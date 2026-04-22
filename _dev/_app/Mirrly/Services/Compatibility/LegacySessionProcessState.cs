namespace Mirrly.Services.Compatibility;

// Compatibility-only state for the legacy external scrcpy.exe process path.
internal sealed class LegacySessionProcessState
{
    public int ProcessId { get; init; }

    public long WindowHandle { get; init; }

    public string Serial { get; init; } = string.Empty;

    public string Profile { get; init; } = string.Empty;

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset LastSeenAt { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    public int DisplayWidth { get; init; }

    public int DisplayHeight { get; init; }

    public int DensityDpi { get; init; }

    public double Xdpi { get; init; }

    public double Ydpi { get; init; }

    public string ProfileLabel => Profile.ToLowerInvariant() switch
    {
        _ when string.IsNullOrWhiteSpace(Profile) => "Трансляция",
        _ => MirrlyProfileCatalog.GetUserLabel(Profile),
    };

    public string DisplayTitle => $"{ProfileLabel}: {Serial}";

    public string StartedAtText => StartedAt == default
        ? "время запуска неизвестно"
        : $"запущено {StartedAt.LocalDateTime:HH:mm:ss}";
}
