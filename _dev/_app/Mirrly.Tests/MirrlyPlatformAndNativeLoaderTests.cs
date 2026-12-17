using System.Runtime.InteropServices;
using Mirrly.Models;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class MirrlyPlatformAndNativeLoaderTests : IDisposable
{
    private readonly string _tempRoot;

    public MirrlyPlatformAndNativeLoaderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-tests-platform-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_bin", "scrcpy"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_support", "config"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_support", "logs"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_native"));
        File.WriteAllText(Path.Combine(_tempRoot, "_bin", "scrcpy", "adb.exe"), string.Empty);
        File.WriteAllText(Path.Combine(_tempRoot, "_bin", "scrcpy", "scrcpy-server"), string.Empty);
    }

    [Fact]
    public void CreateDefaultIgnoresDisableNativeWhenScrcpyExeIsMissing()
    {
        var ctx = WorkspaceContext.ForRoot(_tempRoot);
        var errorLog = new ErrorLogService(Path.Combine(_tempRoot, "_support", "logs"));
        var encoderObs = new EncoderObservationLogService();
        var wsService = new ScrcpyWorkspaceService(ctx, new ProcessRunner(), errorLog);

        var platform = MirrlyPlatform.CreateDefault(
            ctx,
            wsService,
            errorLog,
            encoderObs,
            name => name == MirrlyPlatform.DisableNativeEnvironmentVariable ? "1" : null);

        Assert.NotEqual(MirrlySessionBackendKind.LegacyExternalProcess, platform.SessionBackend.Kind);
        Assert.True(
            platform.SessionBackend.Kind is MirrlySessionBackendKind.NativeHeadlessEngine or MirrlySessionBackendKind.Unavailable,
            $"Unexpected backend kind: {platform.SessionBackend.Kind}");
        Assert.False(platform.SessionBackend.HasCompatibilityFallback);
        Assert.Contains("MIRRLY_DISABLE_NATIVE=1 проигнорирована", platform.SessionBackend.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateDefaultHonorsDisableNativeWhenScrcpyExeExists()
    {
        var ctx = WorkspaceContext.ForRoot(_tempRoot);
        File.WriteAllText(ctx.ScrcpyPath, string.Empty);

        var errorLog = new ErrorLogService(Path.Combine(_tempRoot, "_support", "logs"));
        var encoderObs = new EncoderObservationLogService();
        var wsService = new ScrcpyWorkspaceService(ctx, new ProcessRunner(), errorLog);

        var platform = MirrlyPlatform.CreateDefault(
            ctx,
            wsService,
            errorLog,
            encoderObs,
            name => name == MirrlyPlatform.DisableNativeEnvironmentVariable ? " 1 " : null);

        Assert.Equal(MirrlySessionBackendKind.LegacyExternalProcess, platform.SessionBackend.Kind);
        Assert.True(platform.SessionBackend.IsAvailable);
        Assert.True(platform.SessionBackend.HasCompatibilityFallback);
        Assert.False(platform.SessionBackend.IsNativeBinaryLoaded);
        Assert.Contains("отключен через MIRRLY_DISABLE_NATIVE=1", platform.SessionBackend.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void TryLoadCoreSkipsLoadFailureAndAbiMismatchAndDeduplicatesPaths()
    {
        var k32 = NativeLibrary.Load("kernel32.dll");
        var validNativeExport = NativeLibrary.GetExport(k32, "GetTickCount");

        try
        {
            var freedHandles = new List<nint>();
            var triedPaths = new List<string>();
            var firstBadLoad = @"C:\nonexistent-mirrly-tests\broken.dll";
            var secondBadAbi = @"C:\nonexistent-mirrly-tests\mismatch.dll";
            var thirdValid = @"C:\nonexistent-mirrly-tests\valid.dll";

            var loaded = MirrlyNativeLibrary.TryLoadCore(
                [firstBadLoad, firstBadLoad, secondBadAbi, thirdValid],
                _ => true,
                (string path, out nint handle) =>
                {
                    triedPaths.Add(path);
                    if (string.Equals(path, firstBadLoad, StringComparison.OrdinalIgnoreCase))
                    {
                        handle = IntPtr.Zero;
                        return false;
                    }

                    handle = string.Equals(path, secondBadAbi, StringComparison.OrdinalIgnoreCase)
                        ? new nint(111)
                        : new nint(222);
                    return true;
                },
                handle => freedHandles.Add(handle),
                (handle, exportName) =>
                {
                    if (handle == new nint(111) && exportName == "mirrly_session_create")
                    {
                        return IntPtr.Zero;
                    }

                    return validNativeExport;
                },
                out var library,
                out var details);

            Assert.True(loaded);
            Assert.NotNull(library);
            Assert.Equal(Path.GetFullPath(thirdValid), library!.LibraryPath);
            Assert.Equal(3, triedPaths.Count);
            Assert.Single(freedHandles);
            Assert.Equal(new nint(111), freedHandles[0]);
            Assert.Contains("пропущено неисправных кандидатов: 2", details, StringComparison.Ordinal);
        }
        finally
        {
            NativeLibrary.Free(k32);
        }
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
            // Best-effort temp cleanup.
        }
    }
}
