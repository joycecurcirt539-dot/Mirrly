namespace Mirrly.Models;

public sealed class AudioRenderDeviceInfo
{
    public string Id { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public bool IsDefault { get; init; }
}
