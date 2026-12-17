using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Mirrly.Services;

internal sealed class PrivateAdbPortLease : IDisposable
{
    private FileStream? _lockStream;
    private Action? _onRelease;

    internal PrivateAdbPortLease(int port, FileStream lockStream, Action onRelease)
    {
        Port = port;
        _lockStream = lockStream ?? throw new ArgumentNullException(nameof(lockStream));
        _onRelease = onRelease ?? throw new ArgumentNullException(nameof(onRelease));
    }

    internal int Port { get; }

    public void Dispose()
    {
        var stream = Interlocked.Exchange(ref _lockStream, null);
        if (stream is not null)
        {
            try
            {
                stream.Dispose();
            }
            catch
            {
                // Best-effort lock file release on shutdown.
            }
        }

        var release = Interlocked.Exchange(ref _onRelease, null);
        release?.Invoke();
    }
}

internal static class PrivateAdbPortAllocator
{
    internal const int PrivatePortRangeStart = 15037;
    internal const int PrivatePortRangeCount = 9963;
    private const int MaxPrimaryProbes = 512;
    private const int MaxEphemeralProbes = 32;

    private static readonly object SyncRoot = new();
    private static readonly HashSet<int> ReservedPorts = [];

    internal static int ComputePreferredPort(string rootPath)
    {
        var canonical = CanonicalizeRootPath(rootPath);
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        var value = BinaryPrimitives.ReadUInt32LittleEndian(hashBytes);
        return PrivatePortRangeStart + (int)(value % PrivatePortRangeCount);
    }

    internal static PrivateAdbPortLease Acquire(
        string rootPath,
        string? lockDirectory = null,
        Func<int, bool>? isPortAvailable = null)
    {
        var effectiveLockDir = string.IsNullOrWhiteSpace(lockDirectory)
            ? GetDefaultLockDirectory()
            : Path.GetFullPath(lockDirectory);
        Directory.CreateDirectory(effectiveLockDir);

        var portProbe = isPortAvailable ?? IsLoopbackTcpPortAvailable;
        var preferredPort = ComputePreferredPort(rootPath);
        var preferredOffset = preferredPort - PrivatePortRangeStart;

        for (var attempt = 0; attempt < MaxPrimaryProbes; attempt++)
        {
            var candidatePort = PrivatePortRangeStart + ((preferredOffset + attempt) % PrivatePortRangeCount);
            if (TryReservePort(candidatePort, effectiveLockDir, portProbe, out var lease))
            {
                return lease!;
            }
        }

        for (var attempt = 0; attempt < MaxEphemeralProbes; attempt++)
        {
            if (TryGetEphemeralLoopbackPort(out var ephemeralPort) &&
                TryReservePort(ephemeralPort, effectiveLockDir, portProbe, out var lease))
            {
                return lease!;
            }
        }

        throw new InvalidOperationException(
            $"Не удалось выделить свободный TCP-порт для приватного ADB-сервера (начальный кандидат {preferredPort}).");
    }

    internal static bool IsLoopbackTcpPortAvailable(int port)
    {
        if (port is <= 0 or > 65535)
        {
            return false;
        }

        var listener = new TcpListener(IPAddress.Loopback, port)
        {
            ExclusiveAddressUse = true
        };

        try
        {
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        finally
        {
            try
            {
                listener.Stop();
            }
            catch
            {
                // Ignore listener teardown failures during port probe.
            }
        }
    }

    private static string GetDefaultLockDirectory() =>
        Path.Combine(Path.GetTempPath(), "Mirrly", "adb-port-locks");

    private static string CanonicalizeRootPath(string rootPath)
    {
        var trimmed = (rootPath ?? string.Empty).Trim();
        try
        {
            if (!string.IsNullOrEmpty(trimmed))
            {
                return Path.GetFullPath(trimmed)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .ToUpperInvariant();
            }
        }
        catch
        {
            // Fall back to normalized trimmed text when synthetic test inputs are not OS paths.
        }

        return trimmed
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
    }

    private static bool TryReservePort(
        int port,
        string lockDirectory,
        Func<int, bool> portProbe,
        out PrivateAdbPortLease? lease)
    {
        lease = null;

        lock (SyncRoot)
        {
            if (!ReservedPorts.Add(port))
            {
                return false;
            }
        }

        FileStream? lockStream = null;
        var transferredOwnership = false;
        try
        {
            var lockFilePath = Path.Combine(lockDirectory, $"adb-port-{port}.lock");
            lockStream = new FileStream(
                lockFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);

            if (!portProbe(port))
            {
                return false;
            }

            transferredOwnership = true;
            lease = new PrivateAdbPortLease(port, lockStream, () => ReleaseInProcessPort(port));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
        finally
        {
            if (!transferredOwnership)
            {
                if (lockStream is not null)
                {
                    try
                    {
                        lockStream.Dispose();
                    }
                    catch
                    {
                        // Ignore cleanup error on aborted reservation.
                    }
                }

                ReleaseInProcessPort(port);
            }
        }
    }

    private static void ReleaseInProcessPort(int port)
    {
        lock (SyncRoot)
        {
            ReservedPorts.Remove(port);
        }
    }

    private static bool TryGetEphemeralLoopbackPort(out int port)
    {
        port = 0;
        var listener = new TcpListener(IPAddress.Loopback, 0)
        {
            ExclusiveAddressUse = true
        };

        try
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            return port > 0;
        }
        catch (SocketException)
        {
            return false;
        }
        finally
        {
            try
            {
                listener.Stop();
            }
            catch
            {
                // Ignore ephemeral listener teardown error.
            }
        }
    }
}
