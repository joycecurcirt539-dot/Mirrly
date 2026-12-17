using System.Globalization;

namespace Mirrly.Models;

internal sealed record DetachedPreviewWindowOptions(
    bool StretchToWindow,
    bool AlwaysOnTop,
    bool FullscreenOnStart,
    bool Borderless,
    string WindowTitle,
    int WindowWidth,
    int WindowHeight)
{
    public static DetachedPreviewWindowOptions Default => new(
        StretchToWindow: false,
        AlwaysOnTop: false,
        FullscreenOnStart: false,
        Borderless: false,
        WindowTitle: string.Empty,
        WindowWidth: 0,
        WindowHeight: 0);

    public static DetachedPreviewWindowOptions FromSettings(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || settings.Count == 0)
        {
            return Default;
        }

        return new DetachedPreviewWindowOptions(
            StretchToWindow: ReadBool(settings, "preview.detached.stretch", "detached_preview_stretch"),
            AlwaysOnTop: ReadBool(settings, "window.always_on_top", "always_on_top"),
            FullscreenOnStart: ReadBool(settings, "preview.fullscreen_on_start", "fullscreen_on_start"),
            Borderless: ReadBool(settings, "window.borderless", "window_borderless"),
            WindowTitle: ReadString(settings, "window.title", "window_title"),
            WindowWidth: ReadDimension(settings, "window.width", "window_width"),
            WindowHeight: ReadDimension(settings, "window.height", "window_height"));
    }

    private static bool ReadBool(IReadOnlyDictionary<string, string> settings, string productKey, string legacyKey)
    {
        var raw = ReadString(settings, productKey, legacyKey);
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadString(IReadOnlyDictionary<string, string> settings, string productKey, string legacyKey)
    {
        if (settings.TryGetValue(productKey, out var productValue) && !string.IsNullOrWhiteSpace(productValue))
        {
            return productValue.Trim();
        }

        if (settings.TryGetValue(legacyKey, out var legacyValue) && !string.IsNullOrWhiteSpace(legacyValue))
        {
            return legacyValue.Trim();
        }

        return string.Empty;
    }

    private static int ReadDimension(IReadOnlyDictionary<string, string> settings, string productKey, string legacyKey)
    {
        var raw = ReadString(settings, productKey, legacyKey);
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
        {
            return 0;
        }

        return Math.Clamp(parsed, 280, 4096);
    }
}
