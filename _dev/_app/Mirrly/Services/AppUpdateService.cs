using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mirrly.Services;

public sealed class GitHubReleaseInfo
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("prerelease")]
    public bool IsPrerelease { get; set; }

    [JsonPropertyName("draft")]
    public bool IsDraft { get; set; }

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;
}

public sealed class AppUpdateResult
{
    public bool UpdateAvailable { get; set; }
    public bool CheckSucceeded { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public string LatestVersion { get; set; } = string.Empty;
    public bool IsPrerelease { get; set; }
    public string Changelog { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
}

public static class AppUpdateService
{
    public const string CurrentAppVersion = "5.2.1";
    public const string ReleasesPageUrl = "https://github.com/joycecurcirt539-dot/Mirrly/releases";
    private const string ReleasesApiUrl = "https://api.github.com/repos/joycecurcirt539-dot/Mirrly/releases";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    public static AppUpdateResult? LastCheckResult { get; private set; }

    public static event EventHandler<AppUpdateResult>? UpdateStatusChanged;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) MirrlyUpdateChecker");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static async Task<AppUpdateResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var result = new AppUpdateResult
        {
            CurrentVersion = CurrentAppVersion,
            LatestVersion = $"v{CurrentAppVersion}",
            DownloadUrl = ReleasesPageUrl,
        };

        try
        {
            using var response = await SharedHttpClient.GetAsync(ReleasesApiUrl, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                result.CheckSucceeded = false;
                result.StatusText = $"Ошибка подключения к серверу обновлений (HTTP {(int)response.StatusCode})";
                PublishResult(result);
                return result;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var releases = JsonSerializer.Deserialize<GitHubReleaseInfo[]>(json);
            var latestRelease = releases?
                .FirstOrDefault(r => !r.IsDraft && !string.IsNullOrWhiteSpace(r.TagName));

            if (latestRelease is null)
            {
                result.CheckSucceeded = false;
                result.StatusText = "На сервере обновлений не найдено выпусков.";
                PublishResult(result);
                return result;
            }

            result.CheckSucceeded = true;
            result.LatestVersion = latestRelease.TagName.Trim();
            result.IsPrerelease = latestRelease.IsPrerelease;
            result.DownloadUrl = IsSafeReleaseUrl(latestRelease.HtmlUrl)
                ? latestRelease.HtmlUrl
                : ReleasesPageUrl;
            result.Changelog = CleanChangelog(latestRelease.Body);

            if (IsNewerVersion(CurrentAppVersion, result.LatestVersion))
            {
                result.UpdateAvailable = true;
                result.StatusText = result.IsPrerelease
                    ? $"Доступно экспериментальное обновление: {result.LatestVersion}"
                    : $"Доступно стабильное обновление: {result.LatestVersion}";
            }
            else
            {
                result.UpdateAvailable = false;
                result.StatusText = "Установлена актуальная версия приложения.";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result.CheckSucceeded = false;
            result.StatusText = "Проверка обновлений отменена.";
        }
        catch (Exception ex)
        {
            result.CheckSucceeded = false;
            result.StatusText = $"Не удалось проверить обновления: {ex.Message}";
        }

        PublishResult(result);
        return result;
    }

    private static void PublishResult(AppUpdateResult result)
    {
        LastCheckResult = result;
        UpdateStatusChanged?.Invoke(null, result);
    }

    public static bool IsNewerVersion(string currentVer, string latestVer)
    {
        if (string.IsNullOrWhiteSpace(latestVer))
        {
            return false;
        }

        var (currentCoreText, currentPre) = SplitVersionParts(currentVer);
        var (latestCoreText, latestPre) = SplitVersionParts(latestVer);

        if (TryParseComparableVersion(currentCoreText, out var currentCore) &&
            TryParseComparableVersion(latestCoreText, out var latestCore))
        {
            if (latestCore != currentCore)
            {
                return latestCore > currentCore;
            }

            var currentHasPre = !string.IsNullOrEmpty(currentPre);
            var latestHasPre = !string.IsNullOrEmpty(latestPre);
            if (!latestHasPre && currentHasPre)
            {
                return true;
            }

            if (latestHasPre && !currentHasPre)
            {
                return false;
            }

            if (latestHasPre && currentHasPre)
            {
                return string.Compare(latestPre, currentPre, StringComparison.OrdinalIgnoreCase) > 0;
            }

            return false;
        }

        return string.Compare(latestCoreText, currentCoreText, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static (string Core, string Prerelease) SplitVersionParts(string? version)
    {
        var trimmed = (version ?? string.Empty).Trim().TrimStart('v', 'V');
        var dashIndex = trimmed.IndexOf('-');
        if (dashIndex < 0)
        {
            return (trimmed, string.Empty);
        }

        return (trimmed[..dashIndex], trimmed[(dashIndex + 1)..]);
    }

    private static bool TryParseComparableVersion(string coreText, out Version version)
    {
        if (string.IsNullOrWhiteSpace(coreText))
        {
            version = new Version(0, 0);
            return false;
        }

        var normalized = coreText.Contains('.') ? coreText : $"{coreText}.0";
        if (!Version.TryParse(normalized, out var parsed))
        {
            version = new Version(0, 0);
            return false;
        }

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));
        return true;
    }

    public static bool IsSafeReleaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase);
    }

    public static string CleanChangelog(string? rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return "Описание изменений отсутствует.";
        }

        var lines = rawBody.Split(["\r\n", "\n"], StringSplitOptions.None);
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = lines[i].Trim();
        }

        return string.Join(Environment.NewLine, lines).Trim();
    }

    public static string GetEmbeddedCurrentVersionChangelog() =>
        """
        ### Mirrly v5.2.1

        Изменения по сравнению с v5.2.0:
        * **Встроенный центр обновлений**:
          - Добавлена проверка релизов на GitHub (`AppUpdateService`, `MirrlyUpdateConfig`) с сохранением `updates.auto_check` и 7-дневного пропуска версии (`updates.skipped_version`, `updates.skipped_version_utc`) в `mirrly-settings.ini`.
          - В боковую панель, системный трей (`TrayPopupWindow`) и вкладку `Настройки -> Обновления` добавлены статус версии, кнопка ручной проверки, переключатель автопроверки и модальный оверлей со списком изменений (`Markdown` + блоки кода ` ``` `) с закрытием по `Escape` или клику по фону.
        * **Окно и иконка трея**:
          - Кнопка сворачивания в трей в заголовке и виджете трея переведена с иконки загрузки (`&#xE896;`) на `DockBottom` (`&#xE90E;`).
          - Усилено DPI-зависимое ограничение минимального размера главного окна (`1080×640` DIP) и отдельного окна предпросмотра (`280×320` DIP) через `OverlappedPresenter`, `WM_GETMINMAXINFO`, `WM_DPICHANGED` и `AppWindow.Changed`.
        """;
}
