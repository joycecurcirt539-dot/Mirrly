using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Mirrly.Models;

namespace Mirrly.Services;

public sealed class ErrorLogService
{
    private const int MaxRetainedEntries = 1000;
    private const int TrimBatchSlack = 200;
    private const long DefaultMaxLogBytes = 4L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _syncRoot = new();
    private readonly int _maxRetainedEntries;
    private readonly int _trimTriggerEntries;
    private readonly long _maxLogBytes;
    private int _knownEntryCount = -1;
    private int _compactionCount;
    private int _lineScanCount;

    public ErrorLogService()
        : this(
            Path.Combine(RuntimeBootstrapService.GetRuntimeRootPath(), "logs"),
            MaxRetainedEntries,
            TrimBatchSlack,
            DefaultMaxLogBytes)
    {
    }

    internal ErrorLogService(
        string logDirectory,
        int maxRetainedEntries = MaxRetainedEntries,
        int trimBatchSlack = TrimBatchSlack,
        long maxLogBytes = DefaultMaxLogBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRetainedEntries);
        ArgumentOutOfRangeException.ThrowIfNegative(trimBatchSlack);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLogBytes);

        LogDirectory = logDirectory;
        LogPath = Path.Combine(LogDirectory, "errors.log");
        _maxRetainedEntries = maxRetainedEntries;
        _trimTriggerEntries = checked(maxRetainedEntries + trimBatchSlack);
        _maxLogBytes = maxLogBytes;
    }

    public string LogDirectory { get; }

    public string LogPath { get; }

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

    public event EventHandler<ErrorLogEntry>? EntryWritten;

    public void LogError(
        string source,
        string message,
        Exception? exception = null,
        int? exitCode = null,
        string? details = null)
    {
        if (string.IsNullOrWhiteSpace(message) && exception is null)
        {
            return;
        }

        var rawMessage = string.IsNullOrWhiteSpace(message)
            ? exception?.Message ?? "Неизвестная ошибка"
            : message;

        var entry = new ErrorLogEntry
        {
            Timestamp = DateTimeOffset.Now,
            Source = SensitiveDataMasker.Mask(source),
            Message = SensitiveDataMasker.Mask(rawMessage),
            ExceptionType = exception?.GetType().FullName,
            StackTrace = SensitiveDataMasker.MaskOrNull(exception?.ToString()),
            Details = SensitiveDataMasker.MaskOrNull(details),
            ExitCode = exitCode,
        };

        if (!TryAppend(entry))
        {
            return;
        }

        try
        {
            EntryWritten?.Invoke(this, entry);
        }
        catch
        {
            // Logging must never create a second app failure.
        }
    }

    public IReadOnlyList<ErrorLogEntry> ReadEntries(int maxEntries = 300)
    {
        try
        {
            var limit = Math.Max(1, maxEntries);
            var recent = new Queue<ErrorLogEntry>(Math.Min(limit, 32));

            lock (_syncRoot)
            {
                if (!File.Exists(LogPath))
                {
                    return [];
                }

                foreach (var line in File.ReadLines(LogPath, Encoding.UTF8))
                {
                    var entry = TryParse(line);
                    if (entry is null)
                    {
                        continue;
                    }

                    if (recent.Count == limit)
                    {
                        recent.Dequeue();
                    }

                    recent.Enqueue(entry);
                }
            }

            var result = recent.ToList();
            result.Reverse();
            return result;
        }
        catch (Exception ex)
        {
            return
            [
                new ErrorLogEntry
                {
                    Timestamp = DateTimeOffset.Now,
                    Source = "ErrorLogService",
                    Message = SensitiveDataMasker.Mask($"Не удалось прочитать лог ошибок: {ex.Message}"),
                    ExceptionType = ex.GetType().FullName,
                    StackTrace = SensitiveDataMasker.MaskOrNull(ex.ToString()),
                }
            ];
        }
    }

    public void Clear()
    {
        Directory.CreateDirectory(LogDirectory);
        lock (_syncRoot)
        {
            File.WriteAllText(LogPath, string.Empty, Utf8NoBom);
            _knownEntryCount = 0;
        }
    }

    public void OpenLogFile()
    {
        Directory.CreateDirectory(LogDirectory);
        lock (_syncRoot)
        {
            if (!File.Exists(LogPath))
            {
                File.WriteAllText(LogPath, string.Empty, Utf8NoBom);
                _knownEntryCount = 0;
            }
        }

        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = LogPath,
            UseShellExecute = true,
        });
    }

    private bool TryAppend(ErrorLogEntry entry)
    {
        try
        {
            var payloadText = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
            var payloadBytes = Utf8NoBom.GetBytes(payloadText);

            lock (_syncRoot)
            {
                if (!Directory.Exists(LogDirectory))
                {
                    Directory.CreateDirectory(LogDirectory);
                }

                long fileLength;
                using (var stream = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 4096))
                {
                    stream.Write(payloadBytes, 0, payloadBytes.Length);
                    fileLength = stream.Position;
                }

                if (_knownEntryCount < 0)
                {
                    _knownEntryCount = fileLength == payloadBytes.Length
                        ? 1
                        : CountLinesStreamingLocked(LogPath);
                }
                else
                {
                    _knownEntryCount++;
                }

                if (_knownEntryCount >= _trimTriggerEntries || fileLength >= _maxLogBytes)
                {
                    CompactLogFileLocked(fileLength);
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private int CountLinesStreamingLocked(string path)
    {
        _lineScanCount++;

        var count = 0;
        var buffer = new byte[4096];
        var lastByteWasNewline = true;
        long totalBytes = 0;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096, FileOptions.SequentialScan);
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
        var retained = new Queue<(string Line, int ByteLength)>(Math.Min(_maxRetainedEntries, 128));
        var totalLines = 0;
        long retainedBytes = 0;

        foreach (var line in File.ReadLines(LogPath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            totalLines++;
            var lineBytes = Utf8NoBom.GetByteCount(line) + newlineByteCount;

            if (retained.Count == _maxRetainedEntries)
            {
                var dropped = retained.Dequeue();
                retainedBytes -= dropped.ByteLength;
            }

            retained.Enqueue((line, lineBytes));
            retainedBytes += lineBytes;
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

        var tempPath = Path.Combine(LogDirectory, $"errors.log.{Guid.NewGuid():N}.tmp");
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

    private static ErrorLogEntry? TryParse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ErrorLogEntry>(line, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
