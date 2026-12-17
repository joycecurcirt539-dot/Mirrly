using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mirrly.Models;
using Mirrly.Services;

namespace Mirrly.Pages;

public sealed partial class DevicesPage : Page
{
    private readonly ObservableCollection<DeviceInventoryItem> _items = [];
    private readonly DispatcherTimer _autoRefreshTimer;
    private bool _isRefreshing;
    private bool _hasLoadedInventory;

    public DevicesPage()
    {
        InitializeComponent();
        DevicesListView.ItemsSource = _items;
        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5),
        };
        _autoRefreshTimer.Tick += AutoRefreshTimer_Tick;
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        App.SensitiveDataVisibilityChanged += App_SensitiveDataVisibilityChanged;
        _autoRefreshTimer.Start();
        _ = RefreshAsync(forceProbe: !_hasLoadedInventory);
        _hasLoadedInventory = true;
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        _autoRefreshTimer.Stop();
    }

    private void App_SensitiveDataVisibilityChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            DevicesListView.ItemsSource = null;
            DevicesListView.ItemsSource = _items;
        });
    }

    private void AutoRefreshTimer_Tick(object? sender, object e)
    {
        _ = RefreshAsync(forceProbe: false, showBusyStatus: false);
    }

    private async void DeepProbeButton_Click(object sender, RoutedEventArgs e)
    {
        MirrlyMotion.AnimateIconSpinOnce(DeepProbeIcon);
        await RefreshAsync(forceProbe: true);
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DeviceInventoryItem item)
        {
            return;
        }

        var isUsbTarget = string.IsNullOrWhiteSpace(item.Endpoint) &&
            !string.IsNullOrWhiteSpace(item.Serial) &&
            !DeviceInfo.IsNetworkSerial(item.Serial);

        if (isUsbTarget)
        {
            SetBusy(true, $"Переподключаю USB-устройство {item.Title}...");
            try
            {
                var outcome = await App.Platform.Transport.ConnectUsbAsync(item.Serial);
                ShowMessage(outcome.Message, outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                await RefreshAsync(forceProbe: false);
            }
            catch (Exception ex)
            {
                ShowMessage("Не удалось переподключить USB-устройство.", InfoBarSeverity.Error, ex);
            }
            finally
            {
                SetBusy(false);
            }

            return;
        }

        var endpoint = string.IsNullOrWhiteSpace(item.Endpoint) ? item.Serial : item.Endpoint;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            ShowMessage("У этого устройства нет endpoint для adb connect.", InfoBarSeverity.Warning);
            return;
        }

        SetBusy(true, $"Подключаюсь к {endpoint}...");
        try
        {
            var outcome = await App.Service.AdbConnectDetailedAsync(endpoint);
            ShowMessage(outcome.Message, outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            await RefreshAsync(forceProbe: true);
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалось выполнить adb connect.", InfoBarSeverity.Error, ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DeviceInventoryItem item)
        {
            return;
        }

        var serial = string.IsNullOrWhiteSpace(item.Serial) ? item.Endpoint : item.Serial;
        if (string.IsNullOrWhiteSpace(serial))
        {
            ShowMessage("У этого устройства нет serial для запуска.", InfoBarSeverity.Warning);
            return;
        }

        SetBusy(true, $"Запускаю Баланс для {item.Title}...");
        try
        {
            var outcome = await App.Platform.Sessions.LaunchProfileAsync("balance", serial);
            App.LaunchJournal.Record(outcome);
            ShowMessage(outcome.Message, outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error);
            await RefreshAsync(forceProbe: false);
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалось запустить трансляцию телефона.", InfoBarSeverity.Error, ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ClearInventoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing)
        {
            return;
        }

        SetBusy(true, "Очищаю историю устройств...");
        try
        {
            await App.Service.ClearDeviceInventoryAsync();
            _items.Clear();
            UpdateEmptyState();
            InventoryStatusText.Text = "История очищена. Текущие ADB и Wi-Fi устройства появятся снова автоматически.";
            ShowMessage("Список устройств очищен.", InfoBarSeverity.Success);
            _ = MirrlyMotion.FlashIconConfirmAsync(ClearInventoryIcon);
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалось очистить список устройств.", InfoBarSeverity.Error, ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RefreshAsync(bool forceProbe, bool showBusyStatus = true)
    {
        if (_isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        if (showBusyStatus)
        {
            SetBusy(true, forceProbe ? "Поиск по ADB, mDNS и сохранённым адресам..." : "Обновляю список устройств...");
        }

        try
        {
            var items = await App.Service.GetDeviceInventoryAsync(forceProbe);
            SyncItems(items, includeVolatileFields: showBusyStatus || forceProbe);
            UpdateEmptyState();

            var currentCount = items.Count(static item => item.IsCurrent);
            var availableCount = items.Count(static item => item.IsAvailable);
            InventoryStatusText.Text = items.Count == 0
                ? "История пустая. Подключите телефон по USB/Wi-Fi или запустите глубокий поиск."
                : $"В списке {items.Count} записей. Сейчас доступно: {availableCount}. Готово к запуску: {currentCount}.";
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалось обновить инвентарь устройств.", InfoBarSeverity.Error, ex);
        }
        finally
        {
            _isRefreshing = false;
            if (showBusyStatus)
            {
                SetBusy(false);
            }
        }
    }

    private void SyncItems(IReadOnlyList<DeviceInventoryItem> items, bool includeVolatileFields)
    {
        var toRemove = _items
            .Where(existing => !items.Any(item => SameInventoryItem(existing, item)))
            .ToList();
        foreach (var item in toRemove)
        {
            _items.Remove(item);
        }

        for (var index = 0; index < items.Count; index++)
        {
            var incoming = items[index];
            var existing = _items.FirstOrDefault(item => SameInventoryItem(item, incoming));
            if (existing is null)
            {
                _items.Insert(Math.Min(index, _items.Count), incoming);
                continue;
            }

            var oldIndex = _items.IndexOf(existing);
            if (oldIndex != index)
            {
                _items.Move(oldIndex, index);
            }

            if (!SameInventoryItemContent(_items[index], incoming, includeVolatileFields))
            {
                _items[index] = incoming;
            }
        }
    }

    private void UpdateEmptyState()
    {
        var isEmpty = _items.Count == 0;
        DevicesEmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        DevicesListView.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool SameInventoryItem(DeviceInventoryItem left, DeviceInventoryItem right) =>
        GetInventoryKey(left).Equals(GetInventoryKey(right), StringComparison.OrdinalIgnoreCase);

    private static string GetInventoryKey(DeviceInventoryItem item) =>
        !string.IsNullOrWhiteSpace(item.InventoryId)
            ? item.InventoryId
            : $"{item.Endpoint}|{item.Serial}|{item.StableIdentity}";

    private static bool SameInventoryItemContent(
        DeviceInventoryItem left,
        DeviceInventoryItem right,
        bool includeVolatileFields)
    {
        var sameStableContent =
            SameInventoryItem(left, right) &&
            left.Title.Equals(right.Title, StringComparison.Ordinal) &&
            left.Subtitle.Equals(right.Subtitle, StringComparison.Ordinal) &&
            left.StatusLabel.Equals(right.StatusLabel, StringComparison.Ordinal) &&
            left.ConnectionLabel.Equals(right.ConnectionLabel, StringComparison.Ordinal) &&
            left.SourceLabel.Equals(right.SourceLabel, StringComparison.Ordinal) &&
            left.Endpoint.Equals(right.Endpoint, StringComparison.OrdinalIgnoreCase) &&
            left.Serial.Equals(right.Serial, StringComparison.OrdinalIgnoreCase) &&
            left.StableIdentity.Equals(right.StableIdentity, StringComparison.OrdinalIgnoreCase) &&
            left.IsCurrent == right.IsCurrent &&
            left.IsAvailable == right.IsAvailable &&
            left.IsRemembered == right.IsRemembered &&
            left.IsMdns == right.IsMdns &&
            left.CanConnect == right.CanConnect &&
            left.CanLaunch == right.CanLaunch &&
            left.StatusRank == right.StatusRank;

        if (!sameStableContent || !includeVolatileFields)
        {
            return sameStableContent;
        }

        return
            left.LastResult.Equals(right.LastResult, StringComparison.Ordinal) &&
            Nullable.Equals(left.FirstSeenAt, right.FirstSeenAt) &&
            Nullable.Equals(left.LastSeenAt, right.LastSeenAt) &&
            Nullable.Equals(left.LastAttemptAt, right.LastAttemptAt);
    }

    private void SetBusy(bool isBusy, string? message = null)
    {
        DeepProbeButton.IsEnabled = !isBusy;
        ClearInventoryButton.IsEnabled = !isBusy;
        if (!string.IsNullOrWhiteSpace(message))
        {
            InventoryStatusText.Text = message;
        }
    }

    private static void ShowMessage(
        string message,
        InfoBarSeverity severity,
        Exception? exception = null)
    {
        MainWindow.Instance.ShowNotification(
            message,
            severity,
            exception,
            source: "Device inventory");
    }
}
