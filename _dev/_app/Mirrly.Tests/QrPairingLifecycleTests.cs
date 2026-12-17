using Mirrly.Models;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class QrPairingLifecycleTests
{
    [Fact]
    public void QrLifetimeMatches120SecondMdnsTimeout()
    {
        Assert.Equal(TimeSpan.FromSeconds(120), QrPairingLifecyclePolicy.QrLifetime);
        Assert.Equal(120, QrPairingLifecyclePolicy.MdnsWaitTimeoutSeconds);
    }

    [Fact]
    public void AutoRefreshRespectsLifetimeAndActivePairingStates()
    {
        var generated = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

        Assert.False(QrPairingLifecyclePolicy.ShouldAutoRefreshQr(
            generated, generated.AddSeconds(119),
            isQrPairingInProgress: false,
            isManualPairingInProgress: false,
            isManualPairingDetectInProgress: false,
            isMatchingPairingServiceVisible: false));

        Assert.True(QrPairingLifecyclePolicy.ShouldAutoRefreshQr(
            generated, generated.AddSeconds(120),
            isQrPairingInProgress: false,
            isManualPairingInProgress: false,
            isManualPairingDetectInProgress: false,
            isMatchingPairingServiceVisible: false));

        Assert.False(QrPairingLifecyclePolicy.ShouldAutoRefreshQr(
            generated, generated.AddSeconds(180),
            isQrPairingInProgress: false,
            isManualPairingInProgress: false,
            isManualPairingDetectInProgress: false,
            isMatchingPairingServiceVisible: true));

        Assert.Equal(1.0, QrPairingLifecyclePolicy.ComputeCountdownProgress(
            generated, generated.AddSeconds(10),
            isQrPairingInProgress: true,
            isMatchingPairingServiceVisible: false));
    }

    [Fact]
    public void HasMatchingPairingServiceRequiresPairingTypeAndName()
    {
        var services = new[]
        {
            new MdnsServiceInfo { Name = "mirrly-qr-1", Type = "_adb-tls-connect._tcp", Host = "192.168.1.10", Port = 5555 },
            new MdnsServiceInfo { Name = "mirrly-qr-2", Type = "_adb-tls-pairing._tcp", Host = "192.168.1.10", Port = 37111 },
        };

        Assert.False(QrPairingLifecyclePolicy.HasMatchingPairingService(services, "mirrly-qr-1"));
        Assert.True(QrPairingLifecyclePolicy.HasMatchingPairingService(services, "MIRRLY-QR-2"));
    }

    [Fact]
    public void GenerationGateRejectsStaleAndCancelledUpdates()
    {
        var gate = new QrGenerationGate();
        var gen1 = gate.BeginNext();
        var gen2 = gate.BeginNext();

        var applied = false;
        Assert.False(gate.TryCommit(gen1, CancellationToken.None, "stale", _ => applied = true));
        Assert.False(applied);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.False(gate.TryCommit(gen2, cts.Token, "cancelled", _ => applied = true));
        Assert.False(applied);

        Assert.True(gate.TryCommit(gen2, CancellationToken.None, "current", _ => applied = true));
        Assert.True(applied);

        gate.Invalidate();
        Assert.False(gate.IsCurrent(gen2, CancellationToken.None));
    }

    [Fact]
    public void CancellationScopeRefCountsAndDisposesOnlyWhenLastUserReleases()
    {
        var scope = new CancellationScope();
        Assert.True(scope.TryAcquire());
        Assert.Equal(2, scope.ActiveUserCount);

        scope.Cancel();
        Assert.True(scope.IsCancellationRequested);
        Assert.True(scope.Token.IsCancellationRequested);

        Assert.False(scope.Release());
        Assert.False(scope.IsDisposed);

        Assert.True(scope.Release());
        Assert.True(scope.IsDisposed);
        Assert.False(scope.TryAcquire());
        Assert.False(scope.Release());
    }
}
