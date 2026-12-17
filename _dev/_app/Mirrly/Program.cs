using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace Mirrly;

public static class Program
{
    private const uint SwRestore = 9;
    private static readonly nint HwndBroadcast = new(0xFFFF);
    private static Mutex? _singleInstanceMutex;

    public static readonly uint ActivateExistingInstanceMessage = RegisterWindowMessageW("Mirrly.ActivateExistingInstance");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, uint nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    [STAThread]
    public static void Main(string[] args)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\Mirrly.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            SignalExistingInstance();
            return;
        }

        try
        {
            Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
            WinRT.ComWrappersSupport.InitializeComWrappers();

            Application.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                var app = new App();
            });
        }
        catch (Exception ex)
        {
            var logPath = TryWriteStartupCrashLog(ex);
            var body =
                "Mirrly не удалось запустить на этом ПК." +
                Environment.NewLine + Environment.NewLine +
                $"Причина: {ex.GetType().Name}: {ex.Message}" +
                (string.IsNullOrWhiteSpace(logPath)
                    ? string.Empty
                    : Environment.NewLine + Environment.NewLine + $"Лог запуска: {logPath}") +
                Environment.NewLine + Environment.NewLine +
                "Рекомендация: запустите Mirrly-Setup для проверки Visual C++ Redistributable (x64) и целостности файлов.";
            MessageBoxW(nint.Zero, body, "Mirrly", 0x10);
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            if (ActivateExistingInstanceMessage != 0)
            {
                PostMessageW(HwndBroadcast, ActivateExistingInstanceMessage, nint.Zero, nint.Zero);
            }

            var existingWindow = FindWindowW(null, "Mirrly");
            if (existingWindow != nint.Zero)
            {
                ShowWindow(existingWindow, SwRestore);
                SetForegroundWindow(existingWindow);
            }
        }
        catch
        {
            // Best-effort single-instance activation.
        }
    }

    private static string TryWriteStartupCrashLog(Exception ex)
    {
        try
        {
            var crashDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Mirrly");
            Directory.CreateDirectory(crashDir);
            var logPath = Path.Combine(crashDir, "startup-crash.log");
            var content = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}]{Environment.NewLine}BaseDirectory: {AppContext.BaseDirectory}{Environment.NewLine}{ex}{Environment.NewLine}";
            File.WriteAllText(logPath, content);
            return logPath;
        }
        catch
        {
            return string.Empty;
        }
    }
}
