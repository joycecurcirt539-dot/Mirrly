using System.Globalization;

namespace Mirrly.Services;

internal static class MirrlyStreamingTuning
{
    private const string DefaultSource = "default";
    private const string ProfileSource = "profile";
    private const string ManagedVideoSource = "mirrly-managed-video-v2";
    private const string ManagedAudioSource = "mirrly-managed-audio-v1";
    private const string HighFpsPacingRule = "high-fps-pacing";
    private const string LowLatencyKeyframeRule = "low-latency-keyframe-cadence";
    private const string ManualRule = "manual";

    public static CodecOptionResolution ResolveVideoCodecOptions(
        string normalizedProfileId,
        string videoCodec,
        string? configuredValue,
        string? maxFps,
        string? experimentalBitrateMode)
    {
        if (!string.IsNullOrWhiteSpace(configuredValue))
        {
            return new CodecOptionResolution(configuredValue.Trim(), ProfileSource, ManualRule);
        }

        var entries = new List<CodecOptionEntry>();
        var appliedRules = new List<string>();

        if (ShouldApplyHighFpsVideoEncoderPacing(normalizedProfileId, videoCodec, maxFps, out var effectiveMaxFps))
        {
            entries.Add(new CodecOptionEntry(
                "max-fps-to-encoder",
                "float",
                effectiveMaxFps.ToString(CultureInfo.InvariantCulture)));
            appliedRules.Add(HighFpsPacingRule);
        }

        if (ShouldApplyLowLatencyKeyframeCadence(normalizedProfileId, videoCodec, maxFps))
        {
            entries.Add(new CodecOptionEntry("i-frame-interval", "float", "1"));
            appliedRules.Add(LowLatencyKeyframeRule);
        }

        if (TryResolveExperimentalBitrateMode(experimentalBitrateMode, out var bitrateModeValue, out var bitrateModeRule))
        {
            entries.Add(new CodecOptionEntry("bitrate-mode", "int", bitrateModeValue));
            appliedRules.Add(bitrateModeRule);
        }

        if (entries.Count == 0)
        {
            return CodecOptionResolution.Default;
        }

        return new CodecOptionResolution(
            ComposeCodecOptions(entries),
            ManagedVideoSource,
            string.Join(',', appliedRules));
    }

    public static CodecOptionResolution ResolveAudioCodecOptions(
        string audioCodec,
        string? configuredValue,
        string? experimentalFlacCompressionLevel)
    {
        if (!MirrlySettingsGuard.SupportsAudioCodecOptions(audioCodec))
        {
            return CodecOptionResolution.Default;
        }

        if (!string.IsNullOrWhiteSpace(configuredValue))
        {
            return new CodecOptionResolution(configuredValue.Trim(), ProfileSource, ManualRule);
        }

        if (TryResolveExperimentalFlacCompression(audioCodec, experimentalFlacCompressionLevel, out var level))
        {
            return new CodecOptionResolution(
                $"flac-compression-level:int={level.ToString(CultureInfo.InvariantCulture)}",
                ManagedAudioSource,
                $"experimental-flac-compression-level-{level.ToString(CultureInfo.InvariantCulture)}");
        }

        return CodecOptionResolution.Default;
    }

    public readonly record struct CodecOptionResolution(string? Value, string Source, string Rules)
    {
        public static CodecOptionResolution Default => new(null, DefaultSource, string.Empty);
    }

    private readonly record struct CodecOptionEntry(string Key, string Type, string Value);

    private static bool ShouldApplyHighFpsVideoEncoderPacing(
        string normalizedProfileId,
        string videoCodec,
        string? maxFps,
        out int effectiveMaxFps)
    {
        effectiveMaxFps = 0;

        if (!string.Equals(videoCodec, "h264", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(videoCodec, "h265", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!TryParsePositiveInt(maxFps, out effectiveMaxFps) || effectiveMaxFps < 90)
        {
            return false;
        }

        return !string.Equals(normalizedProfileId, MirrlyProfileCatalog.GlobalId, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldApplyLowLatencyKeyframeCadence(
        string normalizedProfileId,
        string videoCodec,
        string? maxFps)
    {
        if (!string.Equals(normalizedProfileId, "low-latency", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(videoCodec, "h264", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(videoCodec, "h265", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return TryParsePositiveInt(maxFps, out var effectiveMaxFps) && effectiveMaxFps >= 90;
    }

    private static bool TryResolveExperimentalBitrateMode(
        string? configuredValue,
        out string bitrateModeValue,
        out string ruleName)
    {
        switch ((configuredValue ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "vbr":
                bitrateModeValue = "1";
                ruleName = "experimental-bitrate-mode-vbr";
                return true;
            case "cbr":
                bitrateModeValue = "2";
                ruleName = "experimental-bitrate-mode-cbr";
                return true;
            default:
                bitrateModeValue = string.Empty;
                ruleName = string.Empty;
                return false;
        }
    }

    private static bool TryResolveExperimentalFlacCompression(
        string audioCodec,
        string? configuredValue,
        out int level)
    {
        level = 0;

        if (!string.Equals(audioCodec, "flac", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return int.TryParse(configuredValue?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out level)
            && level is >= 0 and <= 8;
    }

    private static string ComposeCodecOptions(IEnumerable<CodecOptionEntry> entries) =>
        string.Join(
            ',',
            entries.Select(static entry => $"{entry.Key}:{entry.Type}={entry.Value}"));

    private static bool TryParsePositiveInt(string? value, out int parsed)
    {
        if (int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
            && parsed > 0)
        {
            return true;
        }

        parsed = 0;
        return false;
    }
}
