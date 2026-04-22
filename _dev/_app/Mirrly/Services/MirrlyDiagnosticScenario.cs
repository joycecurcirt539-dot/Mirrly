namespace Mirrly.Services;

internal sealed record MirrlyDiagnosticScenario
{
    public string Id { get; init; } = string.Empty;

    public string Label { get; init; } = string.Empty;

    public string ProfileId { get; init; } = "standard";

    public string VideoCodec { get; init; } = "h264";

    public string AudioCodec { get; init; } = "opus";

    public string VideoCodecOptions { get; init; } = string.Empty;

    public string AudioCodecOptions { get; init; } = string.Empty;

    public string MaxFps { get; init; } = string.Empty;

    public string PortRange { get; init; } = "27184:27199";

    public uint VideoBitRate { get; init; }

    public uint AudioBitRate { get; init; }

    public uint AudioOutputBufferMs { get; init; } = 45;

    public bool ForceAdbForward { get; init; }

    public string WhatToCheck { get; init; } = string.Empty;
}
