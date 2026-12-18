using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Mirrly.Setup;

internal static class InstallPathSafety
{
    public const string InstallManifestFileName = ".mirrly-install-manifest.txt";

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    private static readonly Guid[] ProtectedKnownFolderIds =
    {
        new("374DE290-123F-4565-9164-39C4925E467B"), // Downloads
        new("3D644C9B-1FB8-4F30-9B45-F670235F79C0"), // PublicDownloads
        new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), // Desktop
        new("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25"), // PublicDesktop
        new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), // Documents
        new("ED4824AF-DCE4-45A8-81E2-FC7965083634"), // PublicDocuments
        new("33E28130-4E1E-4676-835A-98395C3BC3BB"), // Pictures
        new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), // Videos
        new("4BD8D571-6D19-48D3-BE97-422220080E43"), // Music
        new("5E6C858F-0E22-4760-9AFE-EA3317B67173"), // Profile
        new("DFDF76A2-C82A-4D63-906A-5644AC457385"), // Public
        new("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6"), // OneDrive
    };

    public static string NormalizeDirectoryPath(string rawPath)
    {
        string full = Path.GetFullPath(rawPath.Trim());
        string root = Path.GetPathRoot(full) ?? "";
        if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return full.TrimEnd('\\', '/');
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return false;
            }

            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static string? TryGetKnownFolderPath(Guid folderId)
    {
        IntPtr pszPath = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(folderId, 0, IntPtr.Zero, out pszPath) == 0 && pszPath != IntPtr.Zero)
            {
                return Marshal.PtrToStringUni(pszPath);
            }
        }
        catch { }
        finally
        {
            if (pszPath != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pszPath);
            }
        }

        return null;
    }

    public static HashSet<string> GetProtectedExactAndAncestorDirectories()
    {
        var list = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddIfValid(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            try
            {
                string norm = NormalizeDirectoryPath(candidate!);
                list.Add(norm);
            }
            catch { }
        }

        foreach (Guid id in ProtectedKnownFolderIds)
        {
            AddIfValid(TryGetKnownFolderPath(id));
        }

        foreach (var sf in new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.CommonDocuments,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.MyMusic
        })
        {
            AddIfValid(Environment.GetFolderPath(sf));
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            AddIfValid(Path.Combine(userProfile, "Downloads"));
            AddIfValid(Path.Combine(userProfile, "Desktop"));
            AddIfValid(Path.Combine(userProfile, "Documents"));
            AddIfValid(Path.Combine(userProfile, "OneDrive"));
        }

        foreach (string envVar in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer", "PUBLIC" })
        {
            AddIfValid(Environment.GetEnvironmentVariable(envVar));
        }

        AddIfValid(Path.GetTempPath());
        return list;
    }

    public static (bool IsValid, string? ErrorMessage) ValidateDirectoryTarget(string rawPath, bool ru)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return (false, ru ? "Укажите каталог установки." : "Please specify an installation folder.");
        }

        string trimmed = rawPath.Trim();
        if (!Path.IsPathRooted(trimmed) || trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return (false, ru ? "Укажите локальный абсолютный путь на диске." : "Please specify a local absolute drive path.");
        }

        string full;
        try
        {
            full = NormalizeDirectoryPath(trimmed);
        }
        catch (Exception ex)
        {
            return (false, ru ? $"Некорректный путь: {ex.Message}" : $"Invalid path: {ex.Message}");
        }

        string root = (Path.GetPathRoot(full) ?? "").TrimEnd('\\', '/');
        string fullNoSlash = full.TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(root) || string.Equals(fullNoSlash, root, StringComparison.OrdinalIgnoreCase))
        {
            return (false, ru ? "Нельзя использовать корень диска. Выберите подпапку." : "Cannot use drive root directly. Choose a subfolder.");
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\', '/');
        if (!string.IsNullOrEmpty(winDir) &&
            (fullNoSlash.Equals(winDir, StringComparison.OrdinalIgnoreCase) ||
             fullNoSlash.StartsWith(winDir + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            return (false, ru ? "Нельзя использовать системную папку Windows." : "Cannot use the Windows folder.");
        }

        foreach (string protectedDir in GetProtectedExactAndAncestorDirectories())
        {
            string prot = protectedDir.TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(prot))
            {
                continue;
            }

            if (fullNoSlash.Equals(prot, StringComparison.OrdinalIgnoreCase) ||
                prot.StartsWith(fullNoSlash + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return (false,
                    ru ? "Нельзя использовать Загрузки, Рабочий стол, Документы, профиль или системную папку напрямую — выберите отдельную подпапку."
                       : "Cannot use Downloads, Desktop, Documents, Profile, or a system folder directly — choose a dedicated subfolder.");
            }
        }

        if (IsReparsePoint(fullNoSlash))
        {
            return (false,
                ru ? "Выбранный каталог является символической ссылкой или точкой соединения."
                   : "The selected directory is a symbolic link or junction point.");
        }

        return (true, null);
    }

    public static bool TryNormalizeRelativeManifestEntry(string? raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string candidate = raw!.Trim().Replace('/', '\\');
        if (string.IsNullOrEmpty(candidate) || Path.IsPathRooted(candidate))
        {
            return false;
        }

        string[] parts = candidate.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p == "." || p == ".."))
        {
            return false;
        }

        normalized = string.Join("\\", parts);
        return true;
    }

    public static void WriteInstallManifest(string targetDir, IEnumerable<string> relativePaths)
    {
        var normalized = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in relativePaths)
        {
            if (TryNormalizeRelativeManifestEntry(raw, out string clean))
            {
                normalized.Add(clean);
            }
        }

        string manifestPath = Path.Combine(targetDir, InstallManifestFileName);
        File.WriteAllLines(manifestPath, normalized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static HashSet<string> CollectOwnedRelativeFiles(
        string installDir,
        IEnumerable<string> defaultFiles,
        Stream? embeddedPayloadZipStream)
    {
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string def in defaultFiles)
        {
            if (TryNormalizeRelativeManifestEntry(def, out string clean))
            {
                owned.Add(clean);
            }
        }

        owned.Add(InstallManifestFileName);

        string manifestPath = Path.Combine(installDir, InstallManifestFileName);
        if (File.Exists(manifestPath) && !IsReparsePoint(manifestPath))
        {
            try
            {
                foreach (string line in File.ReadAllLines(manifestPath, Encoding.UTF8))
                {
                    if (TryNormalizeRelativeManifestEntry(line, out string clean))
                    {
                        owned.Add(clean);
                    }
                }
            }
            catch { }
        }

        if (embeddedPayloadZipStream != null)
        {
            try
            {
                using var archive = new ZipArchive(embeddedPayloadZipStream, ZipArchiveMode.Read, leaveOpen: true);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue;
                    }

                    if (TryNormalizeRelativeManifestEntry(entry.FullName, out string clean))
                    {
                        owned.Add(clean);
                    }
                }
            }
            catch { }
        }

        return owned;
    }

    public static void RemoveOwnedFilesAndPruneEmptySubdirs(
        string installDir,
        IEnumerable<string> ownedRelativeFiles,
        string? runningExePath)
    {
        var check = ValidateDirectoryTarget(installDir, ru: false);
        if (!check.IsValid || !Directory.Exists(installDir) || IsReparsePoint(installDir))
        {
            return;
        }

        string normalizedDir = NormalizeDirectoryPath(installDir);
        string normalizedRoot = normalizedDir.EndsWith("\\", StringComparison.Ordinal)
            ? normalizedDir
            : normalizedDir + "\\";

        var candidateSubDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rel in ownedRelativeFiles)
        {
            if (!TryNormalizeRelativeManifestEntry(rel, out string cleanRel))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(Path.Combine(normalizedDir, cleanRel));
            }
            catch
            {
                continue;
            }

            if (!fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? parent = Path.GetDirectoryName(fullPath);
            while (!string.IsNullOrEmpty(parent) &&
                   parent!.Length > normalizedDir.Length &&
                   parent.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                candidateSubDirs.Add(parent);
                parent = Path.GetDirectoryName(parent);
            }

            if (!string.IsNullOrEmpty(runningExePath) &&
                string.Equals(fullPath, runningExePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                if (File.Exists(fullPath) && !IsReparsePoint(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            catch { }
        }

        foreach (string subDir in candidateSubDirs.OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(subDir) && !IsReparsePoint(subDir))
                {
                    Directory.Delete(subDir, recursive: false);
                }
            }
            catch { }
        }
    }
}
