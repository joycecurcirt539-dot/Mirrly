using Microsoft.Win32;

namespace Mirrly.Models;

public enum MirrlyTrayIconStyle
{
    Color,
    MonoAuto,
    MonoLight,
    MonoDark,
}

public static class MirrlyTrayIconConfig
{
    public const string KeyIconStyle = "tray.icon_style";

    public const string ValueColor = "color";
    public const string ValueMonoAuto = "mono-auto";
    public const string ValueMonoLight = "mono-light";
    public const string ValueMonoDark = "mono-dark";

    public const string ColorIconFileName = "AppIcon.ico";
    public const string MonoLightIconFileName = "TrayIconMonoLight.ico";
    public const string MonoDarkIconFileName = "TrayIconMonoDark.ico";

    public static MirrlyTrayIconStyle ParseStyle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return MirrlyTrayIconStyle.Color;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            ValueMonoAuto => MirrlyTrayIconStyle.MonoAuto,
            ValueMonoLight => MirrlyTrayIconStyle.MonoLight,
            ValueMonoDark => MirrlyTrayIconStyle.MonoDark,
            _ => MirrlyTrayIconStyle.Color,
        };
    }

    public static string ToSettingValue(MirrlyTrayIconStyle style) => style switch
    {
        MirrlyTrayIconStyle.MonoAuto => ValueMonoAuto,
        MirrlyTrayIconStyle.MonoLight => ValueMonoLight,
        MirrlyTrayIconStyle.MonoDark => ValueMonoDark,
        _ => ValueColor,
    };

    public static MirrlyTrayIconStyle FromSettings(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || !settings.TryGetValue(KeyIconStyle, out var raw))
        {
            return MirrlyTrayIconStyle.Color;
        }

        return ParseStyle(raw);
    }

    public static string ResolveAssetFileName(MirrlyTrayIconStyle style, bool systemUsesLightTheme) => style switch
    {
        MirrlyTrayIconStyle.MonoLight => MonoLightIconFileName,
        MirrlyTrayIconStyle.MonoDark => MonoDarkIconFileName,
        MirrlyTrayIconStyle.MonoAuto => systemUsesLightTheme ? MonoDarkIconFileName : MonoLightIconFileName,
        _ => ColorIconFileName,
    };

    public static string ResolveIconPath(string assetsDirectory, MirrlyTrayIconStyle style, bool systemUsesLightTheme)
    {
        var preferredPath = Path.Combine(assetsDirectory, ResolveAssetFileName(style, systemUsesLightTheme));
        if (File.Exists(preferredPath))
        {
            return preferredPath;
        }

        return Path.Combine(assetsDirectory, ColorIconFileName);
    }

    public static bool ReadSystemUsesLightTheme()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme",
                0);
            return value is int intValue && intValue != 0;
        }
        catch
        {
            return false;
        }
    }

    public static MirrlyTrayIconStyle TryReadStyleFromIniSync(string iniPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath))
            {
                return MirrlyTrayIconStyle.Color;
            }

            var inGlobalSection = false;
            foreach (var rawLine in File.ReadLines(iniPath))
            {
                var line = rawLine.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    var section = line[1..^1].Trim();
                    if (section.Equals("global", StringComparison.OrdinalIgnoreCase))
                    {
                        inGlobalSection = true;
                        continue;
                    }

                    if (inGlobalSection)
                    {
                        break;
                    }

                    continue;
                }

                if (!inGlobalSection)
                {
                    continue;
                }

                var eqIndex = line.IndexOf('=');
                if (eqIndex <= 0)
                {
                    continue;
                }

                var key = line[..eqIndex].Trim();
                if (key.Equals(KeyIconStyle, StringComparison.OrdinalIgnoreCase))
                {
                    return ParseStyle(line[(eqIndex + 1)..]);
                }
            }
        }
        catch
        {
            // Fall back to default icon style on unreadable INI at startup.
        }

        return MirrlyTrayIconStyle.Color;
    }
}
