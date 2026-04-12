using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mirrly.Pages;

namespace Mirrly;

public sealed partial class MainWindow : Window
{
    private const double DefaultCaptionButtonAreaWidth = 138;
    private const double TitleBarNotificationGap = 10;

    public static MainWindow Instance { get; private set; } = null!;
    private readonly DispatcherTimer _adbSyncTimer;
    private bool _isAdbSyncRunning;

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        UpdateTitleBarInsets();
        AppWindow.Changed += (_, _) => UpdateTitleBarInsets();

        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (System.IO.File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        AppWindow.Title = "Mirrly";

        RootNavigationView.SelectedItem ??= DashboardItem;
        NavigateTo("dashboard");

        _adbSyncTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4),
        };
        _adbSyncTimer.Tick += AdbSyncTimer_Tick;
        _adbSyncTimer.Start();
    }

    private async void AdbSyncTimer_Tick(object? sender, object e)
    {
        if (_isAdbSyncRunning)
        {
            return;
        }

        _isAdbSyncRunning = true;
        try
        {
            await App.Service.SynchronizeAdbAsync(externalWaitSeconds: 3);
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("ADB background sync", "Ошибка фоновой синхронизации ADB.", ex);
        }
        finally
        {
            _isAdbSyncRunning = false;
        }
    }

    private void RootNavigationView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string tag)
        {
            return;
        }

        NavigateTo(tag);
    }

    private void NavigateTo(string tag)
    {
        var targetPage = tag switch
        {
            "dashboard" => typeof(DashboardPage),
            "wifi" => typeof(WifiPage),
            "settings" => typeof(SettingsPage),
            "support" => typeof(SupportPage),
            "logs" => typeof(LogsPage),
            _ => typeof(DashboardPage)
        };

        if (RootFrame.CurrentSourcePageType != targetPage)
        {
            RootFrame.Navigate(targetPage);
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
        TitleBarNotificationText.Text = message;
        TitleBarNotificationIcon.Glyph = severity switch
        {
            InfoBarSeverity.Success => "\uE73E",
            InfoBarSeverity.Warning => "\uE7BA",
            InfoBarSeverity.Error => "\uEA39",
            _ => "\uE946",
        };

        TitleBarNotificationIcon.Foreground = severity switch
        {
            InfoBarSeverity.Success => GetBrush("DeviceActiveBrush"),
            InfoBarSeverity.Warning => GetBrush("DeviceConnectBrush"),
            InfoBarSeverity.Error => GetBrush("SystemFillColorCriticalBrush"),
            _ => GetBrush("DeviceConnectBrush"),
        };

        TitleBarNotificationHost.Visibility = Visibility.Visible;

        if (severity == InfoBarSeverity.Error)
        {
            App.ErrorLog.LogError(
                source ?? "Mirrly UI",
                message,
                exception,
                exitCode,
                details);
        }
    }

    private void DismissTitleBarNotificationButton_Click(object sender, RoutedEventArgs e)
    {
        TitleBarNotificationHost.Visibility = Visibility.Collapsed;
    }

    private void UpdateTitleBarInsets()
    {
        var rightInset = (double)AppWindow.TitleBar.RightInset;
        if (rightInset <= 0)
        {
            rightInset = DefaultCaptionButtonAreaWidth;
        }

        TitleBarContent.Padding = new Thickness(
            left: 12,
            top: 0,
            right: rightInset + TitleBarNotificationGap,
            bottom: 0);
    }

    private static Brush GetBrush(string key) => (Brush)Application.Current.Resources[key];
}
