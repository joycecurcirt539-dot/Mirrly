namespace Mirrly.Models;

public enum MirrlyHotKeyAction
{
    ToggleWindow,
    ToggleStream,
    Screenshot,
    TogglePhoneScreen,
    DetachedFullscreen,
    DetachedAlwaysOnTop,
}

public sealed record MirrlyHotKeyConfig(
    bool Enabled,
    string ToggleWindow,
    string ToggleStream,
    string Screenshot,
    string TogglePhoneScreen,
    string DetachedFullscreen,
    string DetachedAlwaysOnTop)
{
    public const string UnboundSentinel = "none";

    public const string KeyEnabled = "hotkeys.enabled";
    public const string KeyToggleWindow = "hotkeys.toggle_window";
    public const string KeyToggleStream = "hotkeys.toggle_stream";
    public const string KeyScreenshot = "hotkeys.screenshot";
    public const string KeyTogglePhoneScreen = "hotkeys.toggle_phone_screen";
    public const string KeyDetachedFullscreen = "hotkeys.detached_fullscreen";
    public const string KeyDetachedAlwaysOnTop = "hotkeys.detached_always_on_top";

    public static MirrlyHotKeyConfig Default { get; } = new(
        Enabled: true,
        ToggleWindow: "Ctrl+Alt+M",
        ToggleStream: "Ctrl+Alt+S",
        Screenshot: "Ctrl+Alt+P",
        TogglePhoneScreen: "Ctrl+Alt+O",
        DetachedFullscreen: "F11",
        DetachedAlwaysOnTop: "Ctrl+Alt+T");

    public string GetBinding(MirrlyHotKeyAction action) => action switch
    {
        MirrlyHotKeyAction.ToggleWindow => ToggleWindow,
        MirrlyHotKeyAction.ToggleStream => ToggleStream,
        MirrlyHotKeyAction.Screenshot => Screenshot,
        MirrlyHotKeyAction.TogglePhoneScreen => TogglePhoneScreen,
        MirrlyHotKeyAction.DetachedFullscreen => DetachedFullscreen,
        MirrlyHotKeyAction.DetachedAlwaysOnTop => DetachedAlwaysOnTop,
        _ => string.Empty,
    };

    public MirrlyHotKeyConfig WithBinding(MirrlyHotKeyAction action, string normalizedShortcut) => action switch
    {
        MirrlyHotKeyAction.ToggleWindow => this with { ToggleWindow = normalizedShortcut },
        MirrlyHotKeyAction.ToggleStream => this with { ToggleStream = normalizedShortcut },
        MirrlyHotKeyAction.Screenshot => this with { Screenshot = normalizedShortcut },
        MirrlyHotKeyAction.TogglePhoneScreen => this with { TogglePhoneScreen = normalizedShortcut },
        MirrlyHotKeyAction.DetachedFullscreen => this with { DetachedFullscreen = normalizedShortcut },
        MirrlyHotKeyAction.DetachedAlwaysOnTop => this with { DetachedAlwaysOnTop = normalizedShortcut },
        _ => this,
    };

    public static string GetSettingKey(MirrlyHotKeyAction action) => action switch
    {
        MirrlyHotKeyAction.ToggleWindow => KeyToggleWindow,
        MirrlyHotKeyAction.ToggleStream => KeyToggleStream,
        MirrlyHotKeyAction.Screenshot => KeyScreenshot,
        MirrlyHotKeyAction.TogglePhoneScreen => KeyTogglePhoneScreen,
        MirrlyHotKeyAction.DetachedFullscreen => KeyDetachedFullscreen,
        MirrlyHotKeyAction.DetachedAlwaysOnTop => KeyDetachedAlwaysOnTop,
        _ => KeyToggleWindow,
    };

    public static MirrlyHotKeyConfig FromSettings(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null)
        {
            return Default;
        }

        var enabled = !settings.TryGetValue(KeyEnabled, out var enabledRaw) ||
            string.IsNullOrWhiteSpace(enabledRaw) ||
            string.Equals(enabledRaw.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        return new MirrlyHotKeyConfig(
            Enabled: enabled,
            ToggleWindow: ResolveBinding(settings, KeyToggleWindow, Default.ToggleWindow),
            ToggleStream: ResolveBinding(settings, KeyToggleStream, Default.ToggleStream),
            Screenshot: ResolveBinding(settings, KeyScreenshot, Default.Screenshot),
            TogglePhoneScreen: ResolveBinding(settings, KeyTogglePhoneScreen, Default.TogglePhoneScreen),
            DetachedFullscreen: ResolveBinding(settings, KeyDetachedFullscreen, Default.DetachedFullscreen),
            DetachedAlwaysOnTop: ResolveBinding(settings, KeyDetachedAlwaysOnTop, Default.DetachedAlwaysOnTop));
    }

    public Dictionary<string, string?> ToSettingsDictionary() => new(StringComparer.OrdinalIgnoreCase)
    {
        [KeyEnabled] = Enabled ? "true" : "false",
        [KeyToggleWindow] = SerializeBinding(ToggleWindow),
        [KeyToggleStream] = SerializeBinding(ToggleStream),
        [KeyScreenshot] = SerializeBinding(Screenshot),
        [KeyTogglePhoneScreen] = SerializeBinding(TogglePhoneScreen),
        [KeyDetachedFullscreen] = SerializeBinding(DetachedFullscreen),
        [KeyDetachedAlwaysOnTop] = SerializeBinding(DetachedAlwaysOnTop),
    };

    private static string ResolveBinding(IReadOnlyDictionary<string, string> settings, string key, string fallback)
    {
        if (!settings.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, UnboundSentinel, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return Services.MirrlyHotKeyService.NormalizeShortcut(trimmed, requireModifierForStandardKeys: IsGlobalActionKey(key));
    }

    private static bool IsGlobalActionKey(string key) =>
        !string.Equals(key, KeyDetachedFullscreen, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(key, KeyDetachedAlwaysOnTop, StringComparison.OrdinalIgnoreCase);

    private static string SerializeBinding(string value) =>
        string.IsNullOrWhiteSpace(value) ? UnboundSentinel : value.Trim();
}
