namespace Mirrly.Services;

internal static class MirrlyProfileCatalog
{
    public const string BalanceId = "standard";
    public const string MaxQualityId = "max-quality";
    public const string LowLatencyId = "low-latency";
    public const string HiddenId = "hidden";
    public const string WifiId = "wifi";
    public const string GlobalId = "global";

    public static string Normalize(string? profileId)
    {
        var normalized = string.IsNullOrWhiteSpace(profileId)
            ? BalanceId
            : profileId.Trim().ToLowerInvariant().Replace('_', '-');

        return normalized switch
        {
            "" => BalanceId,
            "balance" or "balanced" => BalanceId,
            "maxquality" or "quality" or "maximum-quality" or "maximumquality" => MaxQualityId,
            "lowlatency" => LowLatencyId,
            _ => normalized,
        };
    }

    public static string GetSettingsDisplayName(string profileId) => Normalize(profileId) switch
    {
        BalanceId => "Balance",
        MaxQualityId => "Max Quality",
        LowLatencyId => "Low Latency",
        HiddenId => "Hidden",
        WifiId => "Wi-Fi Transport",
        GlobalId => "Global",
        _ => profileId,
    };

    public static string GetUserLabel(string profileId) => Normalize(profileId) switch
    {
        BalanceId => "Баланс",
        MaxQualityId => "Максимальное качество",
        LowLatencyId => "Низкая задержка",
        HiddenId => "Служебный скрытый режим",
        WifiId => "Wi-Fi транспорт",
        GlobalId => "Общие настройки",
        _ => Normalize(profileId),
    };
}
