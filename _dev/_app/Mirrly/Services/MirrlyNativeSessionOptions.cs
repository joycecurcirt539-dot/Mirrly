namespace Mirrly.Services;

internal sealed class MirrlyNativeSessionOptions
{
    public string AdbPath { get; init; } = string.Empty;

    public string ServerJarPath { get; init; } = string.Empty;

    public string Serial { get; init; } = string.Empty;

    public string ProfileId { get; init; } = string.Empty;

    public string? RecordingPath { get; init; }

    public string? RecordingFormat { get; init; }

    public string? AudioSource { get; init; }

    public string VideoCodec { get; init; } = "h264";

    public string AudioCodec { get; init; } = "opus";

    public string? VideoCodecOptions { get; init; }

    public string VideoCodecOptionsSource { get; init; } = "default";

    public string VideoCodecOptionsRules { get; init; } = string.Empty;

    public string? AudioCodecOptions { get; init; }

    public string AudioCodecOptionsSource { get; init; } = "default";

    public string AudioCodecOptionsRules { get; init; } = string.Empty;

    public string? VideoEncoder { get; init; }

    public string VideoEncoderSource { get; init; } = "default";

    public string? AudioEncoder { get; init; }

    public string AudioEncoderSource { get; init; } = "default";

    public string? MaxFps { get; init; }

    public string? PortRange { get; init; }

    public uint VideoBitRate { get; init; }

    public uint AudioBitRate { get; init; }

    public uint? ScreenOffTimeoutSeconds { get; init; }

    public bool ForceAdbForward { get; init; }

    public string? AudioOutputDevice { get; init; }

    public uint AudioOutputBufferMs { get; init; }

    public uint AudioVolumePercent { get; init; } = 100;

    public bool AudioMuted { get; init; }

    public bool VideoEnabled { get; init; } = true;

    public bool AudioEnabled { get; init; } = true;

    public bool ControlEnabled { get; init; } = true;
}
