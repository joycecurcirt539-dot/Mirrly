namespace Mirrly.Models;

public sealed class MirrlySessionBackendStatus
{
    public MirrlySessionBackendKind Kind { get; init; } = MirrlySessionBackendKind.LegacyExternalProcess;

    public string DisplayName { get; init; } = string.Empty;

    public bool IsNativeBinaryLoaded { get; init; }

    public bool IsAvailable => Kind != MirrlySessionBackendKind.Unavailable;

    public bool HasCompatibilityFallback { get; init; }

    public string Details { get; init; } = string.Empty;

    public string? NativeVersion { get; init; }

    public string? LibraryPath { get; init; }
}
