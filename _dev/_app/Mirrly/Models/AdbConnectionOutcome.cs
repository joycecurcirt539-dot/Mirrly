namespace Mirrly.Models;

public sealed record AdbConnectionOutcome(
    bool Succeeded,
    string Message,
    string Endpoint = "",
    string Serial = "",
    int? ExitCode = null,
    string ConsoleText = "");
