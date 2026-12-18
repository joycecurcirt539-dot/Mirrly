using System.IO.Compression;
using Mirrly.Setup;
using Xunit;

namespace Mirrly.Tests;

public sealed class InstallPathSafetyTests : IDisposable
{
    private readonly string _tempRoot;

    public InstallPathSafetyTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-setup-safety-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ValidateDirectoryTarget_RejectsProtectedAndAncestorDirectories()
    {
        Assert.False(InstallPathSafety.ValidateDirectoryTarget(@"C:\", ru: false).IsValid);
        Assert.False(InstallPathSafety.ValidateDirectoryTarget(@"C:\Windows", ru: false).IsValid);
        Assert.False(InstallPathSafety.ValidateDirectoryTarget(@"C:\Windows\System32", ru: false).IsValid);
        Assert.False(InstallPathSafety.ValidateDirectoryTarget(@"C:\Users", ru: false).IsValid);

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            Assert.False(InstallPathSafety.ValidateDirectoryTarget(userProfile, ru: false).IsValid);
            string downloads = Path.Combine(userProfile, "Downloads");
            Assert.False(InstallPathSafety.ValidateDirectoryTarget(downloads, ru: false).IsValid);
            Assert.True(InstallPathSafety.ValidateDirectoryTarget(Path.Combine(downloads, "Mirrly"), ru: false).IsValid);
        }

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            Assert.False(InstallPathSafety.ValidateDirectoryTarget(programFiles, ru: false).IsValid);
            Assert.True(InstallPathSafety.ValidateDirectoryTarget(Path.Combine(programFiles, "Mirrly"), ru: false).IsValid);
        }
    }

    [Fact]
    public void RemoveOwnedFilesAndPruneEmptySubdirs_PreservesUnrelatedUserFilesAndDirs()
    {
        string installDir = Path.Combine(_tempRoot, "Mirrly");
        string appSubDir = Path.Combine(installDir, "Assets");
        string userSubDir = Path.Combine(installDir, "PersonalPhotos");
        Directory.CreateDirectory(appSubDir);
        Directory.CreateDirectory(userSubDir);

        string appFile = Path.Combine(installDir, "Mirrly.exe");
        string assetFile = Path.Combine(appSubDir, "AppIcon.ico");
        string userRootFile = Path.Combine(installDir, "important.zip");
        string userNestedFile = Path.Combine(userSubDir, "vacation.jpg");

        File.WriteAllText(appFile, "exe");
        File.WriteAllText(assetFile, "ico");
        File.WriteAllText(userRootFile, "user");
        File.WriteAllText(userNestedFile, "photo");

        InstallPathSafety.WriteInstallManifest(installDir, new[]
        {
            "Mirrly.exe",
            "Assets\\AppIcon.ico",
            "..\\escape.txt",
            "\\abs.txt",
            InstallPathSafety.InstallManifestFileName
        });

        var owned = InstallPathSafety.CollectOwnedRelativeFiles(
            installDir,
            new[] { "Mirrly.exe", "Uninstall.exe" },
            embeddedPayloadZipStream: null);

        Assert.DoesNotContain("important.zip", owned);
        Assert.DoesNotContain("..\\escape.txt", owned);
        Assert.DoesNotContain("\\abs.txt", owned);
        Assert.DoesNotContain("abs.txt", owned);

        InstallPathSafety.RemoveOwnedFilesAndPruneEmptySubdirs(installDir, owned, runningExePath: null);

        Assert.False(File.Exists(appFile));
        Assert.False(File.Exists(assetFile));
        Assert.False(File.Exists(Path.Combine(installDir, InstallPathSafety.InstallManifestFileName)));
        Assert.False(Directory.Exists(appSubDir));
        Assert.True(File.Exists(userRootFile));
        Assert.True(File.Exists(userNestedFile));
        Assert.True(Directory.Exists(userSubDir));
    }

    [Fact]
    public void CollectOwnedRelativeFiles_ReadsLegacyEmbeddedPayloadWithoutManifest()
    {
        string installDir = Path.Combine(_tempRoot, "LegacyMirrly");
        Directory.CreateDirectory(installDir);

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("Pages/MainPage.xbf");
            using var s = entry.Open();
            s.Write(new byte[] { 1, 2, 3 }, 0, 3);
        }
        ms.Position = 0;

        var owned = InstallPathSafety.CollectOwnedRelativeFiles(
            installDir,
            new[] { "Mirrly.exe", "Uninstall.exe" },
            ms);

        Assert.Contains("Pages\\MainPage.xbf", owned);
        Assert.Contains("Mirrly.exe", owned);
        Assert.Contains("Uninstall.exe", owned);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch { }
    }
}
