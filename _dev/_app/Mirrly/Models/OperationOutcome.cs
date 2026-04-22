namespace Mirrly.Models;

public sealed record OperationOutcome(bool Succeeded, string Message, int? ExitCode = null, string? OutputPath = null);
