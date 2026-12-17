using System.IO.Compression;
using System.Text;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class RuntimeBootstrapServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public RuntimeBootstrapServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-tests-runtime-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void EnsureRuntimePrepared_ExtractsValidArchiveAndVerifiesIntegrity()
    {
        var runtimeRoot = Path.Combine(_tempRoot, "MirrlyRuntime");
        var zipBytes = BuildZipArchive(archive =>
        {
            archive.CreateEntry("_bin/");
            archive.CreateEntry("_bin\\scrcpy\\");
            AddTextEntry(archive, "_bin/scrcpy/adb.exe", "adb-binary");
            AddTextEntry(archive, "_bin/scrcpy/scrcpy-server", "server-binary");
            AddTextEntry(archive, "_native/scrcpy-engine/Mirrly.Native.dll", "native-dll");
            AddTextEntry(archive, "_support/tools/run-visual-audio-matrix.ps1", "# tool");
            AddTextEntry(archive, "_support/config/custom.ini", "key=value");
        });

        RuntimeBootstrapService.EnsureRuntimePrepared(
            runtimeRoot,
            "mirrly-runtime:TEST-STAMP",
            () => new MemoryStream(zipBytes, writable: false));

        Assert.True(File.Exists(Path.Combine(runtimeRoot, "_bin", "scrcpy", "adb.exe")));
        Assert.True(File.Exists(Path.Combine(runtimeRoot, "_native", "scrcpy-engine", "Mirrly.Native.dll")));
        Assert.True(File.Exists(Path.Combine(runtimeRoot, "_support", "tools", "run-visual-audio-matrix.ps1")));
        Assert.True(File.Exists(Path.Combine(runtimeRoot, "_support", "config", "custom.ini")));
        Assert.True(File.Exists(Path.Combine(runtimeRoot, ".runtime-manifest.json")));
        Assert.True(File.Exists(Path.Combine(runtimeRoot, ".runtime-stamp")));
        Assert.True(RuntimeBootstrapService.IsRuntimeReadyWithoutStamp(runtimeRoot));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("../../outside.txt")]
    [InlineData("_bin/../../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("\\outside.txt")]
    [InlineData("C:\\Temp\\outside.txt")]
    [InlineData("C:relative.txt")]
    [InlineData("\\\\server\\share\\outside.txt")]
    [InlineData("_bin/scrcpy/adb.exe:ads")]
    [InlineData("../escape-dir/")]
    [InlineData("./_bin/scrcpy/adb.exe")]
    public void ExtractRuntimeArchive_RejectsTraversalAndUnsafeEntries(string maliciousEntryName)
    {
        var sandboxRoot = Path.Combine(_tempRoot, $"case-{Guid.NewGuid():N}");
        var runtimeRoot = Path.Combine(sandboxRoot, "nested", "MirrlyRuntime");
        var zipBytes = BuildZipArchive(archive =>
        {
            AddRequiredValidEntries(archive);
            if (maliciousEntryName.EndsWith("/", StringComparison.Ordinal) ||
                maliciousEntryName.EndsWith("\\", StringComparison.Ordinal))
            {
                archive.CreateEntry(maliciousEntryName);
            }
            else
            {
                AddTextEntry(archive, maliciousEntryName, "pwned");
            }
        });

        using var stream = new MemoryStream(zipBytes, writable: false);
        Assert.Throws<InvalidDataException>(() => RuntimeBootstrapService.ExtractRuntimeArchive(stream, runtimeRoot));

        Assert.False(File.Exists(Path.Combine(sandboxRoot, "outside.txt")));
        Assert.False(File.Exists(Path.Combine(sandboxRoot, "nested", "outside.txt")));
        Assert.False(Directory.Exists(Path.Combine(sandboxRoot, "nested", "escape-dir")));
        Assert.Empty(Directory.GetDirectories(runtimeRoot, ".runtime-stage-*"));
    }

    [Fact]
    public void EnsureRuntimePrepared_RejectsMaliciousArchiveBeforeExtraction()
    {
        var sandboxRoot = Path.Combine(_tempRoot, $"prepare-{Guid.NewGuid():N}");
        var runtimeRoot = Path.Combine(sandboxRoot, "MirrlyRuntime");
        var zipBytes = BuildZipArchive(archive =>
        {
            AddRequiredValidEntries(archive);
            AddTextEntry(archive, "_bin/../../outside.txt", "escaped");
        });

        Assert.Throws<InvalidDataException>(() =>
            RuntimeBootstrapService.EnsureRuntimePrepared(
                runtimeRoot,
                "mirrly-runtime:EVIL",
                () => new MemoryStream(zipBytes, writable: false)));

        Assert.False(File.Exists(Path.Combine(sandboxRoot, "outside.txt")));
        Assert.False(File.Exists(Path.Combine(runtimeRoot, "_bin", "scrcpy", "adb.exe")));
        Assert.False(File.Exists(Path.Combine(runtimeRoot, ".runtime-stamp")));
    }

    [Fact]
    public void ExtractRuntimeArchive_RejectsUnixSymlinkEntry()
    {
        var runtimeRoot = Path.Combine(_tempRoot, "symlink-runtime");
        var zipBytes = BuildZipArchive(archive =>
        {
            AddRequiredValidEntries(archive);
            var linkEntry = archive.CreateEntry("_bin/scrcpy/evil-link");
            linkEntry.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var writer = new StreamWriter(linkEntry.Open(), Encoding.UTF8);
            writer.Write("../../../etc/passwd");
        });

        using var stream = new MemoryStream(zipBytes, writable: false);
        Assert.Throws<InvalidDataException>(() => RuntimeBootstrapService.ExtractRuntimeArchive(stream, runtimeRoot));
        Assert.False(File.Exists(Path.Combine(runtimeRoot, "_bin", "scrcpy", "evil-link")));
    }

    [Fact]
    public void ResolveSafeExtractionPath_RejectsSiblingPrefixBypass()
    {
        var runtimeRoot = Path.Combine(_tempRoot, "runtime");
        Assert.Throws<InvalidDataException>(() =>
            RuntimeBootstrapService.ResolveSafeExtractionPath(runtimeRoot, "../runtime-sibling/evil.txt"));
    }

    [Fact]
    public void IsRuntimeReadyWithoutStamp_RejectsManifestWithTraversalPath()
    {
        var runtimeRoot = Path.Combine(_tempRoot, "manifest-runtime");
        Directory.CreateDirectory(Path.Combine(runtimeRoot, "_bin", "scrcpy"));
        Directory.CreateDirectory(Path.Combine(runtimeRoot, "_native", "scrcpy-engine"));

        File.WriteAllText(Path.Combine(runtimeRoot, "_bin", "scrcpy", "adb.exe"), "adb");
        File.WriteAllText(Path.Combine(runtimeRoot, "_bin", "scrcpy", "scrcpy-server"), "server");
        File.WriteAllText(Path.Combine(runtimeRoot, "_native", "scrcpy-engine", "Mirrly.Native.dll"), "dll");

        var dummySha = new string('a', 64);
        var manifestJson = $$"""
        {
          "version": 1,
          "files": {
            "_bin/scrcpy/adb.exe": "{{dummySha}}",
            "_bin/scrcpy/scrcpy-server": "{{dummySha}}",
            "_native/scrcpy-engine/Mirrly.Native.dll": "{{dummySha}}",
            "_bin/../../outside.txt": "{{dummySha}}"
          }
        }
        """;
        File.WriteAllText(Path.Combine(runtimeRoot, ".runtime-manifest.json"), manifestJson);

        Assert.False(RuntimeBootstrapService.IsRuntimeReadyWithoutStamp(runtimeRoot));
    }

    [Fact]
    public void ResolveRuntimeRootPath_UsesPortableFolderWhenWritableAndFallsBackToLocalAppDataWhenReadOnly()
    {
        var appDir = @"C:\Program Files\Mirrly";
        var localAppData = @"C:\Users\TestUser\AppData\Local";

        var writablePath = RuntimeBootstrapService.ResolveRuntimeRootPath(appDir, localAppData, _ => true);
        Assert.Equal(Path.Combine(appDir, RuntimeBootstrapService.RuntimeDirectoryName), writablePath);

        var fallbackPath = RuntimeBootstrapService.ResolveRuntimeRootPath(appDir, localAppData, _ => false);
        Assert.Equal(Path.Combine(localAppData, "Mirrly", RuntimeBootstrapService.RuntimeDirectoryName), fallbackPath);
    }

    private static void AddRequiredValidEntries(ZipArchive archive)
    {
        AddTextEntry(archive, "_bin/scrcpy/adb.exe", "adb");
        AddTextEntry(archive, "_bin/scrcpy/scrcpy-server", "server");
        AddTextEntry(archive, "_native/scrcpy-engine/Mirrly.Native.dll", "dll");
    }

    private static byte[] BuildZipArchive(Action<ZipArchive> populate)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            populate(archive);
        }

        return memory.ToArray();
    }

    private static void AddTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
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
        catch
        {
            // Best-effort cleanup of temp test directory.
        }
    }
}
