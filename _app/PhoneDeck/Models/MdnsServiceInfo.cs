namespace PhoneDeck.Models;

public sealed class MdnsServiceInfo
{
    public string Name { get; init; } = string.Empty;

    public string Type { get; init; } = string.Empty;

    public string Host { get; init; } = string.Empty;

    public int Port { get; init; }

    public string Endpoint => $"{Host}:{Port}";

    public bool IsPairingService => Type.Equals("_adb-tls-pairing._tcp", StringComparison.OrdinalIgnoreCase);

    public bool IsConnectService => Type.Equals("_adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase);

    public string KindLabel => IsPairingService ? "Pairing" : IsConnectService ? "Connect" : "mDNS";

    public string DisplayTitle => string.IsNullOrWhiteSpace(Name) ? Endpoint : Name;

    public string DisplaySubtitle => $"{KindLabel}  •  {Type}  •  {Endpoint}";
}
