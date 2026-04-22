using System.Globalization;

namespace Mirrly.Services;

internal static class MirrlySettingsGuard
{
    private static readonly IReadOnlyList<int> H264VideoBitratesMbps = [4, 6, 8, 10, 12, 16, 20, 24];
    private static readonly IReadOnlyList<int> H265VideoBitratesMbps = [4, 6, 8, 10, 12, 16, 20];
    private static readonly IReadOnlyList<int> Av1VideoBitratesMbps = [4, 6, 8, 10, 12, 16];
    private static readonly IReadOnlyList<int> DefaultVideoFps = [0, 30, 60, 90, 120];
    private static readonly IReadOnlyList<int> Av1VideoFps = [0, 30, 60];

    private static readonly IReadOnlyList<int> OpusAudioBitratesKbps = [64, 96, 128, 160, 192, 256];
    private static readonly IReadOnlyList<int> AacAudioBitratesKbps = [96, 128, 160, 192, 256, 320];
    private static readonly IReadOnlyList<string> OpusRecordFormats = ["mp4", "mkv", "m4a", "mka", "opus"];
    private static readonly IReadOnlyList<string> AacRecordFormats = ["mp4", "mkv", "m4a", "mka", "aac"];
    private static readonly IReadOnlyList<string> FlacRecordFormats = ["mp4", "mkv", "m4a", "mka", "flac"];
    private static readonly IReadOnlyList<string> RawRecordFormats = ["mkv", "mka", "wav"];
    private static readonly IReadOnlySet<string> KnownVideoCodecs = new HashSet<string>(["h264", "h265", "av1"], StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> KnownAudioCodecs = new HashSet<string>(["opus", "aac", "flac", "raw"], StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> KnownAudioSources = new HashSet<string>(
        ["output", "playback", "mic", "mic-unprocessed", "mic-camcorder", "mic-voice-recognition", "mic-voice-communication", "voice-call", "voice-call-uplink", "voice-call-downlink", "voice-performance"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> KnownKeyboardModes = new HashSet<string>(["sdk", "uhid", "aoa", "disabled"], StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> KnownMouseModes = new HashSet<string>(["sdk", "uhid", "aoa", "disabled"], StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> KnownDisplayImePolicies = new HashSet<string>(["local", "fallback", "hide"], StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> KnownRecordFormats = new HashSet<string>(["mp4", "mkv", "m4a", "mka", "opus", "aac", "flac", "wav"], StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlySet<string> KnownPauseOnExitModes = new HashSet<string>(["if-error", "true", "false"], StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<int> GetAllowedVideoBitratesMbps(string? codec) => NormalizeVideoCodec(codec) switch
    {
        "h265" => H265VideoBitratesMbps,
        "av1" => Av1VideoBitratesMbps,
        _ => H264VideoBitratesMbps,
    };

    public static IReadOnlyList<int> GetAllowedVideoFps(string? codec) =>
        NormalizeVideoCodec(codec).Equals("av1", StringComparison.OrdinalIgnoreCase)
            ? Av1VideoFps
            : DefaultVideoFps;

    public static IReadOnlyList<int> GetAllowedAudioBitratesKbps(string? codec) => NormalizeAudioCodec(codec) switch
    {
        "aac" => AacAudioBitratesKbps,
        "flac" or "raw" => [],
        _ => OpusAudioBitratesKbps,
    };

    public static IReadOnlyList<string> GetAllowedRecordFormats(string? audioCodec) => NormalizeAudioCodec(audioCodec) switch
    {
        "aac" => AacRecordFormats,
        "flac" => FlacRecordFormats,
        "raw" => RawRecordFormats,
        _ => OpusRecordFormats,
    };

    public static bool SupportsAudioBitrate(string? codec) =>
        GetAllowedAudioBitratesKbps(codec).Count > 0;

    public static bool SupportsAudioCodecOptions(string? codec) =>
        !NormalizeAudioCodec(codec).Equals("raw", StringComparison.OrdinalIgnoreCase);

    public static bool SupportsRecordingFormat(string? recordPath) =>
        !string.IsNullOrWhiteSpace(recordPath);

    public static string NormalizeVideoCodec(string? codec)
    {
        var normalized = codec?.Trim().ToLowerInvariant() ?? string.Empty;
        return KnownVideoCodecs.Contains(normalized) ? normalized : "h264";
    }

    public static string NormalizeAudioCodec(string? codec)
    {
        var normalized = codec?.Trim().ToLowerInvariant() ?? string.Empty;
        return KnownAudioCodecs.Contains(normalized) ? normalized : "opus";
    }

    public static string NormalizeEnumValue(string? value, IReadOnlySet<string> allowedValues)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return allowedValues.Contains(normalized) ? normalized : string.Empty;
    }

    public static string NormalizeBooleanString(string? value, bool fallbackValue)
    {
        if (bool.TryParse(value, out var parsed))
        {
            return parsed ? "true" : "false";
        }

        return fallbackValue ? "true" : "false";
    }

    public static string NormalizeVideoBitRate(string? value, string? codec, string fallbackValue)
    {
        var fallbackMbps = ParseBitrateWithSuffix(fallbackValue, 'M') ?? 8;
        var parsedMbps = ParseBitrateWithSuffix(value, 'M') ?? fallbackMbps;
        return $"{SnapToClosest(parsedMbps, GetAllowedVideoBitratesMbps(codec))}M";
    }

    public static string NormalizeAudioBitRate(string? value, string? codec, string fallbackValue)
    {
        var normalizedCodec = NormalizeAudioCodec(codec);
        var allowedValues = GetAllowedAudioBitratesKbps(normalizedCodec);
        if (allowedValues.Count == 0)
        {
            return string.Empty;
        }

        var fallbackKbps = ParseBitrateWithSuffix(fallbackValue, 'K') ?? allowedValues[0];
        var parsedKbps = ParseBitrateWithSuffix(value, 'K') ?? fallbackKbps;
        return $"{SnapToClosest(parsedKbps, allowedValues)}K";
    }

    public static string NormalizeVideoMaxFps(string? value, string? codec, string fallbackValue)
    {
        var allowedValues = GetAllowedVideoFps(codec);
        var fallbackFps = ParseInt(fallbackValue) ?? allowedValues[0];
        var parsedFps = ParseInt(value) ?? fallbackFps;
        if (parsedFps == 0)
        {
            return "0";
        }

        if (parsedFps < 0)
        {
            return fallbackFps <= 0
                ? "0"
                : SnapToClosest(fallbackFps, allowedValues.Where(static fps => fps > 0).ToArray()).ToString(CultureInfo.InvariantCulture);
        }

        return SnapToClosest(parsedFps, allowedValues).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeVideoBufferMs(string? value, string fallbackValue)
    {
        var fallback = ParseInt(fallbackValue) ?? 0;
        var parsed = ParseInt(value) ?? fallback;
        return Clamp(parsed, 0, 250).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeAudioInputBufferMs(string? value, string fallbackValue)
    {
        var fallback = ParseInt(fallbackValue) ?? 45;
        var parsed = ParseInt(value) ?? fallback;
        return SnapToClosest(Clamp(parsed, 20, 250), [20, 30, 40, 45, 50, 60, 80, 100, 120, 150, 200, 250]).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeAudioOutputBufferMs(string? value, string fallbackValue)
    {
        var fallback = ParseInt(fallbackValue) ?? 45;
        var parsed = ParseInt(value) ?? fallback;
        return Clamp(parsed, 20, 250).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeAudioVolumePercent(string? value, string fallbackValue)
    {
        var fallback = ParseInt(fallbackValue) ?? 100;
        var parsed = ParseInt(value) ?? fallback;
        return Clamp(parsed, 0, 200).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeWindowDimension(string? value)
    {
        var parsed = ParseInt(value);
        if (parsed is null || parsed <= 0)
        {
            return "0";
        }

        return Clamp(parsed.Value, 240, 8192).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeMaxSize(string? value, string fallbackValue)
    {
        var fallback = ParseInt(fallbackValue) ?? 0;
        var parsed = ParseInt(value) ?? fallback;
        if (parsed <= 0)
        {
            return "0";
        }

        return Clamp(parsed, 240, 8192).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizeScreenOffTimeout(string? value)
    {
        var parsed = ParseInt(value);
        if (parsed is null || parsed <= 0)
        {
            return string.Empty;
        }

        return Clamp(parsed.Value, 1, 86400).ToString(CultureInfo.InvariantCulture);
    }

    public static string NormalizePortRange(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        var parts = normalized.Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var singlePort))
        {
            return IsValidPort(singlePort) ? singlePort.ToString(CultureInfo.InvariantCulture) : string.Empty;
        }

        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var startPort) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var endPort) &&
            IsValidPort(startPort) &&
            IsValidPort(endPort) &&
            startPort <= endPort)
        {
            return $"{startPort.ToString(CultureInfo.InvariantCulture)}:{endPort.ToString(CultureInfo.InvariantCulture)}";
        }

        return string.Empty;
    }

    public static string NormalizeShortcutModifiers(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        var parts = normalized
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(static part => part.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var allowedParts = new HashSet<string>(["lalt", "ralt", "lctrl", "rctrl", "lsuper", "rsuper"], StringComparer.OrdinalIgnoreCase);
        return parts.All(allowedParts.Contains) ? string.Join(',', parts) : string.Empty;
    }

    public static string NormalizePauseOnExit(string? value) =>
        NormalizeEnumValue(value, KnownPauseOnExitModes);

    public static string NormalizeAudioSource(string? value) =>
        NormalizeEnumValue(value, KnownAudioSources);

    public static string NormalizeKeyboardMode(string? value) =>
        NormalizeEnumValue(value, KnownKeyboardModes);

    public static string NormalizeMouseMode(string? value) =>
        NormalizeEnumValue(value, KnownMouseModes);

    public static string NormalizeDisplayImePolicy(string? value) =>
        NormalizeEnumValue(value, KnownDisplayImePolicies);

    public static string NormalizeRecordFormat(string? value, string? audioCodec, string? recordPath)
    {
        if (!SupportsRecordingFormat(recordPath))
        {
            return string.Empty;
        }

        var normalized = NormalizeEnumValue(value, KnownRecordFormats);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        return GetAllowedRecordFormats(audioCodec).Contains(normalized, StringComparer.OrdinalIgnoreCase)
            ? normalized
            : string.Empty;
    }

    private static int? ParseBitrateWithSuffix(string? value, char suffix)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.EndsWith(suffix.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^1];
        }

        return int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static int? ParseInt(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    private static int SnapToClosest(int value, IReadOnlyList<int> allowedValues)
    {
        if (allowedValues.Count == 0)
        {
            return value;
        }

        var best = allowedValues[0];
        var bestDistance = Math.Abs(value - best);
        foreach (var candidate in allowedValues.Skip(1))
        {
            var distance = Math.Abs(value - candidate);
            if (distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static int Clamp(int value, int min, int max) =>
        value < min ? min : value > max ? max : value;

    private static bool IsValidPort(int value) => value is >= 1 and <= 65535;
}
