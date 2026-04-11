using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PhoneDeck.Models;

namespace PhoneDeck.Services;

public sealed class ErrorLogService
{
    private const int MaxRetainedEntries = 1000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _syncRoot = new();

    public ErrorLogService()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var basePath = string.IsNullOrWhiteSpace(localAppData) ? AppContext.BaseDirectory : localAppData;

        LogDirectory = Path.Combine(basePath, "PhoneDeck", "logs");
        LogPath = Path.Combine(LogDirectory, "errors.log");
    }

    public string LogDirectory { get; }

    public string LogPath { get; }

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

        var entry = new ErrorLogEntry
        {
            Timestamp = DateTimeOffset.Now,
            Source = source,
            Message = string.IsNullOrWhiteSpace(message)
                ? exception?.Message ?? "Неизвестная ошибка"
                : message,
            ExceptionType = exception?.GetType().FullName,
            StackTrace = exception?.ToString(),
            Details = details,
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
                .Cast<ErrorLogEntry>()
                .ToList();
        }
        catch (Exception ex)
        {
            return
            [
                new ErrorLogEntry
                {
                    Timestamp = DateTimeOffset.Now,
                    Source = "ErrorLogService",
                    Message = $"Не удалось прочитать лог ошибок: {ex.Message}",
                    ExceptionType = ex.GetType().FullName,
                    StackTrace = ex.ToString(),
                }
            ];
        }
    }

    public void Clear()
    {
        Directory.CreateDirectory(LogDirectory);
        lock (_syncRoot)
        {
            File.WriteAllText(LogPath, string.Empty, Encoding.UTF8);
        }
    }

    public void OpenLogFile()
    {
        Directory.CreateDirectory(LogDirectory);
        if (!File.Exists(LogPath))
        {
            File.WriteAllText(LogPath, string.Empty, Encoding.UTF8);
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = LogPath,
            UseShellExecute = true,
        });
    }

    private bool TryAppend(ErrorLogEntry entry)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            var line = JsonSerializer.Serialize(entry, JsonOptions);

            lock (_syncRoot)
            {
                File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8);
                TrimLogFileIfNeeded();
            }

            return true;
        }
        catch
        {
            return false;
        }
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
