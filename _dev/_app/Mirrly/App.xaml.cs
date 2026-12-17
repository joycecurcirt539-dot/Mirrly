using Microsoft.UI.Xaml;
using Mirrly.Services;
using System.Runtime.InteropServices;

namespace Mirrly;

public partial class App : Application
{
    private Window? _window;

    public static ErrorLogService ErrorLog { get; } = new();
    public static EncoderObservationLogService EncoderObservations { get; } = new(ErrorLog);
    public static LaunchJournalService LaunchJournal { get; } = new();
    public static AppLaunchOptions LaunchOptions { get; private set; } = AppLaunchOptions.None;
    public static event EventHandler? SensitiveDataVisibilityChanged;

    private static bool _sensitiveDataVisible;

    public static bool SensitiveDataVisible
    {
        get => _sensitiveDataVisible;
        set
        {
            if (_sensitiveDataVisible == value)
            {
                return;
            }

            _sensitiveDataVisible = value;
            SensitiveDataVisibilityChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    private static readonly Lazy<WorkspaceContext> WorkspaceLazy = new(() => RuntimeBootstrapService.EnsureRuntimeReady(ErrorLog));
    private static readonly Lazy<ScrcpyWorkspaceService> ServiceLazy = new(() => new ScrcpyWorkspaceService(Workspace, new ProcessRunner(), ErrorLog));
    private static readonly Lazy<MirrlyPlatform> PlatformLazy = new(() => MirrlyPlatform.CreateDefault(Workspace, Service, ErrorLog, EncoderObservations));

    public static WorkspaceContext Workspace => WorkspaceLazy.Value;

    public static ScrcpyWorkspaceService Service => ServiceLazy.Value;

    public static MirrlyPlatform Platform => PlatformLazy.Value;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    public App()
    {
        UnhandledException += App_UnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        AppDomain.CurrentDomain.ProcessExit += CurrentDomain_ProcessExit;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            LaunchOptions = AppLaunchOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
            _ = Service;
            _ = Platform;
            Service.LogWifiTrace("app", "Mirrly запущен.", $"Launch options: {LaunchOptions}");
            _window = new MainWindow(LaunchOptions);
            _window.Activate();
            _ = WarmUpAdbServerAsync();
        }
        catch (Exception ex)
        {
            ErrorLog.LogError(
                "App startup",
                "Mirrly не смог подготовить внутренние компоненты при первом запуске.",
                ex,
                details: RuntimeBootstrapService.GetRuntimeRootPath());

            ShowStartupFailureDialog(ex);
            Exit();
        }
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

    private static void CurrentDomain_ProcessExit(object? sender, EventArgs e)
    {
        try
        {
            if (PlatformLazy.IsValueCreated)
            {
                if (Platform.Sessions is MirrlyNativeSessionManager nativeSessions)
                {
                    nativeSessions.CloseDiagnosticSessionAsync().GetAwaiter().GetResult();
                }

                Platform.Sessions.CloseActiveSessionAsync().GetAwaiter().GetResult();
            }

            if (ServiceLazy.IsValueCreated)
            {
                Service.ShutdownAsync().GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            ErrorLog.LogError(
                "Process exit cleanup",
                "Не удалось завершить private процессы Mirrly при закрытии приложения.",
                ex);
        }
    }

    private static void ShowStartupFailureDialog(Exception ex)
    {
        var runtimeRoot = RuntimeBootstrapService.GetRuntimeRootPath();
        var message =
            "Mirrly не смог подготовить внутренние компоненты при запуске." +
            Environment.NewLine + Environment.NewLine +
            $"Папка runtime: {runtimeRoot}" +
            Environment.NewLine + Environment.NewLine +
            "Что проверить:" +
            Environment.NewLine +
            "1. Установите Mirrly через Mirrly-Setup или распакуйте архив полностью перед запуском." +
            Environment.NewLine +
            "2. Убедитесь, что антивирус не заблокировал файлы MirrlyRuntime или Mirrly.Native.dll." +
            Environment.NewLine +
            "3. Убедитесь, что установлен пакет Microsoft Visual C++ 2015-2022 Redistributable (x64)." +
            Environment.NewLine + Environment.NewLine +
            $"Техническая причина: {ex.Message}";

        MessageBoxW(nint.Zero, message, "Mirrly Startup Error", 0x10);
    }

    private static async Task WarmUpAdbServerAsync()
    {
        try
        {
            Service.LogWifiTrace("adb", "Стартует прогрев ADB server.");
            var ready = await Service.IsAdbServerRunningAsync();
            Service.LogWifiTrace("adb", ready ? "ADB server готов." : "ADB server не подтвердил готовность.");
        }
        catch (Exception ex)
        {
            ErrorLog.LogError(
                "ADB startup",
                "Mirrly не смог запустить ADB server при открытии приложения.",
                ex);
        }
    }
}
