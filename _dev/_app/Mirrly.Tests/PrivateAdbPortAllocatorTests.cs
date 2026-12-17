using System.Net;
using System.Net.Sockets;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class PrivateAdbPortAllocatorTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _lockDir;

    public PrivateAdbPortAllocatorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-tests-adbport-{Guid.NewGuid():N}");
        _lockDir = Path.Combine(_tempRoot, "locks");
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_bin", "scrcpy"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_support", "config"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_support", "logs"));
        Directory.CreateDirectory(_lockDir);
        File.WriteAllText(Path.Combine(_tempRoot, "_bin", "scrcpy", "adb.exe"), string.Empty);
    }

    [Fact]
    public void Acquire_UncontestedPreferredPort_ReturnsDeterministicPortAndReacquiresAfterDispose()
    {
        var preferred = PrivateAdbPortAllocator.ComputePreferredPort(_tempRoot);
        Assert.InRange(
            preferred,
            PrivateAdbPortAllocator.PrivatePortRangeStart,
            PrivateAdbPortAllocator.PrivatePortRangeStart + PrivateAdbPortAllocator.PrivatePortRangeCount - 1);

        int firstPort;
        using (var firstLease = PrivateAdbPortAllocator.Acquire(_tempRoot, _lockDir))
        {
            firstPort = firstLease.Port;
            Assert.Equal(preferred, firstPort);
        }

        using var reacquiredLease = PrivateAdbPortAllocator.Acquire(_tempRoot, _lockDir);
        Assert.Equal(firstPort, reacquiredLease.Port);
    }

    [Fact]
    public void Acquire_TwoConcurrentInstancesForSamePath_GetDistinctPorts()
    {
        var ctx = WorkspaceContext.ForRoot(_tempRoot);
        Func<string, string?> envLookup = name => name == "MIRRLY_ADB_SERVER_PORT" ? "private" : null;

        int firstPort;
        using (var firstService = new ScrcpyWorkspaceService(ctx, new ProcessRunner(), errorLog: null, envLookup, _lockDir))
        using (var secondService = new ScrcpyWorkspaceService(ctx, new ProcessRunner(), errorLog: null, envLookup, _lockDir))
        {
            firstPort = firstService.AdbServerPort;
            Assert.NotEqual(firstService.AdbServerPort, secondService.AdbServerPort);
            Assert.InRange(
                firstService.AdbServerPort,
                PrivateAdbPortAllocator.PrivatePortRangeStart,
                PrivateAdbPortAllocator.PrivatePortRangeStart + PrivateAdbPortAllocator.PrivatePortRangeCount - 1);
            Assert.InRange(
                secondService.AdbServerPort,
                PrivateAdbPortAllocator.PrivatePortRangeStart,
                PrivateAdbPortAllocator.PrivatePortRangeStart + PrivateAdbPortAllocator.PrivatePortRangeCount - 1);
        }

        using var reused = new ScrcpyWorkspaceService(ctx, new ProcessRunner(), errorLog: null, envLookup, _lockDir);
        Assert.Equal(firstPort, reused.AdbServerPort);
    }

    [Fact]
    public void Acquire_SkipsOccupiedTcpPort_WhenListenerBindsPreferredPort()
    {
        var preferred = PrivateAdbPortAllocator.ComputePreferredPort(_tempRoot);
        var listener = new TcpListener(IPAddress.Loopback, preferred)
        {
            ExclusiveAddressUse = true
        };

        try
        {
            listener.Start();

            var ctx = WorkspaceContext.ForRoot(_tempRoot);
            using var service = new ScrcpyWorkspaceService(
                ctx,
                new ProcessRunner(),
                errorLog: null,
                name => name == "MIRRLY_ADB_SERVER_PORT" ? "private" : null,
                _lockDir);

            Assert.NotEqual(preferred, service.AdbServerPort);
            Assert.True(PrivateAdbPortAllocator.IsLoopbackTcpPortAvailable(service.AdbServerPort));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Acquire_SkipsPortLockedByExternalProcessLockFile()
    {
        var preferred = PrivateAdbPortAllocator.ComputePreferredPort(_tempRoot);
        var lockFilePath = Path.Combine(_lockDir, $"adb-port-{preferred}.lock");

        using var externalLock = new FileStream(
            lockFilePath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);

        using var lease = PrivateAdbPortAllocator.Acquire(_tempRoot, _lockDir);
        Assert.NotEqual(preferred, lease.Port);
    }

    [Fact]
    public void Acquire_FallsBackToEphemeralPort_WhenPrimaryRangeExhausted()
    {
        var primaryEnd = PrivateAdbPortAllocator.PrivatePortRangeStart + PrivateAdbPortAllocator.PrivatePortRangeCount;
        using var lease = PrivateAdbPortAllocator.Acquire(
            _tempRoot,
            _lockDir,
            port => port < PrivateAdbPortAllocator.PrivatePortRangeStart || port >= primaryEnd);

        Assert.True(
            lease.Port < PrivateAdbPortAllocator.PrivatePortRangeStart || lease.Port >= primaryEnd,
            $"Expected ephemeral fallback port outside [{PrivateAdbPortAllocator.PrivatePortRangeStart}..{primaryEnd - 1}], got {lease.Port}.");
        Assert.True(PrivateAdbPortAllocator.IsLoopbackTcpPortAvailable(lease.Port));
    }

    [Fact]
    public void ResolveAdbServerPort_DefaultAndExplicitModes_DoNotAcquirePrivateLease()
    {
        var ctx = WorkspaceContext.ForRoot(_tempRoot);

        using var defaultService = new ScrcpyWorkspaceService(
            ctx,
            new ProcessRunner(),
            errorLog: null,
            _ => null,
            _lockDir);
        Assert.Equal(5037, defaultService.AdbServerPort);

        using var explicitService = new ScrcpyWorkspaceService(
            ctx,
            new ProcessRunner(),
            errorLog: null,
            name => name == "MIRRLY_ADB_SERVER_PORT" ? "15432" : null,
            _lockDir);
        Assert.Equal(15432, explicitService.AdbServerPort);
        Assert.Empty(Directory.GetFiles(_lockDir, "adb-port-*.lock"));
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
            // Best-effort cleanup of temp directory.
        }
    }
}
