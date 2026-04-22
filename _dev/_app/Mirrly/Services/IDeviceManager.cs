using Mirrly.Models;

namespace Mirrly.Services;

public interface IDeviceManager
{
    Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(
        bool forceExternalSync = false,
        int externalWaitSeconds = 10,
        CancellationToken cancellationToken = default);

    Task<StatusSnapshot> GetStatusSnapshotAsync(
        bool forceExternalSync = false,
        int externalWaitSeconds = 10,
        CancellationToken cancellationToken = default);

    Task<DeviceDisplayInfo> GetDisplayInfoAsync(
        string? serial,
        CancellationToken cancellationToken = default);
}
