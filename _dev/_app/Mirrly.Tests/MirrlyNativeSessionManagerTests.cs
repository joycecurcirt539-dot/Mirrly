using Mirrly.Models;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class MirrlyNativeSessionManagerTests : IDisposable
{
    private readonly string _tempRoot;

    public MirrlyNativeSessionManagerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-tests-sess-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_bin", "scrcpy"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "_support", "logs"));
        File.WriteAllText(Path.Combine(_tempRoot, "_bin", "scrcpy", "adb.exe"), string.Empty);
        File.WriteAllText(Path.Combine(_tempRoot, "_bin", "scrcpy", "scrcpy-server"), string.Empty);
    }

    private MirrlyNativeSessionManager CreateManager(
        FakeNativeLibrary library,
        FakeFallbackSessionManager? fallback = null,
        ErrorLogService? errorLog = null)
    {
        var ctx = WorkspaceContext.ForRoot(_tempRoot);
        errorLog ??= new ErrorLogService(Path.Combine(_tempRoot, "_support", "logs"));
        fallback ??= new FakeFallbackSessionManager();
        return new MirrlyNativeSessionManager(
            ctx,
            library,
            fallback,
            new FakeProfileResolver(),
            errorLog,
            new EncoderObservationLogService(),
            5037);
    }

    [Fact]
    public async Task CancelledLaunchStopsPendingLeaseAndDoesNotCallFallback()
    {
        using var startedGate = new ManualResetEventSlim(false);
        using var allowStartReturn = new ManualResetEventSlim(false);
        var fallback = new FakeFallbackSessionManager();
        var lib = new FakeNativeLibrary(_ => new FakeNativeLease
        {
            OnStart = _ =>
            {
                startedGate.Set();
                allowStartReturn.Wait(TimeSpan.FromSeconds(5));
                return MirrlyNativeResult.Ok;
            },
            OnStop = _ =>
            {
                allowStartReturn.Set();
                return MirrlyNativeResult.Ok;
            }
        });

        var mgr = CreateManager(lib, fallback);
        using var cts = new CancellationTokenSource();

        var launchTask = mgr.LaunchProfileAsync("standard", "phone-1", cts.Token);
        Assert.True(startedGate.Wait(TimeSpan.FromSeconds(5)));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => launchTask);
        Assert.Null(await mgr.GetActiveSessionAsync());
        Assert.Equal(0, fallback.LaunchCalls);
        Assert.Equal(1, lib.Leases[0].StopCalls);
        Assert.Equal(1, lib.Leases[0].DisposeCalls);
    }

    [Fact]
    public async Task KeyUpFailureNeverReplaysKeyViaAdbFallback()
    {
        var fallback = new FakeFallbackSessionManager();
        var keyResultOverride = MirrlyNativeResult.InternalError;
        var lib = new FakeNativeLibrary(_ => new FakeNativeLease
        {
            OnSendKey = (_, action, _) =>
                action == MirrlyNativeKeyAction.Up ? keyResultOverride : MirrlyNativeResult.Ok
        });

        var mgr = CreateManager(lib, fallback);
        var launch = await mgr.LaunchProfileAsync("standard", "phone-1");
        Assert.True(launch.Succeeded);

        var outcome = await mgr.SendBackAsync("phone-1");
        Assert.False(outcome.Succeeded);
        Assert.Equal(0, fallback.SendBackCalls);

        await mgr.CloseActiveSessionAsync();
    }

    [Fact]
    public async Task DiagnosticSessionIsIsolatedAndRestoresSuspendedUserStream()
    {
        var lib = new FakeNativeLibrary(_ => new FakeNativeLease());
        var mgr = CreateManager(lib);

        var userLaunch = await mgr.LaunchProfileAsync("max-quality", "phone-1");
        Assert.True(userLaunch.Succeeded);

        var diagScenario = new MirrlyDiagnosticScenario
        {
            Id = "balance-h264",
            Label = "Balance",
            ProfileId = "standard",
            VideoCodec = "h264",
            AudioCodec = "opus",
            AudioOutputBufferMs = 45,
        };

        var refusedDiag = await mgr.LaunchDiagnosticScenarioAsync(diagScenario, "phone-1");
        Assert.False(refusedDiag.Succeeded);
        Assert.Equal(1, lib.CreateCalls);

        var otherDeviceDiag = await mgr.LaunchDiagnosticScenarioAsync(diagScenario, "phone-2");
        Assert.True(otherDeviceDiag.Succeeded);
        Assert.NotNull(await mgr.GetActiveSessionAsync());
        Assert.NotNull(await mgr.GetActiveDiagnosticSessionAsync());
        Assert.True(await mgr.CloseDiagnosticSessionAsync());
        Assert.NotNull(await mgr.GetActiveSessionAsync());

        var suspended = await mgr.SuspendUserSessionForDiagnosticsAsync("phone-1");
        Assert.NotNull(suspended);
        Assert.Null(await mgr.GetActiveSessionAsync());

        Assert.True((await mgr.LaunchDiagnosticScenarioAsync(diagScenario, "phone-1")).Succeeded);
        Assert.True(await mgr.CloseDiagnosticSessionAsync());

        var restore = await mgr.RestoreUserSessionAfterDiagnosticsAsync(suspended);
        Assert.True(restore.Attempted);
        Assert.True(restore.Restored);

        var restoredSession = await mgr.GetActiveSessionAsync();
        Assert.NotNull(restoredSession);
        Assert.Equal("max-quality", restoredSession!.ProfileId);
        Assert.Equal("phone-1", restoredSession.Serial);

        await mgr.CloseActiveSessionAsync();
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

    private sealed class FakeNativeLibrary(Func<int, FakeNativeLease> leaseFactory) : IMirrlyNativeLibrary
    {
        private int _counter;
        public List<FakeNativeLease> Leases { get; } = [];
        public int CreateCalls => _counter;
        public string LibraryPath => @"C:\fake\Mirrly.Native.dll";

        public MirrlyNativeResult CreateSession(
            MirrlyNativeSessionOptions options,
            MirrlyNativeCallbacks? callbacks,
            out IMirrlyNativeSessionLease? session)
        {
            var lease = leaseFactory(Interlocked.Increment(ref _counter));
            lock (Leases)
            {
                Leases.Add(lease);
            }
            session = lease;
            return MirrlyNativeResult.Ok;
        }
    }

    private sealed class FakeNativeLease : IMirrlyNativeSessionLease
    {
        public Func<FakeNativeLease, MirrlyNativeResult>? OnStart { get; init; }
        public Func<FakeNativeLease, MirrlyNativeResult>? OnStop { get; init; }
        public Func<int, MirrlyNativeKeyAction, uint, MirrlyNativeResult>? OnSendKey { get; init; }
        public int StopCalls;
        public int DisposeCalls;

        public MirrlyNativeResult Start() => OnStart?.Invoke(this) ?? MirrlyNativeResult.Ok;
        public MirrlyNativeResult Stop()
        {
            Interlocked.Increment(ref StopCalls);
            return OnStop?.Invoke(this) ?? MirrlyNativeResult.Ok;
        }
        public MirrlyNativeResult SetDisplayPower(bool displayOn) => MirrlyNativeResult.Ok;
        public MirrlyNativeResult SetSurface(MirrlyVideoSurfaceInfo surface) => MirrlyNativeResult.Ok;
        public MirrlyNativeResult ResizeSurface(int w, int h, float scale) => MirrlyNativeResult.Ok;
        public MirrlyNativeResult SendKey(int keycode, MirrlyNativeKeyAction action, uint meta) =>
            OnSendKey?.Invoke(keycode, action, meta) ?? MirrlyNativeResult.Ok;
        public MirrlyNativeResult SendText(string text) => MirrlyNativeResult.Ok;
        public MirrlyNativeResult SendPointer(long id, int action, float x, float y, uint buttons) => MirrlyNativeResult.Ok;
        public MirrlyNativeResult SendScroll(float x, float y, float h, float v) => MirrlyNativeResult.Ok;
        public MirrlyNativeResult GetStats(out MirrlyNativeSessionStats stats)
        {
            stats = default;
            return MirrlyNativeResult.Ok;
        }
        public void Dispose() => Interlocked.Increment(ref DisposeCalls);
    }

    private sealed class FakeFallbackSessionManager : ISessionManager
    {
        public int LaunchCalls;
        public int SendBackCalls;

        public Task<LaunchOutcome> LaunchProfileAsync(string profileId, string? serial, CancellationToken ct = default)
        {
            Interlocked.Increment(ref LaunchCalls);
            return Task.FromResult(new LaunchOutcome(true, "fallback"));
        }
        public Task<MirrlySessionInfo?> GetActiveSessionAsync(CancellationToken ct = default) => Task.FromResult<MirrlySessionInfo?>(null);
        public Task<bool> BringActiveSessionToFrontAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CloseActiveSessionAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<OperationOutcome> SetVideoSurfaceAsync(MirrlyVideoSurfaceInfo surface, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> ResizeVideoSurfaceAsync(int w, int h, float scale, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> CaptureScreenshotAsync(string? serial, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> SendBackAsync(string? serial, CancellationToken ct = default)
        {
            Interlocked.Increment(ref SendBackCalls);
            return Task.FromResult(new OperationOutcome(true, "adb back"));
        }
        public Task<OperationOutcome> SendHomeAsync(string? serial, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> SendAppSwitchAsync(string? serial, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> SendAndroidKeyAsync(string? serial, int code, uint meta = 0, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> SendTextAsync(string text, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> SendPointerAsync(long id, MirrlyPointerAction action, float x, float y, uint buttons, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> SendScrollAsync(float x, float y, float h, float v, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
        public Task<OperationOutcome> SetDisplayBlankAsync(bool blank, CancellationToken ct = default) => Task.FromResult(new OperationOutcome(false, ""));
    }

    private sealed class FakeProfileResolver : IProfileResolver
    {
        public Task<MirrlyProfileSnapshot> GetProfileSnapshotAsync(string profileId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new MirrlyProfileSnapshot
            {
                ProfileId = profileId,
                DisplayName = profileId,
                EffectiveSettings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["video_codec"] = "h264",
                    ["audio_codec"] = "opus",
                    ["enable_video"] = "true",
                    ["enable_audio"] = "true",
                }
            });
        }

        public string GetMergeDescription(string profileId) => profileId;
        public Task SaveEffectiveProfileAsync(string profileId, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default) => Task.CompletedTask;
    }
}
