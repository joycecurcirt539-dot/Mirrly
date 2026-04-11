namespace PhoneDeck.Models;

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

    public bool IsNetworkDevice =>
        Serial.Contains(':', StringComparison.OrdinalIgnoreCase) ||
        Serial.Contains("._adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase);

    public string TransportLabel => IsNetworkDevice ? "Wi-Fi" : "USB";

    public string DisplayTitle => $"{FriendlyModelName} ({TransportLabel})";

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
                details.Add($"product: {Product}");
            }

            if (!string.IsNullOrWhiteSpace(DeviceName))
            {
                details.Add($"device: {DeviceName}");
            }

            if (!string.IsNullOrWhiteSpace(MarketName) && !MarketName.Equals(Model, StringComparison.OrdinalIgnoreCase))
            {
                details.Add($"model: {Model}");
            }

            if (!string.IsNullOrWhiteSpace(TransportId))
            {
                details.Add($"transport: {TransportId}");
            }

            details.Add(Serial);
            return string.Join("  •  ", details);
        }
    }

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
