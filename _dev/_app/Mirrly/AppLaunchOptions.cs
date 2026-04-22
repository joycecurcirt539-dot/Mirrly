namespace Mirrly;

public sealed record AppLaunchOptions
{
    public static AppLaunchOptions None { get; } = new();

    public string StartPageTag { get; init; } = string.Empty;

    public bool AutoRunDiagnostics { get; init; }

    public string DiagnosticsMatrix { get; init; } = "quick";

    public int DiagnosticsHoldSeconds { get; init; } = 45;

    public bool CloseOnDiagnosticsCompletion { get; init; }

    public bool ShouldOpenDiagnostics =>
        AutoRunDiagnostics ||
        string.Equals(StartPageTag, "diagnostics", StringComparison.OrdinalIgnoreCase);

    public static AppLaunchOptions Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return None;
        }

        var startPageTag = string.Empty;
        var autoRunDiagnostics = false;
        var diagnosticsMatrix = "quick";
        var diagnosticsHoldSeconds = 45;
        var closeOnCompletion = false;

        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            if (string.Equals(arg, "--diagnostics-autostart", StringComparison.OrdinalIgnoreCase))
            {
                autoRunDiagnostics = true;
                startPageTag = "diagnostics";
                continue;
            }

            if (string.Equals(arg, "--diagnostics-close-on-complete", StringComparison.OrdinalIgnoreCase))
            {
                closeOnCompletion = true;
                continue;
            }

            if (TryReadValue(args, ref index, "--page", out var pageValue))
            {
                startPageTag = NormalizePageTag(pageValue);
                continue;
            }

            if (TryReadValue(args, ref index, "--diagnostics-matrix", out var matrixValue))
            {
                diagnosticsMatrix = NormalizeMatrix(matrixValue);
                continue;
            }

            if (TryReadValue(args, ref index, "--diagnostics-hold-seconds", out var holdValue) &&
                int.TryParse(holdValue, out var parsedHoldSeconds))
            {
                diagnosticsHoldSeconds = Math.Clamp(parsedHoldSeconds, 15, 180);
            }
        }

        return new AppLaunchOptions
        {
            StartPageTag = startPageTag,
            AutoRunDiagnostics = autoRunDiagnostics,
            DiagnosticsMatrix = diagnosticsMatrix,
            DiagnosticsHoldSeconds = diagnosticsHoldSeconds,
            CloseOnDiagnosticsCompletion = closeOnCompletion,
        };
    }

    private static bool TryReadValue(
        string[] args,
        ref int index,
        string option,
        out string value)
    {
        value = string.Empty;
        if (!string.Equals(args[index], option, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (index + 1 >= args.Length)
        {
            return true;
        }

        value = args[++index];
        return true;
    }

    private static string NormalizePageTag(string value) =>
        string.Equals(value, "diagnostics", StringComparison.OrdinalIgnoreCase)
            ? "diagnostics"
            : string.Equals(value, "logs", StringComparison.OrdinalIgnoreCase)
                ? "logs"
                : string.Equals(value, "settings", StringComparison.OrdinalIgnoreCase)
                    ? "settings"
                    : string.Equals(value, "devices", StringComparison.OrdinalIgnoreCase)
                        ? "devices"
                        : string.Equals(value, "wifi", StringComparison.OrdinalIgnoreCase)
                            ? "wifi"
                            : string.Equals(value, "support", StringComparison.OrdinalIgnoreCase)
                                ? "support"
                                : "dashboard";

    private static string NormalizeMatrix(string value) =>
        string.Equals(value, "full", StringComparison.OrdinalIgnoreCase)
            ? "full"
            : "quick";
}
