using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Mirrly.Models;
using Mirrly.Pages;
using Mirrly.Services;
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

        App.SensitiveDataVisibilityChanged += App_SensitiveDataVisibilityChanged;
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
            VersionTag: "scrcpy 5.1");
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
                    VersionTag: "scrcpy 5.1");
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
                    VersionTag: "scrcpy 5.1");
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
                VersionTag: "scrcpy 5.1");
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
                VersionTag: "scrcpy 5.1");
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

    private void RootNavigationView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag)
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
