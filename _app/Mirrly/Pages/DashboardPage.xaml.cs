using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mirrly.Models;
using System.Collections.ObjectModel;

namespace Mirrly.Pages;

public sealed partial class DashboardPage : Page
{
    private StatusSnapshot? _snapshot;
    private ActiveSessionInfo? _activeSession;
    private readonly ObservableCollection<DeviceInfo> _devices = [];
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _sessionTimer;
    private bool _isRefreshing;
    private bool _isRefreshingActiveSession;

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += DashboardPage_Loaded;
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
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _refreshTimer.Start();
        _sessionTimer.Start();
        _ = RefreshActiveSessionAsync();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _refreshTimer.Stop();
        _sessionTimer.Stop();
    }

    private async void DashboardPage_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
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
            OverallStatusText.Text = $"Подключено {_snapshot.OnlineDeviceCount} устройств ({_snapshot.UsbDeviceCount} USB, {_snapshot.NetworkDeviceCount} Wi‑Fi)";

            var selectedIdentity = GetSelectedDevice()?.StableIdentity;
            SyncDevices(_snapshot.Devices);
            LastDeviceText.Text = $"Последнее устройство: {_snapshot.LastDevice?.Endpoint ?? "неизвестно"}";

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
            ShowMessage($"Ошибка обновления: {ex.Message}", InfoBarSeverity.Error, ex, "USB dashboard refresh");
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

    private async Task RefreshActiveSessionAsync()
    {
        if (_isRefreshingActiveSession)
        {
            return;
        }

        _isRefreshingActiveSession = true;
        try
        {
            _activeSession = await App.Service.GetActiveSessionAsync();
            if (_activeSession is null)
            {
                ActiveSessionCard.Visibility = Visibility.Collapsed;
                return;
            }

            ActiveSessionTitleText.Text = _activeSession.DisplayTitle;
            ActiveSessionDetailsText.Text = $"PID {_activeSession.ProcessId} • {_activeSession.StartedAtText}";
            ActiveSessionCard.Visibility = Visibility.Visible;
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
            CurrentDeviceText.Text = $"Выбрано: {device.DisplayTitle}";
            LastDeviceText.Text = $"Подключение: {device.TransportLabel}. {device.SerialSummary}";
        }
        else
        {
            CurrentDeviceText.Text = "Устройство не выбрано";
            LastDeviceText.Text = "Выберите телефон в списке слева для начала работы.";
        }

        var hasDevice = device != null;
        LaunchStandardBtn.IsEnabled = hasDevice;
        LaunchLowLatencyBtn.IsEnabled = hasDevice;
        LaunchHiddenBtn.IsEnabled = hasDevice;
    }

    private async Task LaunchSelectedAsync(Func<string?, Task<LaunchOutcome>> launchAction)
    {
        try
        {
            var device = GetSelectedDevice();
            if (device == null)
            {
                ShowMessage("Нет подключенных устройств. Пожалуйста, подключите телефон.", InfoBarSeverity.Error);
                return;
            }

            ShowMessage("Запускаю профиль и проверяю, что сессия не завершилась мгновенно...", InfoBarSeverity.Informational);
            var outcome = await launchAction(device.Serial);
            ShowMessage(
                outcome.Message,
                outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                source: "USB launch",
                exitCode: outcome.ExitCode);
            await RefreshActiveSessionAsync();
        }
        catch (Exception ex)
        {
            ShowMessage($"Запуск не удался: {ex.Message}", InfoBarSeverity.Error, ex, "USB launch");
        }
    }

    private void ShowMessage(
        string message,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        Exception? exception = null,
        string? source = null,
        int? exitCode = null)
    {
        MainWindow.Instance.ShowNotification(message, severity, exception, source, exitCode);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync(forceExternalSync: true);
    }

    private void DevicesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectedDeviceCaption();
    }

    private async void LaunchStandardButton_Click(object sender, RoutedEventArgs e)
    {
        await LaunchSelectedAsync(serial => App.Service.LaunchStandardAsync(serial));
    }

    private async void LaunchHiddenButton_Click(object sender, RoutedEventArgs e)
    {
        await LaunchSelectedAsync(serial => App.Service.LaunchHiddenAsync(serial));
    }

    private async void LaunchLowLatencyButton_Click(object sender, RoutedEventArgs e)
    {
        await LaunchSelectedAsync(serial => App.Service.LaunchLowLatencyAsync(serial));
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
        var ok = await App.Service.BringActiveSessionToFrontAsync();
        ShowMessage(
            ok ? "Окно телефона возвращено." : "Активное окно телефона не найдено.",
            ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        await RefreshActiveSessionAsync();
    }

    private async void CloseActiveSessionButton_Click(object sender, RoutedEventArgs e)
    {
        var ok = await App.Service.CloseActiveSessionAsync();
        ShowMessage(
            ok ? "Окно телефона закрыто." : "Активное окно телефона не найдено.",
            ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        await RefreshActiveSessionAsync();
    }
}
