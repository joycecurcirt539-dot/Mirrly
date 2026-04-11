using Microsoft.UI.Xaml;
using PhoneDeck.Services;

namespace PhoneDeck;

public partial class App : Application
{
    private Window? _window;

    public static ErrorLogService ErrorLog { get; } = new();

    public static WorkspaceContext Workspace { get; } = WorkspaceContext.Detect();

    public static ScrcpyWorkspaceService Service { get; } = new(Workspace, new ProcessRunner(), ErrorLog);

    public App()
    {
        UnhandledException += App_UnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }

    private static void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        ErrorLog.LogError(
            "WinUI unhandled exception",
            string.IsNullOrWhiteSpace(e.Message) ? e.Exception.Message : e.Message,
            e.Exception);
    }

    private static void CurrentDomain_UnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception;
        ErrorLog.LogError(
            "AppDomain unhandled exception",
            exception?.Message ?? e.ExceptionObject?.ToString() ?? "Неизвестная ошибка",
            exception,
            details: $"IsTerminating: {e.IsTerminating}");
    }

    private static void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        ErrorLog.LogError(
            "Unobserved task exception",
            e.Exception.Message,
            e.Exception);
        e.SetObserved();
    }
}
