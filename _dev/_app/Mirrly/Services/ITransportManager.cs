using Mirrly.Models;

namespace Mirrly.Services;

public interface ITransportManager
{
    Task<StatusSnapshot> SynchronizeAsync(
        bool forceExternalSync = false,
        int externalWaitSeconds = 10,
        CancellationToken cancellationToken = default);

    Task<AdbConnectionOutcome> ConnectAsync(
        string endpoint,
        CancellationToken cancellationToken = default);

    Task<AdbConnectionOutcome> ConnectUsbAsync(
        string? serial = null,
        bool allowServerRestart = true,
        CancellationToken cancellationToken = default);

    Task<AdbConnectionOutcome> ConnectAfterPairingAsync(
        string pairingEndpoint,
        int timeoutSeconds = 35,
        CancellationToken cancellationToken = default);

    Task<bool> PairAsync(
        string endpoint,
        string code,
        CancellationToken cancellationToken = default);

    Task<bool> DisconnectAsync(
        string? endpoint = null,
        CancellationToken cancellationToken = default);
}
