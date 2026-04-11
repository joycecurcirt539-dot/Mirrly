namespace PhoneDeck.Models;

public sealed record LaunchOutcome(bool Succeeded, string Message, int? ExitCode = null);
