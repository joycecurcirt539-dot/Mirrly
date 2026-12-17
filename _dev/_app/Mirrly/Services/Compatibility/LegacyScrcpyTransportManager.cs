using Mirrly.Models;
using Mirrly.Services;

namespace Mirrly.Services.Compatibility;

public sealed class LegacyScrcpyTransportManager : ITransportManager
{
    private readonly ScrcpyWorkspaceService _workspaceService;

    public LegacyScrcpyTransportManager(ScrcpyWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService;
    }

    public Task<StatusSnapshot> SynchronizeAsync(
        bool forceExternalSync = false,
        int externalWaitSeconds = 10,
        CancellationToken cancellationToken = default) =>
        _workspaceService.SynchronizeAdbAsync(cancellationToken, forceExternalSync, externalWaitSeconds);

    public Task<AdbConnectionOutcome> ConnectAsync(
        string endpoint,
        CancellationToken cancellationToken = default) =>
        _workspaceService.AdbConnectDetailedAsync(endpoint, cancellationToken);

    public Task<AdbConnectionOutcome> ConnectUsbAsync(
        string? serial = null,
        bool allowServerRestart = true,
        CancellationToken cancellationToken = default) =>
        _workspaceService.ConnectUsbAsync(serial, allowServerRestart, cancellationToken);

    public Task<AdbConnectionOutcome> ConnectAfterPairingAsync(
        string pairingEndpoint,
        int timeoutSeconds = 35,
        CancellationToken cancellationToken = default) =>
        _workspaceService.ConnectAfterPairingAsync(pairingEndpoint, timeoutSeconds, cancellationToken);

    public Task<bool> PairAsync(
        string endpoint,
        string code,
        CancellationToken cancellationToken = default) =>
        _workspaceService.AdbPairAsync(endpoint, code, cancellationToken);

    public Task<bool> DisconnectAsync(
        string? endpoint = null,
        CancellationToken cancellationToken = default) =>
        _workspaceService.AdbDisconnectAsync(endpoint, cancellationToken);
}
