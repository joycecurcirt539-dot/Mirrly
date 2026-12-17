using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mirrly.Models;
using Mirrly.Services;
using System.Collections.ObjectModel;
using System.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using WinRT.Interop;

namespace Mirrly.Pages;

public sealed partial class DashboardPage : Page
{
    private const string EmptyLaunchConsoleStatus = "Готов к запуску";
    private const string EmptyLaunchConsoleText = "Подробности запуска появятся после старта выбранного профиля.";
    private const string EmptyPreviewPlaceholder = "Подключение экрана...";
    private const double ExpandedControlPanelWidth = 332;
    private const double CompactControlPanelWidth = 0;
    private const double DefaultPhoneAspectRatio = 1080d / 2400d;
    private const double MinimumPhoneViewportHeight = 360;
    private const double MaximumPhoneViewportHeight = 760;
    private const double MinimumPhoneViewportWidth = 190;
    private const double MaximumPhoneViewportWidth = 420;
    private const int AndroidKeycodeBack = 4;
    private const int AndroidKeycodeHome = 3;
    private const int AndroidKeycodeAppSwitch = 187;
    private const long NativeMousePointerId = -1;
    private const uint NativePointerButtonsNone = 0;
    private const uint NativePointerButtonsPrimary = 1;

    private StatusSnapshot? _snapshot;
    private MirrlySessionInfo? _activeSession;
    private readonly ObservableCollection<DeviceInfo> _devices = [];
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _sessionTimer;
    private bool _isRefreshing;
    private bool _isRefreshingActiveSession;
    private bool _isLaunchingProfile;
    private bool _isUpdatingPreviewBounds;
    private bool _isConnectingUsb;
    private bool _preferEmbeddedPreview = true;
    private bool _phonePreviewVisible;
    private bool _isLaunchConsoleExpanded;
    private string _launchConsoleStatus = EmptyLaunchConsoleStatus;
    private string _launchConsoleText = EmptyLaunchConsoleText;
    private PreviewHostBounds? _lastPreviewBounds;
    private NativeSurfaceBounds? _lastNativeSurfaceBounds;
    private DeviceDisplayInfo _currentPhoneDisplayInfo = DeviceDisplayInfo.Empty;
    private string _currentDisplayInfoSerial = string.Empty;
    private string _currentPreviewSessionId = string.Empty;
    private IntPtr _nativeVideoSurfaceHandle;
    private WinRT.IObjectReference? _nativeVideoSurfaceObjectReference;
    private string _registeredNativeSurfaceSessionId = string.Empty;
    private uint _activeNativePointerId;
    private bool _nativePointerActive;
    private DetachedNativePreviewWindow? _detachedNativePreviewWindow;
    private bool _isPhoneDisplayBlanked;

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += DashboardPage_Loaded;
        LayoutUpdated += DashboardPage_LayoutUpdated;
        DevicesListView.ItemsSource = _devices;

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();

        _sessionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _sessionTimer.Tick += async (_, _) => await RefreshActiveSessionAsync();

        RefreshLaunchConsole();
        ResetPhonePreviewUi();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.LaunchJournal.Updated -= LaunchJournal_Updated;
        App.LaunchJournal.Updated += LaunchJournal_Updated;
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        App.SensitiveDataVisibilityChanged += App_SensitiveDataVisibilityChanged;
        _refreshTimer.Start();
        _sessionTimer.Start();
        if (App.LaunchJournal.LastOutcome is { } launchOutcome)
        {
            UpdateLaunchConsole(launchOutcome, expandOnFailure: false);
        }

        _ = RefreshProfileCardMetadataAsync();
        _ = RefreshActiveSessionAsync();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.LaunchJournal.Updated -= LaunchJournal_Updated;
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        _refreshTimer.Stop();
        _sessionTimer.Stop();
        _lastPreviewBounds = null;
        _lastNativeSurfaceBounds = null;
        ReleaseNativeVideoSurfaceHandle();
        if (_detachedNativePreviewWindow is null)
        {
            _ = App.Platform.Sessions.SetVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None);
        }

        if (_activeSession?.SupportsEmbeddedVideoSurface != true)
        {
            _ = App.Service.DetachEmbeddedSessionAsync();
        }
    }

    private async void DashboardPage_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshProfileCardMetadataAsync();
        await RefreshAsync();
        if (!App.Platform.SessionBackend.IsAvailable)
        {
            ShowMessage(App.Platform.SessionBackend.Details, InfoBarSeverity.Warning);
        }
    }

    private async Task RefreshProfileCardMetadataAsync()
    {
        try
        {
            var sections = await App.Service.ReadProductIniAsync();
            LaunchStandardMetaText.Text = FormatProfileMetaSummary(
                App.Service.GetEffectiveProductSectionSettings(MirrlyProfileCatalog.BalanceId, sections),
                defaultSummary: "H.264 · 60 FPS · 10 Мбит/с");
            LaunchMaxQualityMetaText.Text = FormatProfileMetaSummary(
                App.Service.GetEffectiveProductSectionSettings(MirrlyProfileCatalog.MaxQualityId, sections),
                defaultSummary: "H.265 · 120 FPS · 24 Мбит/с");
            LaunchLowLatencyMetaText.Text = FormatProfileMetaSummary(
                App.Service.GetEffectiveProductSectionSettings(MirrlyProfileCatalog.LowLatencyId, sections),
                defaultSummary: "H.265 · 120 FPS · 6 Мбит/с");
        }
        catch
        {
            // Keep existing metadata strings on transient read failure.
        }
    }

    private static string FormatProfileMetaSummary(
        IReadOnlyDictionary<string, string> settings,
        string defaultSummary)
    {
        var videoEnabled = !settings.TryGetValue("video.enabled", out var ve) ||
            !string.Equals(ve.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        if (!videoEnabled)
        {
            return "Только звук (без видео)";
        }

        var parts = new List<string>(4);
        if (settings.TryGetValue("video.codec", out var codec) && !string.IsNullOrWhiteSpace(codec))
        {
            parts.Add(codec.Trim().ToLowerInvariant() switch
            {
                "h264" => "H.264",
                "h265" => "H.265",
                "av1" => "AV1",
                _ => codec.Trim().ToUpperInvariant(),
            });
        }
        else
        {
            parts.Add("Авто-кодек");
        }

        if (settings.TryGetValue("video.max_fps", out var fps) && !string.IsNullOrWhiteSpace(fps))
        {
            parts.Add(fps.Trim() == "0" ? "Без лимита FPS" : $"{fps.Trim()} FPS");
        }

        if (settings.TryGetValue("video.bit_rate", out var bitrate) && !string.IsNullOrWhiteSpace(bitrate))
        {
            var trimmed = bitrate.Trim();
            if (trimmed.EndsWith("M", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add($"{trimmed[..^1]} Мбит/с");
            }
            else if (trimmed.EndsWith("K", StringComparison.OrdinalIgnoreCase))
            {
                parts.Add($"{trimmed[..^1]} Кбит/с");
            }
            else
            {
                parts.Add(trimmed);
            }
        }

        var audioDisabled = (settings.TryGetValue("audio.enabled", out var ae) &&
            string.Equals(ae.Trim(), "false", StringComparison.OrdinalIgnoreCase)) ||
            (settings.TryGetValue("audio.muted", out var am) &&
            string.Equals(am.Trim(), "true", StringComparison.OrdinalIgnoreCase));
        if (audioDisabled)
        {
            parts.Add("без звука");
        }

        return parts.Count == 0 ? defaultSummary : string.Join(" · ", parts);
    }

    private void LaunchJournal_Updated(object? sender, LaunchOutcome outcome)
    {
        DispatcherQueue.TryEnqueue(() => UpdateLaunchConsole(outcome, expandOnFailure: !outcome.Succeeded));
    }

    private async Task RefreshAsync(bool forceExternalSync = false)
    {
        if (_isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            _snapshot = await App.Service.SynchronizeAdbAsync(forceExternalSync: forceExternalSync);
            OverallStatusText.Text = _snapshot.OnlineDeviceCount == 0
                ? "Подключённых устройств не найдено"
                : $"Найдено устройств: {_snapshot.OnlineDeviceCount} ({_snapshot.UsbDeviceCount} USB · {_snapshot.NetworkDeviceCount} Wi‑Fi)";

            var selectedIdentity = GetSelectedDevice()?.StableIdentity;
            SyncDevices(_snapshot.Devices);

            DevicesListView.SelectedItem = DeviceSelectionResolver.ResolveListSelection(_devices, selectedIdentity);
            UpdateSelectedDeviceCaption();
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка обновления: {ex.Message}", InfoBarSeverity.Error, ex, "Hub dashboard refresh");
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void SyncDevices(IReadOnlyList<DeviceInfo> devices)
    {
        var toRemove = _devices
            .Where(existing => !devices.Any(device => SameDevice(existing, device)))
            .ToList();
        foreach (var device in toRemove)
        {
            _devices.Remove(device);
        }

        for (var index = 0; index < devices.Count; index++)
        {
            var incoming = devices[index];
            var existing = _devices.FirstOrDefault(device => SameDevice(device, incoming));
            if (existing is null)
            {
                _devices.Insert(Math.Min(index, _devices.Count), incoming);
                continue;
            }

            var oldIndex = _devices.IndexOf(existing);
            if (oldIndex != index)
            {
                _devices.Move(oldIndex, index);
            }

            if (!SameDeviceContent(_devices[index], incoming))
            {
                _devices[index] = incoming;
            }
        }

        if (_devices.Count == 0)
        {
            DevicesListView.SelectedItem = null;
            DevicesListView.Visibility = Visibility.Collapsed;
            DashboardDevicesEmptyState.Visibility = Visibility.Visible;
        }
        else
        {
            DevicesListView.Visibility = Visibility.Visible;
            DashboardDevicesEmptyState.Visibility = Visibility.Collapsed;
        }
    }

    private void GoToWifiHubButton_Click(object sender, RoutedEventArgs e) =>
        MainWindow.Instance.NavigateToTag("wifi");

    private static bool SameDevice(DeviceInfo left, DeviceInfo right) =>
        left.StableIdentity.Equals(right.StableIdentity, StringComparison.OrdinalIgnoreCase);

    private static bool SameDeviceContent(DeviceInfo left, DeviceInfo right) =>
        SameDevice(left, right) &&
        left.Serial.Equals(right.Serial, StringComparison.OrdinalIgnoreCase) &&
        left.Status.Equals(right.Status, StringComparison.OrdinalIgnoreCase) &&
        left.Product.Equals(right.Product, StringComparison.OrdinalIgnoreCase) &&
        left.Model.Equals(right.Model, StringComparison.OrdinalIgnoreCase) &&
        left.DeviceName.Equals(right.DeviceName, StringComparison.OrdinalIgnoreCase) &&
        left.TransportId.Equals(right.TransportId, StringComparison.OrdinalIgnoreCase) &&
        left.Manufacturer.Equals(right.Manufacturer, StringComparison.OrdinalIgnoreCase) &&
        left.MarketName.Equals(right.MarketName, StringComparison.OrdinalIgnoreCase) &&
        left.HardwareSerial.Equals(right.HardwareSerial, StringComparison.OrdinalIgnoreCase) &&
        left.UsbSerial.Equals(right.UsbSerial, StringComparison.OrdinalIgnoreCase) &&
        left.NetworkSerial.Equals(right.NetworkSerial, StringComparison.OrdinalIgnoreCase) &&
        left.PhysicalDeviceId.Equals(right.PhysicalDeviceId, StringComparison.OrdinalIgnoreCase);

    private async Task RefreshActiveSessionAsync(bool forcePreviewAnimation = false)
    {
        if (_isRefreshingActiveSession)
        {
            return;
        }

        _isRefreshingActiveSession = true;
        try
        {
            var previousSessionId = _activeSession?.SessionId ?? string.Empty;
            _activeSession = await App.Platform.Sessions.GetActiveSessionAsync();
            if (_activeSession is null)
            {
                ActiveSessionCard.Visibility = Visibility.Collapsed;
                ResetPhonePreviewUi();
                return;
            }

            if (!_activeSession.SessionId.Equals(previousSessionId, StringComparison.OrdinalIgnoreCase))
            {
                _isPhoneDisplayBlanked = false;
                _registeredNativeSurfaceSessionId = string.Empty;
                _lastNativeSurfaceBounds = null;
            }

            ActiveSessionTitleText.Text = FormatSensitive(_activeSession.DisplayTitle);
            await EnsurePhoneDisplayInfoAsync();
            ActiveSessionDetailsText.Text = BuildActiveSessionDetailsText(_activeSession, _currentPhoneDisplayInfo);
            ActiveSessionCard.Visibility = _preferEmbeddedPreview ? Visibility.Collapsed : Visibility.Visible;
            await UpdatePhonePreviewAsync(forcePreviewAnimation);
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка статуса окна телефона: {ex.Message}", InfoBarSeverity.Error, ex, "Active session refresh");
        }
        finally
        {
            _isRefreshingActiveSession = false;
        }
    }

    private DeviceInfo? GetSelectedDevice() => DevicesListView.SelectedItem as DeviceInfo;

    private void UpdateSelectedDeviceCaption()
    {
        var device = GetSelectedDevice();
        if (device != null)
        {
            CurrentDeviceText.Text = device.FriendlyModelName;
            SelectedDeviceLine2Text.Text = FormatSensitive(device.SerialSummary);
        }
        else if (_devices.Count > 1)
        {
            CurrentDeviceText.Text = $"Выберите телефон ({_devices.Count})";
            SelectedDeviceLine2Text.Text = "Несколько устройств подключено одновременно.";
        }
        else
        {
            CurrentDeviceText.Text = "Устройство не выбрано";
            SelectedDeviceLine2Text.Text = _snapshot?.LastDevice is not null
                ? $"Последний: {FormatSensitive(_snapshot.LastDevice.Endpoint)}"
                : "Подключите телефон по USB или Wi‑Fi.";
        }

        var hasOnlineDevice = DeviceSelectionResolver.IsOnlineDevice(device);
        var hasScreenshotTarget = !string.IsNullOrWhiteSpace(GetCommandTargetSerial());
        LaunchStandardBtn.IsEnabled = hasOnlineDevice;
        LaunchMaxQualityBtn.IsEnabled = hasOnlineDevice;
        LaunchLowLatencyBtn.IsEnabled = hasOnlineDevice;
        CaptureScreenshotBtn.IsEnabled = hasScreenshotTarget;
        UpdateUsbHintBanner();
    }

    private void UpdateUsbHintBanner()
    {
        var selected = GetSelectedDevice();
        if (selected is not null && DeviceSelectionResolver.IsOnlineDevice(selected))
        {
            UsbHintInfoBar.Visibility = Visibility.Collapsed;
            return;
        }

        if (selected is null && _devices.Any(DeviceSelectionResolver.IsOnlineDevice))
        {
            UsbHintInfoBar.Visibility = Visibility.Collapsed;
            return;
        }

        var usbDevice = selected is { IsNetworkDevice: false }
            ? selected
            : _devices.FirstOrDefault(static item => !item.IsNetworkDevice && !DeviceSelectionResolver.IsOnlineDevice(item));

        if (usbDevice is not null)
        {
            var status = usbDevice.Status.Trim().ToLowerInvariant();
            if (status == "unauthorized")
            {
                UsbHintInfoBar.Severity = InfoBarSeverity.Warning;
                UsbHintInfoBar.Title = "Подтвердите отладку по USB";
                UsbHintInfoBar.Message = "Разблокируйте телефон, нажмите «Разрешить отладку» и «Подключить USB».";
                UsbHintInfoBar.Visibility = Visibility.Visible;
                return;
            }

            if (status == "offline")
            {
                UsbHintInfoBar.Severity = InfoBarSeverity.Warning;
                UsbHintInfoBar.Title = "USB-устройство offline";
                UsbHintInfoBar.Message = "Нажмите «Подключить USB» или переключите режим USB на «Передача файлов».";
                UsbHintInfoBar.Visibility = Visibility.Visible;
                return;
            }

            if (!DeviceSelectionResolver.IsOnlineDevice(usbDevice))
            {
                UsbHintInfoBar.Severity = InfoBarSeverity.Warning;
                UsbHintInfoBar.Title = $"USB: {usbDevice.StatusLabel}";
                UsbHintInfoBar.Message = "Включите отладку и нажмите «Подключить USB».";
                UsbHintInfoBar.Visibility = Visibility.Visible;
                return;
            }
        }

        UsbHintInfoBar.Visibility = Visibility.Collapsed;
    }

    private async Task LaunchSelectedAsync(string profileId)
    {
        if (_isLaunchingProfile)
        {
            ShowMessage("Запуск уже выполняется.", InfoBarSeverity.Informational);
            return;
        }

        _isLaunchingProfile = true;
        try
        {
            var profileSnapshot = await App.Platform.Profiles.GetProfileSnapshotAsync(profileId);
            var preferUsb = profileSnapshot.EffectiveSettings.TryGetValue("use_usb_by_default", out var useUsbValue) &&
                string.Equals(useUsbValue.Trim(), "true", StringComparison.OrdinalIgnoreCase);

            var resolution = DeviceSelectionResolver.ResolveLaunchTarget(GetSelectedDevice(), _devices, preferUsb);
            if (resolution.Device is null && _devices.Count == 0)
            {
                await WaitForRefreshIdleAsync();
                await RefreshAsync(forceExternalSync: true);
                resolution = DeviceSelectionResolver.ResolveLaunchTarget(GetSelectedDevice(), _devices, preferUsb);
            }

            if (resolution.IsAmbiguous)
            {
                ShowMessage(
                    $"Подключено несколько устройств ({resolution.OnlineDeviceCount}). Выберите нужное слева.",
                    InfoBarSeverity.Warning);
                return;
            }

            if (resolution.Device is null)
            {
                ShowMessage(
                    _devices.Count == 0
                        ? "Нет подключённых устройств."
                        : "Нет готовых устройств ADB.",
                    _devices.Count == 0 ? InfoBarSeverity.Error : InfoBarSeverity.Warning);
                return;
            }

            var device = resolution.Device;
            if (resolution.AutoSelected)
            {
                DevicesListView.SelectedItem = device;
                UpdateSelectedDeviceCaption();
            }

            if (!DeviceSelectionResolver.IsOnlineDevice(device))
            {
                ShowMessage($"Телефон не готов: {device.Status}.", InfoBarSeverity.Warning);
                return;
            }

            var targetSerial = DeviceSelectionResolver.ResolveLaunchSerial(device, preferUsb);
            var profileLabel = MirrlyProfileCatalog.GetUserLabel(profileId);
            _preferEmbeddedPreview = true;
            ShowMessage($"Запуск «{profileLabel}»...", InfoBarSeverity.Informational);
            var outcome = await App.Platform.Sessions.LaunchProfileAsync(profileId, targetSerial);
            App.LaunchJournal.Record(outcome);
            UpdateLaunchConsole(outcome, expandOnFailure: !outcome.Succeeded);
            ShowMessage(
                outcome.Message,
                outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                source: $"{profileLabel} launch",
                exitCode: outcome.ExitCode);

            await RefreshActiveSessionAsync(forcePreviewAnimation: outcome.Succeeded);

            if (outcome.Succeeded && _activeSession is null)
            {
                _launchConsoleStatus = "Сессия стартовала, но экран телефона пока не подключился.";
                _launchConsoleText = BuildLaunchConsoleText(outcome);
                SetLaunchConsoleExpanded(true);
                RefreshLaunchConsole();
                ShowMessage("Сессия стартовала, но экран пока не найден.", InfoBarSeverity.Warning, source: $"{profileLabel} launch");
            }
        }
        catch (Exception ex)
        {
            _launchConsoleStatus = "Ошибка запуска трансляции.";
            _launchConsoleText = BuildExceptionLaunchConsoleText(ex);
            SetLaunchConsoleExpanded(true);
            RefreshLaunchConsole();
            ShowMessage($"Запуск не удался: {ex.Message}", InfoBarSeverity.Error, ex, "Profile launch");
        }
        finally
        {
            _isLaunchingProfile = false;
        }
    }

    private async Task WaitForRefreshIdleAsync()
    {
        for (var attempt = 0; attempt < 50 && _isRefreshing; attempt++)
        {
            await Task.Delay(100);
        }
    }

    private async Task UpdatePhonePreviewAsync(bool forceAnimation = false)
    {
        if (_activeSession is null)
        {
            ResetPhonePreviewUi();
            return;
        }

        await EnsurePhoneDisplayInfoAsync();
        UpdatePhonePreviewText();
        UpdatePhoneDisplayToggleUi();
        UpdatePhoneViewportLayout();

        if (_preferEmbeddedPreview)
        {
            PhonePreviewCard.Visibility = Visibility.Visible;
            SetEmbeddedLayoutActive(true);
            EmbedPhoneWindowButton.Visibility = Visibility.Collapsed;
            EmbedActiveSessionButton.Visibility = Visibility.Collapsed;
            OpenDetachedPhoneWindowButton.Visibility = Visibility.Visible;
            NativeVideoSurfacePanel.Visibility = _activeSession.SupportsEmbeddedVideoSurface
                ? Visibility.Visible
                : Visibility.Collapsed;
            PhonePreviewPlaceholderText.Text = _activeSession.SupportsEmbeddedVideoSurface
                ? "Подключение экрана..."
                : "Совместимый режим предпросмотра.";
            PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;

            var embedded = _activeSession.SupportsEmbeddedVideoSurface
                ? await UpdateNativeVideoSurfaceAsync(force: true)
                : await UpdateEmbeddedPreviewBoundsAsync(force: true);
            if (embedded)
            {
                UpdatePhonePreviewText();
                PhonePreviewPlaceholderPanel.Visibility = Visibility.Collapsed;
                ShowPhonePreviewCard(forceAnimation);
                return;
            }

            PhonePreviewPlaceholderText.Text = _activeSession.SupportsEmbeddedVideoSurface
                ? "Ожидание первого кадра..."
                : "Откройте экран в отдельном окне, если предпросмотр не подключился.";
            PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;
            ShowPhonePreviewCard(forceAnimation);
            return;
        }

        if (_activeSession.SupportsEmbeddedVideoSurface)
        {
            if (_detachedNativePreviewWindow is null)
            {
                await App.Platform.Sessions.SetVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None);
            }
        }
        else
        {
            await App.Platform.Sessions.SetVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None);
            await App.Service.DetachEmbeddedSessionAsync();
        }

        SetEmbeddedLayoutActive(false);
        _lastPreviewBounds = null;
        _lastNativeSurfaceBounds = null;
        _registeredNativeSurfaceSessionId = string.Empty;
        NativeVideoSurfacePanel.Visibility = Visibility.Collapsed;
        EmbedPhoneWindowButton.Visibility = Visibility.Visible;
        EmbedActiveSessionButton.Visibility = Visibility.Visible;
        OpenDetachedPhoneWindowButton.Visibility = Visibility.Collapsed;
        UpdatePhonePreviewText();
        PhonePreviewCard.Visibility = Visibility.Collapsed;
        _phonePreviewVisible = false;
    }

    private async Task<bool> UpdateEmbeddedPreviewBoundsAsync(bool force = false)
    {
        if (_activeSession is null || !_preferEmbeddedPreview)
        {
            return false;
        }

        if (!TryGetPhonePreviewBounds(out var bounds))
        {
            return false;
        }

        if (!force && _lastPreviewBounds.HasValue && _lastPreviewBounds.Value.Equals(bounds))
        {
            return true;
        }

        if (_isUpdatingPreviewBounds)
        {
            return false;
        }

        _isUpdatingPreviewBounds = true;
        try
        {
            var mainWindowHandle = WindowNative.GetWindowHandle(MainWindow.Instance);
            var embedded = await App.Service.EmbedActiveSessionIntoWindowAsync(
                mainWindowHandle,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height);

            if (embedded)
            {
                _lastPreviewBounds = bounds;
            }

            return embedded;
        }
        finally
        {
            _isUpdatingPreviewBounds = false;
        }
    }

    private async Task<bool> UpdateNativeVideoSurfaceAsync(bool force = false)
    {
        if (_activeSession is null ||
            !_preferEmbeddedPreview ||
            !_activeSession.SupportsEmbeddedVideoSurface)
        {
            return false;
        }

        if (!TryGetNativeSurfaceBounds(out var bounds))
        {
            return false;
        }

        if (_isUpdatingPreviewBounds)
        {
            return false;
        }

        _isUpdatingPreviewBounds = true;
        try
        {
            var target = EnsureNativeVideoSurfaceHandle();
            if (target == IntPtr.Zero)
            {
                return false;
            }

            var sessionChanged = !_registeredNativeSurfaceSessionId.Equals(
                _activeSession.SessionId,
                StringComparison.OrdinalIgnoreCase);
            var boundsChanged = !_lastNativeSurfaceBounds.HasValue ||
                !_lastNativeSurfaceBounds.Value.Equals(bounds);

            if (!force && !sessionChanged && !boundsChanged)
            {
                return true;
            }

            OperationOutcome outcome;
            if (sessionChanged)
            {
                outcome = await App.Platform.Sessions.SetVideoSurfaceAsync(new MirrlyVideoSurfaceInfo
                {
                    Kind = MirrlyVideoSurfaceKind.SwapChainPanel,
                    NativeTarget = target,
                    PixelWidth = bounds.Width,
                    PixelHeight = bounds.Height,
                    RasterizationScale = bounds.RasterizationScale,
                });
            }
            else
            {
                outcome = await App.Platform.Sessions.ResizeVideoSurfaceAsync(
                    bounds.Width,
                    bounds.Height,
                    bounds.RasterizationScale);
            }

            if (outcome.Succeeded)
            {
                _registeredNativeSurfaceSessionId = _activeSession.SessionId;
                _lastNativeSurfaceBounds = bounds;
            }

            return outcome.Succeeded;
        }
        finally
        {
            _isUpdatingPreviewBounds = false;
        }
    }

    private Task<bool> UpdatePreferredEmbeddedPreviewAsync(bool force = false)
    {
        if (_activeSession?.SupportsEmbeddedVideoSurface == true)
        {
            return UpdateNativeVideoSurfaceAsync(force);
        }

        return UpdateEmbeddedPreviewBoundsAsync(force);
    }

    private bool TryGetPhonePreviewBounds(out PreviewHostBounds bounds)
    {
        bounds = default;

        if (MainWindow.Instance.Content is not UIElement root ||
            PhonePreviewHost.ActualWidth < 40 ||
            PhonePreviewHost.ActualHeight < 40)
        {
            return false;
        }

        try
        {
            var transform = PhonePreviewHost.TransformToVisual(root);
            var topLeft = transform.TransformPoint(new Point(0, 0));
            var scale = PhonePreviewHost.XamlRoot?.RasterizationScale ?? 1.0;
            bounds = new PreviewHostBounds(
                (int)Math.Round(topLeft.X * scale),
                (int)Math.Round(topLeft.Y * scale),
                (int)Math.Round(PhonePreviewHost.ActualWidth * scale),
                (int)Math.Round(PhonePreviewHost.ActualHeight * scale));

            return bounds.Width > 0 && bounds.Height > 0;
        }
        catch
        {
            return false;
        }
    }

    private bool TryGetNativeSurfaceBounds(out NativeSurfaceBounds bounds)
    {
        bounds = default;

        if (NativeVideoSurfacePanel.ActualWidth < 40 ||
            NativeVideoSurfacePanel.ActualHeight < 40)
        {
            return false;
        }

        var scale = NativeVideoSurfacePanel.XamlRoot?.RasterizationScale ?? 1.0;
        bounds = new NativeSurfaceBounds(
            (int)Math.Round(NativeVideoSurfacePanel.ActualWidth * scale),
            (int)Math.Round(NativeVideoSurfacePanel.ActualHeight * scale),
            (float)scale);

        return bounds.Width > 0 && bounds.Height > 0;
    }

    private IntPtr EnsureNativeVideoSurfaceHandle()
    {
        if (_nativeVideoSurfaceHandle != IntPtr.Zero)
        {
            return _nativeVideoSurfaceHandle;
        }

        try
        {
            if (NativeVideoSurfacePanel is not WinRT.IWinRTObject winrtObject)
            {
                ShowMessage("WinUI video surface недоступен.", InfoBarSeverity.Warning);
                return IntPtr.Zero;
            }

            _nativeVideoSurfaceObjectReference = winrtObject.NativeObject;
            _nativeVideoSurfaceHandle = _nativeVideoSurfaceObjectReference.ThisPtr;
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка видеоповерхности: {ex.Message}", InfoBarSeverity.Warning, ex, "Native video surface");
            _nativeVideoSurfaceHandle = IntPtr.Zero;
        }

        return _nativeVideoSurfaceHandle;
    }

    private void ReleaseNativeVideoSurfaceHandle()
    {
        if (_nativeVideoSurfaceHandle == IntPtr.Zero)
        {
            return;
        }

        _nativeVideoSurfaceHandle = IntPtr.Zero;
        _nativeVideoSurfaceObjectReference = null;
        _registeredNativeSurfaceSessionId = string.Empty;
        _lastNativeSurfaceBounds = null;
    }

    private void ShowPhonePreviewCard(bool forceAnimation)
    {
        PhonePreviewCard.Visibility = Visibility.Visible;
        MirrlyMotion.StartStatusPulse(EmbeddedPreviewLiveDot);
        if (_phonePreviewVisible && !forceAnimation)
        {
            return;
        }

        _phonePreviewVisible = true;
        MirrlyMotion.AnimatePanelReveal(PhonePreviewCard, fromY: 12f, durationMs: 200);
    }

    private void ResetPhonePreviewUi()
    {
        _lastPreviewBounds = null;
        _lastNativeSurfaceBounds = null;
        _phonePreviewVisible = false;
        _isPhoneDisplayBlanked = false;
        _currentPreviewSessionId = string.Empty;
        _registeredNativeSurfaceSessionId = string.Empty;
        _currentDisplayInfoSerial = string.Empty;
        _currentPhoneDisplayInfo = DeviceDisplayInfo.Empty;
        MirrlyMotion.StopStatusPulse(EmbeddedPreviewLiveDot);
        NativeVideoSurfacePanel.Visibility = Visibility.Collapsed;
        ReleaseNativeVideoSurfaceHandle();
        SetEmbeddedLayoutActive(false);
        PhonePreviewCard.Visibility = Visibility.Collapsed;
        PhonePreviewPlaceholderText.Text = EmptyPreviewPlaceholder;
        PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;
        EmbedPhoneWindowButton.Visibility = Visibility.Collapsed;
        EmbedActiveSessionButton.Visibility = Visibility.Collapsed;
        OpenDetachedPhoneWindowButton.Visibility = Visibility.Visible;
        UpdatePhoneDisplayToggleUi();
        UpdatePhoneViewportLayout();
    }

    private void SetEmbeddedLayoutActive(bool active)
    {
        ControlColumnDefinition.Width = new GridLength(active ? CompactControlPanelWidth : ExpandedControlPanelWidth);
        PhoneColumnDefinition.Width = active ? GridLength.Auto : new GridLength(0);

        ActiveSessionCard.Visibility = !active && _activeSession is not null ? Visibility.Visible : Visibility.Collapsed;
        LaunchCard.Visibility = active ? Visibility.Collapsed : Visibility.Visible;

        UpdatePhoneViewportLayout();
    }

    private void ShowMessage(
        string message,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        Exception? exception = null,
        string? source = null,
        int? exitCode = null)
    {
        MainWindow.Instance.ShowNotification(FormatSensitive(message), severity, exception, source, exitCode);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        MirrlyMotion.AnimateIconSpinOnce(RefreshDevicesIcon);
        await RefreshAsync(forceExternalSync: true);
    }

    private async void ConnectUsbButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isConnectingUsb)
        {
            return;
        }

        _isConnectingUsb = true;
        ConnectUsbButton.IsEnabled = false;
        try
        {
            OverallStatusText.Text = "Поиск и подключение USB-устройства...";
            var targetUsbSerial = GetSelectedDevice() is { IsNetworkDevice: false } selectedUsb
                ? selectedUsb.Serial
                : null;
            var outcome = await App.Platform.Transport.ConnectUsbAsync(targetUsbSerial);
            if (!outcome.Succeeded)
            {
                OverallStatusText.Text = outcome.Message;
            }
            await RefreshAsync(forceExternalSync: false);
        }
        catch (Exception ex)
        {
            ShowMessage($"Не удалось подключить USB: {ex.Message}", InfoBarSeverity.Error, ex, "USB connect");
        }
        finally
        {
            _isConnectingUsb = false;
            ConnectUsbButton.IsEnabled = true;
        }
    }

    private void DevicesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectedDeviceCaption();
    }

    private void App_SensitiveDataVisibilityChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateSelectedDeviceCaption();
            RefreshDevicesListVisuals();
            RefreshLaunchConsole();

            if (_activeSession is not null)
            {
                ActiveSessionTitleText.Text = FormatSensitive(_activeSession.DisplayTitle);
                ActiveSessionDetailsText.Text = BuildActiveSessionDetailsText(_activeSession, _currentPhoneDisplayInfo);
                UpdatePhonePreviewText();
            }
        });
    }

    private void RefreshDevicesListVisuals()
    {
        var selected = DevicesListView.SelectedItem;
        DevicesListView.ItemsSource = null;
        DevicesListView.ItemsSource = _devices;
        DevicesListView.SelectedItem = selected;
    }

    private void ConsoleExpandToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetLaunchConsoleExpanded(!_isLaunchConsoleExpanded);
    }

    private void SetLaunchConsoleExpanded(bool expanded)
    {
        _isLaunchConsoleExpanded = expanded;
        LaunchConsoleTextBox.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ConsoleExpandChevronIcon.Glyph = expanded ? "\uE70E" : "\uE70D";
        if (expanded)
        {
            MirrlyMotion.AnimatePanelReveal(LaunchConsoleTextBox, fromY: 6f, durationMs: 160);
        }
    }

    private void ClearLaunchConsoleButton_Click(object sender, RoutedEventArgs e)
    {
        _launchConsoleStatus = EmptyLaunchConsoleStatus;
        _launchConsoleText = EmptyLaunchConsoleText;
        App.LaunchJournal.Clear();
        RefreshLaunchConsole();
        _ = MirrlyMotion.FlashIconConfirmAsync(ClearLaunchConsoleIcon, holdMs: 950);
    }

    private void CopyLaunchConsoleButton_Click(object sender, RoutedEventArgs e)
    {
        var text = LaunchConsoleTextBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = FormatSensitive(_launchConsoleText);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        _ = MirrlyMotion.FlashIconConfirmAsync(CopyLaunchConsoleIcon, holdMs: 1150);
    }

    private async void LaunchStandardButton_Click(object sender, RoutedEventArgs e)
    {
        await LaunchSelectedAsync("balance");
    }

    private async void LaunchMaxQualityButton_Click(object sender, RoutedEventArgs e)
    {
        await LaunchSelectedAsync("max-quality");
    }

    private async void LaunchLowLatencyButton_Click(object sender, RoutedEventArgs e)
    {
        await LaunchSelectedAsync("low-latency");
    }

    private async void OpenDetachedPhoneWindowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null)
        {
            ShowMessage("Активная трансляция не найдена.", InfoBarSeverity.Warning);
            return;
        }

        if (_activeSession.SupportsEmbeddedVideoSurface)
        {
            _preferEmbeddedPreview = false;
            await App.Platform.Sessions.SetVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None);
            ReleaseNativeVideoSurfaceHandle();
            NativeVideoSurfacePanel.Visibility = Visibility.Collapsed;
            PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;

            _detachedNativePreviewWindow?.Close();
            var windowOptions = await GetDetachedPreviewWindowOptionsAsync(_activeSession.ProfileId);
            _detachedNativePreviewWindow = new DetachedNativePreviewWindow(
                _activeSession,
                windowOptions,
                onEmbedRequested: () => DispatcherQueue.TryEnqueue(() => EmbedPhoneWindowButton_Click(this, new RoutedEventArgs())));
            _detachedNativePreviewWindow.Closed += (_, _) =>
            {
                _detachedNativePreviewWindow = null;
            };
            _detachedNativePreviewWindow.Activate();

            ShowMessage("Трансляция вынесена в отдельное окно.", InfoBarSeverity.Success);
            await RefreshActiveSessionAsync();
            return;
        }

        _preferEmbeddedPreview = false;
        var ok = await App.Service.OpenActiveSessionInSeparateWindowAsync();
        ShowMessage(
            ok ? "Окно телефона открыто отдельно." : "Не удалось вынести окно отдельно.",
            ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        await RefreshActiveSessionAsync();
    }

    private async Task<DetachedPreviewWindowOptions> GetDetachedPreviewWindowOptionsAsync(string profileId)
    {
        try
        {
            var sections = await App.Service.ReadProductIniAsync();
            var settings = App.Service.GetEffectiveProductSectionSettings(profileId, sections);
            return DetachedPreviewWindowOptions.FromSettings(settings);
        }
        catch (Exception ex)
        {
            ShowMessage(
                "Не удалось прочитать настройки отдельного окна, применяются стандартные.",
                InfoBarSeverity.Warning,
                ex,
                "Detached preview settings");
            return DetachedPreviewWindowOptions.Default;
        }
    }

    private async void EmbedPhoneWindowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null)
        {
            ShowMessage("Активная трансляция не найдена.", InfoBarSeverity.Warning);
            return;
        }

        _preferEmbeddedPreview = true;
        if (_detachedNativePreviewWindow is not null)
        {
            _detachedNativePreviewWindow.ClearSurfaceOnClose = false;
            _detachedNativePreviewWindow.Close();
            _detachedNativePreviewWindow = null;
        }

        ActiveSessionCard.Visibility = Visibility.Collapsed;
        await UpdatePhonePreviewAsync(forceAnimation: true);
    }

    private async void CaptureScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var serial = GetCommandTargetSerial();
            if (string.IsNullOrWhiteSpace(serial))
            {
                return;
            }

            var outcome = await App.Platform.Sessions.CaptureScreenshotAsync(serial);
            if (outcome.Succeeded)
            {
                _ = MirrlyMotion.FlashIconConfirmAsync(CaptureScreenshotIcon);
                _ = MirrlyMotion.FlashIconConfirmAsync(TopCaptureScreenshotIcon);
            }
            else
            {
                ShowMessage(
                    outcome.Message,
                    InfoBarSeverity.Error,
                    source: "Screenshot capture",
                    exitCode: outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка снимка экрана: {ex.Message}", InfoBarSeverity.Error, ex, "Screenshot capture");
        }
    }

    private async void PhoneBackButton_Click(object sender, RoutedEventArgs e) =>
        await SendPhoneCommandAsync(serial => App.Platform.Sessions.SendBackAsync(serial), "Назад");

    private async void PhoneHomeButton_Click(object sender, RoutedEventArgs e) =>
        await SendPhoneCommandAsync(serial => App.Platform.Sessions.SendHomeAsync(serial), "Домой");

    private async void PhoneAppSwitchButton_Click(object sender, RoutedEventArgs e) =>
        await SendPhoneCommandAsync(serial => App.Platform.Sessions.SendAppSwitchAsync(serial), "Недавние");

    private async void NativeVideoSurfacePanel_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!CanUseNativeInputPlane())
        {
            return;
        }

        NativeVideoSurfacePanel.Focus(FocusState.Pointer);
        NativeVideoSurfacePanel.CapturePointer(e.Pointer);
        _nativePointerActive = true;
        _activeNativePointerId = e.Pointer.PointerId;
        e.Handled = true;

        await SendNativePointerAsync(e, MirrlyPointerAction.Down, showFailure: true);
    }

    private async void NativeVideoSurfacePanel_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!CanUseNativeInputPlane() ||
            !_nativePointerActive ||
            e.Pointer.PointerId != _activeNativePointerId)
        {
            return;
        }

        e.Handled = true;
        await SendNativePointerAsync(e, MirrlyPointerAction.Move);
    }

    private async void NativeVideoSurfacePanel_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!CanUseNativeInputPlane() ||
            !_nativePointerActive ||
            e.Pointer.PointerId != _activeNativePointerId)
        {
            return;
        }

        e.Handled = true;
        await SendNativePointerAsync(e, MirrlyPointerAction.Up, showFailure: true);
        NativeVideoSurfacePanel.ReleasePointerCapture(e.Pointer);
        _nativePointerActive = false;
    }

    private async void NativeVideoSurfacePanel_PointerCanceled(object sender, PointerRoutedEventArgs e) =>
        await CancelNativePointerAsync(e);

    private async void NativeVideoSurfacePanel_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        await CancelNativePointerAsync(e);

    private async void NativeVideoSurfacePanel_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!CanUseNativeInputPlane() ||
            !TryGetNormalizedNativePointerPosition(e, out var normalizedX, out var normalizedY))
        {
            return;
        }

        var wheelDelta = e.GetCurrentPoint(NativeVideoSurfacePanel).Properties.MouseWheelDelta;
        if (wheelDelta == 0)
        {
            return;
        }

        e.Handled = true;
        var outcome = await App.Platform.Sessions.SendScrollAsync(
            normalizedX,
            normalizedY,
            horizontalDelta: 0,
            verticalDelta: wheelDelta / 120f);
        if (!outcome.Succeeded)
        {
            ShowMessage(outcome.Message, InfoBarSeverity.Warning, source: "Phone input: scroll");
        }
    }

    private async void NativeVideoSurfacePanel_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!CanUseNativeInputPlane() ||
            !TryMapVirtualKeyToAndroidKey(e.Key, out var androidKeycode))
        {
            return;
        }

        e.Handled = true;
        var outcome = await App.Platform.Sessions.SendAndroidKeyAsync(
            GetCommandTargetSerial(),
            androidKeycode);
        if (!outcome.Succeeded)
        {
            ShowMessage(outcome.Message, InfoBarSeverity.Warning, source: "Phone input: key");
        }
    }

    private async void NativeVideoSurfacePanel_CharacterReceived(
        UIElement sender,
        CharacterReceivedRoutedEventArgs args)
    {
        if (!CanUseNativeInputPlane() || args.Character < 0x20)
        {
            return;
        }

        var text = char.ConvertFromUtf32((int)args.Character);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        args.Handled = true;
        var outcome = await App.Platform.Sessions.SendTextAsync(text);
        if (!outcome.Succeeded)
        {
            ShowMessage(outcome.Message, InfoBarSeverity.Warning, source: "Phone input: text");
        }
    }

    private async void TogglePhoneScreenButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var blank = !_isPhoneDisplayBlanked;
            var outcome = await App.Platform.Sessions.SetDisplayBlankAsync(blank);
            if (outcome.Succeeded)
            {
                _isPhoneDisplayBlanked = blank;
                UpdatePhoneDisplayToggleUi();
            }

            ShowMessage(
                outcome.Message,
                outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                source: "Phone command: Экран",
                exitCode: outcome.ExitCode);
        }
        catch (Exception ex)
        {
            ShowMessage($"Экран: ошибка команды: {ex.Message}", InfoBarSeverity.Error, ex, "Phone command: Экран");
        }
    }

    private async Task SendPhoneCommandAsync(Func<string?, Task<OperationOutcome>> command, string actionName)
    {
        try
        {
            var serial = GetCommandTargetSerial();
            var outcome = await command(serial);
            if (!outcome.Succeeded)
            {
                ShowMessage(
                    outcome.Message,
                    InfoBarSeverity.Warning,
                    source: $"Phone command: {actionName}",
                    exitCode: outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            ShowMessage($"{actionName}: ошибка команды: {ex.Message}", InfoBarSeverity.Error, ex, $"Phone command: {actionName}");
        }
    }

    private string? GetCommandTargetSerial()
    {
        if (!string.IsNullOrWhiteSpace(_activeSession?.Serial))
        {
            return _activeSession.Serial;
        }

        return GetSelectedDevice()?.Serial;
    }

    private bool CanUseNativeInputPlane() =>
        _activeSession?.SupportsNativeInputPlane == true &&
        _preferEmbeddedPreview &&
        NativeVideoSurfacePanel.Visibility == Visibility.Visible;

    private async Task SendNativePointerAsync(
        PointerRoutedEventArgs args,
        MirrlyPointerAction action,
        bool showFailure = false)
    {
        if (!TryGetNormalizedNativePointerPosition(args, out var normalizedX, out var normalizedY))
        {
            return;
        }

        var outcome = await App.Platform.Sessions.SendPointerAsync(
            NativeMousePointerId,
            action,
            normalizedX,
            normalizedY,
            GetNativePointerButtons(action));
        if (!outcome.Succeeded && showFailure)
        {
            ShowMessage(outcome.Message, InfoBarSeverity.Warning, source: "Phone input: pointer");
        }
    }

    private async Task CancelNativePointerAsync(PointerRoutedEventArgs args)
    {
        if (!CanUseNativeInputPlane() ||
            !_nativePointerActive ||
            args.Pointer.PointerId != _activeNativePointerId)
        {
            return;
        }

        args.Handled = true;
        await SendNativePointerAsync(args, MirrlyPointerAction.Cancel);
        _nativePointerActive = false;
    }

    private bool TryGetNormalizedNativePointerPosition(
        PointerRoutedEventArgs args,
        out float normalizedX,
        out float normalizedY)
    {
        normalizedX = 0;
        normalizedY = 0;

        if (NativeVideoSurfacePanel.ActualWidth <= 0 ||
            NativeVideoSurfacePanel.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            var position = args.GetCurrentPoint(NativeVideoSurfacePanel).Position;
            normalizedX = Clamp01((float)(position.X / NativeVideoSurfacePanel.ActualWidth));
            normalizedY = Clamp01((float)(position.Y / NativeVideoSurfacePanel.ActualHeight));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryMapVirtualKeyToAndroidKey(VirtualKey key, out int androidKeycode)
    {
        androidKeycode = key switch
        {
            VirtualKey.Escape => AndroidKeycodeBack,
            VirtualKey.GoBack => AndroidKeycodeBack,
            VirtualKey.Back => 67,
            VirtualKey.Delete => 112,
            VirtualKey.Enter => 66,
            VirtualKey.Tab => 61,
            VirtualKey.Space => 62,
            VirtualKey.Up => 19,
            VirtualKey.Down => 20,
            VirtualKey.Left => 21,
            VirtualKey.Right => 22,
            VirtualKey.PageUp => 92,
            VirtualKey.PageDown => 93,
            VirtualKey.Home => 122,
            VirtualKey.End => 123,
            _ => 0,
        };

        return androidKeycode != 0;
    }

    private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);

    private static uint GetNativePointerButtons(MirrlyPointerAction action) =>
        action is MirrlyPointerAction.Up or MirrlyPointerAction.Cancel
            ? NativePointerButtonsNone
            : NativePointerButtonsPrimary;

    private async Task EnsurePhoneDisplayInfoAsync(bool force = false)
    {
        var sessionDisplayInfo = CreateDisplayInfo(_activeSession);
        if (sessionDisplayInfo.IsValid)
        {
            _currentPhoneDisplayInfo = sessionDisplayInfo;
            _currentDisplayInfoSerial = _activeSession?.Serial ?? string.Empty;
            _currentPreviewSessionId = _activeSession?.SessionId ?? string.Empty;
            return;
        }

        var serial = GetCommandTargetSerial();
        if (string.IsNullOrWhiteSpace(serial))
        {
            _currentPhoneDisplayInfo = DeviceDisplayInfo.Empty;
            _currentDisplayInfoSerial = string.Empty;
            return;
        }

        if (!force &&
            serial.Equals(_currentDisplayInfoSerial, StringComparison.OrdinalIgnoreCase) &&
            _currentPhoneDisplayInfo.IsValid)
        {
            return;
        }

        _currentPhoneDisplayInfo = await App.Service.GetDeviceDisplayInfoAsync(serial);
        _currentDisplayInfoSerial = serial;
        _currentPreviewSessionId = _activeSession?.SessionId ?? string.Empty;
    }

    private void UpdatePhonePreviewText()
    {
        if (_activeSession is null)
        {
            EmbeddedPreviewBadgeText.Text = "ЭКРАН";
            return;
        }

        var parts = new List<string>(3)
        {
            _activeSession.ProfileLabel.ToUpperInvariant(),
        };

        if (_currentPhoneDisplayInfo.IsValid)
        {
            parts.Add($"{_currentPhoneDisplayInfo.Width}×{_currentPhoneDisplayInfo.Height}");
        }

        if (_activeSession.AverageVideoLatencyMs > 0)
        {
            parts.Add($"{_activeSession.AverageVideoLatencyMs} мс");
        }

        EmbeddedPreviewBadgeText.Text = string.Join(" · ", parts);
    }

    private static string BuildActiveSessionDetailsText(MirrlySessionInfo session, DeviceDisplayInfo displayInfo)
    {
        var parts = new List<string>();
        if (displayInfo.IsValid)
        {
            parts.Add(displayInfo.ResolutionText);
        }

        parts.Add($"с {session.StartedAtText}");
        if (session.SupportsEmbeddedVideoSurface && session.VideoFramesRendered > 0)
        {
            parts.Add($"кадры: {session.VideoFramesRendered}");
            if (session.AverageAudioLatencyMs > 0)
            {
                parts.Add($"звук: {session.AverageAudioLatencyMs} мс");
            }
        }

        return string.Join(" · ", parts);
    }

    private bool UpdatePhoneViewportLayout()
    {
        var aspectRatio = _currentPhoneDisplayInfo.IsValid && _currentPhoneDisplayInfo.AspectRatio > 0
            ? _currentPhoneDisplayInfo.AspectRatio
            : DefaultPhoneAspectRatio;

        var viewportHeight = CalculatePhoneViewportHeight();
        var viewportWidth = Math.Clamp(viewportHeight * aspectRatio, MinimumPhoneViewportWidth, MaximumPhoneViewportWidth);
        viewportHeight = Math.Clamp(viewportWidth / aspectRatio, MinimumPhoneViewportHeight, MaximumPhoneViewportHeight);

        var roundedWidth = Math.Round(viewportWidth);
        var roundedHeight = Math.Round(viewportHeight);

        if (Math.Abs(PhonePreviewViewport.Width - roundedWidth) < 0.5 &&
            Math.Abs(PhonePreviewViewport.Height - roundedHeight) < 0.5)
        {
            return false;
        }

        PhonePreviewViewport.Width = roundedWidth;
        PhonePreviewViewport.Height = roundedHeight;
        PhoneDeviceShell.Width = roundedWidth + 8;
        PhoneDeviceShell.Height = roundedHeight + 8;
        return true;
    }

    private double CalculatePhoneViewportHeight()
    {
        var viewportHeight = PageScrollViewer.ActualHeight;
        if (viewportHeight < 200)
        {
            viewportHeight = ActualHeight;
        }

        if (viewportHeight < 200)
        {
            viewportHeight = 760;
        }

        var targetHeight = viewportHeight - 165;
        return Math.Clamp(targetHeight, MinimumPhoneViewportHeight, MaximumPhoneViewportHeight);
    }

    private void UpdatePhoneDisplayToggleUi()
    {
        ToolTipService.SetToolTip(
            TopTogglePhoneDisplayButton,
            _isPhoneDisplayBlanked
                ? "Включить экран телефона"
                : "Погасить экран телефона");
        TopTogglePhoneDisplayIcon.Glyph = _isPhoneDisplayBlanked ? "\uE706" : "\uE7E8";
    }

    private static DeviceDisplayInfo CreateDisplayInfo(MirrlySessionInfo? session)
    {
        if (session is null || !session.DisplayInfo.IsValid)
        {
            return DeviceDisplayInfo.Empty;
        }

        return session.DisplayInfo;
    }

    private async void BringActiveSessionButton_Click(object sender, RoutedEventArgs e)
    {
        var ok = await App.Platform.Sessions.BringActiveSessionToFrontAsync();
        if (!ok)
        {
            ShowMessage("Окно телефона не найдено.", InfoBarSeverity.Warning);
        }

        await RefreshActiveSessionAsync();
    }

    private async void CloseActiveSessionButton_Click(object sender, RoutedEventArgs e)
    {
        _preferEmbeddedPreview = true;
        var ok = await App.Platform.Sessions.CloseActiveSessionAsync();
        ShowMessage(
            ok ? "Трансляция остановлена." : "Активная трансляция не найдена.",
            ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        await RefreshActiveSessionAsync();
    }

    private async void PhonePreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_preferEmbeddedPreview || _activeSession is null)
        {
            return;
        }

        UpdatePhoneViewportLayout();
        await UpdatePreferredEmbeddedPreviewAsync(force: true);
    }

    private async void DashboardPage_LayoutUpdated(object? sender, object e)
    {
        if (_activeSession is null || PhonePreviewCard.Visibility != Visibility.Visible)
        {
            return;
        }

        if (!UpdatePhoneViewportLayout() || !_preferEmbeddedPreview)
        {
            return;
        }

        await UpdatePreferredEmbeddedPreviewAsync();
    }

    private async void PageScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_activeSession is null || PhonePreviewCard.Visibility != Visibility.Visible || !_preferEmbeddedPreview)
        {
            return;
        }

        if (_activeSession.SupportsEmbeddedVideoSurface)
        {
            return;
        }

        await UpdateEmbeddedPreviewBoundsAsync(force: true);
    }

    private void UpdateLaunchConsole(LaunchOutcome outcome, bool expandOnFailure)
    {
        _launchConsoleStatus = outcome.Message;
        _launchConsoleText = BuildLaunchConsoleText(outcome);
        if (expandOnFailure && !_isLaunchConsoleExpanded)
        {
            SetLaunchConsoleExpanded(true);
        }

        RefreshLaunchConsole();
    }

    private static string BuildLaunchConsoleText(LaunchOutcome outcome)
    {
        var builder = new StringBuilder();
        builder.AppendLine(outcome.Succeeded ? "Итог: запуск выполнен." : "Итог: запуск не выполнен.");
        builder.AppendLine($"Сообщение: {outcome.Message}");

        if (outcome.ExitCode is not null)
        {
            builder.AppendLine($"Код выхода: {outcome.ExitCode.Value}");
        }

        if (!string.IsNullOrWhiteSpace(outcome.CommandText))
        {
            builder.AppendLine();
            builder.AppendLine("Команда:");
            builder.AppendLine(outcome.CommandText);
        }

        var technicalDetails = BuildReadableTechnicalDetails(outcome.ConsoleText);
        if (!string.IsNullOrWhiteSpace(technicalDetails))
        {
            builder.AppendLine();
            builder.AppendLine("Детали:");
            builder.Append(technicalDetails);
        }

        return builder.ToString().TrimEnd();
    }

    private static string BuildExceptionLaunchConsoleText(Exception exception)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Итог: ошибка запуска.");
        builder.AppendLine($"Сообщение: {exception.Message}");
        builder.AppendLine();
        builder.AppendLine(exception.ToString());
        return builder.ToString().TrimEnd();
    }

    private static string BuildReadableTechnicalDetails(string consoleText)
    {
        if (string.IsNullOrWhiteSpace(consoleText))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var rawLine in consoleText.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (!string.IsNullOrWhiteSpace(line))
            {
                builder.AppendLine($"- {line}");
            }
        }

        return builder.ToString().TrimEnd();
    }

    private void RefreshLaunchConsole()
    {
        LaunchConsoleStatusText.Text = FormatSensitive(_launchConsoleStatus);
        LaunchConsoleTextBox.Text = FormatSensitive(_launchConsoleText);
    }

    private string FormatSensitive(string value) =>
        App.SensitiveDataVisible ? value : SensitiveDataMasker.Mask(value);

    private readonly record struct PreviewHostBounds(int X, int Y, int Width, int Height);

    private readonly record struct NativeSurfaceBounds(int Width, int Height, float RasterizationScale);
}
