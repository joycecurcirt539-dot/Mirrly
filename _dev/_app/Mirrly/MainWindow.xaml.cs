using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Mirrly.Models;
using Mirrly.Pages;
using Mirrly.Services;
using System.Diagnostics;
using Windows.System;
using Windows.UI;

namespace Mirrly;

public sealed partial class MainWindow : Window
{
    private readonly AppLaunchOptions _launchOptions;
    private readonly DispatcherTimer _traySyncTimer;
    private SystemTrayService? _trayService;
    private TrayPopupWindow? _trayPopup;
    private MirrlyHotKeyService? _hotKeyService;
    private IDisposable? _windowMinSizeGuard;
    private MirrlyTrayIconStyle _trayIconStyle = MirrlyTrayIconStyle.Color;
    private Windows.UI.ViewManagement.UISettings? _uiSettings;
    private bool _isPaneExpanded;
    private bool _isWindowVisible = true;
    private bool _isShuttingDown;
    private bool _phoneDisplayBlanked;
    private TrayPopupState? _cachedTrayState;
    private string _currentDownloadUrl = string.Empty;
    private string _latestVersionTag = string.Empty;
    private string _lastChangelogMarkdown = string.Empty;
    private string? _availableUpdateVersion;

    public static MainWindow Instance { get; private set; } = null!;

    public MirrlyHotKeyService? HotKeys => _hotKeyService;

    public MirrlyHotKeyConfig CurrentHotKeyConfig { get; private set; } = MirrlyHotKeyConfig.Default;

    public MainWindow(AppLaunchOptions? launchOptions = null)
    {
        Instance = this;
        _launchOptions = launchOptions ?? AppLaunchOptions.None;
        InitializeComponent();

        MirrlyWindowChromeHelper.ApplyDarkTitleBar(this, "Mirrly", AppTitleBar);
        MirrlyWindowChromeHelper.ApplyInitialWindowSize(this, 1280, 760);
        _windowMinSizeGuard = MirrlyWindowChromeHelper.AttachMinimumSizeConstraint(this, 1080, 640);
        UpdateTitleBarRightInset();

        _traySyncTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _traySyncTimer.Tick += async (_, _) => await RefreshHeaderAndTrayStateAsync();

        MirrlyMotion.AttachPressFeedback(TopPaneToggleButton, pressedScale: 0.94f);
        MirrlyMotion.AttachPressFeedback(TitleBarSessionChip, pressedScale: 0.96f);
        MirrlyMotion.AttachPressFeedback(GlobalPrivacyButton, pressedScale: 0.94f);
        MirrlyMotion.AttachPressFeedback(MinimizeToTrayButton, pressedScale: 0.94f);
        MirrlyMotion.AttachPressFeedback(InstallUpdateButton, pressedScale: 0.97f);
        MirrlyMotion.AttachPressFeedback(SkipVersionButton, pressedScale: 0.96f);
        MirrlyMotion.AttachPressFeedback(CloseUpdateOverlayButton, pressedScale: 0.96f);

        HideUpdateOverlayStoryboard.Completed += (_, _) =>
        {
            UpdateNotificationOverlay.Visibility = Visibility.Collapsed;
        };

        App.SensitiveDataVisibilityChanged += App_SensitiveDataVisibilityChanged;
        AppUpdateService.UpdateStatusChanged += AppUpdateService_UpdateStatusChanged;
        UpdatePrivacyButtonUi();

        CustomTitleBarGrid.SizeChanged += (_, _) => UpdateTitleBarRightInset();
        SizeChanged += (_, _) => UpdateTitleBarRightInset();

        InitializeSystemTray();
        InitializeHotKeys();

        var startupTag = _launchOptions.ShouldOpenDiagnostics
            ? "diagnostics"
            : string.IsNullOrWhiteSpace(_launchOptions.StartPageTag)
                ? "dashboard"
                : _launchOptions.StartPageTag;
        RootNavigationView.SelectedItem ??= ResolveNavigationItem(startupTag) ?? DashboardItem;
        NavigateTo(startupTag);

        _traySyncTimer.Start();
        DispatcherQueue.TryEnqueue(async () => await CheckForAppUpdatesOnStartupAsync());
        Closed += MainWindow_Closed;
    }

    private void InitializeSystemTray()
    {
        _trayIconStyle = MirrlyTrayIconConfig.TryReadStyleFromIniSync(App.Service.Context.MirrlySettingsPath);
        var iconPath = ResolveCurrentTrayIconPath();
        _trayService = new SystemTrayService(DispatcherQueue);
        _trayService.LeftClick += async (_, _) => await ShowTrayPopupAsync(contextMenuMode: false, 0, 0);
        _trayService.RightClick += async (_, coords) => await ShowTrayPopupAsync(contextMenuMode: true, coords.ScreenX, coords.ScreenY);
        _trayService.DoubleClick += (_, _) =>
        {
            _trayPopup?.HideMenu();
            ToggleMainWindowVisibility(forceShow: true);
        };
        _ = _trayService.Initialize("Mirrly", iconPath);

        try
        {
            _uiSettings = new Windows.UI.ViewManagement.UISettings();
            _uiSettings.ColorValuesChanged += UiSettings_ColorValuesChanged;
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Tray theme watcher", $"Не удалось подписаться на смену темы Windows: {ex.Message}", ex);
        }
    }

    private string ResolveCurrentTrayIconPath()
    {
        var assetsDirectory = Path.Combine(AppContext.BaseDirectory, "Assets");
        var isLightTheme = MirrlyTrayIconConfig.ReadSystemUsesLightTheme();
        return MirrlyTrayIconConfig.ResolveIconPath(assetsDirectory, _trayIconStyle, isLightTheme);
    }

    private void ApplyCurrentTrayIcon()
    {
        _trayService?.UpdateIcon(ResolveCurrentTrayIconPath());
    }

    private void UiSettings_ColorValuesChanged(Windows.UI.ViewManagement.UISettings sender, object args)
    {
        if (_isShuttingDown || _trayIconStyle != MirrlyTrayIconStyle.MonoAuto)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(ApplyCurrentTrayIcon);
    }

    public async Task ReloadTrayIconAsync()
    {
        if (_isShuttingDown || _trayService is null)
        {
            return;
        }

        try
        {
            var sections = await App.Service.ReadProductIniAsync();
            var effective = App.Service.GetEffectiveProductSectionSettings(MirrlyProfileCatalog.GlobalId, sections);
            _trayIconStyle = MirrlyTrayIconConfig.FromSettings(effective);
            ApplyCurrentTrayIcon();
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Tray icon reload", $"Не удалось обновить иконку в трее: {ex.Message}", ex);
        }
    }

    private void InitializeHotKeys()
    {
        try
        {
            _hotKeyService = new MirrlyHotKeyService(this, DispatcherQueue);
            _hotKeyService.HotKeyPressed += HotKeyService_HotKeyPressed;
            _hotKeyService.ActivateExistingInstanceRequested += (_, _) =>
            {
                _trayPopup?.HideMenu();
                ToggleMainWindowVisibility(forceShow: true);
            };
            _ = ReloadHotKeysAsync();
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("HotKeys", $"Не удалось инициализировать горячие клавиши: {ex.Message}", ex);
        }
    }

    public async Task ReloadHotKeysAsync()
    {
        if (_isShuttingDown || _hotKeyService is null)
        {
            return;
        }

        try
        {
            var sections = await App.Service.ReadProductIniAsync();
            var effective = App.Service.GetEffectiveProductSectionSettings(MirrlyProfileCatalog.GlobalId, sections);
            var config = MirrlyHotKeyConfig.FromSettings(effective);
            CurrentHotKeyConfig = config;
            _hotKeyService.ApplyConfig(config);
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("HotKeys reload", $"Не удалось применить горячие клавиши: {ex.Message}", ex);
        }
    }

    private async void HotKeyService_HotKeyPressed(object? sender, MirrlyHotKeyAction action)
    {
        try
        {
            switch (action)
            {
                case MirrlyHotKeyAction.ToggleWindow:
                    _trayPopup?.HideMenu();
                    ToggleMainWindowVisibility();
                    break;
                case MirrlyHotKeyAction.ToggleStream:
                    await ToggleStreamFromHotKeyAsync();
                    break;
                case MirrlyHotKeyAction.Screenshot:
                    await CaptureScreenshotFromTrayAsync();
                    break;
                case MirrlyHotKeyAction.TogglePhoneScreen:
                    await TogglePhoneScreenFromHotKeyAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("HotKey action", $"Ошибка выполнения горячей клавиши {action}: {ex.Message}", ex);
        }
    }

    private async Task ToggleStreamFromHotKeyAsync()
    {
        var session = await App.Platform.Sessions.GetActiveSessionAsync();
        if (session is not null)
        {
            await CloseActiveStreamFromTrayAsync();
            return;
        }

        var profileId = _trayPopup?.SelectedProfileId ?? MirrlyProfileCatalog.BalanceId;
        await LaunchProfileFromTrayAsync(profileId);
    }

    private async Task TogglePhoneScreenFromHotKeyAsync()
    {
        var session = await App.Platform.Sessions.GetActiveSessionAsync();
        if (session is null)
        {
            return;
        }

        var nextBlank = !_phoneDisplayBlanked;
        var outcome = await App.Platform.Sessions.SetDisplayBlankAsync(nextBlank);
        if (outcome.Succeeded)
        {
            _phoneDisplayBlanked = nextBlank;
        }
        else
        {
            App.ErrorLog.LogError("HotKey display", outcome.Message, exitCode: outcome.ExitCode);
        }
    }

    private async Task ShowTrayPopupAsync(bool contextMenuMode, int screenX, int screenY)
    {
        try
        {
            var popup = EnsureTrayPopupWindow();
            var initialState = BuildQuickFallbackTrayState(popup.SelectedProfileId);
            popup.UpdateState(initialState);

            if (contextMenuMode)
            {
                popup.ShowContextMenuAt(screenX, screenY);
            }
            else
            {
                popup.ShowQuickWidget();
            }

            var liveState = await CollectTrayStateAsync(popup.SelectedProfileId);
            _cachedTrayState = liveState;
            popup.UpdateState(liveState);
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Tray menu", $"Не удалось открыть окно трея: {ex.Message}", ex);
        }
    }

    private TrayPopupState BuildQuickFallbackTrayState(string selectedProfileId)
    {
        if (_cachedTrayState is { } cached)
        {
            return cached with
            {
                IsMainWindowVisible = _isWindowVisible,
                SelectedProfileId = selectedProfileId,
            };
        }

        var hasSession = TitleBarSessionChip.Visibility == Visibility.Visible;
        return new TrayPopupState(
            IsMainWindowVisible: _isWindowVisible,
            HasActiveSession: hasSession,
            HasReadyDevice: hasSession,
            DeviceTitle: hasSession ? TitleBarSessionText.Text : "Не подключено",
            DeviceSubtitle: hasSession ? "Активно" : "USB или Wi‑Fi",
            SessionSubtitle: hasSession ? "LIVE" : "Нет устройства",
            SelectedProfileId: selectedProfileId,
            VersionTag: $"v{AppUpdateService.CurrentAppVersion}",
            AvailableUpdateVersion: _availableUpdateVersion);
    }

    private TrayPopupWindow EnsureTrayPopupWindow()
    {
        if (_trayPopup is not null)
        {
            return _trayPopup;
        }

        var popup = new TrayPopupWindow();
        popup.ToggleMainWindowRequested += (_, _) =>
        {
            if (_isWindowVisible)
            {
                MinimizeToTray();
            }
            else
            {
                ToggleMainWindowVisibility(forceShow: true);
            }
        };
        popup.LaunchProfileRequested += async (_, profileId) => await LaunchProfileFromTrayAsync(profileId);
        popup.OpenStreamWindowRequested += (_, _) =>
        {
            ToggleMainWindowVisibility(forceShow: true);
            NavigateToTag("dashboard");
        };
        popup.ScreenshotRequested += async (_, _) => await CaptureScreenshotFromTrayAsync();
        popup.CloseStreamRequested += async (_, _) => await CloseActiveStreamFromTrayAsync();
        popup.NavigateRequested += (_, tag) =>
        {
            ToggleMainWindowVisibility(forceShow: true);
            NavigateToTag(tag);
        };
        popup.OpenUpdateRequested += (_, _) =>
        {
            ToggleMainWindowVisibility(forceShow: true);
            var last = AppUpdateService.LastCheckResult;
            if (last is not null && last.UpdateAvailable)
            {
                ShowUpdateModal(last);
            }
            else
            {
                ShowCurrentVersionModal();
            }
        };
        popup.ExitRequested += (_, _) => ExitApplication();

        _trayPopup = popup;
        return popup;
    }

    private async Task<TrayPopupState> CollectTrayStateAsync(string selectedProfileId)
    {
        try
        {
            var session = await App.Platform.Sessions.GetActiveSessionAsync();
            if (session is not null)
            {
                var deviceName = App.SensitiveDataVisible
                    ? session.DisplayTitle
                    : MirrlyProfileCatalog.GetUserLabel(session.ProfileId);
                var sessionSubtitle = session.DisplayInfo.IsValid
                    ? $"{session.DisplayInfo.Width}×{session.DisplayInfo.Height}"
                    : "LIVE";
                return new TrayPopupState(
                    IsMainWindowVisible: _isWindowVisible,
                    HasActiveSession: true,
                    HasReadyDevice: true,
                    DeviceTitle: deviceName,
                    DeviceSubtitle: session.ProfileLabel,
                    SessionSubtitle: sessionSubtitle,
                    SelectedProfileId: selectedProfileId,
                    VersionTag: $"v{AppUpdateService.CurrentAppVersion}",
                    AvailableUpdateVersion: _availableUpdateVersion);
            }

            var snapshot = await App.Service.SynchronizeAdbAsync(forceExternalSync: false);
            var readyDevices = snapshot.Devices.Where(DeviceSelectionResolver.IsOnlineDevice).ToList();
            if (readyDevices.Count == 0)
            {
                return new TrayPopupState(
                    IsMainWindowVisible: _isWindowVisible,
                    HasActiveSession: false,
                    HasReadyDevice: false,
                    DeviceTitle: "Не подключено",
                    DeviceSubtitle: "USB или Wi‑Fi",
                    SessionSubtitle: "Ожидание",
                    SelectedProfileId: selectedProfileId,
                    VersionTag: $"v{AppUpdateService.CurrentAppVersion}",
                    AvailableUpdateVersion: _availableUpdateVersion);
            }

            var primary = readyDevices[0];
            var subtitle = readyDevices.Count > 1
                ? $"{primary.TransportLabel} (+{readyDevices.Count - 1})"
                : primary.TransportLabel;
            return new TrayPopupState(
                IsMainWindowVisible: _isWindowVisible,
                HasActiveSession: false,
                HasReadyDevice: true,
                DeviceTitle: primary.FriendlyModelName,
                DeviceSubtitle: subtitle,
                SessionSubtitle: "Готов",
                SelectedProfileId: selectedProfileId,
                VersionTag: $"v{AppUpdateService.CurrentAppVersion}",
                AvailableUpdateVersion: _availableUpdateVersion);
        }
        catch
        {
            return new TrayPopupState(
                IsMainWindowVisible: _isWindowVisible,
                HasActiveSession: false,
                HasReadyDevice: false,
                DeviceTitle: "Не подключено",
                DeviceSubtitle: "Ошибка ADB",
                SessionSubtitle: "Ожидание",
                SelectedProfileId: selectedProfileId,
                VersionTag: $"v{AppUpdateService.CurrentAppVersion}",
                AvailableUpdateVersion: _availableUpdateVersion);
        }
    }

    private async Task LaunchProfileFromTrayAsync(string profileId)
    {
        try
        {
            var snapshot = await App.Service.SynchronizeAdbAsync(forceExternalSync: false);
            var profile = await App.Platform.Profiles.GetProfileSnapshotAsync(profileId);
            var preferUsb = profile.EffectiveSettings.TryGetValue("use_usb_by_default", out var useUsbValue) &&
                string.Equals(useUsbValue.Trim(), "true", StringComparison.OrdinalIgnoreCase);

            var resolution = DeviceSelectionResolver.ResolveLaunchTarget(null, snapshot.Devices, preferUsb);
            if (resolution.Device is null || !DeviceSelectionResolver.IsOnlineDevice(resolution.Device))
            {
                ToggleMainWindowVisibility(forceShow: true);
                NavigateToTag("dashboard");
                return;
            }

            var serial = DeviceSelectionResolver.ResolveLaunchSerial(resolution.Device, preferUsb);
            var outcome = await App.Platform.Sessions.LaunchProfileAsync(profileId, serial);
            App.LaunchJournal.Record(outcome);

            if (outcome.Succeeded)
            {
                ToggleMainWindowVisibility(forceShow: true);
                NavigateToTag("dashboard");
            }
            else
            {
                App.ErrorLog.LogError("Tray launch", outcome.Message, exitCode: outcome.ExitCode);
                ToggleMainWindowVisibility(forceShow: true);
                NavigateToTag("dashboard");
            }

            await RefreshHeaderAndTrayStateAsync();
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Tray launch", $"Не удалось запустить профиль из трея: {ex.Message}", ex);
        }
    }

    private async Task CaptureScreenshotFromTrayAsync()
    {
        try
        {
            var session = await App.Platform.Sessions.GetActiveSessionAsync();
            var serial = session?.Serial;
            if (string.IsNullOrWhiteSpace(serial))
            {
                var snapshot = await App.Service.SynchronizeAdbAsync(forceExternalSync: false);
                serial = snapshot.Devices.FirstOrDefault(DeviceSelectionResolver.IsOnlineDevice)?.Serial;
            }

            if (string.IsNullOrWhiteSpace(serial))
            {
                return;
            }

            var outcome = await App.Platform.Sessions.CaptureScreenshotAsync(serial);
            if (!outcome.Succeeded)
            {
                App.ErrorLog.LogError("Tray screenshot", outcome.Message, exitCode: outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Tray screenshot", $"Ошибка снимка: {ex.Message}", ex);
        }
    }

    private async Task CloseActiveStreamFromTrayAsync()
    {
        _ = await App.Platform.Sessions.CloseActiveSessionAsync();
        await RefreshHeaderAndTrayStateAsync();
    }

    private async Task RefreshHeaderAndTrayStateAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        try
        {
            var session = await App.Platform.Sessions.GetActiveSessionAsync();
            if (session is not null)
            {
                TitleBarSessionText.Text = session.ProfileLabel;
                if (TitleBarSessionChip.Visibility != Visibility.Visible)
                {
                    TitleBarSessionChip.Visibility = Visibility.Visible;
                    MirrlyMotion.StartStatusPulse(TitleBarSessionDot);
                }

                _trayService?.UpdateTooltip($"Mirrly — {session.ProfileLabel}");
            }
            else
            {
                if (TitleBarSessionChip.Visibility != Visibility.Collapsed)
                {
                    MirrlyMotion.StopStatusPulse(TitleBarSessionDot);
                    TitleBarSessionChip.Visibility = Visibility.Collapsed;
                }

                _trayService?.UpdateTooltip("Mirrly");
            }

            var refreshedTrayState = await CollectTrayStateAsync(_trayPopup?.SelectedProfileId ?? MirrlyProfileCatalog.BalanceId);
            _cachedTrayState = refreshedTrayState;
            if (_trayPopup is { AppWindow.IsVisible: true } popup)
            {
                popup.UpdateState(refreshedTrayState);
            }
        }
        catch
        {
            // Keep header timer resilient.
        }
    }

    public void MinimizeToTray()
    {
        try
        {
            _isWindowVisible = false;
            AppWindow.Hide();
        }
        catch
        {
            // Fallback safe ignore if window is closing.
        }
    }

    public void ToggleMainWindowVisibility(bool forceShow = false)
    {
        if (forceShow || !_isWindowVisible)
        {
            _isWindowVisible = true;
            AppWindow.Show(activateWindow: true);
            Activate();
        }
        else
        {
            MinimizeToTray();
        }
    }

    public void ExitApplication()
    {
        _isShuttingDown = true;
        _trayPopup?.ForceClose();
        _trayPopup = null;
        Close();
    }

    private void UpdateTitleBarRightInset()
    {
        try
        {
            var scale = CustomTitleBarGrid.XamlRoot?.RasterizationScale is > 0
                ? CustomTitleBarGrid.XamlRoot.RasterizationScale
                : 1.0;
            var rightInsetDip = Math.Max(140.0, (AppWindow.TitleBar.RightInset / scale) + 12.0);
            TitleBarRightActionsPanel.Margin = new Thickness(8, 0, rightInsetDip, 0);
        }
        catch
        {
            TitleBarRightActionsPanel.Margin = new Thickness(8, 0, 148, 0);
        }
    }

    private void TopPaneToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _isPaneExpanded = !_isPaneExpanded;
        RootNavigationView.IsPaneOpen = _isPaneExpanded;
    }

    private void GlobalPrivacyButton_Click(object sender, RoutedEventArgs e)
    {
        App.SensitiveDataVisible = !App.SensitiveDataVisible;
        UpdatePrivacyButtonUi();
        MirrlyMotion.AnimateReveal(GlobalPrivacyButton, fromY: 0f, fromScale: 0.92f, durationMs: 140);
    }

    private void App_SensitiveDataVisibilityChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(UpdatePrivacyButtonUi);
    }

    private void UpdatePrivacyButtonUi()
    {
        GlobalPrivacyIcon.Glyph = App.SensitiveDataVisible ? "\uE890" : "\uED1A";
        GlobalPrivacyIcon.Foreground = App.SensitiveDataVisible
            ? (Brush)Application.Current.Resources["MirrlyAccentBrush"]
            : (Brush)Application.Current.Resources["MirrlyTextSecondaryBrush"];
        GlobalPrivacyButton.Background = App.SensitiveDataVisible
            ? new SolidColorBrush(Color.FromArgb(255, 22, 46, 78))
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        GlobalPrivacyButton.BorderBrush = App.SensitiveDataVisible
            ? new SolidColorBrush(Color.FromArgb(255, 62, 116, 184))
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ToolTipService.SetToolTip(
            GlobalPrivacyButton,
            App.SensitiveDataVisible ? "Скрыть личные данные (IP, serial, пути)" : "Показать личные данные");
    }

    private void MinimizeToTrayButton_Click(object sender, RoutedEventArgs e)
    {
        MinimizeToTray();
    }

    private void TitleBarSessionChip_Click(object sender, RoutedEventArgs e)
    {
        NavigateToTag("dashboard");
    }

    private void RootNavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is not string tag)
        {
            return;
        }

        if (string.Equals(tag, "update_status", StringComparison.OrdinalIgnoreCase))
        {
            UpdateStatusItem_Tapped();
        }
    }

    private void RootNavigationView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag)
        {
            return;
        }

        if (string.Equals(tag, "update_status", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        NavigateTo(tag);
    }

    public void NavigateToTag(string tag)
    {
        RootNavigationView.SelectedItem = ResolveNavigationItem(tag);
        NavigateTo(tag);
    }

    private NavigationViewItem? ResolveNavigationItem(string tag) =>
        RootNavigationView.MenuItems
            .Concat(RootNavigationView.FooterMenuItems)
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase));

    private void NavigateTo(string tag)
    {
        var (targetPage, sectionTitle) = tag switch
        {
            "dashboard" => (typeof(DashboardPage), "Хаб"),
            "wifi" => (typeof(WifiPage), "Wi‑Fi Хаб"),
            "devices" => (typeof(DevicesPage), "Устройства"),
            "settings" => (typeof(SettingsPage), "Настройки"),
            "support" => (typeof(SupportPage), "Поддержка"),
            "diagnostics" => (typeof(DiagnosticsPage), "Диагностика"),
            _ => (typeof(DashboardPage), "Хаб")
        };

        if (!string.Equals(TitleBarSectionLabel.Text, sectionTitle, StringComparison.Ordinal))
        {
            TitleBarSectionLabel.Text = sectionTitle;
            MirrlyMotion.AnimateReveal(TitleBarSectionLabel, fromY: 4f, fromScale: 0.96f, durationMs: 140);
        }

        if (RootFrame.CurrentSourcePageType != targetPage)
        {
            RootFrame.Navigate(targetPage, null, new SuppressNavigationTransitionInfo());
        }
    }

    private void RootFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (RootFrame.Content is FrameworkElement pageElement)
        {
            MirrlyMotion.AnimatePageEntrance(pageElement);
            MirrlyMotion.AttachPressFeedbackOnLoaded(pageElement);
        }
    }

    private void AppUpdateService_UpdateStatusChanged(object? sender, AppUpdateResult result)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() => UpdateSidebarStatus(result));
    }

    private async Task CheckForAppUpdatesOnStartupAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        try
        {
            var updateConfig = await ReadUpdateConfigAsync();
            var result = await AppUpdateService.CheckForUpdatesAsync();
            if (_isShuttingDown)
            {
                return;
            }

            UpdateSidebarStatus(result);

            if (!updateConfig.AutoCheck || !result.UpdateAvailable)
            {
                return;
            }

            if (updateConfig.IsVersionSkipped(result.LatestVersion, DateTime.UtcNow))
            {
                return;
            }

            ShowUpdateModal(result);
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("App update startup", $"Ошибка проверки обновлений при запуске: {ex.Message}", ex);
        }
    }

    private async Task<MirrlyUpdateConfig> ReadUpdateConfigAsync()
    {
        var sections = await App.Service.ReadProductIniAsync();
        var effective = App.Service.GetEffectiveProductSectionSettings(MirrlyProfileCatalog.GlobalId, sections);
        return MirrlyUpdateConfig.FromSettings(effective);
    }

    public void UpdateSidebarStatus(AppUpdateResult result)
    {
        if (result is null || _isShuttingDown)
        {
            return;
        }

        _availableUpdateVersion = result.UpdateAvailable ? result.LatestVersion : null;

        if (result.UpdateAvailable)
        {
            var cautionBrush = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
            UpdateStatusIcon.Glyph = "\uE896";
            UpdateStatusIcon.Foreground = cautionBrush;
            UpdateStatusItem.Content = "Доступно обновление";

            UpdateTooltipIcon.Glyph = "\uE896";
            UpdateTooltipIcon.Foreground = cautionBrush;
            UpdateTooltipTitle.Text = "Доступна новая версия";
            UpdateTooltipDesc.Text = $"Версия {result.LatestVersion} ({(result.IsPrerelease ? "Предрелиз" : "Релиз")}) готова к загрузке.";
        }
        else
        {
            var secondaryBrush = (Brush)Application.Current.Resources["MirrlyTextSecondaryBrush"];
            var successBrush = (Brush)Application.Current.Resources["SystemFillColorSuccessBrush"];
            UpdateStatusIcon.Glyph = "\uE930";
            UpdateStatusIcon.Foreground = secondaryBrush;
            UpdateStatusItem.Content = $"Версия v{AppUpdateService.CurrentAppVersion}";

            UpdateTooltipIcon.Glyph = "\uE930";
            UpdateTooltipIcon.Foreground = successBrush;
            UpdateTooltipTitle.Text = result.CheckSucceeded ? "Приложение актуально" : "Статус обновлений";
            UpdateTooltipDesc.Text = result.CheckSucceeded
                ? $"Установлена версия Mirrly v{AppUpdateService.CurrentAppVersion}."
                : result.StatusText;
        }

        if (_cachedTrayState is { } cached)
        {
            var updatedTrayState = cached with
            {
                VersionTag = $"v{AppUpdateService.CurrentAppVersion}",
                AvailableUpdateVersion = _availableUpdateVersion,
            };
            _cachedTrayState = updatedTrayState;
            if (_trayPopup is { AppWindow.IsVisible: true } popup)
            {
                popup.UpdateState(updatedTrayState);
            }
        }
    }

    private void UpdateStatusItem_Tapped()
    {
        var result = AppUpdateService.LastCheckResult;
        if (result is not null && result.UpdateAvailable)
        {
            ShowUpdateModal(result);
            return;
        }

        ShowCurrentVersionModal();
    }

    public void ShowUpdateModal(AppUpdateResult update)
    {
        ShowVersionModal(
            versionTag: update.LatestVersion,
            title: "Доступно обновление",
            changelog: update.Changelog,
            isPrerelease: update.IsPrerelease,
            isNewUpdate: true,
            downloadUrl: update.DownloadUrl);
    }

    public void ShowCurrentVersionModal()
    {
        var last = AppUpdateService.LastCheckResult;
        var changelog = last is not null && last.CheckSucceeded && !string.IsNullOrWhiteSpace(last.Changelog)
            ? last.Changelog
            : AppUpdateService.GetEmbeddedCurrentVersionChangelog();

        ShowVersionModal(
            versionTag: AppUpdateService.CurrentAppVersion,
            title: $"История версии v{AppUpdateService.CurrentAppVersion}",
            changelog: changelog,
            isPrerelease: false,
            isNewUpdate: false,
            downloadUrl: null);
    }

    public void ShowVersionModal(
        string versionTag,
        string title,
        string changelog,
        bool isPrerelease,
        bool isNewUpdate,
        string? downloadUrl)
    {
        _currentDownloadUrl = downloadUrl ?? string.Empty;
        _latestVersionTag = versionTag ?? string.Empty;
        _lastChangelogMarkdown = changelog ?? string.Empty;

        UpdateModalTitleText.Text = title;
        UpdateTagNameText.Text = $"Версия {versionTag}";
        PopulateRichTextBlockWithMarkdown(UpdateChangelogText, _lastChangelogMarkdown);

        UpdateStableBadge.Visibility = isPrerelease ? Visibility.Collapsed : Visibility.Visible;
        UpdatePrereleaseBadge.Visibility = isPrerelease ? Visibility.Visible : Visibility.Collapsed;

        InstallUpdateButton.Visibility = isNewUpdate ? Visibility.Visible : Visibility.Collapsed;
        SkipVersionButton.Visibility = isNewUpdate ? Visibility.Visible : Visibility.Collapsed;
        CloseUpdateOverlayButtonText.Text = isNewUpdate ? "Позже" : "Закрыть";

        UpdateNotificationOverlay.Visibility = Visibility.Visible;
        if (MirrlyMotion.AreAnimationsEnabled)
        {
            ShowUpdateOverlayStoryboard.Begin();
        }
        else
        {
            UpdateNotificationOverlay.Opacity = 1.0;
            UpdateCardScale.ScaleX = 1.0;
            UpdateCardScale.ScaleY = 1.0;
            UpdateCardTranslate.Y = 0;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            Control focusTarget = InstallUpdateButton.Visibility == Visibility.Visible
                ? InstallUpdateButton
                : CloseUpdateOverlayButton;
            focusTarget.Focus(FocusState.Programmatic);
        });
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && UpdateNotificationOverlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            HideUpdateModal();
        }
    }

    private void UpdateNotificationOverlay_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, UpdateNotificationOverlay) &&
            UpdateNotificationOverlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            HideUpdateModal();
        }
    }

    private void UpdateNotificationOverlay_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && UpdateNotificationOverlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            HideUpdateModal();
        }
    }

    private void HideUpdateModal()
    {
        if (MirrlyMotion.AreAnimationsEnabled)
        {
            HideUpdateOverlayStoryboard.Begin();
            return;
        }

        UpdateNotificationOverlay.Opacity = 0.0;
        UpdateNotificationOverlay.Visibility = Visibility.Collapsed;
    }

    private void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        var targetUrl = AppUpdateService.IsSafeReleaseUrl(_currentDownloadUrl)
            ? _currentDownloadUrl
            : AppUpdateService.ReleasesPageUrl;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = targetUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("App update open URL", $"Не удалось открыть страницу релиза: {ex.Message}", ex);
        }

        HideUpdateModal();
    }

    private async void SkipVersion_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_latestVersionTag))
        {
            try
            {
                var current = await ReadUpdateConfigAsync();
                var updated = current with
                {
                    SkippedVersion = _latestVersionTag.Trim(),
                    SkippedVersionUtc = DateTime.UtcNow,
                };
                await App.Service.SaveMirroredProductSectionAsync(
                    MirrlyProfileCatalog.GlobalId,
                    updated.ToSettingsDictionary());
            }
            catch (Exception ex)
            {
                App.ErrorLog.LogError("App update skip", $"Не удалось сохранить пропуск версии: {ex.Message}", ex);
            }
        }

        HideUpdateModal();
    }

    private void CloseUpdateOverlay_Click(object sender, RoutedEventArgs e) => HideUpdateModal();

    private static void PopulateRichTextBlockWithMarkdown(RichTextBlock rtb, string markdown)
    {
        rtb.Blocks.Clear();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return;
        }

        var primaryBrush = (Brush)Application.Current.Resources["MirrlyTextPrimaryBrush"];
        var secondaryBrush = (Brush)Application.Current.Resources["MirrlyTextSecondaryBrush"];
        var accentBrush = (Brush)Application.Current.Resources["MirrlyAccentBrush"];
        var linkBrush = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        var ruleBrush = (Brush)Application.Current.Resources["MirrlyHairlineBrush"];

        var lines = markdown.Split(["\r\n", "\n"], StringSplitOptions.None);
        Paragraph? currentParagraph = null;
        var inCodeFence = false;
        var codeFenceLines = new List<string>();

        void FlushCodeFence()
        {
            if (codeFenceLines.Count == 0)
            {
                return;
            }

            var codeText = string.Join(Environment.NewLine, codeFenceLines);
            codeFenceLines.Clear();
            var codeParagraph = new Paragraph { Margin = new Thickness(0, 6, 0, 8) };
            codeParagraph.Inlines.Add(new InlineUIContainer
            {
                Child = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(255, 8, 11, 16)),
                    BorderBrush = ruleBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 8, 12, 8),
                    Child = new TextBlock
                    {
                        Text = codeText,
                        FontFamily = new FontFamily("Cascadia Mono"),
                        FontSize = 11.5,
                        Foreground = accentBrush,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    },
                },
            });
            rtb.Blocks.Add(codeParagraph);
        }

        foreach (var line in lines)
        {
            var trimmedLine = line.Trim();

            if (trimmedLine.StartsWith("```", StringComparison.Ordinal))
            {
                currentParagraph = null;
                if (inCodeFence)
                {
                    FlushCodeFence();
                    inCodeFence = false;
                }
                else
                {
                    inCodeFence = true;
                    codeFenceLines.Clear();
                }

                continue;
            }

            if (inCodeFence)
            {
                codeFenceLines.Add(line.TrimEnd());
                continue;
            }

            if (trimmedLine.StartsWith('>'))
            {
                var quoteText = trimmedLine.TrimStart('>').Trim();
                var quoteParagraph = new Paragraph { Margin = new Thickness(12, 6, 0, 6) };
                quoteParagraph.Inlines.Add(new Run { Text = "┃  ", FontWeight = FontWeights.Bold, Foreground = accentBrush });
                var quoteContent = new Italic { Foreground = secondaryBrush };
                ParseInlineMarkdown(quoteContent.Inlines, quoteText, accentBrush, linkBrush);
                quoteParagraph.Inlines.Add(quoteContent);
                rtb.Blocks.Add(quoteParagraph);
                currentParagraph = null;
                continue;
            }

            if (trimmedLine.StartsWith('#'))
            {
                var depth = 0;
                while (depth < trimmedLine.Length && trimmedLine[depth] == '#')
                {
                    depth++;
                }

                var headerText = trimmedLine[depth..].Trim();
                var headerParagraph = new Paragraph { Margin = new Thickness(0, depth == 1 ? 12 : 8, 0, 4) };
                headerParagraph.Inlines.Add(new Run
                {
                    Text = headerText,
                    FontSize = depth == 1 ? 15.5 : depth == 2 ? 14 : 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primaryBrush,
                });
                rtb.Blocks.Add(headerParagraph);
                currentParagraph = null;
                continue;
            }

            if (trimmedLine is "---" or "***")
            {
                var ruleParagraph = new Paragraph { Margin = new Thickness(0, 10, 0, 10) };
                ruleParagraph.Inlines.Add(new InlineUIContainer
                {
                    Child = new Border
                    {
                        Height = 1,
                        Background = ruleBrush,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Width = rtb.ActualWidth > 0 ? rtb.ActualWidth : 540,
                    },
                });
                rtb.Blocks.Add(ruleParagraph);
                currentParagraph = null;
                continue;
            }

            if (trimmedLine.StartsWith("* ", StringComparison.Ordinal) ||
                trimmedLine.StartsWith("- ", StringComparison.Ordinal) ||
                trimmedLine.StartsWith("• ", StringComparison.Ordinal))
            {
                var itemText = trimmedLine[2..].Trim();
                var listParagraph = new Paragraph { Margin = new Thickness(14, 3, 0, 3) };
                listParagraph.Inlines.Add(new Run { Text = "•  ", FontWeight = FontWeights.Bold, Foreground = accentBrush });
                ParseInlineMarkdown(listParagraph.Inlines, itemText, accentBrush, linkBrush);
                rtb.Blocks.Add(listParagraph);
                currentParagraph = null;
                continue;
            }

            if (trimmedLine.Length > 2 && char.IsDigit(trimmedLine[0]))
            {
                var dotIndex = trimmedLine.IndexOf('.');
                if (dotIndex > 0 &&
                    dotIndex < trimmedLine.Length - 1 &&
                    trimmedLine[dotIndex + 1] == ' ' &&
                    trimmedLine[..dotIndex].All(char.IsDigit))
                {
                    var numberPrefix = trimmedLine[..(dotIndex + 2)];
                    var itemText = trimmedLine[(dotIndex + 2)..].Trim();
                    var listParagraph = new Paragraph { Margin = new Thickness(14, 3, 0, 3) };
                    listParagraph.Inlines.Add(new Run { Text = numberPrefix + " ", FontWeight = FontWeights.Bold, Foreground = accentBrush });
                    ParseInlineMarkdown(listParagraph.Inlines, itemText, accentBrush, linkBrush);
                    rtb.Blocks.Add(listParagraph);
                    currentParagraph = null;
                    continue;
                }
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                currentParagraph = null;
                continue;
            }

            if (currentParagraph is null)
            {
                currentParagraph = new Paragraph { Margin = new Thickness(0, 4, 0, 4) };
                rtb.Blocks.Add(currentParagraph);
            }
            else
            {
                currentParagraph.Inlines.Add(new LineBreak());
            }

            ParseInlineMarkdown(currentParagraph.Inlines, line, accentBrush, linkBrush);
        }

        if (inCodeFence)
        {
            FlushCodeFence();
        }
    }

    private static void ParseInlineMarkdown(InlineCollection inlines, string text, Brush codeBrush, Brush linkBrush)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end != -1)
                {
                    inlines.Add(new Run
                    {
                        Text = text.Substring(i + 1, end - (i + 1)),
                        FontFamily = new FontFamily("Cascadia Mono"),
                        FontSize = 12,
                        Foreground = codeBrush,
                    });
                    i = end + 1;
                    continue;
                }
            }

            if (text[i] == '[')
            {
                var endText = text.IndexOf("](", i + 1, StringComparison.Ordinal);
                if (endText != -1)
                {
                    var endUrl = text.IndexOf(')', endText + 2);
                    if (endUrl != -1)
                    {
                        var linkText = text.Substring(i + 1, endText - (i + 1));
                        var urlStr = text.Substring(endText + 2, endUrl - (endText + 2));
                        if (Uri.TryCreate(urlStr, UriKind.Absolute, out var uri) &&
                            (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
                        {
                            var hyperlink = new Hyperlink { NavigateUri = uri, Foreground = linkBrush };
                            hyperlink.Inlines.Add(new Run { Text = linkText });
                            inlines.Add(hyperlink);
                            i = endUrl + 1;
                            continue;
                        }
                    }
                }
            }

            if (text.AsSpan(i).StartsWith("**", StringComparison.Ordinal))
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end != -1)
                {
                    var bold = new Bold();
                    ParseInlineMarkdown(bold.Inlines, text.Substring(i + 2, end - (i + 2)), codeBrush, linkBrush);
                    inlines.Add(bold);
                    i = end + 2;
                    continue;
                }
            }

            if (text.AsSpan(i).StartsWith("__", StringComparison.Ordinal))
            {
                var end = text.IndexOf("__", i + 2, StringComparison.Ordinal);
                if (end != -1)
                {
                    var bold = new Bold();
                    ParseInlineMarkdown(bold.Inlines, text.Substring(i + 2, end - (i + 2)), codeBrush, linkBrush);
                    inlines.Add(bold);
                    i = end + 2;
                    continue;
                }
            }

            var nextSpecial = -1;
            for (var k = i + 1; k < text.Length; k++)
            {
                if (text[k] is '*' or '_' or '`' or '[')
                {
                    nextSpecial = k;
                    break;
                }
            }

            if (nextSpecial == -1)
            {
                inlines.Add(new Run { Text = text[i..] });
                break;
            }

            inlines.Add(new Run { Text = text.Substring(i, nextSpecial - i) });
            i = nextSpecial;
        }
    }

    public void ShowNotification(
        string message,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        Exception? exception = null,
        string? source = null,
        int? exitCode = null,
        string? details = null)
    {
        // All visual popup notifications are intentionally disabled.
        // Only errors are persisted silently to App.ErrorLog for diagnostics.
        if (severity == InfoBarSeverity.Error || exception is not null)
        {
            App.ErrorLog.LogError(
                source ?? "Mirrly UI",
                message,
                exception,
                exitCode,
                details);
        }
    }

    private async void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _isShuttingDown = true;
        _traySyncTimer.Stop();
        MirrlyMotion.StopStatusPulse(TitleBarSessionDot);
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        AppUpdateService.UpdateStatusChanged -= AppUpdateService_UpdateStatusChanged;

        try
        {
            _trayPopup?.ForceClose();
            _trayPopup = null;
        }
        catch
        {
            // Ignore popup close failure during shutdown.
        }

        try
        {
            _hotKeyService?.Dispose();
            _hotKeyService = null;
        }
        catch
        {
            // Ignore hotkey cleanup errors on exit.
        }

        try
        {
            _windowMinSizeGuard?.Dispose();
            _windowMinSizeGuard = null;
        }
        catch
        {
            // Ignore window min-size subclass cleanup errors on exit.
        }

        try
        {
            if (_uiSettings is not null)
            {
                _uiSettings.ColorValuesChanged -= UiSettings_ColorValuesChanged;
                _uiSettings = null;
            }
        }
        catch
        {
            // Ignore UISettings unsubscribe errors on exit.
        }

        try
        {
            _trayService?.Dispose();
            _trayService = null;
        }
        catch
        {
            // Ignore tray cleanup errors on exit.
        }

        try
        {
            await App.Service.ShutdownAsync();
            Application.Current.Exit();
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("App shutdown", "Не удалось корректно завершить фоновые процессы Mirrly.", ex);
        }
    }
}
