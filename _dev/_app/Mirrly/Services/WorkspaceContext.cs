using System.Reflection;

namespace Mirrly.Services;

public sealed class WorkspaceContext
{
    private WorkspaceContext(string rootPath)
    {
        RootPath = rootPath;
    }

    public string RootPath { get; }

    public string BinRoot => Path.Combine(RootPath, "_bin", "scrcpy");

    public string SupportRoot => Path.Combine(RootPath, "_support");

    public string AppRoot => Path.Combine(RootPath, "_app", "Mirrly");

    public string NativeRoot => Path.Combine(RootPath, "_native");

    public string AdbPath => Path.Combine(BinRoot, "adb.exe");

    public string ScrcpyPath => Path.Combine(BinRoot, "scrcpy.exe");

    public string ScrcpyServerPath => Path.Combine(BinRoot, "scrcpy-server");

    public string MirrlyNativeLibraryPath => Path.Combine(NativeRoot, "Mirrly.Native.dll");

    public string SettingsPath => Path.Combine(SupportRoot, "config", "scrcpy-settings.ini");

    public string MirrlySettingsPath => Path.Combine(SupportRoot, "config", "mirrly-settings.ini");

    public string LastDeviceStatePath => Path.Combine(SupportRoot, "wifi-debug", "state", "last-device.json");

    public string DeviceInventoryStatePath => Path.Combine(SupportRoot, "wifi-debug", "state", "device-inventory.json");

    public string ActiveSessionStatePath => Path.Combine(SupportRoot, "wifi-debug", "state", "active-session.json");

    public string WifiDebugRoot => Path.Combine(SupportRoot, "wifi-debug");

    public string WifiDebugLogDirectory => Path.Combine(WifiDebugRoot, "logs");

    public string WifiTraceLogPath => Path.Combine(WifiDebugLogDirectory, "wifi-connect.log");

    public string RootExplorerPath => RootPath;

    public string CapturesRoot => Path.Combine(SupportRoot, "captures");

    public string ScreenshotCapturesPath => Path.Combine(CapturesRoot, "screenshots");

    public static WorkspaceContext ForRoot(string rootPath) => new(rootPath);

    public static WorkspaceContext Detect()
    {
        foreach (var seed in GetSeedDirectories())
        {
            var resolved = TryResolveFrom(seed);
            if (resolved is not null)
            {
                return new WorkspaceContext(resolved);
            }
        }

        throw new DirectoryNotFoundException("Не удалось определить корневую папку Mirrly runtime.");
    }

    private static IEnumerable<string> GetSeedDirectories()
    {
        yield return AppContext.BaseDirectory;
        yield return Directory.GetCurrentDirectory();

        var entryAssemblyLocation = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrWhiteSpace(entryAssemblyLocation))
        {
            yield return Path.GetDirectoryName(entryAssemblyLocation)!;
        }
    }

    private static string? TryResolveFrom(string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory) || !Directory.Exists(startDirectory))
        {
            return null;
        }

        var current = new DirectoryInfo(startDirectory);
        while (current is not null)
        {
            var adbPath = Path.Combine(current.FullName, "_bin", "scrcpy", "adb.exe");
            var serverPath = Path.Combine(current.FullName, "_bin", "scrcpy", "scrcpy-server");
            var supportPath = Path.Combine(current.FullName, "_support");
            if (File.Exists(adbPath) && File.Exists(serverPath) && Directory.Exists(supportPath))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }
}
