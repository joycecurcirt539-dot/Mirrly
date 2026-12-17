using Mirrly.Models;
using Mirrly.Services;
using Windows.System;
using Xunit;

namespace Mirrly.Tests;

public sealed class MirrlyHotKeyServiceTests
{
    [Theory]
    [InlineData("ctrl+alt+m", "Ctrl+Alt+M")]
    [InlineData(" Control + Shift + S ", "Ctrl+Shift+S")]
    [InlineData("win+alt+p", "Alt+Win+P")]
    [InlineData("f11", "F11")]
    public void NormalizeShortcut_CanonicalizesValidCombinations(string input, string expected)
    {
        var normalized = MirrlyHotKeyService.NormalizeShortcut(input, requireModifierForStandardKeys: true);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("M")]
    [InlineData("Ctrl+")]
    [InlineData("NotAKey")]
    public void TryParseShortcut_RejectsBareStandardKeysOrInvalidStringsForGlobalHotKeys(string raw)
    {
        var ok = MirrlyHotKeyService.TryParseShortcut(raw, requireModifierForStandardKeys: true, out _, out _, out _, out _);
        Assert.False(ok);
    }

    [Fact]
    public void FormatKeyCombo_FormatsModifiersAndKeyConsistently()
    {
        var combo = MirrlyHotKeyService.FormatKeyCombo(ctrl: true, alt: true, shift: false, win: false, VirtualKey.T);
        Assert.Equal("Ctrl+Alt+T", combo);
        Assert.Equal(string.Empty, MirrlyHotKeyService.FormatKeyCombo(ctrl: true, alt: false, shift: false, win: false, VirtualKey.Control));
    }

    [Fact]
    public void MirrlyHotKeyConfig_RespectsDefaultsCustomBindingsAndUnboundSentinel()
    {
        var config = MirrlyHotKeyConfig.FromSettings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [MirrlyHotKeyConfig.KeyEnabled] = "false",
            [MirrlyHotKeyConfig.KeyToggleWindow] = "ctrl+shift+w",
            [MirrlyHotKeyConfig.KeyToggleStream] = MirrlyHotKeyConfig.UnboundSentinel,
            [MirrlyHotKeyConfig.KeyDetachedFullscreen] = "F10",
        });

        Assert.False(config.Enabled);
        Assert.Equal("Ctrl+Shift+W", config.ToggleWindow);
        Assert.Equal(string.Empty, config.ToggleStream);
        Assert.Equal("Ctrl+Alt+P", config.Screenshot);
        Assert.Equal("F10", config.DetachedFullscreen);

        var serialized = config.ToSettingsDictionary();
        Assert.Equal("false", serialized[MirrlyHotKeyConfig.KeyEnabled]);
        Assert.Equal("Ctrl+Shift+W", serialized[MirrlyHotKeyConfig.KeyToggleWindow]);
        Assert.Equal(MirrlyHotKeyConfig.UnboundSentinel, serialized[MirrlyHotKeyConfig.KeyToggleStream]);
    }

    [Fact]
    public void FindDuplicateBindings_DetectsConflictingActionsAndIgnoresUnbound()
    {
        var config = MirrlyHotKeyConfig.Default with
        {
            ToggleStream = "ctrl+alt+m",
            Screenshot = string.Empty,
            TogglePhoneScreen = string.Empty,
        };

        var duplicates = MirrlyHotKeyService.FindDuplicateBindings(config);
        Assert.True(duplicates.ContainsKey(MirrlyHotKeyAction.ToggleWindow));
        Assert.True(duplicates.ContainsKey(MirrlyHotKeyAction.ToggleStream));
        Assert.False(duplicates.ContainsKey(MirrlyHotKeyAction.Screenshot));
    }
}
