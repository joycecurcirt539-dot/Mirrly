using System.Globalization;

namespace Mirrly.Models;

public sealed record MirrlyUpdateConfig(
    bool AutoCheck,
    string SkippedVersion,
    DateTime? SkippedVersionUtc)
{
    public const string KeyAutoCheck = "updates.auto_check";
    public const string KeySkippedVersion = "updates.skipped_version";
    public const string KeySkippedVersionUtc = "updates.skipped_version_utc";
    public const double SkipCooldownDays = 7.0;

    public static MirrlyUpdateConfig Default { get; } = new(
        AutoCheck: true,
        SkippedVersion: string.Empty,
        SkippedVersionUtc: null);

    public static MirrlyUpdateConfig FromSettings(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || settings.Count == 0)
        {
            return Default;
        }

        var autoCheck = true;
        if (settings.TryGetValue(KeyAutoCheck, out var rawAutoCheck) &&
            !string.IsNullOrWhiteSpace(rawAutoCheck))
        {
            autoCheck = !string.Equals(rawAutoCheck.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        }

        var skippedVersion = settings.TryGetValue(KeySkippedVersion, out var rawSkippedVersion)
            ? rawSkippedVersion?.Trim() ?? string.Empty
            : string.Empty;

        DateTime? skippedVersionUtc = null;
        if (settings.TryGetValue(KeySkippedVersionUtc, out var rawSkippedUtc) &&
            !string.IsNullOrWhiteSpace(rawSkippedUtc) &&
            DateTime.TryParse(
                rawSkippedUtc.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var parsedUtc))
        {
            skippedVersionUtc = parsedUtc;
        }

        return new MirrlyUpdateConfig(autoCheck, skippedVersion, skippedVersionUtc);
    }

    public bool IsVersionSkipped(string? latestVersion, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(latestVersion) ||
            string.IsNullOrWhiteSpace(SkippedVersion) ||
            !SkippedVersionUtc.HasValue)
        {
            return false;
        }

        if (!string.Equals(SkippedVersion.Trim(), latestVersion.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var elapsed = utcNow - SkippedVersionUtc.Value;
        return elapsed.TotalDays >= -1.0 && elapsed.TotalDays < SkipCooldownDays;
    }

    public Dictionary<string, string?> ToSettingsDictionary() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [KeyAutoCheck] = AutoCheck ? "true" : "false",
            [KeySkippedVersion] = SkippedVersion.Trim(),
            [KeySkippedVersionUtc] = SkippedVersionUtc.HasValue
                ? SkippedVersionUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                : string.Empty,
        };
}
