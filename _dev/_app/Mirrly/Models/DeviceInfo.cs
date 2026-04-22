namespace Mirrly.Models;

public sealed class DeviceInfo
{
    public string Serial { get; init; } = string.Empty;

    public string Status { get; init; } = "unknown";

    public string Product { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public string DeviceName { get; init; } = string.Empty;

    public string TransportId { get; init; } = string.Empty;

    public string Manufacturer { get; init; } = string.Empty;

    public string MarketName { get; init; } = string.Empty;

    public string HardwareSerial { get; init; } = string.Empty;

    public string UsbSerial { get; init; } = string.Empty;

    public string NetworkSerial { get; init; } = string.Empty;

    public string PhysicalDeviceId { get; init; } = string.Empty;

    public bool IsNetworkDevice =>
        IsNetworkSerial(Serial);

    public bool HasUsbTransport =>
        !string.IsNullOrWhiteSpace(UsbSerial) ||
        (!IsNetworkDevice && !string.IsNullOrWhiteSpace(Serial));

    public bool HasNetworkTransport =>
        !string.IsNullOrWhiteSpace(NetworkSerial) ||
        IsNetworkDevice;

    public string StableIdentity
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(PhysicalDeviceId))
            {
                return PhysicalDeviceId;
            }

            if (!string.IsNullOrWhiteSpace(HardwareSerial))
            {
                return $"hardware:{HardwareSerial}";
            }

            if (!string.IsNullOrWhiteSpace(UsbSerial))
            {
                return $"usb:{UsbSerial}";
            }

            if (!string.IsNullOrWhiteSpace(NetworkSerial))
            {
                return $"network:{NetworkSerial}";
            }

            return Serial;
        }
    }

    public string TransportLabel => (HasUsbTransport, HasNetworkTransport) switch
    {
        (true, true) => "USB + Wi-Fi",
        (false, true) => "Wi-Fi",
        _ => "USB",
    };

    public string StatusLabel =>
        Status.Trim().ToLowerInvariant() switch
        {
            "device" => "Текущее устройство",
            "offline" => "Не в сети",
            "unauthorized" => "Не подтверждено",
            "recovery" => "Recovery",
            "sideload" => "Sideload",
            "bootloader" => "Bootloader",
            _ => string.IsNullOrWhiteSpace(Status) ? "Неизвестно" : Status,
        };

    public string DisplayTitle => $"{FriendlyModelName} ({TransportLabel})";

    public string SerialSummary
    {
        get
        {
            var parts = new List<string>();
            if (HasUsbTransport && !string.IsNullOrWhiteSpace(UsbSerial))
            {
                parts.Add($"USB: {UsbSerial}");
            }

            if (HasNetworkTransport && !string.IsNullOrWhiteSpace(NetworkSerial))
            {
                parts.Add($"Wi-Fi: {NetworkSerial}");
            }

            if (parts.Count == 0 && !string.IsNullOrWhiteSpace(Serial))
            {
                parts.Add($"ADB: {Serial}");
            }

            return string.Join("  •  ", parts);
        }
    }

    public string SerialSummaryMasked => SensitiveDataMasker.Mask(SerialSummary);

    public string SerialSummaryPrivacyAware =>
        global::Mirrly.App.SensitiveDataVisible ? SerialSummary : SerialSummaryMasked;

    public string FriendlyModelName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(MarketName))
            {
                return MarketName;
            }

            foreach (var value in new[] { Model, DeviceName, Product })
            {
                if (!string.IsNullOrWhiteSpace(value) &&
                    KnownDeviceNames.TryGetValue(value, out var knownName))
                {
                    return knownName;
                }
            }

            if (!string.IsNullOrWhiteSpace(Manufacturer) && !string.IsNullOrWhiteSpace(Model))
            {
                return Model.StartsWith(Manufacturer, StringComparison.OrdinalIgnoreCase)
                    ? Model
                    : $"{Manufacturer} {Model}";
            }

            return string.IsNullOrWhiteSpace(Model) ? Serial : Model;
        }
    }

    public string DisplaySubtitle
    {
        get
        {
            var details = new List<string>();
            if (!string.IsNullOrWhiteSpace(Product))
            {
                details.Add($"платформа: {Product}");
            }

            if (!string.IsNullOrWhiteSpace(DeviceName))
            {
                details.Add($"текущее устройство: {DeviceName}");
            }

            if (!string.IsNullOrWhiteSpace(MarketName) && !MarketName.Equals(Model, StringComparison.OrdinalIgnoreCase))
            {
                details.Add($"модель: {Model}");
            }

            if (!string.IsNullOrWhiteSpace(TransportId))
            {
                details.Add($"ADB transport: {TransportId}");
            }

            if (!string.IsNullOrWhiteSpace(SerialSummary))
            {
                details.Add(SerialSummary);
            }

            return string.Join("  •  ", details);
        }
    }

    public string DisplaySubtitleMasked => SensitiveDataMasker.Mask(DisplaySubtitle);

    public string DisplaySubtitlePrivacyAware =>
        global::Mirrly.App.SensitiveDataVisible ? DisplaySubtitle : DisplaySubtitleMasked;

    public static bool IsNetworkSerial(string serial) =>
        serial.Contains(':', StringComparison.OrdinalIgnoreCase) ||
        serial.Contains("._adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, string> KnownDeviceNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["2107113SG"] = "Xiaomi 11T Pro",
            ["2107113SI"] = "Xiaomi 11T Pro",
            ["2107113SR"] = "Xiaomi 11T Pro",
            ["vili"] = "Xiaomi 11T Pro",
            ["vili_ru"] = "Xiaomi 11T Pro",
        };
}
