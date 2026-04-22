using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Mirrly.Services;

public static class RuntimeBootstrapService
{
    public const string RuntimeDirectoryName = "MirrlyRuntime";
    private const string RuntimeBundleResourceName = "Mirrly.RuntimeAssets.mirrly-runtime.zip";
    private const string RuntimeStampFileName = ".runtime-stamp";

    public static WorkspaceContext EnsureRuntimeReady(ErrorLogService? errorLog = null)
    {
        if (!HasEmbeddedRuntimeBundle())
        {
            return ResolveDevelopmentRuntime(errorLog);
        }

        var runtimeRoot = GetRuntimeRootPath();
        var legacyRuntimeRoot = GetLegacyRuntimeRootPath();
        var currentStamp = BuildCurrentStamp();

        try
        {
            Directory.CreateDirectory(runtimeRoot);

            if (!IsRuntimeReady(runtimeRoot, currentStamp))
            {
                ExtractEmbeddedRuntime(runtimeRoot);
                MigrateLegacyStateIfNeeded(legacyRuntimeRoot, runtimeRoot);
                File.WriteAllText(GetStampPath(runtimeRoot), currentStamp);
            }

            Directory.CreateDirectory(Path.Combine(runtimeRoot, "_support", "config"));
            Directory.CreateDirectory(Path.Combine(runtimeRoot, "_support", "wifi-debug", "state"));
            Directory.CreateDirectory(Path.Combine(runtimeRoot, "_support", "captures", "screenshots"));
            Directory.CreateDirectory(Path.Combine(runtimeRoot, "_native", "scrcpy-engine"));
            EnsureBootstrapFilesExist(runtimeRoot);

            return WorkspaceContext.ForRoot(runtimeRoot);
        }
        catch (Exception ex)
        {
            errorLog?.LogError(
                "Runtime bootstrap",
                "Не удалось подготовить встроенный runtime Mirrly.",
                ex,
                details: runtimeRoot);
            throw;
        }
    }

    public static string GetRuntimeRootPath()
    {
        var processPath = Environment.ProcessPath;
        var baseDirectory = !string.IsNullOrWhiteSpace(processPath)
            ? Path.GetDirectoryName(processPath)
            : AppContext.BaseDirectory;

        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            throw new DirectoryNotFoundException("Не удалось определить директорию запуска Mirrly.");
        }

        return Path.Combine(baseDirectory!, RuntimeDirectoryName);
    }

    public static string GetLegacyRuntimeRootPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Mirrly", "runtime");
    }

    private static string BuildCurrentStamp()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var runtimeStream = assembly.GetManifestResourceStream(RuntimeBundleResourceName)
            ?? throw new FileNotFoundException($"Не найден встроенный runtime-ресурс '{RuntimeBundleResourceName}'.");
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(runtimeStream);
        return $"mirrly-runtime:{Convert.ToHexString(hash)}";
    }

    private static bool HasEmbeddedRuntimeBundle()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var runtimeStream = assembly.GetManifestResourceStream(RuntimeBundleResourceName);
        return runtimeStream is not null;
    }

    private static WorkspaceContext ResolveDevelopmentRuntime(ErrorLogService? errorLog)
    {
        try
        {
            return WorkspaceContext.Detect();
        }
        catch (Exception ex)
        {
            var runtimeRoot = GetRuntimeRootPath();
            if (IsRuntimeReadyWithoutStamp(runtimeRoot))
            {
                return WorkspaceContext.ForRoot(runtimeRoot);
            }

            errorLog?.LogError(
                "Runtime bootstrap",
                "Embedded Mirrly runtime bundle is missing and no source runtime root was found.",
                ex,
                details: runtimeRoot);

            throw new FileNotFoundException(
                $"Не найден встроенный runtime-ресурс '{RuntimeBundleResourceName}', и source runtime root недоступен.",
                ex);
        }
    }

    private static string GetStampPath(string runtimeRoot) =>
        Path.Combine(runtimeRoot, RuntimeStampFileName);

    private static bool IsRuntimeReady(string runtimeRoot, string currentStamp)
    {
        var stampPath = GetStampPath(runtimeRoot);
        if (!File.Exists(stampPath))
        {
            return false;
        }

        var previousStamp = File.ReadAllText(stampPath).Trim();
        if (!string.Equals(previousStamp, currentStamp, StringComparison.Ordinal))
        {
            return false;
        }

        return File.Exists(Path.Combine(runtimeRoot, "_bin", "scrcpy", "adb.exe"))
            && File.Exists(Path.Combine(runtimeRoot, "_bin", "scrcpy", "scrcpy-server"))
            && File.Exists(Path.Combine(runtimeRoot, "_native", "scrcpy-engine", "Mirrly.Native.dll"))
            && File.Exists(Path.Combine(runtimeRoot, "_support", "wifi-debug", "qrcodejs", "qrcode.min.js"));
    }

    private static bool IsRuntimeReadyWithoutStamp(string runtimeRoot) =>
        File.Exists(Path.Combine(runtimeRoot, "_bin", "scrcpy", "adb.exe"))
        && File.Exists(Path.Combine(runtimeRoot, "_bin", "scrcpy", "scrcpy-server"))
        && File.Exists(Path.Combine(runtimeRoot, "_native", "scrcpy-engine", "Mirrly.Native.dll"))
        && File.Exists(Path.Combine(runtimeRoot, "_support", "wifi-debug", "qrcodejs", "qrcode.min.js"));

    private static void ExtractEmbeddedRuntime(string runtimeRoot)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var runtimeStream = assembly.GetManifestResourceStream(RuntimeBundleResourceName)
            ?? throw new FileNotFoundException($"Не найден встроенный runtime-ресурс '{RuntimeBundleResourceName}'.");

        RemoveDirectoryIfExists(Path.Combine(runtimeRoot, "_bin"));
        RemoveDirectoryIfExists(Path.Combine(runtimeRoot, "_native"));
        RemoveDirectoryIfExists(Path.Combine(runtimeRoot, "_support", "wifi-debug", "qrcodejs"));

        using var archive = new ZipArchive(runtimeStream, ZipArchiveMode.Read, leaveOpen: false);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName))
            {
                continue;
            }

            var destinationPath = Path.Combine(runtimeRoot, entry.FullName);
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                entry.FullName.EndsWith("\\", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            var destinationDirectory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            using var source = entry.Open();
            using var destination = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            source.CopyTo(destination);
        }
    }

    private static void RemoveDirectoryIfExists(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static void MigrateLegacyStateIfNeeded(string legacyRuntimeRoot, string runtimeRoot)
    {
        if (!Directory.Exists(legacyRuntimeRoot))
        {
            return;
        }

        CopyFileIfPresent(
            Path.Combine(legacyRuntimeRoot, "_support", "config", "scrcpy-settings.ini"),
            Path.Combine(runtimeRoot, "_support", "config", "scrcpy-settings.ini"));

        CopyFileIfPresent(
            Path.Combine(legacyRuntimeRoot, "_support", "config", "mirrly-settings.ini"),
            Path.Combine(runtimeRoot, "_support", "config", "mirrly-settings.ini"));

        CopyFileIfPresent(
            Path.Combine(legacyRuntimeRoot, "_support", "wifi-debug", "state", "last-device.json"),
            Path.Combine(runtimeRoot, "_support", "wifi-debug", "state", "last-device.json"));

        CopyDirectoryIfPresent(
            Path.Combine(legacyRuntimeRoot, "_support", "captures"),
            Path.Combine(runtimeRoot, "_support", "captures"));
    }

    private static void CopyFileIfPresent(string sourcePath, string destinationPath)
    {
        try
        {
            if (!File.Exists(sourcePath) || File.Exists(destinationPath))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            File.Copy(sourcePath, destinationPath, overwrite: false);
        }
        catch
        {
            // Legacy migration must never block a fresh portable runtime bootstrap.
        }
    }

    private static void CopyDirectoryIfPresent(string sourceRoot, string destinationRoot)
    {
        try
        {
            if (!Directory.Exists(sourceRoot))
            {
                return;
            }

            foreach (var sourcePath in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourceRoot, sourcePath);
                var destinationPath = Path.Combine(destinationRoot, relativePath);
                if (File.Exists(destinationPath))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
                File.Copy(sourcePath, destinationPath, overwrite: false);
            }
        }
        catch
        {
            // Legacy migration must never block a fresh portable runtime bootstrap.
        }
    }

    private static void EnsureBootstrapFilesExist(string runtimeRoot)
    {
        var settingsPath = Path.Combine(runtimeRoot, "_support", "config", "scrcpy-settings.ini");
        if (!File.Exists(settingsPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(settingsPath, ScrcpyWorkspaceService.DefaultSettingsTemplateContent, new UTF8Encoding(true));
        }

        var mirrlySettingsPath = Path.Combine(runtimeRoot, "_support", "config", "mirrly-settings.ini");
        if (!File.Exists(mirrlySettingsPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(mirrlySettingsPath)!);
            File.WriteAllText(mirrlySettingsPath, ScrcpyWorkspaceService.DefaultMirrlySettingsTemplateContent, new UTF8Encoding(true));
        }

        var stateMarkerPath = Path.Combine(runtimeRoot, "_support", "wifi-debug", "state", ".gitkeep");
        if (!File.Exists(stateMarkerPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateMarkerPath)!);
            File.WriteAllText(stateMarkerPath, Environment.NewLine, Encoding.UTF8);
        }
    }
}
