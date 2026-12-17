using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Mirrly.Setup;

internal static class InstallEngine
{
    public const string AppDisplayName = "Mirrly";
    public const string AppPublisher = "MirrlyDev";
    public const string AppVersion = "5.1.0";
    public const string AppExeName = "Mirrly.exe";
    public const string UninstallExeName = "Uninstall.exe";
    public const string UninstallRegSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Mirrly";
    private const string StartupRegSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "Mirrly";
    private const string PayloadResourceName = "Mirrly.Setup.payload.zip";

    public static string GetDefaultInstallDirectory()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Mirrly");
    }

    public static string? TryGetExistingInstallDirectory()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(UninstallRegSubKey);
            if (key?.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
            {
                return loc.TrimEnd('\\', '/');
            }
        }
        catch { }

        string exeDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        if (File.Exists(Path.Combine(exeDir, AppExeName)))
        {
            return exeDir;
        }

        string defDir = GetDefaultInstallDirectory();
        if (File.Exists(Path.Combine(defDir, AppExeName)))
        {
            return defDir;
        }

        return null;
    }

    public static bool HasEmbeddedPayload()
    {
        return Assembly.GetExecutingAssembly().GetManifestResourceInfo(PayloadResourceName) != null;
    }

    public static async Task<(bool Ok, string Message)> InstallAsync(
        string installDir,
        bool installVcRedistIfMissing,
        bool createDesktopShortcut,
        bool createStartMenuShortcut,
        bool runAtStartup,
        bool ru,
        IProgress<(string Status, double Progress)> progress,
        CancellationToken ct)
    {
        string targetDir = Path.GetFullPath(installDir.Trim()).TrimEnd('\\', '/');

        try
        {
            if (installVcRedistIfMissing && !SystemChecks.IsVcRedistX64Installed())
            {
                var (vcOk, vcMsg) = await SystemChecks.DownloadAndInstallVcRedistAsync(ru, progress, ct);
                if (!vcOk)
                {
                    return (false, vcMsg);
                }
            }

            progress.Report((ru ? "Остановка запущенных процессов Mirrly..." : "Stopping running Mirrly processes...", 34));
            await Task.Run(() => StopRunningMirrlyProcesses(targetDir), ct);

            progress.Report((ru ? "Подготовка каталога установки..." : "Preparing installation folder...", 40));
            Directory.CreateDirectory(targetDir);

            progress.Report((ru ? "Распаковка файлов приложения..." : "Extracting application files...", 44));
            await Task.Run(() => ExtractPayload(targetDir, ru, progress, ct), ct);

            progress.Report((ru ? "Установка модуля удаления..." : "Installing uninstaller...", 86));
            string currentSetupExe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
            string uninstallExe = Path.Combine(targetDir, UninstallExeName);
            if (!string.IsNullOrEmpty(currentSetupExe) && File.Exists(currentSetupExe) &&
                !string.Equals(currentSetupExe, uninstallExe, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(currentSetupExe, uninstallExe, overwrite: true);
            }

            string mainExe = Path.Combine(targetDir, AppExeName);
            if (!File.Exists(mainExe))
            {
                return (false, ru
                    ? $"Ошибка: после распаковки не найден {AppExeName}."
                    : $"Error: {AppExeName} missing after extraction.");
            }

            progress.Report((ru ? "Создание ярлыков и регистрация в Windows..." : "Creating shortcuts and registering app...", 92));
            CreateShortcuts(targetDir, mainExe, uninstallExe, createDesktopShortcut, createStartMenuShortcut);
            RegisterUninstallEntry(targetDir, mainExe, uninstallExe);
            SetStartupEntry(mainExe, runAtStartup);

            progress.Report((ru ? "Установка завершена." : "Installation completed.", 100));
            return (true, ru ? "Mirrly успешно установлен." : "Mirrly installed successfully.");
        }
        catch (OperationCanceledException)
        {
            return (false, ru ? "Установка отменена." : "Installation cancelled.");
        }
        catch (Exception ex)
        {
            return (false, ru ? $"Ошибка установки: {ex.Message}" : $"Installation failed: {ex.Message}");
        }
    }

    public static async Task<(bool Ok, string Message)> UninstallAsync(
        string installDir,
        bool removeUserData,
        bool ru,
        IProgress<(string Status, double Progress)> progress)
    {
        try
        {
            string targetDir = Path.GetFullPath(installDir.Trim()).TrimEnd('\\', '/');

            progress.Report((ru ? "Остановка процессов Mirrly..." : "Stopping Mirrly processes...", 25));
            await Task.Run(() => StopRunningMirrlyProcesses(targetDir));

            progress.Report((ru ? "Удаление ярлыков и записей реестра..." : "Removing shortcuts and registry entries...", 55));
            RemoveShortcutsAndRegistry();

            if (removeUserData)
            {
                progress.Report((ru ? "Удаление настроек и кэша (%LocalAppData%)..." : "Removing user settings and runtime data...", 75));
                string localData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Mirrly");
                TryDeleteDirectory(localData);
            }

            progress.Report((ru ? "Удаление файлов программы..." : "Removing application files...", 90));
            RemoveInstallDirectoryFiles(targetDir);

            progress.Report((ru ? "Удаление завершено." : "Uninstallation completed.", 100));
            return (true, ru ? "Mirrly удалён с компьютера." : "Mirrly has been uninstalled.");
        }
        catch (Exception ex)
        {
            return (false, ru ? $"Ошибка удаления: {ex.Message}" : $"Uninstallation failed: {ex.Message}");
        }
    }

    public static void LaunchInstalledAppNonElevated(string mainExePath)
    {
        if (!File.Exists(mainExePath))
        {
            return;
        }

        try
        {
            // Launching through explorer.exe drops setup elevation so Mirrly starts at normal user integrity level.
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{mainExePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = mainExePath,
                    WorkingDirectory = Path.GetDirectoryName(mainExePath) ?? "",
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    private static void ExtractPayload(
        string targetDir,
        bool ru,
        IProgress<(string Status, double Progress)> progress,
        CancellationToken ct)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(PayloadResourceName);
        if (stream == null)
        {
            throw new InvalidOperationException(ru
                ? "Внутренний архив payload.zip не найден в установщике."
                : "Embedded payload.zip archive was not found.");
        }

        string normalizedRoot = targetDir.EndsWith("\\", StringComparison.Ordinal) ? targetDir : targetDir + "\\";
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        int total = Math.Max(1, archive.Entries.Count);
        int done = 0;

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            string destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
            if (!destPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Unsafe zip entry path: {entry.FullName}");
            }

            string? parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(destPath, overwrite: true);

            if (done % 16 == 0 || done == total)
            {
                double pct = 44.0 + (40.0 * done / total);
                progress.Report((ru ? $"Распаковка ({done}/{total})..." : $"Extracting ({done}/{total})...", pct));
            }
        }
    }

    private static void StopRunningMirrlyProcesses(string targetDir)
    {
        string localRuntimePrefix = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Mirrly",
            "MirrlyRuntime");

        foreach (var proc in Process.GetProcessesByName("Mirrly"))
        {
            try
            {
                if (proc.Id != Process.GetCurrentProcess().Id)
                {
                    proc.Kill();
                    proc.WaitForExit(3000);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }

        foreach (var proc in Process.GetProcessesByName("adb"))
        {
            try
            {
                string? exePath = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath) &&
                    (exePath!.StartsWith(targetDir, StringComparison.OrdinalIgnoreCase) ||
                     exePath.StartsWith(localRuntimePrefix, StringComparison.OrdinalIgnoreCase)))
                {
                    proc.Kill();
                    proc.WaitForExit(2000);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
    }

    private static void CreateShortcuts(string installDir, string mainExe, string uninstallExe, bool desktop, bool startMenu)
    {
        if (desktop)
        {
            string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), $"{AppDisplayName}.lnk");
            CreateShortcutFile(link, mainExe, installDir, "");
        }

        if (startMenu)
        {
            string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppDisplayName);
            Directory.CreateDirectory(smDir);
            CreateShortcutFile(Path.Combine(smDir, $"{AppDisplayName}.lnk"), mainExe, installDir, "");
            if (File.Exists(uninstallExe))
            {
                CreateShortcutFile(Path.Combine(smDir, $"Удалить {AppDisplayName}.lnk"), uninstallExe, installDir, "--uninstall");
            }
        }
    }

    private static void CreateShortcutFile(string lnkPath, string targetExe, string workingDir, string arguments)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null)
            {
                return;
            }

            object shell = Activator.CreateInstance(t)!;
            try
            {
                object shortcut = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath })!;
                try
                {
                    var st = shortcut.GetType();
                    st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetExe });
                    st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDir });
                    if (!string.IsNullOrWhiteSpace(arguments))
                    {
                        st.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments });
                    }
                    st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { $"{targetExe},0" });
                    st.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                }
                finally
                {
                    Marshal.FinalReleaseComObject(shortcut);
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
        catch { }
    }

    private static void RegisterUninstallEntry(string installDir, string mainExe, string uninstallExe)
    {
        try
        {
            long bytes = 0;
            foreach (var fi in new DirectoryInfo(installDir).GetFiles("*", SearchOption.AllDirectories))
            {
                bytes += fi.Length;
            }

            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .CreateSubKey(UninstallRegSubKey, writable: true);
            if (key == null)
            {
                return;
            }

            key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
            key.SetValue("Publisher", AppPublisher, RegistryValueKind.String);
            key.SetValue("DisplayIcon", mainExe, RegistryValueKind.String);
            key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{uninstallExe}\" --uninstall", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", $"\"{uninstallExe}\" --uninstall --silent", RegistryValueKind.String);
            key.SetValue("EstimatedSize", (int)Math.Max(1, bytes / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("URLInfoAbout", "https://github.com/joycecurcirt539-dot/Mirrly", RegistryValueKind.String);
        }
        catch { }
    }

    private static void SetStartupEntry(string mainExe, bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegSubKey, writable: true);
            if (key == null)
            {
                return;
            }

            if (enabled)
            {
                key.SetValue(StartupValueName, $"\"{mainExe}\"");
            }
            else
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    private static void RemoveShortcutsAndRegistry()
    {
        try
        {
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), $"{AppDisplayName}.lnk");
            if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

            string userDesktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"{AppDisplayName}.lnk");
            if (File.Exists(userDesktopLnk)) File.Delete(userDesktopLnk);

            string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), AppDisplayName);
            TryDeleteDirectory(smDir);

            using var runKey = Registry.CurrentUser.OpenSubKey(StartupRegSubKey, writable: true);
            runKey?.DeleteValue(StartupValueName, throwOnMissingValue: false);

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            hklm.DeleteSubKeyTree(UninstallRegSubKey, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static void RemoveInstallDirectoryFiles(string installDir)
    {
        var check = SystemChecks.ValidateInstallPath(installDir, ru: false);
        if (!check.IsValid || !Directory.Exists(installDir))
        {
            return;
        }

        string currentExe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
        bool runningFromTarget = !string.IsNullOrEmpty(currentExe) &&
                                 currentExe.StartsWith(installDir + "\\", StringComparison.OrdinalIgnoreCase);

        foreach (string dir in Directory.GetDirectories(installDir))
        {
            TryDeleteDirectory(dir);
        }

        foreach (string file in Directory.GetFiles(installDir))
        {
            if (string.Equals(file, currentExe, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try { File.Delete(file); } catch { }
        }

        if (runningFromTarget)
        {
            try
            {
                string cmdExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                Process.Start(new ProcessStartInfo
                {
                    FileName = cmdExe,
                    Arguments = $"/C ping -n 2 127.0.0.1 > nul & rmdir /s /q \"{installDir}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
            }
            catch { }
        }
        else
        {
            TryDeleteDirectory(installDir);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch { }
    }
}
