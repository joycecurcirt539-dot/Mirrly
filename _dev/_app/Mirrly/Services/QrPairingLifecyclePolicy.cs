using Mirrly.Models;

namespace Mirrly.Services;

internal static class QrPairingLifecyclePolicy
{
    public static readonly TimeSpan QrLifetime = TimeSpan.FromSeconds(120);

    public static int MdnsWaitTimeoutSeconds => (int)QrLifetime.TotalSeconds;

    public static bool HasMatchingPairingService(
        IEnumerable<MdnsServiceInfo>? services,
        string? activeServiceName)
    {
        if (services is null || string.IsNullOrWhiteSpace(activeServiceName))
        {
            return false;
        }

        return services.Any(service =>
            service.IsPairingService &&
            service.Name.Equals(activeServiceName, StringComparison.OrdinalIgnoreCase));
    }

    public static bool ShouldAutoRefreshQr(
        DateTimeOffset generatedAtUtc,
        DateTimeOffset nowUtc,
        bool isQrPairingInProgress,
        bool isManualPairingInProgress,
        bool isManualPairingDetectInProgress,
        bool isMatchingPairingServiceVisible)
    {
        if (isQrPairingInProgress ||
            isManualPairingInProgress ||
            isManualPairingDetectInProgress ||
            isMatchingPairingServiceVisible)
        {
            return false;
        }

        return (nowUtc - generatedAtUtc) >= QrLifetime;
    }

    public static double ComputeCountdownProgress(
        DateTimeOffset generatedAtUtc,
        DateTimeOffset nowUtc,
        bool isQrPairingInProgress,
        bool isMatchingPairingServiceVisible)
    {
        if (isQrPairingInProgress || isMatchingPairingServiceVisible)
        {
            return 1.0;
        }

        var elapsedMs = (nowUtc - generatedAtUtc).TotalMilliseconds;
        return Math.Clamp(elapsedMs / QrLifetime.TotalMilliseconds, 0.0, 1.0);
    }
}

internal sealed class QrGenerationGate
{
    private long _currentGeneration;

    public long CurrentGeneration => Volatile.Read(ref _currentGeneration);

    public long BeginNext() => Interlocked.Increment(ref _currentGeneration);

    public long Invalidate() => Interlocked.Increment(ref _currentGeneration);

    public bool IsCurrent(long generation, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested &&
        Volatile.Read(ref _currentGeneration) == generation;

    public bool TryCommit<T>(
        long generation,
        CancellationToken cancellationToken,
        T value,
        Action<T> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        if (!IsCurrent(generation, cancellationToken))
        {
            return false;
        }

        apply(value);
        return true;
    }
}

internal sealed class CancellationScope
{
    private readonly CancellationTokenSource _cts = new();
    private int _activeUsers = 1;
    private int _cancelRequested;
    private int _disposed;

    public CancellationToken Token => _cts.Token;

    public bool IsCancellationRequested => Volatile.Read(ref _cancelRequested) != 0;

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal int ActiveUserCount => Volatile.Read(ref _activeUsers);

    public bool TryAcquire()
    {
        while (true)
        {
            var current = Volatile.Read(ref _activeUsers);
            if (current <= 0 || Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _activeUsers, current + 1, current) == current)
            {
                return true;
            }
        }
    }

    public void Cancel()
    {
        Volatile.Write(ref _cancelRequested, 1);
        if (!TryAcquire())
        {
            return;
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Scope reached disposal concurrently.
        }
        finally
        {
            Release();
        }
    }

    public bool Release()
    {
        var remaining = Interlocked.Decrement(ref _activeUsers);
        if (remaining > 0)
        {
            return false;
        }

        if (remaining < 0)
        {
            Interlocked.Exchange(ref _activeUsers, 0);
            return false;
        }

        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _cts.Dispose();
            return true;
        }

        return false;
    }
}


