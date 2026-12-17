using System.Text;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class EncoderObservationLogServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public EncoderObservationLogServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mirrly-tests-encoder-obs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void AppendAndResolvePreferredEncoders_UsesInMemoryCacheWithoutReReadingDisk()
    {
        var logDir = Path.Combine(_tempRoot, "logs-cache");
        var service = new EncoderObservationLogService(logDir, errorLog: null, maxRetainedEntries: 20, trimBatchSlack: 10);

        var t0 = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        service.Append(CreateEntry("DEV-1", "h264", "opus", "c2.qti.avc.encoder.old", "c2.android.opus.encoder", t0));
        service.Append(CreateEntry("DEV-1", "h264", "opus", "c2.qti.avc.encoder.new", "c2.android.opus.encoder", t0));
        service.Append(CreateEntry("DEV-1", "h264", "opus", "c2.qti.avc.encoder.stale", "c2.android.opus.encoder", t0.AddMinutes(-5)));

        var firstHint = service.ResolvePreferredEncoders("dev-1", "H264", "OPUS", videoEnabled: true, audioEnabled: true);
        var secondHint = service.ResolvePreferredEncoders("DEV-1", "h264", "opus", videoEnabled: true, audioEnabled: true);
        var recent = service.ReadEntries(10);

        Assert.True(firstHint.HasAnyHint);
        Assert.Equal("c2.qti.avc.encoder.new", firstHint.VideoEncoder);
        Assert.Equal("c2.android.opus.encoder", firstHint.AudioEncoder);
        Assert.Equal(firstHint, secondHint);
        Assert.Equal(3, recent.Count);
        Assert.Equal(0, service.DiskReadCount);
        Assert.Equal(0, service.CompactionCount);
        Assert.Equal(0, service.LineScanCount);
    }

    [Fact]
    public void Append_BatchesCompactionAndEnforcesRetentionAtomically()
    {
        var logDir = Path.Combine(_tempRoot, "logs-compact");
        var service = new EncoderObservationLogService(logDir, errorLog: null, maxRetainedEntries: 10, trimBatchSlack: 5);
        var baseTime = new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero);

        for (var i = 1; i <= 14; i++)
        {
            service.Append(CreateEntry("DEV-COMPACT", "h265", "aac", $"enc-{i}", $"aud-{i}", baseTime.AddSeconds(i)));
        }

        Assert.Equal(0, service.CompactionCount);

        service.Append(CreateEntry("DEV-COMPACT", "h265", "aac", "enc-15", "aud-15", baseTime.AddSeconds(15)));

        Assert.Equal(1, service.CompactionCount);
        Assert.Empty(Directory.GetFiles(logDir, "*.tmp"));

        var diskLines = File.ReadAllLines(service.LogPath, Encoding.UTF8);
        Assert.Equal(10, diskLines.Length);

        var entries = service.ReadEntries(50);
        Assert.Equal(10, entries.Count);
        Assert.Equal("enc-15", entries[0].VideoEncoderName);
        Assert.Equal("enc-6", entries[^1].VideoEncoderName);

        var hint = service.ResolvePreferredEncoders("DEV-COMPACT", "h265", "aac", videoEnabled: true, audioEnabled: true);
        Assert.Equal("enc-15", hint.VideoEncoder);
    }

    [Fact]
    public void ResolvePreferredEncoders_ReloadsOnceFromExistingFileAndDetectsExternalModification()
    {
        var logDir = Path.Combine(_tempRoot, "logs-reload");
        var writer = new EncoderObservationLogService(logDir);
        var t0 = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        writer.Append(CreateEntry("DEV-EXT", "h264", "opus", "c2.initial", "c2.opus.initial", t0));

        var reader = new EncoderObservationLogService(logDir);
        var hint1 = reader.ResolvePreferredEncoders("DEV-EXT", "h264", "opus", videoEnabled: true, audioEnabled: true);
        var hint2 = reader.ResolvePreferredEncoders("DEV-EXT", "h264", "opus", videoEnabled: true, audioEnabled: true);

        Assert.Equal("c2.initial", hint1.VideoEncoder);
        Assert.Equal("c2.initial", hint2.VideoEncoder);
        Assert.Equal(1, reader.DiskReadCount);

        var externalWriter = new EncoderObservationLogService(logDir);
        externalWriter.Append(CreateEntry("DEV-EXT", "h264", "opus", "c2.updated", "c2.opus.updated", t0.AddSeconds(30)));

        var hint3 = reader.ResolvePreferredEncoders("DEV-EXT", "h264", "opus", videoEnabled: true, audioEnabled: true);
        Assert.Equal("c2.updated", hint3.VideoEncoder);
        Assert.Equal(2, reader.DiskReadCount);
    }

    [Fact]
    public void StorageErrors_AreHandledSafelyWithoutThrowingAndPreserveInMemoryFallback()
    {
        var errorDir = Path.Combine(_tempRoot, "error-log");
        var errorLog = new ErrorLogService(errorDir);

        // Case A: Exclusively locked encoder-observations.log
        var lockedLogDir = Path.Combine(_tempRoot, "logs-locked");
        Directory.CreateDirectory(lockedLogDir);
        var lockedLogPath = Path.Combine(lockedLogDir, "encoder-observations.log");
        File.WriteAllText(lockedLogPath, string.Empty, Encoding.UTF8);

        var lockedService = new EncoderObservationLogService(lockedLogDir, errorLog);
        var t0 = new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero);
        var fallbackEntry = CreateEntry("DEV-LOCK", "h264", "opus", "c2.memory.fallback", "c2.opus.fallback", t0);

        using (var _ = new FileStream(lockedLogPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(lockedService.TryAppend(fallbackEntry));
            var readFallback = lockedService.ReadEntries(10);
            var hintFallback = lockedService.ResolvePreferredEncoders("DEV-LOCK", "h264", "opus", videoEnabled: true, audioEnabled: true);

            Assert.Single(readFallback);
            Assert.Equal("c2.memory.fallback", readFallback[0].VideoEncoderName);
            Assert.Equal("c2.memory.fallback", hintFallback.VideoEncoder);
        }

        Assert.True(lockedService.StorageErrorCount >= 1);

        // Case B: Uncreatable log directory (file occupies the path of LogDirectory)
        var blockingFile = Path.Combine(_tempRoot, "file-not-dir");
        File.WriteAllText(blockingFile, "occupied", Encoding.UTF8);
        var brokenService = new EncoderObservationLogService(blockingFile, errorLog);

        brokenService.Append(CreateEntry("DEV-BROKEN", "av1", "opus", "c2.av1.mem", "c2.opus.mem", t0));
        var brokenRead = brokenService.ReadEntries(10);
        var brokenHint = brokenService.ResolvePreferredEncoders("DEV-BROKEN", "av1", "opus", videoEnabled: true, audioEnabled: true);

        Assert.Single(brokenRead);
        Assert.Equal("c2.av1.mem", brokenHint.VideoEncoder);
        Assert.True(brokenService.StorageErrorCount >= 1);
        Assert.NotEmpty(errorLog.ReadEntries(20));
    }

    [Fact]
    public void ReadEntries_IgnoresMalformedJsonLinesAndReturnsNewestFirst()
    {
        var logDir = Path.Combine(_tempRoot, "logs-corrupt");
        Directory.CreateDirectory(logDir);
        var service = new EncoderObservationLogService(logDir);
        var baseTime = new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero);

        service.Append(CreateEntry("DEV-C", "h264", "opus", "enc-first", "aud-first", baseTime));
        File.AppendAllLines(service.LogPath, ["{broken-json", "   ", "{\"serial\":123}"], Encoding.UTF8);
        service.Append(CreateEntry("DEV-C", "h264", "opus", "enc-last", "aud-last", baseTime.AddSeconds(10)));

        var entries = service.ReadEntries(10);
        Assert.Equal(2, entries.Count);
        Assert.Equal("enc-last", entries[0].VideoEncoderName);
        Assert.Equal("enc-first", entries[1].VideoEncoderName);
    }

    private static EncoderObservationEntry CreateEntry(
        string serial,
        string reqVideo,
        string reqAudio,
        string videoEncoder,
        string audioEncoder,
        DateTimeOffset timestamp) =>
        new()
        {
            Timestamp = timestamp,
            SessionId = Guid.NewGuid().ToString("N"),
            Serial = serial,
            ProfileId = "standard",
            ProfileLabel = "Стандартный",
            RequestedVideoCodec = reqVideo,
            RequestedAudioCodec = reqAudio,
            NegotiatedVideoCodec = reqVideo,
            NegotiatedAudioCodec = reqAudio,
            VideoEncoderName = videoEncoder,
            AudioEncoderName = audioEncoder,
            VideoEnabled = true,
            AudioEnabled = true,
        };

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp directory.
        }
    }
}
