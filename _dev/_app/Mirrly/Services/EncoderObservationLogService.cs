using System.Text;
using System.Text.Json;

namespace Mirrly.Services;

public sealed class EncoderObservationLogService
{
    private const int MaxRetainedEntries = 2000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _syncRoot = new();

    public EncoderObservationLogService()
    {
        LogDirectory = Path.Combine(RuntimeBootstrapService.GetRuntimeRootPath(), "logs");
        LogPath = Path.Combine(LogDirectory, "encoder-observations.log");
    }

    public string LogDirectory { get; }

    public string LogPath { get; }

    public void Append(EncoderObservationEntry entry)
    {
        Directory.CreateDirectory(LogDirectory);
        var line = JsonSerializer.Serialize(entry, JsonOptions);

        lock (_syncRoot)
        {
            File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8);
            TrimLogFileIfNeeded();
        }
    }

    public IReadOnlyList<EncoderObservationEntry> ReadEntries(int maxEntries = 300)
    {
        if (!File.Exists(LogPath))
        {
            return [];
        }

        string[] lines;
        lock (_syncRoot)
        {
            lines = File.ReadAllLines(LogPath, Encoding.UTF8);
        }

        return lines
            .Reverse()
            .Select(TryParse)
            .Where(static entry => entry is not null)
            .Take(Math.Max(1, maxEntries))
            .Cast<EncoderObservationEntry>()
            .ToList();
    }

    public EncoderPreferenceHint ResolvePreferredEncoders(
        string serial,
        string requestedVideoCodec,
        string requestedAudioCodec,
        bool videoEnabled,
        bool audioEnabled)
    {
        var match = ReadEntries(MaxRetainedEntries)
            .Where(entry =>
                string.Equals(entry.Serial, serial, StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.RequestedVideoCodec, requestedVideoCodec, StringComparison.OrdinalIgnoreCase)
                && string.Equals(entry.RequestedAudioCodec, requestedAudioCodec, StringComparison.OrdinalIgnoreCase)
                && entry.VideoEnabled == videoEnabled
                && entry.AudioEnabled == audioEnabled
                && (!videoEnabled || !string.IsNullOrWhiteSpace(entry.VideoEncoderName))
                && (!audioEnabled || !string.IsNullOrWhiteSpace(entry.AudioEncoderName)))
            .OrderByDescending(entry => entry.Timestamp)
            .FirstOrDefault();

        if (match is null)
        {
            return EncoderPreferenceHint.None;
        }

        return new EncoderPreferenceHint(
            !videoEnabled ? null : match.VideoEncoderName,
            !audioEnabled ? null : match.AudioEncoderName,
            $"encoder-observations:{match.Timestamp:yyyy-MM-ddTHH:mm:sszzz}");
    }

    private void TrimLogFileIfNeeded()
    {
        var lines = File.ReadAllLines(LogPath, Encoding.UTF8);
        if (lines.Length <= MaxRetainedEntries)
        {
            return;
        }

        File.WriteAllLines(LogPath, lines.Skip(lines.Length - MaxRetainedEntries), Encoding.UTF8);
    }

    private static EncoderObservationEntry? TryParse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<EncoderObservationEntry>(line, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}

public readonly record struct EncoderPreferenceHint(
    string? VideoEncoder,
    string? AudioEncoder,
    string Source)
{
    public static EncoderPreferenceHint None => new(null, null, "default");

    public bool HasAnyHint =>
        !string.IsNullOrWhiteSpace(VideoEncoder) || !string.IsNullOrWhiteSpace(AudioEncoder);
}

public sealed class EncoderObservationEntry
{
    public DateTimeOffset Timestamp { get; init; }

    public string SessionId { get; init; } = string.Empty;

    public string Serial { get; init; } = string.Empty;

    public string ProfileId { get; init; } = string.Empty;

    public string ProfileLabel { get; init; } = string.Empty;

    public string ServerDeviceName { get; init; } = string.Empty;

    public string RequestedVideoCodec { get; init; } = string.Empty;

    public string RequestedAudioCodec { get; init; } = string.Empty;

    public string NegotiatedVideoCodec { get; init; } = string.Empty;

    public string NegotiatedAudioCodec { get; init; } = string.Empty;

    public string VideoEncoderName { get; init; } = string.Empty;

    public string AudioEncoderName { get; init; } = string.Empty;

    public bool VideoEnabled { get; init; }

    public bool AudioEnabled { get; init; }

    public string RequestedVideoCodecOptions { get; init; } = string.Empty;

    public string RequestedAudioCodecOptions { get; init; } = string.Empty;

    public string AppliedVideoCodecOptions { get; init; } = string.Empty;

    public string AppliedAudioCodecOptions { get; init; } = string.Empty;

    public string VideoCodecOptionsRules { get; init; } = string.Empty;

    public string AudioCodecOptionsRules { get; init; } = string.Empty;

    public bool ForceAdbForward { get; init; }

    public string PortRange { get; init; } = string.Empty;
}
