namespace Mirrly.Models;

public sealed class ActiveSessionInfo
{
    public int ProcessId { get; init; }

    public long WindowHandle { get; init; }

    public string Serial { get; init; } = string.Empty;

    public string Profile { get; init; } = string.Empty;

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset LastSeenAt { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

    public string ProfileLabel => Profile.ToLowerInvariant() switch
    {
        "standard" => "Обычная трансляция",
        "low-latency" => "Игровой режим",
        "hidden" => "Фоновый режим",
        "wifi" => "Wi-Fi трансляция",
        _ => string.IsNullOrWhiteSpace(Profile) ? "Трансляция" : Profile,
    };

    public string DisplayTitle => $"{ProfileLabel}: {Serial}";

    public string StartedAtText => StartedAt == default
        ? "время запуска неизвестно"
        : $"запущено {StartedAt.LocalDateTime:HH:mm:ss}";
}
