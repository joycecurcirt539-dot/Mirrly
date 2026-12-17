using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mirrly.Models;
using Mirrly.Services;
using QRCoder;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using System.Globalization;

namespace Mirrly.Pages;

public sealed partial class WifiPage : Page
{
    private static readonly TimeSpan QrRefreshInterval = QrPairingLifecyclePolicy.QrLifetime;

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
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(700);
        _refreshTimer.Tick += async (s, e) => await RefreshAsync();

        _qrRefreshTimer = new DispatcherTimer
        {
            Interval = QrRefreshInterval,
        };
        _qrRefreshTimer.Tick += (_, _) =>
        {
            if (ShouldAutoRefreshQrNow())
            {
                RegenerateQr(showWaitingMessage: false);
            }
        };

    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        App.SensitiveDataVisibilityChanged += App_SensitiveDataVisibilityChanged;
        DiscoveryListView.ItemsSource = _discoveryItems;
        _refreshTimer?.Start();
        StartAutoPairing();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        _refreshTimer?.Stop();
        _qrRefreshTimer?.Stop();
        StopQrCountdownRendering();
        CancelQrPairingAttempt("navigation");
        CancelManualPairingDetect("navigation");
        CancelManualPairConnect("navigation");
        _activeQrServiceName = null;
        _isQrPairingInProgress = false;
    }

    private async void WifiPage_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        MirrlyMotion.AnimateIconSpinOnce(RefreshWifiIcon);
        App.Service.LogWifiTrace("wifi-ui", "Нажато обновление Wi-Fi страницы.");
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
            _snapshot = await App.Service.GetDiscoverySnapshotAsync(warmupMdns: forceExternalSync);
            if (HasVisibleMatchingQrPairingService() && _qrRefreshTimer.IsEnabled)
            {
                _qrRefreshTimer.Stop();
            }

            _preferredWifiHost = GetPreferredWifiHost(_snapshot) ?? _preferredWifiHost;
            var newItems = new List<DiscoveryItem>();
            var ignoreDeviceFilters = GetIgnoreDeviceFilters(_snapshot);

            // 1. Active Wi-Fi Devices
            foreach (var dev in _snapshot.Devices.Where(d => d.HasNetworkTransport && IsOnline(d)))
            {
                var networkSerial = GetNetworkSerial(dev);
                newItems.Add(new DiscoveryItem {
                    Title = dev.DisplayTitle,
                    Subtitle = $"Подключено по Wi‑Fi: {FormatSensitive(networkSerial)}",
                    Icon = "\uE8EA",
                    IconBrush = GetBrush("DeviceActiveBrush"),
                    CardBrush = GetBrush("DeviceActiveTintBrush"),
                    CardBorderBrush = GetBrush("DeviceActiveBrush"),
                    StatusBrush = GetBrush("DeviceActiveBrush"),
                    StatusBackgroundBrush = GetBrush("DeviceActiveTintBrush"),
                    StatusText = "Подключено",
                    ActionText = "Запустить",
                    ShowActionButton = true,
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
                    Subtitle = isAlreadyConnected
                        ? $"ADB уже видит устройство: {FormatSensitive(svc.Endpoint)}"
                        : $"Найден адрес для подключения: {FormatSensitive(svc.Endpoint)}",
                    Icon = "\uE701",
                    IconBrush = isAlreadyConnected ? GetBrush("DeviceActiveBrush") : GetBrush("DeviceConnectBrush"),
                    CardBrush = isAlreadyConnected ? GetBrush("DeviceActiveTintBrush") : GetBrush("DeviceConnectTintBrush"),
                    CardBorderBrush = isAlreadyConnected ? GetBrush("DeviceActiveBrush") : GetBrush("DeviceConnectBrush"),
                    StatusBrush = isAlreadyConnected ? GetBrush("DeviceActiveBrush") : GetBrush("DeviceConnectBrush"),
                    StatusBackgroundBrush = isAlreadyConnected ? GetBrush("DeviceActiveTintBrush") : GetBrush("DeviceConnectTintBrush"),
                    StatusText = isAlreadyConnected ? "Активно" : "Готово",
                    ActionText = "Подключить",
                    ShowActionButton = !isAlreadyConnected,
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
                    Subtitle = $"Ожидает код сопряжения: {FormatSensitive(svc.Endpoint)}",
                    Icon = "\uE701",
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

            if (ignoreDeviceFilters)
            {
                foreach (var dev in _snapshot.Devices.Where(static device => !device.HasNetworkTransport || !IsOnline(device)))
                {
                    var isOfflineNetwork = dev.HasNetworkTransport && !IsOnline(dev);
                    var statusText = isOfflineNetwork
                        ? $"ADB видит запись, но статус: {GetHumanDeviceStatus(dev.Status)}"
                        : dev.HasUsbTransport
                            ? "Найдено через ADB/USB"
                            : $"Сырой ADB статус: {GetHumanDeviceStatus(dev.Status)}";
                    var subtitle = isOfflineNetwork
                        ? $"ADB видит сетевую запись: {FormatSensitive(GetNetworkSerial(dev))}"
                        : $"Сырой результат ADB: {FormatSensitive(dev.DisplaySubtitle)}";

                    newItems.Add(new DiscoveryItem
                    {
                        Title = dev.DisplayTitle,
                        Subtitle = subtitle,
                        Icon = isOfflineNetwork ? "\uE711" : "\uE8EA",
                        IconBrush = isOfflineNetwork ? GetBrush("DeviceConnectBrush") : GetBrush("DeviceMutedBrush"),
                        CardBrush = isOfflineNetwork ? GetBrush("DeviceConnectTintBrush") : GetBrush("DeviceMutedTintBrush"),
                        CardBorderBrush = isOfflineNetwork ? GetBrush("DeviceConnectBrush") : GetBrush("DeviceMutedBrush"),
                        StatusBrush = isOfflineNetwork ? GetBrush("DeviceConnectBrush") : GetBrush("DeviceMutedBrush"),
                        StatusBackgroundBrush = isOfflineNetwork ? GetBrush("DeviceConnectTintBrush") : GetBrush("DeviceMutedTintBrush"),
                        StatusText = statusText,
                        ActionText = "Подключить",
                        ShowActionButton = isOfflineNetwork,
                        Type = isOfflineNetwork ? "ReconnectDevice" : "RawDevice",
                        RawData = dev
                    });
                }
            }

            // Sync the existing collection instead of replacing it to avoid jumpy animations
            SyncItems(newItems);
            UpdateManualReconnectUi();

            WifiStatusText.Text = ignoreDeviceFilters
                ? $"Найдено устройств: {_discoveryItems.Count}. Подключено по Wi‑Fi: {_snapshot.NetworkDeviceCount}. Также показаны служебные записи ADB."
                : $"Найдено устройств: {_discoveryItems.Count}. Подключено по Wi‑Fi: {_snapshot.NetworkDeviceCount}.";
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

    private async void ConnectByPortButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ManualPortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        {
            ShowMessage("Введи только новый порт, например 38833.", InfoBarSeverity.Warning);
            return;
        }

        try
        {
            ConnectByPortButton.IsEnabled = false;
            AutoDetectHostButton.IsEnabled = false;
            App.Service.LogWifiTrace("wifi-ui", "Нажато подключение по новому порту.", $"host={ManualHostTextBox.Text.Trim()}, port={port}");
            ShowMessage("Пробую подключить телефон по новому порту...", InfoBarSeverity.Informational);
            var outcome = await App.Service.AdbConnectByPortAsync(port, ManualHostTextBox.Text);

            if (outcome.Succeeded && !string.IsNullOrWhiteSpace(outcome.Endpoint))
            {
                await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: outcome.Endpoint);
                await RefreshUntilConnectedAsync(outcome.Endpoint, CancellationToken.None);
                ManualPortTextBox.Text = string.Empty;
            }
            else
            {
                await RefreshAsync(forceExternalSync: true);
            }

            ShowMessage(outcome.Message, outcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалось подключиться по новому порту.", InfoBarSeverity.Error, ex, "Wi-Fi manual port");
        }
        finally
        {
            ConnectByPortButton.IsEnabled = true;
            AutoDetectHostButton.IsEnabled = true;
        }
    }

    private async void AutoDetectHostButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AutoDetectHostButton.IsEnabled = false;
            App.Service.LogWifiTrace("wifi-ui", "Нажат автопоиск IP телефона.");
            var host = await App.Service.ResolvePreferredWifiHostAsync();
            _preferredWifiHost = host;
            UpdateManualReconnectUi();

            ShowMessage(
                string.IsNullOrWhiteSpace(host)
                    ? "Mirrly пока не нашёл IP автоматически."
                    : $"Mirrly нашёл IP телефона: {FormatSensitive(host)}.",
                string.IsNullOrWhiteSpace(host) ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалось автоматически определить IP телефона.", InfoBarSeverity.Error, ex, "Wi-Fi host detect");
        }
        finally
        {
            AutoDetectHostButton.IsEnabled = true;
        }
    }

    private void UpdateManualReconnectUi()
    {
        var currentManualHost = ManualHostTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(currentManualHost) || string.Equals(currentManualHost, "Пока не найден", StringComparison.OrdinalIgnoreCase))
        {
            ManualHostTextBox.Text = _preferredWifiHost ?? string.Empty;
        }

        ManualPortHintTextBlock.Text = string.IsNullOrWhiteSpace(_preferredWifiHost)
            ? "Этот способ работает только для уже связанного телефона. Введите IP вручную или нажмите поиск справа."
            : $"Этот способ работает только для уже связанного телефона. IP найден: {FormatSensitive(_preferredWifiHost)}. Введите новый порт из беспроводной отладки.";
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

        var hasItems = _discoveryItems.Count > 0;
        WifiDiscoveryEmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        DiscoveryListView.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void DiscoveryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not DiscoveryItem item)
        {
            return;
        }

        try
        {
            App.Service.LogWifiTrace("wifi-ui", $"Нажато действие discovery item типа {item.Type}.", item.Title);
            switch (item.Type)
            {
                case "Active":
                    if (item.RawData is DeviceInfo dev)
                    {
                        if (_isLaunchingWifiSession)
                        {
                            ShowMessage("Wi-Fi запуск уже идет. Подождите текущую попытку.", InfoBarSeverity.Informational);
                            return;
                        }

                        _isLaunchingWifiSession = true;
                        ShowMessage("Запускаю Баланс через Wi-Fi и проверяю старт сессии...", InfoBarSeverity.Informational);
                        try
                        {
                            var launchOutcome = await App.Platform.Sessions.LaunchProfileAsync("balance", GetNetworkSerial(dev));
                            App.LaunchJournal.Record(launchOutcome);
                            ShowMessage(
                                launchOutcome.Message,
                                launchOutcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Error,
                                source: "Wi-Fi launch",
                                exitCode: launchOutcome.ExitCode);
                        }
                        finally
                        {
                            _isLaunchingWifiSession = false;
                        }
                    }
                    break;
                case "Connect":
                    if (item.RawData is MdnsServiceInfo svc)
                    {
                        ShowMessage($"Подключаюсь к {FormatSensitive(svc.Endpoint)}...", InfoBarSeverity.Informational);
                        var connectOutcome = await App.Service.AdbConnectDetailedAsync(svc.Endpoint);
                        await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: svc.Endpoint);
                        await RefreshUntilConnectedAsync(svc, CancellationToken.None);

                        if (_snapshot != null && IsServiceAlreadyConnected(svc, _snapshot.Devices))
                        {
                            ShowMessage("Подключено!", InfoBarSeverity.Success);
                        }
                        else if (connectOutcome.Succeeded)
                        {
                            ShowMessage("ADB ответил подключением, но устройство пока не появилось в списке.", InfoBarSeverity.Warning);
                        }
                        else ShowMessage(connectOutcome.Message, InfoBarSeverity.Error, source: "Wi-Fi connect");
                    }
                    break;
                case "ReconnectDevice":
                    if (item.RawData is DeviceInfo reconnectDevice)
                    {
                        var endpoint = GetNetworkSerial(reconnectDevice);
                        ShowMessage($"Пробую заново подключить {FormatSensitive(endpoint)}...", InfoBarSeverity.Informational);
                        var reconnectOutcome = await App.Service.AdbConnectDetailedAsync(endpoint);
                        await RefreshAsync(forceExternalSync: true);
                        ShowMessage(reconnectOutcome.Message, reconnectOutcome.Succeeded ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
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
        var formatted = FormatSensitive(message);
        if (!string.IsNullOrWhiteSpace(formatted) && severity != InfoBarSeverity.Informational)
        {
            WifiStatusText.Text = formatted;
        }

        MainWindow.Instance.ShowNotification(formatted, severity, exception, source, exitCode);
    }

    private async void App_SensitiveDataVisibilityChanged(object? sender, EventArgs e)
    {
        await RefreshAsync(forceExternalSync: false);
        UpdateManualReconnectUi();
    }

    private static string FormatSensitive(string value) =>
        App.SensitiveDataVisible ? value : SensitiveDataMasker.Mask(value);

    private async void AutoDetectPairing_Click(object sender, RoutedEventArgs e)
    {
        if (_isManualPairingDetectInProgress)
        {
            App.Service.LogWifiTrace("wifi-ui", "Повторный автопоиск pairing-адреса пропущен: поиск уже идет.");
            ShowMessage("Уже ищу адрес сопряжения...", InfoBarSeverity.Informational);
            return;
        }

        CancelQrPairingAttempt("manual pairing address search started");
        CancelManualPairConnect("manual pairing address search started");
        CancelManualPairingDetect("manual pairing address search restarted");
        var detectScope = new CancellationScope();
        _manualPairingDetectScope = detectScope;
        var token = detectScope.Token;
        _isManualPairingDetectInProgress = true;

        try
        {
            App.Service.LogWifiTrace("wifi-ui", "Нажат автопоиск pairing-адреса.");
            ShowMessage("Ищу устройства в сети...", InfoBarSeverity.Informational);
            var pairSvc = await App.Service.AdbMdnsWaitAsync("_adb-tls-pairing._tcp", preferredName: null, timeoutSeconds: 3, cancellationToken: token);
            if (pairSvc != null)
            {
                PairingIpTextBox.Text = pairSvc.Endpoint;
                PairingCodeTextBox.Focus(FocusState.Programmatic);
                await RefreshAsync();
                ShowMessage($"Найдено: {pairSvc.DisplayTitle}", InfoBarSeverity.Success);
            }
            else
            {
                await RefreshAsync();
                ShowMessage("Устройства для сопряжения не найдены. Убедитесь, что 'Сопряжение с помощью кода' открыто на телефоне.", InfoBarSeverity.Warning);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            App.Service.LogWifiTrace("wifi-ui", "Автопоиск pairing-адреса отменен.");
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка поиска сопряжения: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi pairing detect");
        }
        finally
        {
            _isManualPairingDetectInProgress = false;
            ReleaseScope(ref _manualPairingDetectScope, detectScope);
        }
    }

    private async void PairButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isManualPairingInProgress)
        {
            App.Service.LogWifiTrace("wifi-ui", "Повторное сопряжение по коду пропущено: pairing уже идет.");
            ShowMessage("Сопряжение уже идет...", InfoBarSeverity.Informational);
            return;
        }

        var endpoint = PairingIpTextBox.Text.Trim();
        var code = PairingCodeTextBox.Text.Trim();

        if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(code))
        {
            ShowMessage("Введите адрес и код сопряжения.", InfoBarSeverity.Warning);
            return;
        }

        CancellationScope? pairConnectScope = null;

        try
        {
            App.Service.LogWifiTrace("wifi-ui", "Нажата кнопка сопряжения по коду.", $"endpoint={endpoint}");
            var host = GetEndpointHost(endpoint);
            if (host is null)
            {
                ShowMessage("Адрес сопряжения должен быть в формате IP:порт.", InfoBarSeverity.Warning);
                return;
            }

            CancelQrPairingAttempt("manual pairing started");
            CancelManualPairingDetect("manual pairing started");
            CancelManualPairConnect("manual pairing restarted");
            pairConnectScope = new CancellationScope();
            _manualPairConnectScope = pairConnectScope;
            var token = pairConnectScope.Token;
            _isManualPairingInProgress = true;

            ShowMessage($"Выполняю сопряжение с {endpoint}...", InfoBarSeverity.Informational);
            var ok = await App.Service.AdbPairAsync(endpoint, code, token);
            if (ok) {
                ShowMessage("Успешно связано. Ищу основной Wi-Fi порт...", InfoBarSeverity.Informational);
                PairingCodeTextBox.Text = "";
                var connectOutcome = await App.Service.ConnectAfterPairingAsync(endpoint, cancellationToken: token);

                if (connectOutcome.Succeeded)
                {
                    await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: connectOutcome.Endpoint, cancellationToken: token);
                    await RefreshUntilConnectedAsync(connectOutcome.Endpoint, token);

                    if (_snapshot != null && IsEndpointAlreadyConnected(connectOutcome.Endpoint, _snapshot.Devices))
                    {
                        ShowMessage("Устройство связано и подключено по Wi-Fi.", InfoBarSeverity.Success);
                    }
                    else
                    {
                        ShowMessage("Сопряжение прошло, ADB ответил подключением, но список еще не обновился.", InfoBarSeverity.Warning);
                    }
                }
                else
                {
                    await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 2, cancellationToken: token);
                    await RefreshAsync(forceExternalSync: true);
                    if (_snapshot?.Devices.Any(device => device.HasNetworkTransport && IsOnline(device)) == true)
                    {
                        ShowMessage("Устройство связано и найдено через ADB-sync.", InfoBarSeverity.Success);
                    }
                    else
                    {
                        ShowMessage(connectOutcome.Message, InfoBarSeverity.Warning, source: "Wi-Fi pairing connect");
                    }
                }
            }
            else ShowMessage("Ошибка сопряжения. Проверьте адрес и код.", InfoBarSeverity.Error, source: "Wi-Fi pairing");
        }
        catch (OperationCanceledException)
        {
            App.Service.LogWifiTrace("wifi-ui", "Сопряжение по коду отменено.");
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка сопряжения: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi pairing");
        }
        finally
        {
            _isManualPairingInProgress = false;
            ReleaseScope(ref _manualPairConnectScope, pairConnectScope);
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
            App.Service.LogWifiTrace("wifi-ui", "Нажато отключить все.");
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

    private CancellationScope? _qrScope;
    private CancellationScope? _manualPairingDetectScope;
    private CancellationScope? _manualPairConnectScope;

    private void StartAutoPairing()
    {
        RegenerateQr(showWaitingMessage: true);
    }

    private bool HasVisibleMatchingQrPairingService() =>
        QrPairingLifecyclePolicy.HasMatchingPairingService(_snapshot?.MdnsServices, _activeQrServiceName);

    private bool ShouldAutoRefreshQrNow() =>
        QrPairingLifecyclePolicy.ShouldAutoRefreshQr(
            _qrGeneratedAtUtc,
            DateTimeOffset.UtcNow,
            _isQrPairingInProgress,
            _isManualPairingInProgress,
            _isManualPairingDetectInProgress,
            HasVisibleMatchingQrPairingService());

    private void RestartQrRefreshTimer()
    {
        _qrRefreshTimer.Stop();
        _qrRefreshTimer.Start();
    }

    private static void ReleaseScope(ref CancellationScope? slot, CancellationScope? scope)
    {
        if (scope is null)
        {
            return;
        }

        if (scope.Release())
        {
            Interlocked.CompareExchange(ref slot, null, scope);
        }
    }

    private void CancelQrPairingAttempt(string reason)
    {
        _qrGenerationGate.Invalidate();
        var scope = Interlocked.Exchange(ref _qrScope, null);
        _activeQrServiceName = null;
        _isQrPairingInProgress = false;
        if (scope == null)
        {
            return;
        }

        App.Service.LogWifiTrace("wifi-ui", "Отменяю текущую QR/pairing попытку.", $"reason={reason}");
        scope.Cancel();
    }

    private void CancelManualPairingDetect(string reason)
    {
        var scope = Interlocked.Exchange(ref _manualPairingDetectScope, null);
        _isManualPairingDetectInProgress = false;
        if (scope == null)
        {
            return;
        }

        App.Service.LogWifiTrace("wifi-ui", "Отменяю автопоиск pairing-адреса.", $"reason={reason}");
        scope.Cancel();
    }

    private void CancelManualPairConnect(string reason)
    {
        var scope = Interlocked.Exchange(ref _manualPairConnectScope, null);
        _isManualPairingInProgress = false;
        if (scope == null)
        {
            return;
        }

        App.Service.LogWifiTrace("wifi-ui", "Отменяю ручное pairing/connect.", $"reason={reason}");
        scope.Cancel();
    }

    private void RegenerateQrButton_Click(object sender, RoutedEventArgs e)
    {
        MirrlyMotion.AnimateIconSpinOnce(RegenerateQrIcon);
        CancelManualPairingDetect("QR regenerated");
        CancelManualPairConnect("QR regenerated");
        _isQrPairingInProgress = false;
        App.Service.LogWifiTrace("wifi-ui", "Нажато показать новый QR-код.");
        RegenerateQr(showWaitingMessage: true);
    }

    private void RegenerateQr(bool showWaitingMessage = false)
    {
        _ = RegenerateQrAsync(showWaitingMessage);
    }

    private async Task RegenerateQrAsync(bool showWaitingMessage = false)
    {
        CancelQrPairingAttempt("QR regenerated");
        var generation = _qrGenerationGate.BeginNext();
        var scope = new CancellationScope();
        _qrScope = scope;
        var token = scope.Token;

        var serviceName = App.Service.NewRandomToken(10);
        var password = App.Service.NewRandomNumericToken(6); // MUST be 6 digits for Android
        var payload = $"WIFI:T:ADB;S:{serviceName};P:{password};;";
        _activeQrServiceName = serviceName;
        _qrGeneratedAtUtc = DateTimeOffset.UtcNow;
        RestartQrRefreshTimer();
        UpdateQrCountdown();
        StartQrCountdownRendering();
        App.Service.LogWifiTrace("wifi-ui", "Сгенерирован новый QR pairing payload.", $"service={serviceName}");

        try
        {
            QrStatusText.Text = "Подготовка кода...";
            QrProgressBar.Visibility = Visibility.Visible;

            var applied = await UpdateQrCodeAsync(payload, generation, token);
            if (!applied || !_qrGenerationGate.IsCurrent(generation, token))
            {
                return;
            }

            QrStatusText.Text = "Готов к сканированию";
            QrProgressBar.Visibility = Visibility.Collapsed;

            if (!scope.TryAcquire())
            {
                return;
            }

            // Automation task holds its own scope lease and passes CancellationToken.None to Task.Run
            // so the finally block still runs and releases/disposes the CTS if cancelled before scheduling.
            _ = Task.Run(async () => {
                try {
                    if (token.IsCancellationRequested || !_qrGenerationGate.IsCurrent(generation, token))
                    {
                        return;
                    }

                    if (showWaitingMessage)
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (_qrGenerationGate.IsCurrent(generation, token))
                            {
                                ShowMessage("Ожидание сканирования QR-кода...", InfoBarSeverity.Informational);
                            }
                        });
                    }

                    var pairSvc = await App.Service.AdbMdnsWaitAsync("_adb-tls-pairing._tcp", serviceName, QrPairingLifecyclePolicy.MdnsWaitTimeoutSeconds, token);
                    if (pairSvc == null)
                    {
                        if (_qrGenerationGate.IsCurrent(generation, token))
                        {
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                if (_qrGenerationGate.IsCurrent(generation, token) && ShouldAutoRefreshQrNow())
                                {
                                    RegenerateQr(showWaitingMessage: false);
                                }
                            });
                        }

                        return;
                    }

                    if (!_qrGenerationGate.IsCurrent(generation, token))
                    {
                        return;
                    }

                    _isQrPairingInProgress = true;

                    DispatcherQueue.TryEnqueue(() => {
                        if (!_qrGenerationGate.IsCurrent(generation, token))
                        {
                            return;
                        }

                        _qrRefreshTimer.Stop();
                        QrStatusText.Text = "Связываюсь...";
                        ShowMessage($"Телефон обнаружен! Выполняю сопряжение...", InfoBarSeverity.Informational);
                    });

                    var pairOk = await App.Service.AdbPairAsync(pairSvc.Endpoint, password, token);
                    token.ThrowIfCancellationRequested();
                    if (!_qrGenerationGate.IsCurrent(generation, token))
                    {
                        return;
                    }

                    if (!pairOk) {
                        _isQrPairingInProgress = false;
                        DispatcherQueue.TryEnqueue(() => {
                            if (!_qrGenerationGate.IsCurrent(generation, token))
                            {
                                return;
                            }

                            QrStatusText.Text = "Ошибка сопряжения.";
                            ShowMessage("Ошибка сопряжения. Попробуйте обновить код.", InfoBarSeverity.Error, source: "Wi-Fi QR pairing");
                            _qrGeneratedAtUtc = DateTimeOffset.UtcNow;
                            RestartQrRefreshTimer();
                        });
                        return;
                    }

                    DispatcherQueue.TryEnqueue(() => {
                        if (!_qrGenerationGate.IsCurrent(generation, token))
                        {
                            return;
                        }

                        QrStatusText.Text = "Подключаюсь...";
                        ShowMessage("Сопряжение успешно! Устанавливаю соединение...", InfoBarSeverity.Informational);
                    });

                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_qrGenerationGate.IsCurrent(generation, token))
                        {
                            ShowMessage("Ожидаю основной Wi-Fi порт устройства...", InfoBarSeverity.Informational);
                        }
                    });
                    var connectOutcome = await App.Service.ConnectAfterPairingAsync(pairSvc.Endpoint, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    if (!_qrGenerationGate.IsCurrent(generation, token))
                    {
                        return;
                    }

                    if (!connectOutcome.Succeeded)
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (_qrGenerationGate.IsCurrent(generation, token))
                            {
                                ShowMessage(connectOutcome.Message, InfoBarSeverity.Warning, source: "Wi-Fi QR connect");
                            }
                        });
                    }

                    if (connectOutcome.Succeeded) {
                        var connectedEndpoint = connectOutcome.Endpoint;
                        await App.Service.RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: connectedEndpoint, cancellationToken: token);
                        if (!_qrGenerationGate.IsCurrent(generation, token))
                        {
                            return;
                        }

                        await RunOnUiThreadAsync(async () => {
                            if (!_qrGenerationGate.IsCurrent(generation, token))
                            {
                                return;
                            }

                            QrStatusText.Text = "Успешно!";
                            ShowMessage("Устройство подключено по Wi-Fi!", InfoBarSeverity.Success);
                            _qrRefreshTimer.Stop();
                            StopQrCountdownRendering();
                            UpdateQrFrameProgress(1);

                            await RefreshUntilConnectedAsync(connectedEndpoint, token);
                        });
                        if (_qrGenerationGate.IsCurrent(generation, token))
                        {
                            _isQrPairingInProgress = false;
                        }
                    } else {
                        if (_qrGenerationGate.IsCurrent(generation, token))
                        {
                            _isQrPairingInProgress = false;
                        }

                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!_qrGenerationGate.IsCurrent(generation, token))
                            {
                                return;
                            }

                            ShowMessage("Не удалось установить соединение после сопряжения.", InfoBarSeverity.Warning);
                            _qrGeneratedAtUtc = DateTimeOffset.UtcNow;
                            RestartQrRefreshTimer();
                        });
                    }
                } catch (OperationCanceledException) when (token.IsCancellationRequested || !_qrGenerationGate.IsCurrent(generation, token)) {
                    // QR regeneration and navigation cancel the previous pairing attempt intentionally.
                    if (_qrGenerationGate.IsCurrent(generation, token))
                    {
                        _isQrPairingInProgress = false;
                    }
                } catch (Exception ex) {
                    if (!_qrGenerationGate.IsCurrent(generation, token))
                    {
                        return;
                    }

                    _isQrPairingInProgress = false;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_qrGenerationGate.IsCurrent(generation, token))
                        {
                            return;
                        }

                        ShowMessage(
                            $"Ошибка автоматизации: {ex.Message}",
                            InfoBarSeverity.Error,
                            ex,
                            "Wi-Fi QR automation");
                        _qrGeneratedAtUtc = DateTimeOffset.UtcNow;
                        RestartQrRefreshTimer();
                    });
                }
                finally
                {
                    ReleaseScope(ref _qrScope, scope);
                }
            }, CancellationToken.None);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || !_qrGenerationGate.IsCurrent(generation, token))
        {
            // Superseded or cancelled QR generation must not overwrite newer UI state.
        }
        catch (Exception ex)
        {
            if (!_qrGenerationGate.IsCurrent(generation, token))
            {
                return;
            }

            QrStatusText.Text = "Ошибка генерации";
            ShowMessage($"QR Error: {ex.Message}", InfoBarSeverity.Error, ex, "Wi-Fi QR generation");
        }
        finally
        {
            ReleaseScope(ref _qrScope, scope);
        }
    }

    private async Task<bool> UpdateQrCodeAsync(string payload, long generation, CancellationToken cancellationToken)
    {
        if (!_qrGenerationGate.IsCurrent(generation, cancellationToken))
        {
            return false;
        }

        var pngBytes = await Task.Run(() => GenerateQrPngBytes(payload), cancellationToken);
        if (!_qrGenerationGate.IsCurrent(generation, cancellationToken))
        {
            return false;
        }

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(pngBytes.AsBuffer()).AsTask(cancellationToken);
        if (!_qrGenerationGate.IsCurrent(generation, cancellationToken))
        {
            return false;
        }

        stream.Seek(0);

        var imageSource = new BitmapImage();
        await imageSource.SetSourceAsync(stream).AsTask(cancellationToken);

        return _qrGenerationGate.TryCommit(
            generation,
            cancellationToken,
            imageSource,
            source =>
            {
                QrImage.Source = source;
                MirrlyMotion.AnimateReveal(QrImage, fromY: 0f, fromScale: 0.94f, durationMs: 180);
            });
    }

    private static byte[] GenerateQrPngBytes(string payload) =>
        MirrlyQrCodeRenderer.RenderWifiPairingQrPng(payload, pixelSize: 440);

    private Microsoft.UI.Xaml.Media.Brush GetBrush(string key) =>
        (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[key];

    private void UpdateQrCountdown()
    {
        var progress = QrPairingLifecyclePolicy.ComputeCountdownProgress(
            _qrGeneratedAtUtc,
            DateTimeOffset.UtcNow,
            _isQrPairingInProgress,
            HasVisibleMatchingQrPairingService());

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
        await RefreshUntilConnectedAsync(connectService.Endpoint, token);
    }

    private async Task RefreshUntilConnectedAsync(string endpoint, CancellationToken token)
    {
        try
        {
            for (var i = 0; i < 5; i++)
            {
                token.ThrowIfCancellationRequested();
                await RefreshAsync(forceExternalSync: true);
                if (_snapshot != null && IsEndpointAlreadyConnected(endpoint, _snapshot.Devices))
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

    private static bool GetIgnoreDeviceFilters(StatusSnapshot snapshot) =>
        snapshot.Settings.TryGetValue("global", out var global) &&
        global.TryGetValue("ignore_device_filters", out var value) &&
        bool.TryParse(value, out var enabled) &&
        enabled;

    private static string? GetPreferredWifiHost(StatusSnapshot snapshot)
    {
        foreach (var device in snapshot.Devices.Where(static device => device.HasNetworkTransport))
        {
            var host = GetEndpointHost(GetNetworkSerial(device));
            if (!string.IsNullOrWhiteSpace(host))
            {
                return host;
            }
        }

        foreach (var service in snapshot.MdnsServices.Where(static service => service.IsConnectService || service.IsPairingService))
        {
            var host = GetEndpointHost(service.Endpoint);
            if (!string.IsNullOrWhiteSpace(host))
            {
                return host;
            }
        }

        return snapshot.LastDevice is null
            ? null
            : GetEndpointHost(snapshot.LastDevice.Endpoint);
    }

    private static string GetNetworkSerial(DeviceInfo device) =>
        string.IsNullOrWhiteSpace(device.NetworkSerial) ? device.Serial : device.NetworkSerial;

    private static string GetHumanDeviceStatus(string status) =>
        status.Trim().ToLowerInvariant() switch
        {
            "device" => "готово",
            "offline" => "offline",
            "unauthorized" => "не подтверждено на телефоне",
            "recovery" => "recovery",
            "sideload" => "sideload",
            "bootloader" => "bootloader",
            _ => string.IsNullOrWhiteSpace(status) ? "неизвестно" : status,
        };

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

    private static bool IsEndpointAlreadyConnected(string endpoint, IEnumerable<DeviceInfo> devices)
    {
        var host = GetEndpointHost(endpoint);
        return devices.Any(device =>
            IsOnline(device) &&
            device.HasNetworkTransport &&
            new[] { device.NetworkSerial, device.Serial }
                .Where(static serial => !string.IsNullOrWhiteSpace(serial))
                .Any(serial =>
                    serial.Equals(endpoint, StringComparison.OrdinalIgnoreCase) ||
                    serial.Contains(endpoint, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(host) && serial.Contains(host, StringComparison.OrdinalIgnoreCase))));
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
    private string? _preferredWifiHost;
    private bool _isRefreshing;
    private bool _isLaunchingWifiSession;
    private readonly QrGenerationGate _qrGenerationGate = new();
    private volatile bool _isQrPairingInProgress;
    private volatile string? _activeQrServiceName;
    private bool _isManualPairingDetectInProgress;
    private bool _isManualPairingInProgress;
    private DateTimeOffset _qrGeneratedAtUtc = DateTimeOffset.UtcNow;
    private bool _isQrCountdownRendering;
}
