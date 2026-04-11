namespace PhoneDeck.Models;

public sealed class LastDeviceInfo
{
    public string Endpoint { get; init; } = string.Empty;

    public string Serial { get; init; } = string.Empty;

    public string UpdatedAt { get; init; } = string.Empty;
}
