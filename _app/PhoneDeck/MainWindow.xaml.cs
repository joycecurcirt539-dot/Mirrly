using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhoneDeck.Pages;

namespace PhoneDeck;

public sealed partial class MainWindow : Window
{
    public static MainWindow Instance { get; private set; } = null!;
    private readonly DispatcherTimer _adbSyncTimer;
    private bool _isAdbSyncRunning;

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Title = "PhoneDeck";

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

        if (tag == "folder")
        {
            App.Service.OpenProjectFolder();
            RootNavigationView.SelectedItem = DashboardItem;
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
        GlobalInfoBar.Message = message;
        GlobalInfoBar.Severity = severity;
        GlobalInfoBar.IsOpen = true;

        if (severity == InfoBarSeverity.Error)
        {
            App.ErrorLog.LogError(
                source ?? "PhoneDeck UI",
                message,
                exception,
                exitCode,
                details);
        }
    }
}
