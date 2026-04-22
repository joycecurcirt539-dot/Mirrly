using Mirrly.Models;
using Mirrly.Services;

namespace Mirrly.Services.Compatibility;

public sealed class LegacyScrcpyDeviceManager : IDeviceManager
{
    private readonly ScrcpyWorkspaceService _workspaceService;

    public LegacyScrcpyDeviceManager(ScrcpyWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService;
    }

    public async Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(
        bool forceExternalSync = false,
        int externalWaitSeconds = 10,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await GetStatusSnapshotAsync(forceExternalSync, externalWaitSeconds, cancellationToken);
        return snapshot.Devices;
    }

    public Task<StatusSnapshot> GetStatusSnapshotAsync(
        bool forceExternalSync = false,
        int externalWaitSeconds = 10,
        CancellationToken cancellationToken = default) =>
        _workspaceService.SynchronizeAdbAsync(cancellationToken, forceExternalSync, externalWaitSeconds);

    public Task<DeviceDisplayInfo> GetDisplayInfoAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _workspaceService.GetDeviceDisplayInfoAsync(serial, cancellationToken);
}
