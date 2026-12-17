using Mirrly.Models;

namespace Mirrly.Services;

internal readonly record struct DeviceLaunchTargetResolution(
    DeviceInfo? Device,
    bool AutoSelected,
    bool IsAmbiguous,
    int OnlineDeviceCount);

internal static class DeviceSelectionResolver
{
    public static bool IsOnlineDevice(DeviceInfo? device) =>
        device?.Status.Equals("device", StringComparison.OrdinalIgnoreCase) == true;

    public static DeviceInfo? ResolveListSelection(
        IReadOnlyList<DeviceInfo> devices,
        string? previousSelectedIdentity)
    {
        if (devices.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(previousSelectedIdentity))
        {
            foreach (var device in devices)
            {
                if (device.StableIdentity.Equals(previousSelectedIdentity, StringComparison.OrdinalIgnoreCase))
                {
                    return device;
                }
            }
        }

        return devices.Count == 1 ? devices[0] : null;
    }

    public static DeviceLaunchTargetResolution ResolveLaunchTarget(
        DeviceInfo? selectedDevice,
        IReadOnlyList<DeviceInfo> devices,
        bool preferUsb = false)
    {
        var onlineDevices = devices.Where(IsOnlineDevice).ToList();

        if (selectedDevice is not null)
        {
            return new DeviceLaunchTargetResolution(
                selectedDevice,
                AutoSelected: false,
                IsAmbiguous: false,
                OnlineDeviceCount: onlineDevices.Count);
        }

        if (onlineDevices.Count == 1)
        {
            return new DeviceLaunchTargetResolution(
                onlineDevices[0],
                AutoSelected: true,
                IsAmbiguous: false,
                OnlineDeviceCount: 1);
        }

        if (onlineDevices.Count > 1)
        {
            if (preferUsb)
            {
                var onlineUsbDevices = onlineDevices.Where(static device => device.HasUsbTransport).ToList();
                if (onlineUsbDevices.Count == 1)
                {
                    return new DeviceLaunchTargetResolution(
                        onlineUsbDevices[0],
                        AutoSelected: true,
                        IsAmbiguous: false,
                        OnlineDeviceCount: onlineDevices.Count);
                }
            }

            return new DeviceLaunchTargetResolution(
                null,
                AutoSelected: false,
                IsAmbiguous: true,
                OnlineDeviceCount: onlineDevices.Count);
        }

        return new DeviceLaunchTargetResolution(
            null,
            AutoSelected: false,
            IsAmbiguous: false,
            OnlineDeviceCount: 0);
    }

    public static string ResolveLaunchSerial(DeviceInfo device, bool preferUsb)
    {
        if (preferUsb && !device.IsNetworkDevice && !string.IsNullOrWhiteSpace(device.UsbSerial))
        {
            return device.UsbSerial;
        }

        return device.Serial;
    }
}
