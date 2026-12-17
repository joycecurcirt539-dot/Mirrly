using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mirrly.Services;

public static class RuntimeBootstrapService
{
    public const string RuntimeDirectoryName = "MirrlyRuntime";
    private const string RuntimeBundleResourceName = "Mirrly.RuntimeAssets.mirrly-runtime.zip";
    private const string RuntimeStampFileName = ".runtime-stamp";
    private const string RuntimeManifestFileName = ".runtime-manifest.json";
    private const int RuntimeManifestVersion = 1;
    private const string RuntimeLockFileName = ".runtime-update.lock";
    private const string RuntimeStagePrefix = ".runtime-stage-";
    private const string RuntimeBackupPrefix = ".runtime-backup-";
    private const int ErrorSharingViolationHResult = unchecked((int)0x80070020);
    private const int ErrorLockViolationHResult = unchecked((int)0x80070021);
    private static readonly TimeSpan DefaultRuntimeLockTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RuntimeLockRetryInterval = TimeSpan.FromMilliseconds(50);
    private static readonly string[] RequiredRuntimeRelativeFiles =
    [
        "_bin/scrcpy/adb.exe",
        "_bin/scrcpy/scrcpy-server",
        "_native/scrcpy-engine/Mirrly.Native.dll"
    ];
    private static readonly string[] ManagedRuntimeRelativePrefixes =
    [
        "_bin/",
        "_native/",
        "_support/tools/"
    ];
    private static readonly JsonSerializerOptions RuntimeManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };
    private static readonly string[] ManagedRuntimeRelativeDirectories =
    [
        "_bin",
        "_native",
        Path.Combine("_support", "tools")
    ];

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
            EnsureRuntimePrepared(
                runtimeRoot,
                currentStamp,
                OpenEmbeddedRuntimeStream,
                legacyRuntimeRoot);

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

    internal static void EnsureRuntimePrepared(
        string runtimeRoot,
        string currentStamp,
        Func<Stream> openRuntimeStream,
        string? legacyRuntimeRoot = null,
        TimeSpan? lockTimeout = null)
    {
        Directory.CreateDirectory(runtimeRoot);
        using var updateLock = AcquireRuntimeUpdateLock(runtimeRoot, lockTimeout ?? DefaultRuntimeLockTimeout);

        RecoverInterruptedUpdateIfNeeded(runtimeRoot);

        var expectedHashes = LoadExpectedManagedFileHashes(openRuntimeStream);

        if (!IsRuntimeReady(runtimeRoot, currentStamp, expectedHashes))
        {
            using var runtimeStream = openRuntimeStream();
            ExtractRuntimeArchive(runtimeStream, runtimeRoot);
            if (!VerifyManagedFilesIntegrity(runtimeRoot, expectedHashes))
            {
                throw new InvalidDataException("Извлечённый runtime не прошёл проверку целостности SHA-256.");
            }

            if (!string.IsNullOrWhiteSpace(legacyRuntimeRoot))
            {
                MigrateLegacyStateIfNeeded(legacyRuntimeRoot, runtimeRoot);
            }

            WriteManifestAtomically(runtimeRoot, expectedHashes);
            WriteStampAtomically(runtimeRoot, currentStamp);
        }

        Directory.CreateDirectory(Path.Combine(runtimeRoot, "_support", "config"));
        Directory.CreateDirectory(Path.Combine(runtimeRoot, "_support", "wifi-debug", "state"));
        Directory.CreateDirectory(Path.Combine(runtimeRoot, "_support", "captures", "screenshots"));
        Directory.CreateDirectory(Path.Combine(runtimeRoot, "_native", "scrcpy-engine"));
        EnsureBootstrapFilesExist(runtimeRoot);
    }

    private static readonly object RuntimeRootResolveLock = new();
    private static string? _resolvedRuntimeRootPath;

    public static string GetRuntimeRootPath()
    {
        if (!string.IsNullOrWhiteSpace(_resolvedRuntimeRootPath))
        {
            return _resolvedRuntimeRootPath;
        }

        lock (RuntimeRootResolveLock)
        {
            if (!string.IsNullOrWhiteSpace(_resolvedRuntimeRootPath))
            {
                return _resolvedRuntimeRootPath;
            }

            var processPath = Environment.ProcessPath;
            var baseDirectory = !string.IsNullOrWhiteSpace(processPath)
                ? Path.GetDirectoryName(processPath)
                : AppContext.BaseDirectory;

            if (string.IsNullOrWhiteSpace(baseDirectory))
            {
                throw new DirectoryNotFoundException("Не удалось определить директорию запуска Mirrly.");
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _resolvedRuntimeRootPath = ResolveRuntimeRootPath(baseDirectory!, localAppData, TryCanWriteDirectory);
            return _resolvedRuntimeRootPath;
        }
    }

    internal static string ResolveRuntimeRootPath(
        string baseDirectory,
        string localAppDataPath,
        Func<string, bool> canWriteDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        ArgumentNullException.ThrowIfNull(canWriteDirectory);

        var portableCandidate = Path.Combine(baseDirectory, RuntimeDirectoryName);
        if (canWriteDirectory(portableCandidate))
        {
            return portableCandidate;
        }

        if (!string.IsNullOrWhiteSpace(localAppDataPath))
        {
            return Path.Combine(localAppDataPath, "Mirrly", RuntimeDirectoryName);
        }

        return portableCandidate;
    }

    private static bool TryCanWriteDirectory(string candidateRuntimeRoot)
    {
        try
        {
            var probeParent = Directory.Exists(candidateRuntimeRoot)
                ? candidateRuntimeRoot
                : Path.GetDirectoryName(candidateRuntimeRoot);
            if (string.IsNullOrWhiteSpace(probeParent) || !Directory.Exists(probeParent))
            {
                return false;
            }

            var probePath = Path.Combine(probeParent, $".mirrly-write-probe-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.WriteByte(0);
            }

            File.Delete(probePath);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static string GetLegacyRuntimeRootPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Mirrly", "runtime");
    }

    private static string BuildCurrentStamp()
    {
        using var runtimeStream = OpenEmbeddedRuntimeStream();
        return $"mirrly-runtime:{ComputeStreamSha256Hex(runtimeStream)}";
    }

    private static Stream OpenEmbeddedRuntimeStream()
    {
        var assembly = Assembly.GetExecutingAssembly();
        return assembly.GetManifestResourceStream(RuntimeBundleResourceName)
            ?? throw new FileNotFoundException($"Не найден встроенный runtime-ресурс '{RuntimeBundleResourceName}'.");
    }

    private static FileStream AcquireRuntimeUpdateLock(string runtimeRoot, TimeSpan timeout)
    {
        var lockPath = Path.Combine(runtimeRoot, RuntimeLockFileName);
        var stopwatch = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (ex.HResult is ErrorSharingViolationHResult or ErrorLockViolationHResult)
            {
                if (stopwatch.Elapsed >= timeout)
                {
                    throw new TimeoutException($"Истекло время ожидания блокировки обновления runtime в '{runtimeRoot}'.", ex);
                }

                Thread.Sleep(RuntimeLockRetryInterval);
            }
        }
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

    private static bool IsRuntimeReady(
        string runtimeRoot,
        string currentStamp,
        IReadOnlyDictionary<string, string> expectedHashes)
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

        return HasRequiredRuntimeFiles(runtimeRoot)
            && VerifyManagedFilesIntegrity(runtimeRoot, expectedHashes);
    }

    internal static bool IsRuntimeReadyWithoutStamp(string runtimeRoot)
    {
        if (!HasRequiredRuntimeFiles(runtimeRoot))
        {
            return false;
        }

        var manifestPath = Path.Combine(runtimeRoot, RuntimeManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return true;
        }

        try
        {
            using var stream = File.OpenRead(manifestPath);
            return TryReadManifestFromStream(stream, out var diskManifest)
                && VerifyManagedFilesIntegrity(runtimeRoot, diskManifest);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasRequiredRuntimeFiles(string runtimeRoot) =>
        RequiredRuntimeRelativeFiles.All(relativePath =>
            File.Exists(Path.Combine(runtimeRoot, relativePath.Replace('/', Path.DirectorySeparatorChar))));

    internal static bool TryNormalizeSafeRelativePath(
        string? rawPath,
        bool allowTrailingDirectorySeparator,
        out string normalizedRelativePath)
    {
        normalizedRelativePath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.IndexOf('\0') >= 0)
        {
            return false;
        }

        if (rawPath.StartsWith('/') ||
            rawPath.StartsWith('\\') ||
            rawPath.Contains(':') ||
            Path.IsPathRooted(rawPath) ||
            Path.IsPathFullyQualified(rawPath))
        {
            return false;
        }

        var endsWithSeparator = rawPath.EndsWith('/') || rawPath.EndsWith('\\');
        if (endsWithSeparator && !allowTrailingDirectorySeparator)
        {
            return false;
        }

        var trimmed = rawPath.TrimEnd('/', '\\');
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        var segments = trimmed.Split(['/', '\\']);
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) ||
                string.Equals(segment, ".", StringComparison.Ordinal) ||
                string.Equals(segment, "..", StringComparison.Ordinal))
            {
                return false;
            }
        }

        normalizedRelativePath = string.Join('/', segments);
        return true;
    }

    internal static string ResolveSafeExtractionPath(
        string rootDirectory,
        string entryPath,
        bool allowDirectoryTrailingSeparator = false)
    {
        if (!TryNormalizeSafeRelativePath(entryPath, allowDirectoryTrailingSeparator, out var normalizedRelative))
        {
            throw new InvalidDataException($"Обнаружен небезопасный путь записи в архиве runtime: '{entryPath}'.");
        }

        var fullRoot = Path.GetFullPath(rootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = fullRoot + Path.DirectorySeparatorChar;
        var relativeOsPath = normalizedRelative.Replace('/', Path.DirectorySeparatorChar);
        var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, relativeOsPath));

        if (!fullTarget.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Путь записи архива выходит за пределы каталога runtime: '{entryPath}'.");
        }

        return fullTarget;
    }

    private static bool IsUnixSymlinkEntry(ZipArchiveEntry entry)
    {
        var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        return unixMode == 0xA000;
    }

    private static bool IsManagedRuntimeRelativePath(string normalizedRelativePath) =>
        ManagedRuntimeRelativePrefixes.Any(prefix =>
            normalizedRelativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static bool IsValidSha256Hex(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length == 64
        && value.All(char.IsAsciiHexDigit);

    private static string ComputeStreamSha256Hex(Stream stream) =>
        Convert.ToHexString(SHA256.HashData(stream));

    private static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return ComputeStreamSha256Hex(stream);
    }

    private static Dictionary<string, string> LoadExpectedManagedFileHashes(Func<Stream> openRuntimeStream)
    {
        using var runtimeStream = openRuntimeStream();
        using var archive = new ZipArchive(runtimeStream, ZipArchiveMode.Read, leaveOpen: true);

        ZipArchiveEntry? manifestEntry = null;
        var managedEntries = new List<(string RelativePath, ZipArchiveEntry Entry)>();

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName))
            {
                continue;
            }

            if (IsUnixSymlinkEntry(entry))
            {
                throw new InvalidDataException($"Архив runtime содержит запрещённую символическую ссылку: '{entry.FullName}'.");
            }

            var isDirectoryEntry = entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                                   entry.FullName.EndsWith("\\", StringComparison.Ordinal);
            if (!TryNormalizeSafeRelativePath(entry.FullName, isDirectoryEntry, out var normalized))
            {
                throw new InvalidDataException($"Обнаружен небезопасный путь записи в архиве runtime: '{entry.FullName}'.");
            }

            if (isDirectoryEntry)
            {
                continue;
            }

            if (string.Equals(normalized, RuntimeManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                manifestEntry = entry;
                continue;
            }

            if (IsManagedRuntimeRelativePath(normalized))
            {
                managedEntries.Add((normalized, entry));
            }
        }

        if (manifestEntry is not null)
        {
            using var manifestStream = manifestEntry.Open();
            if (TryReadManifestFromStream(manifestStream, out var manifestHashes) &&
                manifestHashes.Count == managedEntries.Count)
            {
                return manifestHashes;
            }
        }

        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (relativePath, entry) in managedEntries)
        {
            using var entryStream = entry.Open();
            hashes[relativePath] = ComputeStreamSha256Hex(entryStream);
        }

        return hashes;
    }

    private static bool TryReadManifestFromStream(Stream stream, out Dictionary<string, string> hashes)
    {
        hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var manifest = JsonSerializer.Deserialize<RuntimeIntegrityManifest>(stream, RuntimeManifestJsonOptions);
            if (manifest is null || manifest.Version != RuntimeManifestVersion || manifest.Files is not { Count: > 0 })
            {
                return false;
            }

            var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in manifest.Files)
            {
                if (!TryNormalizeSafeRelativePath(key, allowTrailingDirectorySeparator: false, out var normalized) ||
                    !IsManagedRuntimeRelativePath(normalized) ||
                    !IsValidSha256Hex(value))
                {
                    return false;
                }

                parsed[normalized] = value.ToUpperInvariant();
            }

            if (!RequiredRuntimeRelativeFiles.All(parsed.ContainsKey))
            {
                return false;
            }

            hashes = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool VerifyManagedFilesIntegrity(
        string runtimeRoot,
        IReadOnlyDictionary<string, string> expectedHashes)
    {
        if (expectedHashes.Count == 0)
        {
            return false;
        }

        foreach (var (relativePath, expectedHash) in expectedHashes)
        {
            string fullPath;
            try
            {
                fullPath = ResolveSafeExtractionPath(runtimeRoot, relativePath, allowDirectoryTrailingSeparator: false);
            }
            catch (InvalidDataException)
            {
                return false;
            }

            if (!File.Exists(fullPath))
            {
                return false;
            }

            try
            {
                var actualHash = ComputeFileSha256Hex(fullPath);
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        return true;
    }

    internal static void RecoverInterruptedUpdateIfNeeded(string runtimeRoot)
    {
        if (!Directory.Exists(runtimeRoot))
        {
            return;
        }

        string[] backupDirectories;
        try
        {
            backupDirectories = Directory
                .GetDirectories(runtimeRoot, $"{RuntimeBackupPrefix}*", SearchOption.TopDirectoryOnly)
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .ToArray();
        }
        catch
        {
            return;
        }

        foreach (var backupDir in backupDirectories)
        {
            foreach (var relativePath in ManagedRuntimeRelativeDirectories)
            {
                var livePath = Path.Combine(runtimeRoot, relativePath);
                var backupTarget = Path.Combine(backupDir, relativePath);
                if (Directory.Exists(livePath) || !Directory.Exists(backupTarget))
                {
                    continue;
                }

                try
                {
                    var liveParent = Path.GetDirectoryName(livePath);
                    if (!string.IsNullOrWhiteSpace(liveParent))
                    {
                        Directory.CreateDirectory(liveParent);
                    }

                    Directory.Move(backupTarget, livePath);
                }
                catch
                {
                    // Best-effort per directory so other backed-up directories can still be restored.
                }
            }
        }

        try
        {
            foreach (var stageDir in Directory.GetDirectories(runtimeRoot, $"{RuntimeStagePrefix}*", SearchOption.TopDirectoryOnly))
            {
                TryRemoveDirectory(stageDir);
            }

            foreach (var backupDir in backupDirectories)
            {
                TryRemoveDirectory(backupDir);
            }
        }
        catch
        {
            // Best-effort cleanup of stale staging and backup directories.
        }
    }

    internal static void ExtractRuntimeArchive(Stream runtimeStream, string runtimeRoot)
    {
        Directory.CreateDirectory(runtimeRoot);

        var stagingRoot = Path.Combine(runtimeRoot, $"{RuntimeStagePrefix}{Guid.NewGuid():N}");
        var backupRoot = Path.Combine(runtimeRoot, $"{RuntimeBackupPrefix}{Guid.NewGuid():N}");
        var movedToBackup = new List<(string LivePath, string BackupPath)>();
        var movedToLive = new List<string>();
        var swapCommitted = false;
        var rollbackComplete = true;

        try
        {
            Directory.CreateDirectory(stagingRoot);

            using (var archive = new ZipArchive(runtimeStream, ZipArchiveMode.Read, leaveOpen: true))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.FullName))
                    {
                        continue;
                    }

                    if (IsUnixSymlinkEntry(entry))
                    {
                        throw new InvalidDataException($"Архив runtime содержит запрещённую символическую ссылку: '{entry.FullName}'.");
                    }

                    var isDirectoryEntry = entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                                           entry.FullName.EndsWith("\\", StringComparison.Ordinal);
                    var destinationPath = ResolveSafeExtractionPath(
                        stagingRoot,
                        entry.FullName,
                        allowDirectoryTrailingSeparator: isDirectoryEntry);
                    if (isDirectoryEntry)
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

            if (!HasRequiredRuntimeFiles(stagingRoot))
            {
                throw new InvalidDataException("Встроенный runtime-архив не содержит все обязательные файлы.");
            }

            var directoriesToSwap = ManagedRuntimeRelativeDirectories
                .Where(rel => Directory.Exists(Path.Combine(stagingRoot, rel)))
                .ToList();

            Directory.CreateDirectory(backupRoot);

            foreach (var relativePath in directoriesToSwap)
            {
                var livePath = Path.Combine(runtimeRoot, relativePath);
                if (!Directory.Exists(livePath))
                {
                    continue;
                }

                var backupPath = Path.Combine(backupRoot, relativePath);
                var backupParent = Path.GetDirectoryName(backupPath);
                if (!string.IsNullOrWhiteSpace(backupParent))
                {
                    Directory.CreateDirectory(backupParent);
                }

                Directory.Move(livePath, backupPath);
                movedToBackup.Add((livePath, backupPath));
            }

            foreach (var relativePath in directoriesToSwap)
            {
                var stagedPath = Path.Combine(stagingRoot, relativePath);
                var livePath = Path.Combine(runtimeRoot, relativePath);
                var liveParent = Path.GetDirectoryName(livePath);
                if (!string.IsNullOrWhiteSpace(liveParent))
                {
                    Directory.CreateDirectory(liveParent);
                }

                Directory.Move(stagedPath, livePath);
                movedToLive.Add(livePath);
            }

            foreach (var directory in Directory.EnumerateDirectories(stagingRoot, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(stagingRoot, directory);
                var destinationDirectory = ResolveSafeExtractionPath(
                    runtimeRoot,
                    relativePath,
                    allowDirectoryTrailingSeparator: false);
                Directory.CreateDirectory(destinationDirectory);
            }

            foreach (var sourceFile in Directory.EnumerateFiles(stagingRoot, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(stagingRoot, sourceFile);
                if (!TryNormalizeSafeRelativePath(relativePath, allowTrailingDirectorySeparator: false, out var normalized))
                {
                    throw new InvalidDataException($"Обнаружен небезопасный относительный путь при развёртывании runtime: '{relativePath}'.");
                }

                if (string.Equals(normalized, RuntimeManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, RuntimeStampFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var destinationPath = ResolveSafeExtractionPath(
                    runtimeRoot,
                    relativePath,
                    allowDirectoryTrailingSeparator: false);
                if (File.Exists(destinationPath))
                {
                    continue;
                }

                var destinationDirectory = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrWhiteSpace(destinationDirectory))
                {
                    Directory.CreateDirectory(destinationDirectory);
                }

                File.Copy(sourceFile, destinationPath, overwrite: false);
            }

            swapCommitted = true;
        }
        catch
        {
            for (var i = movedToLive.Count - 1; i >= 0; i--)
            {
                TryRemoveDirectory(movedToLive[i]);
            }

            for (var i = movedToBackup.Count - 1; i >= 0; i--)
            {
                var (livePath, backupPath) = movedToBackup[i];
                try
                {
                    if (Directory.Exists(backupPath))
                    {
                        if (!Directory.Exists(livePath))
                        {
                            var liveParent = Path.GetDirectoryName(livePath);
                            if (!string.IsNullOrWhiteSpace(liveParent))
                            {
                                Directory.CreateDirectory(liveParent);
                            }

                            Directory.Move(backupPath, livePath);
                        }
                        else
                        {
                            rollbackComplete = false;
                        }
                    }
                }
                catch
                {
                    rollbackComplete = false;
                }
            }

            throw;
        }
        finally
        {
            TryRemoveDirectory(stagingRoot);
            if (swapCommitted || rollbackComplete)
            {
                TryRemoveDirectory(backupRoot);
            }
        }
    }

    private static void WriteManifestAtomically(
        string runtimeRoot,
        IReadOnlyDictionary<string, string> expectedHashes)
    {
        var manifestPath = Path.Combine(runtimeRoot, RuntimeManifestFileName);
        var tempManifestPath = $"{manifestPath}.{Guid.NewGuid():N}.tmp";

        var sortedFiles = expectedHashes
            .OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);

        var json = JsonSerializer.Serialize(
            new RuntimeIntegrityManifest(RuntimeManifestVersion, sortedFiles),
            RuntimeManifestJsonOptions);

        try
        {
            File.WriteAllText(tempManifestPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempManifestPath, manifestPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempManifestPath))
                {
                    File.Delete(tempManifestPath);
                }
            }
            catch
            {
                // Best-effort temp manifest cleanup.
            }

            throw;
        }
    }

    private static void WriteStampAtomically(string runtimeRoot, string currentStamp)
    {
        var stampPath = GetStampPath(runtimeRoot);
        var tempStampPath = $"{stampPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempStampPath, currentStamp);
            File.Move(tempStampPath, stampPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempStampPath))
                {
                    File.Delete(tempStampPath);
                }
            }
            catch
            {
                // Best-effort temp stamp cleanup.
            }

            throw;
        }
    }

    private static void TryRemoveDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup must not mask primary errors or fail committed updates.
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
            AtomicFileWriter.WriteAllTextAtomically(
                settingsPath,
                ScrcpyWorkspaceService.DefaultSettingsTemplateContent,
                new UTF8Encoding(true));
        }

        var mirrlySettingsPath = Path.Combine(runtimeRoot, "_support", "config", "mirrly-settings.ini");
        if (!File.Exists(mirrlySettingsPath))
        {
            AtomicFileWriter.WriteAllTextAtomically(
                mirrlySettingsPath,
                ScrcpyWorkspaceService.DefaultMirrlySettingsTemplateContent,
                new UTF8Encoding(true));
        }

        var stateMarkerPath = Path.Combine(runtimeRoot, "_support", "wifi-debug", "state", ".gitkeep");
        if (!File.Exists(stateMarkerPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateMarkerPath)!);
            File.WriteAllText(stateMarkerPath, Environment.NewLine, Encoding.UTF8);
        }
    }

    private sealed record RuntimeIntegrityManifest(int Version, Dictionary<string, string>? Files);
}
