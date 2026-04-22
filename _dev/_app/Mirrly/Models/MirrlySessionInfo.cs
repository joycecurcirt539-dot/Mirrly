namespace Mirrly.Models;

public sealed class MirrlySessionInfo
{
    public string SessionId { get; init; } = string.Empty;

    public string Serial { get; init; } = string.Empty;

    public string DeviceStableIdentity { get; init; } = string.Empty;

    public string ProfileId { get; init; } = string.Empty;

    public string ProfileLabel { get; init; } = string.Empty;

    public MirrlySessionState State { get; init; } = MirrlySessionState.Unknown;

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset LastSeenAt { get; init; }

    public DeviceDisplayInfo DisplayInfo { get; init; } = DeviceDisplayInfo.Empty;

    public bool SupportsEmbeddedVideoSurface { get; init; }

    public bool SupportsNativeInputPlane { get; init; }

    public string LastEventName { get; init; } = string.Empty;

    public ulong VideoFramesDecoded { get; init; }

    public ulong VideoFramesRendered { get; init; }

    public ulong AudioPacketsDecoded { get; init; }

    public ulong AudioFramesRendered { get; init; }

    public ulong AudioFramesDropped { get; init; }

    public ulong AudioRendererUnderruns { get; init; }

    public ulong AudioDeviceReopenCount { get; init; }

    public ulong AudioSyncCorrectionCount { get; init; }

    public ulong ControlMessagesSent { get; init; }

    public uint AverageVideoLatencyMs { get; init; }

    public uint AverageAudioLatencyMs { get; init; }

    public uint CurrentAudioLatencyMs { get; init; }

    public uint MaxAudioLatencyMs { get; init; }

    public string StartedAtText => StartedAt == default
        ? "время запуска неизвестно"
        : $"запущено {StartedAt.LocalDateTime:HH:mm:ss}";

    public string DisplayTitle => string.IsNullOrWhiteSpace(Serial)
        ? ProfileLabel
        : $"{ProfileLabel}: {Serial}";
}
