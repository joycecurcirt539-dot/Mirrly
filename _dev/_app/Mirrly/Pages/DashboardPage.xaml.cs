using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Mirrly.Models;
using Mirrly.Services;
using System.Collections.ObjectModel;
using System.Text;
using Windows.Foundation;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using WinRT.Interop;

namespace Mirrly.Pages;

public sealed partial class DashboardPage : Page
{
    private const string EmptyLaunchConsoleStatus = "После первой попытки запуска здесь появится диагностический вывод.";
    private const string EmptyLaunchConsoleText = "Здесь появится понятный журнал запуска: что Mirrly сделал, чем ответил ADB/native runtime и где искать причину, если запуск не удался.";
    private const string EmptyPreviewStatus = "После запуска Mirrly подключит экран Android-телефона сюда.";
    private const string EmptyPreviewPlaceholder = "Экран телефона появится здесь после успешного запуска.";
    private const double ExpandedControlPanelWidth = 360;
    private const double CompactControlPanelWidth = 0;
    private const double DefaultPhoneAspectRatio = 1080d / 2400d;
    private const double MinimumPhoneViewportHeight = 360;
    private const double MaximumPhoneViewportHeight = 760;
    private const double MinimumPhoneViewportWidth = 190;
    private const double MaximumPhoneViewportWidth = 430;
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
    private bool _preferEmbeddedPreview = true;
    private bool _phonePreviewVisible;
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

        UpdateSensitiveToggleUi();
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
            UpdateLaunchConsole(launchOutcome);
        }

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
        await RefreshAsync();
    }

    private void LaunchJournal_Updated(object? sender, LaunchOutcome outcome)
    {
        DispatcherQueue.TryEnqueue(() => UpdateLaunchConsole(outcome));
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
            OverallStatusText.Text = $"ADB видит {_snapshot.OnlineDeviceCount} Android-устройств ({_snapshot.UsbDeviceCount} USB, {_snapshot.NetworkDeviceCount} Wi‑Fi)";

            var selectedIdentity = GetSelectedDevice()?.StableIdentity;
            SyncDevices(_snapshot.Devices);

            if (_devices.Count > 0)
            {
                DevicesListView.SelectedItem =
                    _devices.FirstOrDefault(device => device.StableIdentity.Equals(selectedIdentity, StringComparison.OrdinalIgnoreCase)) ??
                    _devices[0];
            }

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
        }
    }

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
            ActiveSessionCard.Visibility = Visibility.Visible;
            UpdateQuickActionsVisibility();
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
            CurrentDeviceText.Text = device.DisplayTitle;
            SelectedDeviceLine2Text.Text = $"ADB: {FormatSensitive(device.SerialSummary)}";
            SelectedDeviceLine3Text.Text = BuildSelectedDeviceDetails(device);
        }
        else
        {
            CurrentDeviceText.Text = "Устройство не выбрано";
            SelectedDeviceLine2Text.Text = _snapshot?.LastDevice is not null
                ? $"Последнее устройство: {FormatSensitive(_snapshot.LastDevice.Endpoint)}"
                : "Выберите Android-телефон в списке слева.";
            SelectedDeviceLine3Text.Text = "После выбора станут доступны запуск трансляции и снимки.";
        }

        var hasOnlineDevice = device?.Status.Equals("device", StringComparison.OrdinalIgnoreCase) == true;
        var hasScreenshotTarget = !string.IsNullOrWhiteSpace(GetCommandTargetSerial());
        LaunchStandardBtn.IsEnabled = hasOnlineDevice;
        LaunchMaxQualityBtn.IsEnabled = hasOnlineDevice;
        LaunchLowLatencyBtn.IsEnabled = hasOnlineDevice;
        CaptureScreenshotBtn.IsEnabled = hasScreenshotTarget;
        UpdateQuickActionsVisibility();
    }

    private async Task LaunchSelectedAsync(string profileId)
    {
        if (_isLaunchingProfile)
        {
            ShowMessage("Запуск уже идет. Подождите, пока Mirrly закончит текущую попытку.", InfoBarSeverity.Informational);
            return;
        }

        _isLaunchingProfile = true;
        try
        {
            var device = GetSelectedDevice();
            if (device is null)
            {
                if (_devices.Count == 0)
                {
                    await WaitForRefreshIdleAsync();
                    await RefreshAsync(forceExternalSync: true);
                }

                device = _devices.FirstOrDefault(candidate =>
                    candidate.Status.Equals("device", StringComparison.OrdinalIgnoreCase));
                if (device is not null)
                {
                    DevicesListView.SelectedItem = device;
                    UpdateSelectedDeviceCaption();
                }
            }

            if (device == null)
            {
                ShowMessage("Нет подключенных устройств. Пожалуйста, подключите телефон.", InfoBarSeverity.Error);
                return;
            }

            if (!device.Status.Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                ShowMessage($"Телефон найден, но ADB не готов: {device.Status}. Разрешите отладку на телефоне и обновите список.", InfoBarSeverity.Warning);
                return;
            }

            var profileLabel = MirrlyProfileCatalog.GetUserLabel(profileId);
            _preferEmbeddedPreview = true;
            ShowMessage($"Запускаю {profileLabel} и проверяю, что сессия не завершилась мгновенно...", InfoBarSeverity.Informational);
            var outcome = await App.Platform.Sessions.LaunchProfileAsync(profileId, device.Serial);
            App.LaunchJournal.Record(outcome);
            UpdateLaunchConsole(outcome);
            ShowMessage(
                outcome.Message,
                outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                source: $"{profileLabel} launch",
                exitCode: outcome.ExitCode);

            await RefreshActiveSessionAsync(forcePreviewAnimation: outcome.Succeeded);

            if (outcome.Succeeded && _activeSession is null)
            {
                _launchConsoleStatus = "Native session стартовала, но экран телефона пока не найден.";
                _launchConsoleText = BuildLaunchConsoleText(outcome) +
                    Environment.NewLine +
                    "Что это значит: Mirrly смог запустить native-сессию, но пока не увидел активный экран телефона. Обычно стоит проверить разрешение ADB на телефоне и строки технических деталей ниже.";
                RefreshLaunchConsole();

                ShowMessage(
                    "Native session стартовала, но экран телефона пока не найден. Смотри журнал запуска ниже.",
                    InfoBarSeverity.Warning,
                    source: $"{profileLabel} launch");
            }
        }
        catch (Exception ex)
        {
            _launchConsoleStatus = "Mirrly поймал исключение во время запуска.";
            _launchConsoleText = BuildExceptionLaunchConsoleText(ex);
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

        PhonePreviewCard.Visibility = Visibility.Visible;

        if (_preferEmbeddedPreview)
        {
            SetEmbeddedLayoutActive(true);
            EmbedPhoneWindowButton.Visibility = Visibility.Collapsed;
            EmbedActiveSessionButton.Visibility = Visibility.Collapsed;
            OpenDetachedPhoneWindowButton.Visibility = Visibility.Visible;
            NativeVideoSurfacePanel.Visibility = _activeSession.SupportsEmbeddedVideoSurface
                ? Visibility.Visible
                : Visibility.Collapsed;
            PhonePreviewPlaceholderText.Text = _activeSession.SupportsEmbeddedVideoSurface
                ? "Mirrly подключает D3D11 renderer к WinUI video surface."
                : "Mirrly держит здесь совместимый режим предпросмотра.";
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
                ? "Native surface пока не подключился. Mirrly оставляет место под встроенный renderer."
                : "Совместимый встроенный режим пока не подключился. Mirrly держит место, пока вы не откроете телефон отдельным окном.";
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
        PhonePreviewPlaceholderText.Text = "Окно телефона вынесено отдельно. Верните его обратно, когда понадобится встроенный режим.";
        PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;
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
                ShowMessage("WinUI video surface не отдал native object reference.", InfoBarSeverity.Warning);
                return IntPtr.Zero;
            }

            _nativeVideoSurfaceObjectReference = winrtObject.NativeObject;
            _nativeVideoSurfaceHandle = _nativeVideoSurfaceObjectReference.ThisPtr;
        }
        catch (Exception ex)
        {
            ShowMessage($"WinUI video surface недоступен: {ex.Message}", InfoBarSeverity.Warning, ex, "Native video surface");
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
        if (_phonePreviewVisible && !forceAnimation)
        {
            PhonePreviewCard.Visibility = Visibility.Visible;
            PhonePreviewCard.Opacity = 1;
            PhonePreviewCardTranslateTransform.Y = 0;
            return;
        }

        _phonePreviewVisible = true;
        PhonePreviewCard.Visibility = Visibility.Visible;
        PhonePreviewCard.Opacity = 0;
        PhonePreviewCardTranslateTransform.Y = 18;

        var storyboard = new Storyboard();

        var fadeAnimation = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(260),
        };
        Storyboard.SetTarget(fadeAnimation, PhonePreviewCard);
        Storyboard.SetTargetProperty(fadeAnimation, "Opacity");

        var slideAnimation = new DoubleAnimation
        {
            From = 18,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(320),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(slideAnimation, PhonePreviewCardTranslateTransform);
        Storyboard.SetTargetProperty(slideAnimation, "Y");

        storyboard.Children.Add(fadeAnimation);
        storyboard.Children.Add(slideAnimation);
        storyboard.Begin();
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
        NativeVideoSurfacePanel.Visibility = Visibility.Collapsed;
        ReleaseNativeVideoSurfaceHandle();
        SetEmbeddedLayoutActive(false);
        PhonePreviewCard.Visibility = Visibility.Collapsed;
        PhonePreviewCard.Opacity = 0;
        PhonePreviewCardTranslateTransform.Y = 18;
        PhoneSessionSummaryCard.Visibility = Visibility.Collapsed;
        PhoneSessionSummaryStatusText.Text = EmptyPreviewStatus;
        PhoneSessionSummaryMetricsText.Text = "Размер и плотность экрана появятся после чтения ADB.";
        PhonePreviewPlaceholderText.Text = EmptyPreviewPlaceholder;
        PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;
        EmbedPhoneWindowButton.Visibility = Visibility.Collapsed;
        EmbedActiveSessionButton.Visibility = Visibility.Collapsed;
        OpenDetachedPhoneWindowButton.Visibility = Visibility.Visible;
        UpdatePhoneDisplayToggleUi();
        UpdateQuickActionsVisibility();
        UpdatePhoneViewportLayout();
    }

    private void SetEmbeddedLayoutActive(bool active)
    {
        ControlColumnDefinition.Width = new GridLength(active ? CompactControlPanelWidth : ExpandedControlPanelWidth);
        PhoneColumnDefinition.Width = active ? GridLength.Auto : new GridLength(0);

        ControlPanelTitle.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        SelectedDeviceCard.Visibility = Visibility.Collapsed;
        PrivacyTipCard.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        ActiveSessionCard.Visibility = active ? Visibility.Collapsed : ActiveSessionCard.Visibility;
        LaunchCard.Visibility = active ? Visibility.Collapsed : Visibility.Visible;

        LaunchStandardText.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        CaptureScreenshotText.Visibility = active ? Visibility.Collapsed : Visibility.Visible;

        LaunchStandardBtn.Padding = active ? new Thickness(0) : new Thickness(20);
        LaunchStandardBtn.Width = active ? 52 : double.NaN;
        LaunchStandardBtn.Height = active ? 52 : double.NaN;
        LaunchStandardBtn.HorizontalAlignment = active ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

        CaptureScreenshotBtn.Padding = active ? new Thickness(0) : new Thickness(14);
        CaptureScreenshotBtn.Width = active ? 52 : double.NaN;
        CaptureScreenshotBtn.Height = active ? 52 : double.NaN;
        CaptureScreenshotBtn.HorizontalAlignment = active ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

        UpdateQuickActionsVisibility();
        UpdatePhoneViewportLayout();
    }

    private void UpdateQuickActionsVisibility()
    {
        var showQuickActions = _activeSession is not null && !_preferEmbeddedPreview;
        QuickActionsTitle.Visibility = showQuickActions ? Visibility.Visible : Visibility.Collapsed;
        QuickActionsCard.Visibility = showQuickActions ? Visibility.Visible : Visibility.Collapsed;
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
        await RefreshAsync(forceExternalSync: true);
    }

    private void DevicesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectedDeviceCaption();
    }

    private void ToggleSensitiveButton_Click(object sender, RoutedEventArgs e)
    {
        App.SensitiveDataVisible = !App.SensitiveDataVisible;
        UpdateSensitiveToggleUi();
        UpdateSelectedDeviceCaption();
        RefreshDevicesListVisuals();
        RefreshLaunchConsole();

        if (_activeSession is not null)
        {
            ActiveSessionTitleText.Text = FormatSensitive(_activeSession.DisplayTitle);
            ActiveSessionDetailsText.Text = BuildActiveSessionDetailsText(_activeSession, _currentPhoneDisplayInfo);
            UpdatePhonePreviewText();
        }
    }

    private void App_SensitiveDataVisibilityChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateSensitiveToggleUi();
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

    private void ClearLaunchConsoleButton_Click(object sender, RoutedEventArgs e)
    {
        _launchConsoleStatus = EmptyLaunchConsoleStatus;
        _launchConsoleText = EmptyLaunchConsoleText;
        App.LaunchJournal.Clear();
        RefreshLaunchConsole();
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
            ShowMessage("Журнал запуска пока пуст.", InfoBarSeverity.Informational);
            return;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        ShowMessage("Журнал запуска скопирован.", InfoBarSeverity.Success);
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
            ShowMessage("Активная сессия телефона пока не найдена.", InfoBarSeverity.Warning);
            return;
        }

        if (_activeSession.SupportsEmbeddedVideoSurface)
        {
            _preferEmbeddedPreview = false;
            await App.Platform.Sessions.SetVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None);
            ReleaseNativeVideoSurfaceHandle();
            NativeVideoSurfacePanel.Visibility = Visibility.Collapsed;
            PhonePreviewPlaceholderText.Text = "Экран телефона вынесен в отдельное окно Mirrly.";
            PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;

            _detachedNativePreviewWindow?.Close();
            var stretchToWindow = await GetDetachedPreviewStretchAsync(_activeSession.ProfileId);
            _detachedNativePreviewWindow = new DetachedNativePreviewWindow(_activeSession, stretchToWindow);
            _detachedNativePreviewWindow.Closed += (_, _) =>
            {
                _detachedNativePreviewWindow = null;
            };
            _detachedNativePreviewWindow.Activate();

            ShowMessage("Экран телефона открыт отдельным окном Mirrly.", InfoBarSeverity.Success);
            await RefreshActiveSessionAsync();
            return;
        }

        _preferEmbeddedPreview = false;
        var ok = await App.Service.OpenActiveSessionInSeparateWindowAsync();
        ShowMessage(
            ok ? "Окно телефона вынесено отдельно." : "Не удалось открыть телефон отдельным окном.",
            ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        await RefreshActiveSessionAsync();
    }

    private async Task<bool> GetDetachedPreviewStretchAsync(string profileId)
    {
        try
        {
            var sections = await App.Service.ReadIniAsync();
            var settings = App.Service.GetEffectiveSectionSettings(profileId, sections);
            return settings.TryGetValue("detached_preview_stretch", out var value) &&
                string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            ShowMessage(
                "Не удалось прочитать режим отдельного окна, использую пропорции телефона.",
                InfoBarSeverity.Warning,
                ex,
                "Detached preview settings");
            return false;
        }
    }

    private async void EmbedPhoneWindowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSession is null)
        {
            ShowMessage("Активная сессия телефона пока не найдена.", InfoBarSeverity.Warning);
            return;
        }

        _preferEmbeddedPreview = true;
        if (_detachedNativePreviewWindow is not null)
        {
            _detachedNativePreviewWindow.ClearSurfaceOnClose = false;
            _detachedNativePreviewWindow.Close();
            _detachedNativePreviewWindow = null;
        }

        await UpdatePhonePreviewAsync(forceAnimation: true);
    }

    private async void CaptureScreenshotButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var serial = GetCommandTargetSerial();
            if (string.IsNullOrWhiteSpace(serial))
            {
                ShowMessage("Сначала выберите устройство или запустите трансляцию.", InfoBarSeverity.Warning);
                return;
            }

            ShowMessage("Снимаю экран устройства...", InfoBarSeverity.Informational);
            var outcome = await App.Platform.Sessions.CaptureScreenshotAsync(serial);
            ShowMessage(
                outcome.Message,
                outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                source: "Screenshot capture",
                exitCode: outcome.ExitCode);
        }
        catch (Exception ex)
        {
            ShowMessage($"Скриншот не получился: {ex.Message}", InfoBarSeverity.Error, ex, "Screenshot capture");
        }
    }

    private async void PhoneBackButton_Click(object sender, RoutedEventArgs e)
    {
        await SendPhoneCommandAsync(serial => App.Platform.Sessions.SendBackAsync(serial), "Назад");
    }

    private async void PhoneHomeButton_Click(object sender, RoutedEventArgs e)
    {
        await SendPhoneCommandAsync(serial => App.Platform.Sessions.SendHomeAsync(serial), "Домой");
    }

    private async void PhoneAppSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        await SendPhoneCommandAsync(serial => App.Platform.Sessions.SendAppSwitchAsync(serial), "Все окна");
    }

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

    private async void NativeVideoSurfacePanel_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        await CancelNativePointerAsync(e);
    }

    private async void NativeVideoSurfacePanel_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        await CancelNativePointerAsync(e);
    }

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
            ShowMessage($"Экран: команда не выполнена: {ex.Message}", InfoBarSeverity.Error, ex, "Phone command: Экран");
        }
    }

    private async Task SendPhoneCommandAsync(Func<string?, Task<OperationOutcome>> command, string actionName)
    {
        try
        {
            var serial = GetCommandTargetSerial();
            var outcome = await command(serial);
            ShowMessage(
                outcome.Message,
                outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                source: $"Phone command: {actionName}",
                exitCode: outcome.ExitCode);
        }
        catch (Exception ex)
        {
            ShowMessage($"{actionName}: команда не выполнена: {ex.Message}", InfoBarSeverity.Error, ex, $"Phone command: {actionName}");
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
        PhoneSessionSummaryCard.Visibility = Visibility.Collapsed;
        if (_activeSession is null)
        {
            PhoneSessionSummaryStatusText.Text = EmptyPreviewStatus;
            PhoneSessionSummaryMetricsText.Text = "Размер и плотность экрана появятся после чтения ADB.";
            return;
        }

        var modeText = _activeSession.SupportsEmbeddedVideoSurface
            ? "native surface"
            : _preferEmbeddedPreview ? "совместимый предпросмотр" : "отдельное окно";
        PhoneSessionSummaryTitleText.Text = "Экран телефона";
        PhoneSessionSummaryStatusText.Text = $"{_activeSession.ProfileLabel} • {modeText}";

        var metricsText = _currentPhoneDisplayInfo.IsValid
            ? _currentPhoneDisplayInfo.SummaryText
            : "Mirrly читает размер экрана телефона через ADB.";
        PhoneSessionSummaryMetricsText.Text = metricsText;
    }

    private static string BuildActiveSessionDetailsText(MirrlySessionInfo session, DeviceDisplayInfo displayInfo)
    {
        var parts = new List<string>();
        if (displayInfo.IsValid)
        {
            parts.Add(displayInfo.ResolutionText);
            if (displayInfo.DensityDpi > 0)
            {
                parts.Add(displayInfo.DensityText);
            }
        }

        parts.Add(session.SupportsEmbeddedVideoSurface ? "native session" : "compatibility path");
        parts.Add(session.State.ToString().ToLowerInvariant());
        parts.Add(session.StartedAtText);
        if (!string.IsNullOrWhiteSpace(session.LastEventName))
        {
            parts.Add($"event {session.LastEventName}");
        }

        if (session.SupportsEmbeddedVideoSurface)
        {
            parts.Add($"video {session.VideoFramesRendered}/{session.VideoFramesDecoded}");
            parts.Add($"audio {session.AudioPacketsDecoded}");
            parts.Add($"audio frames {session.AudioFramesRendered} ok, {session.AudioFramesDropped} drop");
            parts.Add($"audio latency {session.CurrentAudioLatencyMs}/{session.AverageAudioLatencyMs}/{session.MaxAudioLatencyMs} ms");
            parts.Add($"audio recoveries {session.AudioRendererUnderruns} underrun, {session.AudioSyncCorrectionCount} sync");
            parts.Add($"input {session.ControlMessagesSent}");
        }

        return string.Join("  •  ", parts);
    }

    private void UpdatePhoneViewportLayout()
    {
        var aspectRatio = _currentPhoneDisplayInfo.IsValid && _currentPhoneDisplayInfo.AspectRatio > 0
            ? _currentPhoneDisplayInfo.AspectRatio
            : DefaultPhoneAspectRatio;

        var viewportHeight = CalculatePhoneViewportHeight();
        var viewportWidth = Math.Clamp(viewportHeight * aspectRatio, MinimumPhoneViewportWidth, MaximumPhoneViewportWidth);
        viewportHeight = Math.Clamp(viewportWidth / aspectRatio, MinimumPhoneViewportHeight, MaximumPhoneViewportHeight);

        var roundedWidth = Math.Round(viewportWidth);
        var roundedHeight = Math.Round(viewportHeight);

        PhonePreviewViewport.Width = roundedWidth;
        PhonePreviewViewport.Height = roundedHeight;

        var shellWidth = roundedWidth + 12;
        var shellHeight = roundedHeight + 12;

        PhoneDeviceShell.Width = shellWidth;
        PhoneDeviceShell.Height = shellHeight;
        PhoneBottomBar.Width = double.NaN;
        PhonePreviewCard.Width = double.NaN;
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

        var targetHeight = viewportHeight - 220;
        return Math.Clamp(targetHeight, MinimumPhoneViewportHeight, MaximumPhoneViewportHeight);
    }

    private void UpdatePhoneDisplayToggleUi()
    {
        ToolTipService.SetToolTip(
            TopTogglePhoneDisplayButton,
            _isPhoneDisplayBlanked
                ? "Вернуть подсветку экрана телефона"
                : "Погасить экран телефона, не останавливая трансляцию");
        ToolTipService.SetToolTip(
            TopCaptureScreenshotButton,
            "Быстрый снимок экрана");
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

    private void OpenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        App.Service.OpenSettingsEditor();
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        App.Service.OpenProjectFolder();
    }

    private async void BringActiveSessionButton_Click(object sender, RoutedEventArgs e)
    {
        var ok = await App.Platform.Sessions.BringActiveSessionToFrontAsync();
        ShowMessage(
            ok ? "Окно телефона возвращено." : "Активное окно телефона не найдено.",
            ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        await RefreshActiveSessionAsync();
    }

    private async void CloseActiveSessionButton_Click(object sender, RoutedEventArgs e)
    {
        _preferEmbeddedPreview = true;
        var ok = await App.Platform.Sessions.CloseActiveSessionAsync();
        ShowMessage(
            ok ? "Окно телефона закрыто." : "Активное окно телефона не найдено.",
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

        UpdatePhoneViewportLayout();
        if (!_preferEmbeddedPreview)
        {
            return;
        }

        await UpdatePreferredEmbeddedPreviewAsync();
    }

    private async void PageScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_activeSession is null || PhonePreviewCard.Visibility != Visibility.Visible)
        {
            return;
        }

        UpdatePhoneViewportLayout();
        if (!_preferEmbeddedPreview)
        {
            return;
        }

        await UpdatePreferredEmbeddedPreviewAsync(force: true);
    }

    private void UpdateSensitiveToggleUi()
    {
        UpdateSensitiveToggleButton(DevicesSensitiveToggleButton, DevicesSensitiveToggleIcon, "Скрыть личные данные в списке устройств", "Показать личные данные в списке устройств");
        UpdateSensitiveToggleButton(ConsoleSensitiveToggleButton, ConsoleSensitiveToggleIcon, "Скрыть чувствительные данные в журнале запуска", "Показать чувствительные данные в журнале запуска");
        UpdateSensitiveToggleButton(SelectionSensitiveToggleButton, SelectionSensitiveToggleIcon, "Скрыть личные данные выбранного устройства", "Показать личные данные выбранного устройства");
        UpdateSensitiveToggleButton(ActiveSessionSensitiveToggleButton, ActiveSessionSensitiveToggleIcon, "Скрыть личные данные активной сессии", "Показать личные данные активной сессии");
        UpdateSensitiveToggleButton(PrivacyTipSensitiveToggleButton, PrivacyTipSensitiveToggleIcon, "Скрыть личные данные", "Показать личные данные");
    }

    private void UpdateLaunchConsole(LaunchOutcome outcome)
    {
        _launchConsoleStatus = outcome.Message;
        _launchConsoleText = BuildLaunchConsoleText(outcome);
        RefreshLaunchConsole();
    }

    private static string BuildLaunchConsoleText(LaunchOutcome outcome)
    {
        var builder = new StringBuilder();
        builder.AppendLine(outcome.Succeeded ? "Итог: запуск выполнен." : "Итог: запуск не выполнен.");
        builder.AppendLine($"Сообщение: {NormalizeLaunchLine(outcome.Message)}");

        if (outcome.ExitCode is not null)
        {
            builder.AppendLine($"Код выхода: {outcome.ExitCode.Value} ({DescribeExitCode(outcome.ExitCode.Value)})");
        }
        else
        {
            builder.AppendLine("Код выхода: пока неизвестен, процесс еще мог быть активен во время проверки.");
        }

        if (!string.IsNullOrWhiteSpace(outcome.CommandText))
        {
            builder.AppendLine();
            builder.AppendLine("Команда запуска:");
            builder.AppendLine(NormalizeLaunchLine(outcome.CommandText));
        }

        builder.AppendLine();
        builder.AppendLine("Что проверял Mirrly:");
        builder.AppendLine("- ADB-устройство выбрано и доступно.");
        builder.AppendLine("- Native runtime стартовал выбранный профиль.");
        builder.AppendLine("- После старта Mirrly проверил, появилось ли окно/сессия телефона.");

        var technicalDetails = BuildReadableTechnicalDetails(outcome.ConsoleText);
        if (!string.IsNullOrWhiteSpace(technicalDetails))
        {
            builder.AppendLine();
            builder.AppendLine("Технические детали:");
            builder.Append(technicalDetails);
        }

        return builder.ToString().TrimEnd();
    }

    private static string BuildExceptionLaunchConsoleText(Exception exception)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Итог: запуск остановлен из-за ошибки в Mirrly.");
        builder.AppendLine($"Сообщение: {NormalizeLaunchLine(exception.Message)}");
        builder.AppendLine();
        builder.AppendLine("Что это значит:");
        builder.AppendLine("Mirrly не дошел до штатного завершения запуска. Ниже оставлены технические детали для диагностики.");
        builder.AppendLine();
        builder.AppendLine("Технические детали:");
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
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            builder.AppendLine($"- {NormalizeLaunchLine(line)}");
        }

        return builder.ToString().TrimEnd();
    }

    private static string NormalizeLaunchLine(string value) =>
        value
            .Replace("Mirrly:", "Mirrly:", StringComparison.OrdinalIgnoreCase)
            .Replace("native session", "native-сессия", StringComparison.OrdinalIgnoreCase)
            .Replace("launch transcript", "журнал запуска", StringComparison.OrdinalIgnoreCase)
            .Replace("active phone screen", "активный экран телефона", StringComparison.OrdinalIgnoreCase)
            .Replace("headless process", "фоновый процесс", StringComparison.OrdinalIgnoreCase)
            .Replace("process", "процесс", StringComparison.OrdinalIgnoreCase)
            .Replace("window", "окно", StringComparison.OrdinalIgnoreCase)
            .Replace("exit code", "код выхода", StringComparison.OrdinalIgnoreCase)
            .Replace("PID", "PID", StringComparison.OrdinalIgnoreCase);

    private static string DescribeExitCode(int exitCode) =>
        exitCode == 0
            ? "успешное завершение"
            : "ошибка или раннее завершение процесса";

    private void RefreshLaunchConsole()
    {
        LaunchConsoleStatusText.Text = FormatSensitive(_launchConsoleStatus);
        LaunchConsoleTextBox.Text = FormatSensitive(_launchConsoleText);
    }

    private string BuildSelectedDeviceDetails(DeviceInfo device)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(device.Manufacturer))
        {
            parts.Add(device.Manufacturer);
        }

        if (!string.IsNullOrWhiteSpace(device.Model))
        {
            parts.Add(device.Model);
        }

        if (!string.IsNullOrWhiteSpace(device.Product))
        {
            parts.Add($"product {device.Product}");
        }

        if (!string.IsNullOrWhiteSpace(device.DeviceName))
        {
            parts.Add($"device {device.DeviceName}");
        }

        if (!string.IsNullOrWhiteSpace(device.NetworkSerial))
        {
            parts.Add($"Wi-Fi {device.NetworkSerial}");
        }

        if (!string.IsNullOrWhiteSpace(device.UsbSerial))
        {
            parts.Add($"USB {device.UsbSerial}");
        }

        if (!string.IsNullOrWhiteSpace(device.HardwareSerial))
        {
            parts.Add($"HW {device.HardwareSerial}");
        }

        if (!string.IsNullOrWhiteSpace(device.PhysicalDeviceId))
        {
            parts.Add($"ID {device.PhysicalDeviceId}");
        }

        if (!string.IsNullOrWhiteSpace(device.TransportId))
        {
            parts.Add($"transport {device.TransportId}");
        }

        return FormatSensitive(parts.Count == 0
            ? "Mirrly покажет здесь подробности устройства после следующего обновления ADB."
            : string.Join("  •  ", parts));
    }

    private string FormatSensitive(string value) =>
        App.SensitiveDataVisible ? value : SensitiveDataMasker.Mask(value);

    private void UpdateSensitiveToggleButton(Button button, FontIcon icon, string visibleTooltip, string hiddenTooltip)
    {
        icon.Glyph = App.SensitiveDataVisible ? "\uE891" : "\uE890";
        ToolTipService.SetToolTip(button, App.SensitiveDataVisible ? visibleTooltip : hiddenTooltip);
    }

    private readonly record struct PreviewHostBounds(int X, int Y, int Width, int Height);

    private readonly record struct NativeSurfaceBounds(int Width, int Height, float RasterizationScale);
}
