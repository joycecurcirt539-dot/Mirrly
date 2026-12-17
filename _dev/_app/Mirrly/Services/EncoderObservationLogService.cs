using System.Security;
using System.Text;
using System.Text.Json;

namespace Mirrly.Services;

public sealed class EncoderObservationLogService
{
    private const int MaxRetainedEntries = 2000;
    private const int TrimBatchSlack = 250;
    private const long DefaultMaxLogBytes = 4L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _syncRoot = new();
    private readonly ErrorLogService? _errorLog;
    private readonly int _maxRetainedEntries;
    private readonly int _trimTriggerEntries;
    private readonly long _maxLogBytes;

    private readonly List<EncoderObservationEntry> _cachedEntries = [];
    private readonly List<EncoderObservationEntry> _memoryOnlyEntries = [];
    private readonly Dictionary<EncoderPreferenceKey, EncoderObservationEntry> _preferredIndex =
        new(EncoderPreferenceKeyComparer.Instance);

    private bool _cacheLoaded;
    private bool _cachedFileExists;
    private long _cachedFileLength;
    private DateTime _cachedLastWriteTimeUtc;
    private int _knownEntryCount = -1;
    private int _diskReadCount;
    private int _compactionCount;
    private int _lineScanCount;
    private int _storageErrorCount;

    public EncoderObservationLogService()
        : this(
            Path.Combine(RuntimeBootstrapService.GetRuntimeRootPath(), "logs"),
            errorLog: null,
            MaxRetainedEntries,
            TrimBatchSlack,
            DefaultMaxLogBytes)
    {
    }

    public EncoderObservationLogService(ErrorLogService? errorLog)
        : this(
            Path.Combine(RuntimeBootstrapService.GetRuntimeRootPath(), "logs"),
            errorLog,
            MaxRetainedEntries,
            TrimBatchSlack,
            DefaultMaxLogBytes)
    {
    }

    internal EncoderObservationLogService(
        string logDirectory,
        ErrorLogService? errorLog = null,
        int maxRetainedEntries = MaxRetainedEntries,
        int trimBatchSlack = TrimBatchSlack,
        long maxLogBytes = DefaultMaxLogBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRetainedEntries);
        ArgumentOutOfRangeException.ThrowIfNegative(trimBatchSlack);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLogBytes);

        LogDirectory = logDirectory;
        LogPath = Path.Combine(LogDirectory, "encoder-observations.log");
        _errorLog = errorLog;
        _maxRetainedEntries = maxRetainedEntries;
        _trimTriggerEntries = checked(maxRetainedEntries + trimBatchSlack);
        _maxLogBytes = maxLogBytes;
    }

    public string LogDirectory { get; }

    public string LogPath { get; }

    internal int DiskReadCount
    {
        get
        {
            lock (_syncRoot)
            {
                return _diskReadCount;
            }
        }
    }

    internal int CompactionCount
    {
        get
        {
            lock (_syncRoot)
            {
                return _compactionCount;
            }
        }
    }

    internal int LineScanCount
    {
        get
        {
            lock (_syncRoot)
            {
                return _lineScanCount;
            }
        }
    }

    internal int StorageErrorCount
    {
        get
        {
            lock (_syncRoot)
            {
                return _storageErrorCount;
            }
        }
    }

    public void Append(EncoderObservationEntry entry) => _ = TryAppend(entry);

    internal bool TryAppend(EncoderObservationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var payloadText = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
        var payloadBytes = Utf8NoBom.GetBytes(payloadText);

        lock (_syncRoot)
        {
            var addedToCache = false;
            try
            {
                if (!Directory.Exists(LogDirectory))
                {
                    Directory.CreateDirectory(LogDirectory);
                }

                var existedBefore = File.Exists(LogPath);
                long fileLength;
                using (var stream = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 4096))
                {
                    stream.Write(payloadBytes, 0, payloadBytes.Length);
                    fileLength = stream.Position;
                }

                var isBrandNewFile = !existedBefore || fileLength == payloadBytes.Length;
                if (isBrandNewFile)
                {
                    _knownEntryCount = 1;
                    _cachedEntries.Clear();
                    _cachedEntries.Add(entry);
                    _preferredIndex.Clear();
                    IndexPreferredEntryLocked(entry);
                    if (_memoryOnlyEntries.Count > 0)
                    {
                        foreach (var pending in _memoryOnlyEntries)
                        {
                            AddEntryToBoundedCacheLocked(pending);
                            IndexPreferredEntryLocked(pending);
                        }
                    }

                    _cacheLoaded = true;
                    addedToCache = true;
                }
                else
                {
                    if (_knownEntryCount < 0)
                    {
                        _knownEntryCount = CountLinesStreamingLocked(LogPath);
                    }
                    else
                    {
                        _knownEntryCount++;
                    }

                    if (_cacheLoaded)
                    {
                        AddEntryToBoundedCacheLocked(entry);
                        IndexPreferredEntryLocked(entry);
                        addedToCache = true;
                    }
                }

                if (_knownEntryCount >= _trimTriggerEntries || fileLength >= _maxLogBytes)
                {
                    CompactLogFileLocked(fileLength);
                }

                UpdateFileStampLocked();
                return true;
            }
            catch (Exception ex) when (IsRecoverableFileSystemException(ex))
            {
                if (!addedToCache)
                {
                    PreserveInMemoryEntryOnFailureLocked(entry);
                }

                HandleStorageFailureLocked("Не удалось записать наблюдение кодеков в журнал.", ex);
                return false;
            }
        }
    }

    public IReadOnlyList<EncoderObservationEntry> ReadEntries(int maxEntries = 300)
    {
        var limit = Math.Max(1, maxEntries);

        lock (_syncRoot)
        {
            try
            {
                EnsureCacheLoadedLocked();
                return BuildRecentEntriesLocked(limit);
            }
            catch (Exception ex) when (IsRecoverableFileSystemException(ex))
            {
                HandleStorageFailureLocked("Не удалось прочитать журнал encoder-наблюдений.", ex);
                return BuildFallbackEntriesLocked(limit);
            }
        }
    }

    public EncoderPreferenceHint ResolvePreferredEncoders(
        string serial,
        string requestedVideoCodec,
        string requestedAudioCodec,
        bool videoEnabled,
        bool audioEnabled)
    {
        if (string.IsNullOrWhiteSpace(serial) || (!videoEnabled && !audioEnabled))
        {
            return EncoderPreferenceHint.None;
        }

        var key = new EncoderPreferenceKey(
            serial,
            requestedVideoCodec ?? string.Empty,
            requestedAudioCodec ?? string.Empty,
            videoEnabled,
            audioEnabled);

        lock (_syncRoot)
        {
            EncoderObservationEntry? match = null;
            try
            {
                EnsureCacheLoadedLocked();
                _preferredIndex.TryGetValue(key, out match);
            }
            catch (Exception ex) when (IsRecoverableFileSystemException(ex))
            {
                HandleStorageFailureLocked("Не удалось подобрать предпочтительный энкодер из журнала.", ex);
                match = ResolveFallbackEntryLocked(key);
            }

            if (match is null)
            {
                return EncoderPreferenceHint.None;
            }

            return new EncoderPreferenceHint(
                !videoEnabled ? null : match.VideoEncoderName,
                !audioEnabled ? null : match.AudioEncoderName,
                $"encoder-observations:{match.Timestamp:yyyy-MM-ddTHH:mm:sszzz}");
        }
    }

    private void EnsureCacheLoadedLocked()
    {
        var fileInfo = new FileInfo(LogPath);
        var exists = fileInfo.Exists;
        var length = exists ? fileInfo.Length : 0L;
        var lastWriteUtc = exists ? fileInfo.LastWriteTimeUtc : DateTime.MinValue;

        if (_cacheLoaded &&
            _cachedFileExists == exists &&
            _cachedFileLength == length &&
            _cachedLastWriteTimeUtc == lastWriteUtc)
        {
            return;
        }

        var loaded = new Queue<EncoderObservationEntry>(Math.Min(_maxRetainedEntries, 128));
        var parsedCount = 0;

        if (exists)
        {
            _diskReadCount++;

            using var stream = new FileStream(
                LogPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 4096,
                FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (reader.ReadLine() is { } line)
            {
                var parsed = TryParse(line);
                if (parsed is null)
                {
                    continue;
                }

                parsedCount++;
                if (loaded.Count == _maxRetainedEntries)
                {
                    loaded.Dequeue();
                }

                loaded.Enqueue(parsed);
            }
        }

        _cachedEntries.Clear();
        _cachedEntries.AddRange(loaded);

        if (_memoryOnlyEntries.Count > 0)
        {
            foreach (var pending in _memoryOnlyEntries)
            {
                AddEntryToBoundedCacheLocked(pending);
            }
        }

        RebuildPreferredIndexLocked();
        _knownEntryCount = exists ? parsedCount : _memoryOnlyEntries.Count;
        _cachedFileExists = exists;
        _cachedFileLength = length;
        _cachedLastWriteTimeUtc = lastWriteUtc;
        _cacheLoaded = true;
    }

    private int CountLinesStreamingLocked(string path)
    {
        _lineScanCount++;

        var count = 0;
        var buffer = new byte[4096];
        var lastByteWasNewline = true;
        long totalBytes = 0;

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 4096,
            FileOptions.SequentialScan);
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            totalBytes += read;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                {
                    count++;
                }
            }

            lastByteWasNewline = buffer[read - 1] == (byte)'\n';
        }

        if (totalBytes > 0 && !lastByteWasNewline)
        {
            count++;
        }

        return count;
    }

    private void CompactLogFileLocked(long currentFileLength)
    {
        _compactionCount++;

        var newlineByteCount = Utf8NoBom.GetByteCount(Environment.NewLine);
        var retained = new Queue<(string Line, int ByteLength, EncoderObservationEntry? Entry)>(Math.Min(_maxRetainedEntries, 128));
        var totalLines = 0;
        long retainedBytes = 0;

        using (var readStream = new FileStream(
                   LogPath,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.ReadWrite,
                   bufferSize: 8192,
                   FileOptions.SequentialScan))
        using (var reader = new StreamReader(readStream, Encoding.UTF8))
        {
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                totalLines++;
                var lineBytes = Utf8NoBom.GetByteCount(line) + newlineByteCount;
                var parsed = TryParse(line);

                if (retained.Count == _maxRetainedEntries)
                {
                    var dropped = retained.Dequeue();
                    retainedBytes -= dropped.ByteLength;
                }

                retained.Enqueue((line, lineBytes, parsed));
                retainedBytes += lineBytes;
            }
        }

        if (currentFileLength >= _maxLogBytes)
        {
            var targetBytes = Math.Max(1024L, _maxLogBytes / 2);
            while (retained.Count > 1 && retainedBytes > targetBytes)
            {
                var dropped = retained.Dequeue();
                retainedBytes -= dropped.ByteLength;
            }
        }
        else if (totalLines <= _maxRetainedEntries)
        {
            _knownEntryCount = totalLines;
            return;
        }

        var tempPath = Path.Combine(LogDirectory, $"encoder-observations.log.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var tempStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 8192))
            using (var writer = new StreamWriter(tempStream, Utf8NoBom))
            {
                foreach (var item in retained)
                {
                    writer.WriteLine(item.Line);
                }

                writer.Flush();
                tempStream.Flush(flushToDisk: true);
            }

            if (File.Exists(LogPath))
            {
                File.Replace(tempPath, LogPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, LogPath, overwrite: true);
            }

            _knownEntryCount = retained.Count;

            if (_cacheLoaded)
            {
                _cachedEntries.Clear();
                foreach (var item in retained)
                {
                    if (item.Entry is not null)
                    {
                        _cachedEntries.Add(item.Entry);
                    }
                }

                if (_memoryOnlyEntries.Count > 0)
                {
                    foreach (var pending in _memoryOnlyEntries)
                    {
                        AddEntryToBoundedCacheLocked(pending);
                    }
                }

                RebuildPreferredIndexLocked();
            }
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup errors.
            }

            throw;
        }
    }

    private void UpdateFileStampLocked()
    {
        var fileInfo = new FileInfo(LogPath);
        _cachedFileExists = fileInfo.Exists;
        _cachedFileLength = fileInfo.Exists ? fileInfo.Length : 0L;
        _cachedLastWriteTimeUtc = fileInfo.Exists ? fileInfo.LastWriteTimeUtc : DateTime.MinValue;
    }

    private void AddEntryToBoundedCacheLocked(EncoderObservationEntry entry)
    {
        if (_cachedEntries.Count >= _maxRetainedEntries)
        {
            var overflow = _cachedEntries.Count - _maxRetainedEntries + 1;
            _cachedEntries.RemoveRange(0, overflow);
        }

        _cachedEntries.Add(entry);
    }

    private void RebuildPreferredIndexLocked()
    {
        _preferredIndex.Clear();
        foreach (var entry in _cachedEntries)
        {
            IndexPreferredEntryLocked(entry);
        }
    }

    private void IndexPreferredEntryLocked(EncoderObservationEntry entry)
    {
        if (!IsPreferenceCandidate(entry))
        {
            return;
        }

        var key = CreateKey(entry);
        if (!_preferredIndex.TryGetValue(key, out var existing) || entry.Timestamp >= existing.Timestamp)
        {
            _preferredIndex[key] = entry;
        }
    }

    private void PreserveInMemoryEntryOnFailureLocked(EncoderObservationEntry entry)
    {
        if (_memoryOnlyEntries.Count >= _maxRetainedEntries)
        {
            _memoryOnlyEntries.RemoveAt(0);
        }

        _memoryOnlyEntries.Add(entry);

        if (_cacheLoaded)
        {
            AddEntryToBoundedCacheLocked(entry);
        }

        IndexPreferredEntryLocked(entry);
    }

    private IReadOnlyList<EncoderObservationEntry> BuildRecentEntriesLocked(int limit)
    {
        if (_cachedEntries.Count == 0)
        {
            return [];
        }

        var count = Math.Min(limit, _cachedEntries.Count);
        var result = new List<EncoderObservationEntry>(count);
        for (var i = _cachedEntries.Count - 1; i >= 0 && result.Count < count; i--)
        {
            result.Add(_cachedEntries[i]);
        }

        return result;
    }

    private IReadOnlyList<EncoderObservationEntry> BuildFallbackEntriesLocked(int limit)
    {
        if (_cachedEntries.Count > 0)
        {
            return BuildRecentEntriesLocked(limit);
        }

        if (_memoryOnlyEntries.Count == 0)
        {
            return [];
        }

        var count = Math.Min(limit, _memoryOnlyEntries.Count);
        var result = new List<EncoderObservationEntry>(count);
        for (var i = _memoryOnlyEntries.Count - 1; i >= 0 && result.Count < count; i--)
        {
            result.Add(_memoryOnlyEntries[i]);
        }

        return result;
    }

    private EncoderObservationEntry? ResolveFallbackEntryLocked(EncoderPreferenceKey key)
    {
        if (_preferredIndex.TryGetValue(key, out var indexed))
        {
            return indexed;
        }

        EncoderObservationEntry? best = null;
        foreach (var entry in _memoryOnlyEntries)
        {
            if (!IsPreferenceCandidate(entry) || !EncoderPreferenceKeyComparer.Instance.Equals(CreateKey(entry), key))
            {
                continue;
            }

            if (best is null || entry.Timestamp >= best.Timestamp)
            {
                best = entry;
            }
        }

        return best;
    }

    private void HandleStorageFailureLocked(string message, Exception exception)
    {
        _storageErrorCount++;
        try
        {
            _errorLog?.LogError("Encoder observations", message, exception, details: LogPath);
        }
        catch
        {
            // Logging failures must never break caller execution.
        }
    }

    private static bool IsRecoverableFileSystemException(Exception exception) =>
        exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or PathTooLongException
            or SecurityException;

    private static bool IsPreferenceCandidate(EncoderObservationEntry entry) =>
        !string.IsNullOrWhiteSpace(entry.Serial)
        && (entry.VideoEnabled || entry.AudioEnabled)
        && (!entry.VideoEnabled || !string.IsNullOrWhiteSpace(entry.VideoEncoderName))
        && (!entry.AudioEnabled || !string.IsNullOrWhiteSpace(entry.AudioEncoderName));

    private static EncoderPreferenceKey CreateKey(EncoderObservationEntry entry) =>
        new(
            entry.Serial,
            entry.RequestedVideoCodec ?? string.Empty,
            entry.RequestedAudioCodec ?? string.Empty,
            entry.VideoEnabled,
            entry.AudioEnabled);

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

    private readonly record struct EncoderPreferenceKey(
        string Serial,
        string RequestedVideoCodec,
        string RequestedAudioCodec,
        bool VideoEnabled,
        bool AudioEnabled);

    private sealed class EncoderPreferenceKeyComparer : IEqualityComparer<EncoderPreferenceKey>
    {
        public static readonly EncoderPreferenceKeyComparer Instance = new();

        public bool Equals(EncoderPreferenceKey x, EncoderPreferenceKey y) =>
            x.VideoEnabled == y.VideoEnabled
            && x.AudioEnabled == y.AudioEnabled
            && string.Equals(x.Serial, y.Serial, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.RequestedVideoCodec, y.RequestedVideoCodec, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.RequestedAudioCodec, y.RequestedAudioCodec, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(EncoderPreferenceKey obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Serial ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.RequestedVideoCodec ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.RequestedAudioCodec ?? string.Empty),
                obj.VideoEnabled,
                obj.AudioEnabled);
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
