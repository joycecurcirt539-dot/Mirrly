using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhoneDeck.Models;

namespace PhoneDeck.Pages;

public sealed partial class DashboardPage : Page
{
    private StatusSnapshot? _snapshot;
    private readonly DispatcherTimer _refreshTimer;
    private bool _isRefreshing;

    public DashboardPage()
    {
        InitializeComponent();
        Loaded += DashboardPage_Loaded;

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _refreshTimer.Start();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _refreshTimer.Stop();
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
            
            DevicesListView.ItemsSource = _snapshot.Devices;
            LastDeviceText.Text = $"Последнее устройство: {_snapshot.LastDevice?.Endpoint ?? "неизвестно"}";

            if (_snapshot.Devices.Count > 0)
            {
                DevicesListView.SelectedItem ??= _snapshot.Devices[0];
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

    private DeviceInfo? GetSelectedDevice() => DevicesListView.SelectedItem as DeviceInfo;

    private void UpdateSelectedDeviceCaption()
    {
        var device = GetSelectedDevice();
        if (device != null)
        {
            CurrentDeviceText.Text = $"Выбрано: {device.DisplayTitle}";
            LastDeviceText.Text = $"Тип: {(device.IsNetworkDevice ? "Сеть" : "USB")}. Серийный номер: {device.Serial}";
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
}
