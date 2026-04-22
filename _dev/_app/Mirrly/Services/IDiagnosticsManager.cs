using Mirrly.Models;

namespace Mirrly.Services;

public interface IDiagnosticsManager
{
    string LogPath { get; }

    IReadOnlyList<ErrorLogEntry> ReadEntries(int maxEntries = 300);

    void Clear();

    void OpenLogFile();

    void LogError(
        string source,
        string message,
        Exception? exception = null,
        int? exitCode = null,
        string? details = null);
}
