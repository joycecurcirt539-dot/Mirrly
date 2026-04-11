namespace PhoneDeck.Models;

public sealed class StatusSnapshot
{
    public IReadOnlyList<DeviceInfo> Devices { get; init; } = Array.Empty<DeviceInfo>();

    public IReadOnlyList<MdnsServiceInfo> MdnsServices { get; init; } = Array.Empty<MdnsServiceInfo>();

    public LastDeviceInfo? LastDevice { get; init; }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Settings { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

    public int OnlineDeviceCount => Devices.Count(static device => device.Status.Equals("device", StringComparison.OrdinalIgnoreCase));

    public int UsbDeviceCount => Devices.Count(static device =>
        device.Status.Equals("device", StringComparison.OrdinalIgnoreCase) &&
        !device.IsNetworkDevice);

    public int NetworkDeviceCount => Devices.Count(static device =>
        device.Status.Equals("device", StringComparison.OrdinalIgnoreCase) &&
        device.IsNetworkDevice);

    public int PairingServiceCount => MdnsServices.Count(static service => service.IsPairingService);

    public int ConnectServiceCount => MdnsServices.Count(static service => service.IsConnectService);
}
