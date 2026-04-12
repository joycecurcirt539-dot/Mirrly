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

    public string AdbPath => Path.Combine(BinRoot, "adb.exe");

    public string ScrcpyPath => Path.Combine(BinRoot, "scrcpy.exe");

    public string SettingsPath => Path.Combine(SupportRoot, "config", "scrcpy-settings.ini");

    public string ProfileLauncherPath => Path.Combine(SupportRoot, "launchers", "scrcpy-profile.ps1");

    public string HiddenLauncherPath => Path.Combine(SupportRoot, "launchers", "scrcpy-noconsole.vbs");

    public string WifiLauncherScriptPath => Path.Combine(SupportRoot, "wifi-debug", "scrcpy-wifi-debug.ps1");

    public string AdbSyncScriptPath => Path.Combine(SupportRoot, "wifi-debug", "mirrly-adb-sync.ps1");

    public string LastDeviceStatePath => Path.Combine(SupportRoot, "wifi-debug", "state", "last-device.json");

    public string ActiveSessionStatePath => Path.Combine(SupportRoot, "wifi-debug", "state", "active-session.json");

    public string RootExplorerPath => RootPath;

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
            var scrcpyPath = Path.Combine(current.FullName, "_bin", "scrcpy", "scrcpy.exe");
            var supportPath = Path.Combine(current.FullName, "_support");
            if (File.Exists(scrcpyPath) && Directory.Exists(supportPath))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }
}
