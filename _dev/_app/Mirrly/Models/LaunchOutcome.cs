namespace Mirrly.Models;

public sealed record LaunchOutcome(
    bool Succeeded,
    string Message,
    int? ExitCode = null,
    string CommandText = "",
    string ConsoleText = "");
