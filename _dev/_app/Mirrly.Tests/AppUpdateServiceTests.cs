using Mirrly.Models;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class AppUpdateServiceTests
{
    [Theory]
    [InlineData("5.2.0", "v5.2.1", true)]
    [InlineData("5.2.0", "5.3.0", true)]
    [InlineData("5.2.0", "v6.0.0", true)]
    [InlineData("5.2.0-beta.1", "v5.2.0", true)]
    [InlineData("5.2.0", "v5.2.0-beta.1", false)]
    [InlineData("5.2.0", "v5.2.0", false)]
    [InlineData("5.2.0", "5.1.9", false)]
    [InlineData("5.2.0", "", false)]
    public void IsNewerVersion_ComparesVersionsCorrectly(string current, string latest, bool expected)
    {
        Assert.Equal(expected, AppUpdateService.IsNewerVersion(current, latest));
    }

    [Theory]
    [InlineData("https://github.com/joycecurcirt539-dot/Mirrly/releases/tag/v5.3.0", true)]
    [InlineData("https://gist.github.com/example", true)]
    [InlineData("http://github.com/joycecurcirt539-dot/Mirrly/releases", false)]
    [InlineData("https://evil.example.com/Mirrly", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSafeReleaseUrl_AllowsOnlyHttpsGitHubHosts(string? url, bool expected)
    {
        Assert.Equal(expected, AppUpdateService.IsSafeReleaseUrl(url));
    }

    [Fact]
    public void CleanChangelog_TrimsLinesAndHandlesEmptyBody()
    {
        Assert.Equal("Описание изменений отсутствует.", AppUpdateService.CleanChangelog("   \r\n  "));
        var cleaned = AppUpdateService.CleanChangelog("  ### Заголовок  \n  * Пункт 1  \r\n");
        Assert.Equal($"### Заголовок{Environment.NewLine}* Пункт 1", cleaned);
    }

    [Fact]
    public void MirrlyUpdateConfig_ParsesDefaultsAndEnforcesSevenDaySkipCooldown()
    {
        var defaults = MirrlyUpdateConfig.FromSettings(new Dictionary<string, string>());
        Assert.True(defaults.AutoCheck);
        Assert.Equal(string.Empty, defaults.SkippedVersion);
        Assert.Null(defaults.SkippedVersionUtc);

        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var skipped = MirrlyUpdateConfig.FromSettings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [MirrlyUpdateConfig.KeyAutoCheck] = "false",
            [MirrlyUpdateConfig.KeySkippedVersion] = "v5.3.0",
            [MirrlyUpdateConfig.KeySkippedVersionUtc] = now.AddDays(-3).ToString("O"),
        });

        Assert.False(skipped.AutoCheck);
        Assert.True(skipped.IsVersionSkipped("v5.3.0", now));
        Assert.False(skipped.IsVersionSkipped("v5.3.1", now));
        Assert.False(skipped.IsVersionSkipped("v5.3.0", now.AddDays(5))); // 8 days after skip

        var serialized = skipped.ToSettingsDictionary();
        Assert.Equal("false", serialized[MirrlyUpdateConfig.KeyAutoCheck]);
        Assert.Equal("v5.3.0", serialized[MirrlyUpdateConfig.KeySkippedVersion]);
        Assert.False(string.IsNullOrWhiteSpace(serialized[MirrlyUpdateConfig.KeySkippedVersionUtc]));
    }
}
