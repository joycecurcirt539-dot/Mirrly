using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mirrly.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Mirrly.Pages;

public sealed partial class WifiPage : Page
{
    private static readonly TimeSpan QrRefreshInterval = TimeSpan.FromSeconds(30);

    public sealed class DiscoveryItem : INotifyPropertyChanged
    {
        private string _title = "";
        private string _subtitle = "";
        private string _icon = "\uE8EA";
        private string _actionText = "Действие";
        private object? _rawData;
        private string _type = "Unknown";
        private bool _canDisconnect;
        private bool _showActionButton = true;
        private Brush _iconBrush = (Brush)Application.Current.Resources["BrandIndigoBrush"];
        private Brush _cardBrush = (Brush)Application.Current.Resources["DeviceMutedTintBrush"];
        private Brush _cardBorderBrush = (Brush)Application.Current.Resources["DeviceMutedBrush"];
        private Brush _statusBrush = (Brush)Application.Current.Resources["DeviceMutedBrush"];
        private Brush _statusBackgroundBrush = (Brush)Application.Current.Resources["DeviceMutedTintBrush"];
        private string _statusText = "Неизвестно";

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        public string Subtitle
        {
            get => _subtitle;
            set => SetProperty(ref _subtitle, value);
        }

        public string Icon
        {
            get => _icon;
            set => SetProperty(ref _icon, value);
        }

        public string ActionText
        {
            get => _actionText;
            set => SetProperty(ref _actionText, value);
        }

        public object? RawData
        {
            get => _rawData;
            set => SetProperty(ref _rawData, value);
        }

        public string Type
        {
            get => _type;
            set => SetProperty(ref _type, value);
        }

        public bool CanDisconnect
        {
            get => _canDisconnect;
            set => SetProperty(ref _canDisconnect, value);
        }

        public bool ShowActionButton
        {
            get => _showActionButton;
            set => SetProperty(ref _showActionButton, value);
        }

        public Brush IconBrush
        {
            get => _iconBrush;
            set => SetProperty(ref _iconBrush, value);
        }

        public Brush CardBrush
        {
            get => _cardBrush;
            set => SetProperty(ref _cardBrush, value);
        }

        public Brush CardBorderBrush
        {
            get => _cardBorderBrush;
            set => SetProperty(ref _cardBorderBrush, value);
        }

        public Brush StatusBrush
        {
            get => _statusBrush;
            set => SetProperty(ref _statusBrush, value);
        }

        public Brush StatusBackgroundBrush
        {
            get => _statusBackgroundBrush;
            set => SetProperty(ref _statusBackgroundBrush, value);
        }

        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        // Used for smooth syncing to avoid jumpy animations
        public string UniqueId => RawData switch {
            DeviceInfo d => d.StableIdentity,
            MdnsServiceInfo s => s.Endpoint,
            _ => Title + Subtitle
        };

        private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public WifiPage()
    {
        InitializeComponent();
        Loaded += WifiPage_Loaded;

        _discoveryItems = new System.Collections.ObjectModel.ObservableCollection<DiscoveryItem>();
        _refreshTimer = new DispatcherTimer();
        _refreshTimer.Interval = TimeSpan.FromSeconds(2); // Increased frequency for 'instant' feel
        _refreshTimer.Tick += async (s, e) => await RefreshAsync();

        _qrRefreshTimer = new DispatcherTimer
        {
            Interval = QrRefreshInterval,
        };
        _qrRefreshTimer.Tick += (_, _) =>
        {
            if (!_isQrPairingInProgress)
            {
                RegenerateQr(showWaitingMessage: false);
            }
        };

    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DiscoveryListView.ItemsSource = _discoveryItems;
        _refreshTimer?.Start();
        StartAutoPairing();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _refreshTimer?.Stop();
        _qrRefreshTimer?.Stop();
        StopQrCountdownRendering();
        _qrCts?.Cancel();
        _qrCts?.Dispose();
        _qrCts = null;
        _isQrPairingInProgress = false;
    }

    private async void WifiPage_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync(forceExternalSync: true);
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
            var newItems = new List<DiscoveryItem>();

            // 1. Active Wi-Fi Devices
            foreach (var dev in _snapshot.Devices.Where(d => d.HasNetworkTransport && IsOnline(d)))
            {
                var networkSerial = GetNetworkSerial(dev);
                newItems.Add(new DiscoveryItem {
                    Title = dev.DisplayTitle,
                    Subtitle = $"Подключено по Wi‑Fi ({networkSerial})",
                    Icon = "\uE8EA",
                    IconBrush = GetBrush("DeviceActiveBrush"),
                    CardBrush = GetBrush("DeviceActiveTintBrush"),
                    CardBorderBrush = GetBrush("DeviceActiveBrush"),
                    StatusBrush = GetBrush("DeviceActiveBrush"),
                    StatusBackgroundBrush = GetBrush("DeviceActiveTintBrush"),
                    StatusText = "Подключено",
                    ActionText = "Запустить",
                    CanDisconnect = true,
                    Type = "Active",
                    RawData = dev
                });
            }

            // 2. Connect Services (Found via mDNS)
            foreach (var svc in _snapshot.MdnsServices.Where(s => s.IsConnectService))
            {
                var isAlreadyConnected = IsServiceAlreadyConnected(svc, _snapshot.Devices);

                newItems.Add(new DiscoveryItem {
                    Title = svc.DisplayTitle,
                    Subtitle = isAlreadyConnected ? $"ADB уже видит устройство ({svc.Endpoint})" : $"Wi-Fi debug сервис: {svc.Endpoint}",
                    Icon = "\uE701",
                    IconBrush = isAlreadyConnected ? GetBrush("DeviceActiveBrush") : GetBrush("DeviceConnectBrush"),
                    CardBrush = isAlreadyConnected ? GetBrush("DeviceActiveTintBrush") : GetBrush("DeviceConnectTintBrush"),
                    CardBorderBrush = isAlreadyConnected ? GetBrush("DeviceActiveBrush") : GetBrush("DeviceConnectBrush"),
                    StatusBrush = isAlreadyConnected ? GetBrush("DeviceActiveBrush") : GetBrush("DeviceConnectBrush"),
                    StatusBackgroundBrush = isAlreadyConnected ? GetBrush("DeviceActiveTintBrush") : GetBrush("DeviceConnectTintBrush"),
                    StatusText = isAlreadyConnected ? "Активно" : "Готово к подключению",
                    ActionText = "Подключить",
                    ShowActionButton = !isAlreadyConnected, // Hide button if already connected
                    Type = "Connect",
                    RawData = svc
                });
            }

            // 3. Pairing Services (Waiting for manual code entry)
            foreach (var svc in _snapshot.MdnsServices.Where(s => s.IsPairingService))
            {
                // Auto-fill the pairing box only when the user is not actively editing it.
                if (string.IsNullOrWhiteSpace(PairingIpTextBox.Text) &&
                    PairingIpTextBox.FocusState == FocusState.Unfocused)
                {
                    PairingIpTextBox.Text = svc.Endpoint;
                }

                newItems.Add(new DiscoveryItem {
                    Title = svc.DisplayTitle,
                    Subtitle = $"Ожидает код сопряжения: {svc.Endpoint}",
                    Icon = "\uE12B",
                    IconBrush = GetBrush("DevicePairBrush"),
                    CardBrush = GetBrush("DevicePairTintBrush"),
                    CardBorderBrush = GetBrush("DevicePairBrush"),
                    StatusBrush = GetBrush("DevicePairBrush"),
                    StatusBackgroundBrush = GetBrush("DevicePairTintBrush"),
                    StatusText = "Нужен код",
                    ActionText = "Связать",
                    ShowActionButton = true,
                    Type = "Pair",
                    RawData = svc
                });
            }

            // Sync the existing collection instead of replacing it to avoid jumpy animations
            SyncItems(newItems);

            WifiStatusText.Text = $"Найдено {_discoveryItems.Count} элементов. Активных Wi‑Fi: {_snapshot.NetworkDeviceCount}";
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi refresh");
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void SyncItems(List<DiscoveryItem> newItems)
    {
        var toRemove = _discoveryItems.Where(old => !newItems.Any(n => n.UniqueId == old.UniqueId)).ToList();
        foreach (var item in toRemove) _discoveryItems.Remove(item);

        foreach (var item in newItems)
        {
            var existing = _discoveryItems.FirstOrDefault(old => old.UniqueId == item.UniqueId);
            if (existing == null)
            {
                _discoveryItems.Add(item);
            }
            else
            {
                existing.Title = item.Title;
                existing.Subtitle = item.Subtitle;
                existing.Icon = item.Icon;
                existing.ActionText = item.ActionText;
                existing.RawData = item.RawData;
                existing.Type = item.Type;
                existing.CanDisconnect = item.CanDisconnect;
                existing.ShowActionButton = item.ShowActionButton;
                existing.IconBrush = item.IconBrush;
                existing.CardBrush = item.CardBrush;
                existing.CardBorderBrush = item.CardBorderBrush;
                existing.StatusBrush = item.StatusBrush;
                existing.StatusBackgroundBrush = item.StatusBackgroundBrush;
                existing.StatusText = item.StatusText;
            }
        }
    }

    private async void DiscoveryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DiscoveryItem item)
        {
            return;
        }

        try
        {
            switch (item.Type)
            {
                case "Active":
                    if (item.RawData is DeviceInfo dev)
                    {
                        ShowMessage("Запускаю Wi-Fi профиль и проверяю старт сессии...", InfoBarSeverity.Informational);
                        var launchOutcome = await App.Service.LaunchWifiSelectedAsync(GetNetworkSerial(dev));
                        ShowMessage(
                            launchOutcome.Message,
                            launchOutcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                            source: "Wi-Fi launch",
                            exitCode: launchOutcome.ExitCode);
                    }
                    break;
                case "Connect":
                    if (item.RawData is MdnsServiceInfo svc)
                    {
                        ShowMessage($"Подключаюсь к {svc.Endpoint}...", InfoBarSeverity.Informational);
                        var ok = await App.Service.AdbConnectAsync(svc.Endpoint);
                        await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: svc.Endpoint);
                        await RefreshUntilConnectedAsync(svc, CancellationToken.None);

                        if (_snapshot != null && IsServiceAlreadyConnected(svc, _snapshot.Devices))
                        {
                            ShowMessage("Подключено!", InfoBarSeverity.Success);
                        }
                        else if (ok)
                        {
                            ShowMessage("ADB ответил подключением, но устройство пока не появилось в списке.", InfoBarSeverity.Warning);
                        }
                        else ShowMessage("Ошибка подключения.", InfoBarSeverity.Error, source: "Wi-Fi connect");
                    }
                    break;
                case "Pair":
                    if (item.RawData is MdnsServiceInfo pairSvc)
                    {
                        PairingIpTextBox.Text = pairSvc.Endpoint;
                        PairingCodeTextBox.Focus(FocusState.Programmatic);
                        ShowMessage("Адрес вставлен. Введите код из настроек телефона.", InfoBarSeverity.Informational);
                    }
                    else
                    {
                        PairButton_Click(this, new RoutedEventArgs());
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка Wi-Fi действия: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi action");
        }
    }

    private void ShowMessage(
        string message,
        InfoBarSeverity severity,
        Exception? exception = null,
        string? source = null,
        int? exitCode = null)
    {
        MainWindow.Instance.ShowNotification(message, severity, exception, source, exitCode);
    }

    private async void AutoDetectPairing_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowMessage("Ищу устройства в сети...", InfoBarSeverity.Informational);
            await RefreshAsync();

            var pairSvc = _snapshot?.MdnsServices.FirstOrDefault(s => s.IsPairingService);
            if (pairSvc != null)
            {
                PairingIpTextBox.Text = pairSvc.Endpoint;
                PairingCodeTextBox.Focus(FocusState.Programmatic);
                ShowMessage($"Найдено: {pairSvc.DisplayTitle}", InfoBarSeverity.Success);
            }
            else
            {
                ShowMessage("Устройства для сопряжения не найдены. Убедитесь, что 'Сопряжение с помощью кода' открыто на телефоне.", InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка поиска сопряжения: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi pairing detect");
        }
    }

    private async void PairButton_Click(object sender, RoutedEventArgs e)
    {
        var endpoint = PairingIpTextBox.Text.Trim();
        var code = PairingCodeTextBox.Text.Trim();

        if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(code))
        {
            ShowMessage("Введите адрес и код сопряжения.", InfoBarSeverity.Warning);
            return;
        }

        try
        {
            var host = GetEndpointHost(endpoint);
            if (host is null)
            {
                ShowMessage("Адрес сопряжения должен быть в формате IP:порт.", InfoBarSeverity.Warning);
                return;
            }

            ShowMessage($"Выполняю сопряжение с {endpoint}...", InfoBarSeverity.Informational);
            var ok = await App.Service.AdbPairAsync(endpoint, code);
            if (ok) {
                ShowMessage("Успешно связано. Ищу основной Wi-Fi порт...", InfoBarSeverity.Informational);
                PairingCodeTextBox.Text = "";
                var connectService = await App.Service.AdbMdnsWaitAsync("_adb-tls-connect._tcp", null, 20, preferredHost: host);
                var connOk = connectService != null && await App.Service.AdbConnectAsync(connectService.Endpoint);

                if (connectService is not null)
                {
                    await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: connectService.Endpoint);
                    await RefreshUntilConnectedAsync(connectService, CancellationToken.None);

                    if (_snapshot != null && IsServiceAlreadyConnected(connectService, _snapshot.Devices))
                    {
                        ShowMessage("Устройство связано и подключено по Wi-Fi.", InfoBarSeverity.Success);
                    }
                    else if (connOk)
                    {
                        ShowMessage("Сопряжение прошло, ADB ответил подключением, но список еще не обновился.", InfoBarSeverity.Warning);
                    }
                    else
                    {
                        ShowMessage("Сопряжение прошло, но ADB не смог подключить основной Wi-Fi порт.", InfoBarSeverity.Warning);
                    }
                }
                else
                {
                    await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10);
                    await RefreshAsync(forceExternalSync: true);
                    if (_snapshot?.Devices.Any(device => device.HasNetworkTransport && IsOnline(device)) == true)
                    {
                        ShowMessage("Устройство связано и найдено через ADB-sync.", InfoBarSeverity.Success);
                    }
                    else
                    {
                        ShowMessage("Сопряжение прошло, но основной Wi-Fi порт не найден. QR обновится автоматически, либо попробуйте код еще раз.", InfoBarSeverity.Warning);
                    }
                }
            }
            else ShowMessage("Ошибка сопряжения. Проверьте адрес и код.", InfoBarSeverity.Error, source: "Wi-Fi pairing");
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка сопряжения: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi pairing");
        }
    }


    private async void DiscoveryDisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button btn && btn.Tag is DiscoveryItem item && item.RawData is DeviceInfo dev)
            {
                var networkSerial = GetNetworkSerial(dev);
                ShowMessage($"Отключаю {networkSerial}...", InfoBarSeverity.Informational);
                var ok = await App.Service.AdbDisconnectAsync(networkSerial);
                if (ok) { ShowMessage("Отключено.", InfoBarSeverity.Success); await RefreshAsync(); }
                else ShowMessage("Ошибка при отключении.", InfoBarSeverity.Error, source: "Wi-Fi disconnect");
            }
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка отключения: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi disconnect");
        }
    }

    private async void DisconnectAllButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowMessage("Отключаю все устройства...", InfoBarSeverity.Informational);
            var ok = await App.Service.AdbDisconnectAsync();
            if (ok) {
                ShowMessage("Все сетевые устройства отключены.", InfoBarSeverity.Success);
                await RefreshAsync();
            }
            else ShowMessage("Ошибка при массовом отключении.", InfoBarSeverity.Error, source: "Wi-Fi disconnect all");
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка массового отключения: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi disconnect all");
        }
    }

    private CancellationTokenSource? _qrCts;

    private void StartAutoPairing()
    {
        _qrRefreshTimer?.Start();
        RegenerateQr(showWaitingMessage: true);
    }

    private void RegenerateQrButton_Click(object sender, RoutedEventArgs e)
    {
        _isQrPairingInProgress = false;
        RegenerateQr(showWaitingMessage: true);
    }

    private void RegenerateQr(bool showWaitingMessage = false)
    {
        _ = RegenerateQrAsync(showWaitingMessage);
    }

    private async Task RegenerateQrAsync(bool showWaitingMessage = false)
    {
        _qrCts?.Cancel();
        _qrCts?.Dispose();
        _qrCts = new CancellationTokenSource();
        var token = _qrCts.Token;
        _qrGeneratedAtUtc = DateTimeOffset.UtcNow;
        UpdateQrCountdown();
        StartQrCountdownRendering();

        var serviceName = App.Service.NewRandomToken(10);
        var password = App.Service.NewRandomNumericToken(6); // MUST be 6 digits for Android
        var payload = $"WIFI:T:ADB;S:{serviceName};P:{password};;";

        try
        {
            QrStatusText.Text = "Подготовка кода...";
            QrProgressBar.Visibility = Visibility.Visible;

            await UpdateQrCodeAsync(payload, token);
            QrStatusText.Text = "Готов к сканированию";
            QrProgressBar.Visibility = Visibility.Collapsed;

            // Automation task
            _ = Task.Run(async () => {
                try {
                    if (showWaitingMessage)
                    {
                        DispatcherQueue.TryEnqueue(() => ShowMessage("Ожидание сканирования QR-кода...", InfoBarSeverity.Informational));
                    }

                    var pairSvc = await App.Service.AdbMdnsWaitAsync("_adb-tls-pairing._tcp", serviceName, 120, token);
                    if (pairSvc == null) return;

                    _isQrPairingInProgress = true;

                    DispatcherQueue.TryEnqueue(() => {
                        QrStatusText.Text = "Связываюсь...";
                        ShowMessage($"Телефон обнаружен! Выполняю сопряжение...", InfoBarSeverity.Informational);
                    });

                    var pairOk = await App.Service.AdbPairAsync(pairSvc.Endpoint, password, token);
                    if (!pairOk) {
                        _isQrPairingInProgress = false;
                        DispatcherQueue.TryEnqueue(() => {
                            QrStatusText.Text = "Ошибка сопряжения.";
                            ShowMessage("Ошибка сопряжения. Попробуйте обновить код.", InfoBarSeverity.Error, source: "Wi-Fi QR pairing");
                        });
                        return;
                    }

                    DispatcherQueue.TryEnqueue(() => {
                        QrStatusText.Text = "Подключаюсь...";
                        ShowMessage("Сопряжение успешно! Устанавливаю соединение...", InfoBarSeverity.Informational);
                    });

                    DispatcherQueue.TryEnqueue(() => ShowMessage("Ожидаю основной Wi-Fi порт устройства...", InfoBarSeverity.Informational));
                    var connSvc = await App.Service.AdbMdnsWaitAsync("_adb-tls-connect._tcp", null, 30, token, pairSvc.Host);
                    var connOk = connSvc != null && await App.Service.AdbConnectAsync(connSvc.Endpoint, token);

                    if (!connOk && connSvc == null)
                    {
                        DispatcherQueue.TryEnqueue(() => ShowMessage("Основной Wi-Fi порт пока не найден.", InfoBarSeverity.Warning));
                    }

                    if (connOk && connSvc is not null) {
                        var connectedService = connSvc;
                        await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: connectedService.Endpoint, cancellationToken: token);
                        await RunOnUiThreadAsync(async () => {
                            QrStatusText.Text = "Успешно!";
                            ShowMessage("Устройство подключено по Wi-Fi!", InfoBarSeverity.Success);

                            await RefreshUntilConnectedAsync(connectedService, token);
                        });
                        _isQrPairingInProgress = false;
                    } else {
                        _isQrPairingInProgress = false;
                        DispatcherQueue.TryEnqueue(() => ShowMessage("Не удалось установить соединение после сопряжения.", InfoBarSeverity.Warning));
                    }
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    // QR regeneration and navigation cancel the previous pairing attempt intentionally.
                    _isQrPairingInProgress = false;
                } catch (Exception ex) {
                    _isQrPairingInProgress = false;
                    DispatcherQueue.TryEnqueue(() => ShowMessage(
                        $"Ошибка автоматизации: {ex.Message}",
                        InfoBarSeverity.Error,
                        ex,
                        "Wi-Fi QR automation"));
                }
            }, token);
        }
        catch (Exception ex)
        {
            QrStatusText.Text = "Ошибка генерации";
            ShowMessage($"QR Error: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi QR generation");
        }
    }

    private async Task UpdateQrCodeAsync(string payload, CancellationToken cancellationToken)
    {
        await EnsureQrWebViewReadyAsync(cancellationToken);

        var escapedPayload = JsonSerializer.Serialize(payload);
        var script = $"window.MirrlyQr.setPayload({escapedPayload});";
        await QrWebView.ExecuteScriptAsync(script);
    }

    private async Task EnsureQrWebViewReadyAsync(CancellationToken cancellationToken)
    {
        if (_isQrWebViewReady)
        {
            return;
        }

        await QrWebView.EnsureCoreWebView2Async();

        var qrLibPath = System.IO.Path.Combine(App.Service.Context.RootPath, "_support", "wifi-debug", "qrcodejs", "qrcode.min.js");
        var qrLibContent = await System.IO.File.ReadAllTextAsync(qrLibPath, cancellationToken);
        var navigationCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnNavigationCompleted(WebView2 sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs args)
        {
            QrWebView.NavigationCompleted -= OnNavigationCompleted;
            if (args.IsSuccess)
            {
                navigationCompleted.TrySetResult();
            }
            else
            {
                navigationCompleted.TrySetException(new InvalidOperationException($"QR WebView navigation failed: {args.WebErrorStatus}"));
            }
        }

        QrWebView.NavigationCompleted += OnNavigationCompleted;
        QrWebView.NavigateToString(BuildQrHostHtml(qrLibContent));

        await navigationCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        _isQrWebViewReady = true;
    }

    private static string BuildQrHostHtml(string qrLibContent) =>
        """
        <!doctype html>
        <html>
        <head>
            <meta charset="utf-8">
            <style>
                html,
                body {
                    width: 100%;
                    height: 100%;
                    margin: 0;
                    overflow: hidden;
                    background: #fff;
                }

                body {
                    display: grid;
                    place-items: center;
                }

                #stage {
                    position: relative;
                    width: 200px;
                    height: 200px;
                    overflow: hidden;
                    background: #fff;
                    transform-origin: 50% 50%;
                    will-change: transform, opacity, filter;
                    contain: layout paint style;
                    isolation: isolate;
                }

                .qr-layer {
                    position: absolute;
                    inset: 0;
                    display: grid;
                    place-items: center;
                    background: #fff;
                    opacity: 0;
                    transform: translate3d(0, 0, 0) scale(1);
                    transform-origin: 50% 50%;
                    backface-visibility: hidden;
                    will-change: transform, opacity, filter;
                    z-index: 1;
                }

                .qr-layer.is-current {
                    opacity: 1;
                }

                .qr-layer canvas,
                .qr-layer img {
                    width: 200px !important;
                    height: 200px !important;
                    image-rendering: pixelated;
                }

                #flash {
                    position: absolute;
                    inset: -28px;
                    opacity: 0;
                    pointer-events: none;
                    background:
                        radial-gradient(circle at 50% 50%, rgba(167, 154, 131, 0.28), rgba(167, 154, 131, 0) 58%),
                        linear-gradient(135deg, rgba(255, 255, 255, 0.38), rgba(255, 255, 255, 0));
                    transform: translate3d(0, 0, 0) scale(0.86);
                    will-change: transform, opacity;
                    z-index: 4;
                }

                #scan {
                    position: absolute;
                    left: -18px;
                    right: -18px;
                    height: 22px;
                    top: 0;
                    opacity: 0;
                    pointer-events: none;
                    background: linear-gradient(
                        180deg,
                        rgba(255,255,255,0),
                        rgba(167,154,131,0.46),
                        rgba(255,255,255,0.42),
                        rgba(255,255,255,0)
                    );
                    transform: translate3d(0, -30px, 0);
                    will-change: transform, opacity;
                    z-index: 5;
                }

                #stage.appear .qr-layer.is-current,
                #stage.swap .qr-layer.is-incoming {
                    animation: qrLayerIn 156ms cubic-bezier(.16, 1, .3, 1) both;
                }

                #stage.swap .qr-layer.is-outgoing {
                    animation: qrLayerOut 118ms cubic-bezier(.4, 0, .2, 1) both;
                }

                #stage.breathe .qr-layer.is-current {
                    animation: qrBreathe 132ms cubic-bezier(.16, 1, .3, 1) both;
                }

                #stage.scan #scan {
                    animation: qrScan 176ms cubic-bezier(.2, .75, .25, 1) both;
                }

                #stage.scan #flash {
                    animation: qrFlash 176ms ease-out both;
                }

                @keyframes qrLayerOut {
                    0% {
                        opacity: 1;
                        transform: translate3d(0, 0, 0) scale(1);
                        filter: blur(0) contrast(1);
                    }

                    100% {
                        opacity: 0;
                        transform: translate3d(0, 2px, 0) scale(.972);
                        filter: blur(.55px) contrast(.96) saturate(.92);
                    }
                }

                @keyframes qrLayerIn {
                    0% {
                        opacity: 0;
                        transform: translate3d(0, -2px, 0) scale(1.022);
                        filter: blur(.7px) contrast(1.18);
                    }

                    58% {
                        opacity: 1;
                        transform: translate3d(0, 0, 0) scale(.996);
                        filter: blur(.08px) contrast(1.05);
                    }

                    100% {
                        opacity: 1;
                        transform: translate3d(0, 0, 0) scale(1);
                        filter: blur(0) contrast(1);
                    }
                }

                @keyframes qrBreathe {
                    0% {
                        transform: translate3d(0, 0, 0) scale(1);
                        filter: contrast(1);
                    }

                    52% {
                        transform: translate3d(0, 0, 0) scale(1.012);
                        filter: contrast(1.1);
                    }

                    100% {
                        transform: translate3d(0, 0, 0) scale(1);
                        filter: contrast(1);
                    }
                }

                @keyframes qrScan {
                    0% {
                        opacity: 0;
                        transform: translate3d(0, -30px, 0);
                    }

                    18% {
                        opacity: 1;
                    }

                    70% {
                        opacity: .82;
                    }

                    100% {
                        opacity: 0;
                        transform: translate3d(0, 206px, 0);
                    }
                }

                @keyframes qrFlash {
                    0% {
                        opacity: 0;
                        transform: translate3d(0, 0, 0) scale(.86);
                    }

                    30% {
                        opacity: .78;
                        transform: translate3d(0, 0, 0) scale(1);
                    }

                    100% {
                        opacity: 0;
                        transform: translate3d(0, 0, 0) scale(1.1);
                    }
                }

                @media (prefers-reduced-motion: reduce) {
                    #stage.appear .qr-layer.is-current,
                    #stage.swap .qr-layer.is-incoming,
                    #stage.swap .qr-layer.is-outgoing,
                    #stage.breathe .qr-layer.is-current,
                    #stage.scan #scan,
                    #stage.scan #flash {
                        animation-duration: 1ms;
                    }
                }
            </style>
        </head>
        <body>
            <div id="stage">
                <div id="qr-a" class="qr-layer"></div>
                <div id="qr-b" class="qr-layer"></div>
                <div id="flash"></div>
                <div id="scan"></div>
            </div>
            <script>
        """ + qrLibContent + """
            </script>
            <script>
                window.MirrlyQr = (() => {
                    const stage = document.getElementById('stage');
                    const layers = [
                        document.getElementById('qr-a'),
                        document.getElementById('qr-b')
                    ];
                    let currentPayload = '';
                    let activeLayerIndex = 0;
                    let sequence = 0;

                    const sleep = (ms) => new Promise(resolve => setTimeout(resolve, ms));

                    function restartAnimation(...classNames) {
                        stage.classList.remove('appear', 'swap', 'breathe', 'scan');
                        void stage.offsetWidth;
                        if (classNames.length > 0) {
                            stage.classList.add(...classNames);
                        }
                    }

                    function draw(layer, payload) {
                        layer.replaceChildren();
                        new QRCode(layer, {
                            text: payload,
                            width: 200,
                            height: 200,
                            correctLevel: QRCode.CorrectLevel.M
                        });
                    }

                    function hasCurrentQr() {
                        return layers[activeLayerIndex].childElementCount > 0;
                    }

                    async function setPayload(payload) {
                        const updateId = ++sequence;
                        const normalizedPayload = String(payload ?? '');

                        if (normalizedPayload === currentPayload && hasCurrentQr()) {
                            restartAnimation('breathe', 'scan');
                            return true;
                        }

                        if (!hasCurrentQr()) {
                            const activeLayer = layers[activeLayerIndex];
                            draw(activeLayer, normalizedPayload);
                            currentPayload = normalizedPayload;
                            activeLayer.className = 'qr-layer is-current';
                            restartAnimation('appear', 'scan');
                            return true;
                        }

                        const incomingIndex = 1 - activeLayerIndex;
                        const outgoingLayer = layers[activeLayerIndex];
                        const incomingLayer = layers[incomingIndex];

                        draw(incomingLayer, normalizedPayload);
                        incomingLayer.className = 'qr-layer is-incoming';
                        outgoingLayer.className = 'qr-layer is-outgoing';
                        restartAnimation('swap', 'scan');

                        await sleep(162);
                        if (updateId !== sequence) {
                            return false;
                        }

                        outgoingLayer.replaceChildren();
                        outgoingLayer.className = 'qr-layer';
                        incomingLayer.className = 'qr-layer is-current';
                        activeLayerIndex = incomingIndex;
                        currentPayload = normalizedPayload;
                        stage.classList.remove('appear', 'swap', 'breathe', 'scan');
                        return true;
                    }

                    return { setPayload };
                })();
            </script>
        </body>
        </html>
        """;

    private Microsoft.UI.Xaml.Media.Brush GetBrush(string key) =>
        (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[key];

    private void UpdateQrCountdown()
    {
        if (_isQrPairingInProgress)
        {
            UpdateQrFrameProgress(1);
            return;
        }

        var elapsed = DateTimeOffset.UtcNow - _qrGeneratedAtUtc;
        var progress = Math.Clamp(elapsed.TotalMilliseconds / QrRefreshInterval.TotalMilliseconds, 0, 1);

        UpdateQrFrameProgress(progress);
    }

    private void StartQrCountdownRendering()
    {
        if (_isQrCountdownRendering)
        {
            return;
        }

        CompositionTarget.Rendering += QrCountdown_Rendering;
        _isQrCountdownRendering = true;
    }

    private void StopQrCountdownRendering()
    {
        if (!_isQrCountdownRendering)
        {
            return;
        }

        CompositionTarget.Rendering -= QrCountdown_Rendering;
        _isQrCountdownRendering = false;
    }

    private void QrCountdown_Rendering(object? sender, object e)
    {
        UpdateQrCountdown();
    }

    private void UpdateQrFrameProgress(double progress)
    {
        const double roundedRectDashUnits = 194;
        var normalized = Math.Clamp(progress, 0, 1);

        QrFrameProgressPath.StrokeDashArray = new DoubleCollection
        {
            Math.Max(0.1, roundedRectDashUnits * normalized),
            roundedRectDashUnits,
        };
    }

    private async Task RefreshUntilConnectedAsync(MdnsServiceInfo connectService, CancellationToken token)
    {
        try
        {
            for (var i = 0; i < 5; i++)
            {
                token.ThrowIfCancellationRequested();
                await RefreshAsync();
                if (_snapshot != null && IsServiceAlreadyConnected(connectService, _snapshot.Devices))
                {
                    break;
                }

                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            return action();
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enqueued = DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await action();
                completion.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                completion.TrySetCanceled();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });

        if (!enqueued)
        {
            completion.TrySetException(new InvalidOperationException("Не удалось передать задачу в UI Dispatcher."));
        }

        return completion.Task;
    }

    private static bool IsOnline(DeviceInfo device) =>
        device.Status.Equals("device", StringComparison.OrdinalIgnoreCase);

    private static string GetNetworkSerial(DeviceInfo device) =>
        string.IsNullOrWhiteSpace(device.NetworkSerial) ? device.Serial : device.NetworkSerial;

    private static bool IsServiceAlreadyConnected(MdnsServiceInfo service, IEnumerable<DeviceInfo> devices)
    {
        var mdnsSerial = $"{service.Name}.{service.Type}";
        return devices.Any(device =>
            IsOnline(device) &&
            device.HasNetworkTransport &&
            new[] { device.NetworkSerial, device.Serial }
                .Where(static serial => !string.IsNullOrWhiteSpace(serial))
                .Any(serial =>
                    serial.Equals(mdnsSerial, StringComparison.OrdinalIgnoreCase) ||
                    serial.Contains(service.Endpoint, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(service.Host) && serial.Contains(service.Host, StringComparison.OrdinalIgnoreCase))));
    }

    private static string? GetEndpointHost(string endpoint)
    {
        var separatorIndex = endpoint.LastIndexOf(':');
        return separatorIndex > 0 ? endpoint[..separatorIndex] : null;
    }

    private StatusSnapshot? _snapshot;
    private DispatcherTimer _refreshTimer;
    private DispatcherTimer _qrRefreshTimer;
    private System.Collections.ObjectModel.ObservableCollection<DiscoveryItem> _discoveryItems;
    private bool _isRefreshing;
    private bool _isQrPairingInProgress;
    private DateTimeOffset _qrGeneratedAtUtc = DateTimeOffset.UtcNow;
    private bool _isQrWebViewReady;
    private bool _isQrCountdownRendering;
}
