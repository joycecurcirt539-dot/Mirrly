using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mirrly.Pages;

namespace Mirrly;

public sealed partial class MainWindow : Window
{
    private bool _isPaneExpandedByLogo;
    private readonly AppLaunchOptions _launchOptions;

    public static MainWindow Instance { get; private set; } = null!;

    public MainWindow(AppLaunchOptions? launchOptions = null)
    {
        Instance = this;
        _launchOptions = launchOptions ?? AppLaunchOptions.None;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (System.IO.File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        AppWindow.Title = "Mirrly";

        var startupTag = _launchOptions.ShouldOpenDiagnostics
            ? "diagnostics"
            : string.IsNullOrWhiteSpace(_launchOptions.StartPageTag)
                ? "dashboard"
                : _launchOptions.StartPageTag;
        RootNavigationView.SelectedItem ??= ResolveNavigationItem(startupTag) ?? DashboardItem;
        NavigateTo(startupTag);
        Closed += MainWindow_Closed;
    }

    private void RootNavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is string tag &&
            string.Equals(tag, "paneToggle", StringComparison.OrdinalIgnoreCase))
        {
            _isPaneExpandedByLogo = !_isPaneExpandedByLogo;
            RootNavigationView.IsPaneOpen = _isPaneExpandedByLogo;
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

    public void NavigateToTag(string tag)
    {
        RootNavigationView.SelectedItem = ResolveNavigationItem(tag);
        NavigateTo(tag);
    }

    private NavigationViewItem? ResolveNavigationItem(string tag) =>
        RootNavigationView.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase));

    private void NavigateTo(string tag)
    {
        if (string.Equals(tag, "paneToggle", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var targetPage = tag switch
        {
            "dashboard" => typeof(DashboardPage),
            "wifi" => typeof(WifiPage),
            "devices" => typeof(DevicesPage),
            "settings" => typeof(SettingsPage),
            "support" => typeof(SupportPage),
            "logs" => typeof(LogsPage),
            "diagnostics" => typeof(DiagnosticsPage),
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
        App.Notifications.TryShow(message, severity, App.ErrorLog);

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

    private async void MainWindow_Closed(object sender, WindowEventArgs args)
    {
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
