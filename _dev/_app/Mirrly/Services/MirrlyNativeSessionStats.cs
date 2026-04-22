namespace Mirrly.Services;

internal readonly record struct MirrlyNativeSessionStats(
    ulong VideoFramesDecoded,
    ulong VideoFramesRendered,
    ulong AudioPacketsDecoded,
    ulong AudioFramesRendered,
    ulong AudioFramesDropped,
    ulong AudioRendererUnderruns,
    ulong AudioDeviceReopenCount,
    ulong AudioSyncCorrectionCount,
    ulong ControlMessagesSent,
    uint AverageVideoLatencyMs,
    uint AverageAudioLatencyMs,
    uint CurrentAudioLatencyMs,
    uint MaxAudioLatencyMs);
