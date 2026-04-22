using Mirrly.Models;

namespace Mirrly.Services;

public sealed class RuntimeDiagnosticsManager : IDiagnosticsManager
{
    private readonly ErrorLogService _errorLog;

    public RuntimeDiagnosticsManager(ErrorLogService errorLog)
    {
        _errorLog = errorLog;
    }

    public string LogPath => _errorLog.LogPath;

    public IReadOnlyList<ErrorLogEntry> ReadEntries(int maxEntries = 300) =>
        _errorLog.ReadEntries(maxEntries);

    public void Clear() => _errorLog.Clear();

    public void OpenLogFile() => _errorLog.OpenLogFile();

    public void LogError(
        string source,
        string message,
        Exception? exception = null,
        int? exitCode = null,
        string? details = null) =>
        _errorLog.LogError(source, message, exception, exitCode, details);
}
