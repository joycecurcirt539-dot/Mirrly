using System.Globalization;

namespace Mirrly.Models;

public sealed class DeviceInventoryItem
{
    public string InventoryId { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Subtitle { get; set; } = string.Empty;

    public string StatusLabel { get; set; } = "Неизвестно";

    public string ConnectionLabel { get; set; } = string.Empty;

    public string SourceLabel { get; set; } = string.Empty;

    public string Endpoint { get; set; } = string.Empty;

    public string Serial { get; set; } = string.Empty;

    public string StableIdentity { get; set; } = string.Empty;

    public string LastResult { get; set; } = string.Empty;

    public DateTimeOffset? FirstSeenAt { get; set; }

    public DateTimeOffset? LastSeenAt { get; set; }

    public DateTimeOffset? LastAttemptAt { get; set; }

    public bool IsCurrent { get; set; }

    public bool IsAvailable { get; set; }

    public bool IsRemembered { get; set; }

    public bool IsMdns { get; set; }

    public bool CanConnect { get; set; }

    public bool CanLaunch { get; set; }

    public int StatusRank { get; set; } = 50;

    public string ActionLabel => CanLaunch ? "Запустить" : CanConnect ? "Подключить" : "Недоступно";

    public string AvailabilityLabel => IsAvailable ? "Сейчас доступно" : "Не найдено сейчас";

    public string ConnectionDisplay => WithFallback(ConnectionLabel, "тип подключения не записан");

    public string SourceDisplay => WithFallback(SourceLabel, "источник не записан");

    public string EndpointDisplay => WithFallback(Endpoint, "endpoint не записан");

    public string SerialDisplay => WithFallback(Serial, "serial не записан");

    public string StableIdentityDisplay => WithFallback(StableIdentity, "идентификатор не записан");

    public string LastResultDisplay => WithFallback(LastResult, "последняя проверка не записана");

    public string EndpointMasked => SensitiveDataMasker.Mask(Endpoint);

    public string SerialMasked => SensitiveDataMasker.Mask(Serial);

    public string StableIdentityMasked => SensitiveDataMasker.Mask(StableIdentity);

    public string SubtitlePrivacyAware =>
        global::Mirrly.App.SensitiveDataVisible ? Subtitle : SensitiveDataMasker.Mask(Subtitle);

    public string EndpointPrivacyAware =>
        global::Mirrly.App.SensitiveDataVisible ? EndpointDisplay : SensitiveDataMasker.Mask(EndpointDisplay);

    public string SerialPrivacyAware =>
        global::Mirrly.App.SensitiveDataVisible ? SerialDisplay : SensitiveDataMasker.Mask(SerialDisplay);

    public string LastResultPrivacyAware =>
        global::Mirrly.App.SensitiveDataVisible ? LastResultDisplay : SensitiveDataMasker.Mask(LastResultDisplay);

    public string FirstSeenText => FormatTimestamp(FirstSeenAt, "пока не записано");

    public string LastSeenText => FormatTimestamp(LastSeenAt, "пока не видели");

    public string LastAttemptText => FormatTimestamp(LastAttemptAt, "нет попыток");

    public string DetailLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(ConnectionLabel))
            {
                parts.Add(ConnectionLabel);
            }

            if (!string.IsNullOrWhiteSpace(SourceLabel))
            {
                parts.Add(SourceLabel);
            }

            parts.Add(AvailabilityLabel);
            return string.Join("  •  ", parts);
        }
    }

    private static string FormatTimestamp(DateTimeOffset? value, string fallback)
    {
        if (value is null)
        {
            return fallback;
        }

        return value.Value.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.CurrentCulture);
    }

    private static string WithFallback(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
