using Microsoft.UI.Xaml.Controls;
using Mirrly.Models;
using Mirrly.Services;
using Windows.Graphics;
using Xunit;

namespace Mirrly.Tests;

public sealed class UiServicesAndOptionsTests
{
    [Fact]
    public void DetachedPreviewWindowOptions_ParsesProductAndLegacyKeysAndClampsDimensions()
    {
        var fromProduct = DetachedPreviewWindowOptions.FromSettings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["window.always_on_top"] = "true",
            ["preview.fullscreen_on_start"] = "false",
            ["window.borderless"] = "true",
            ["preview.detached.stretch"] = "true",
            ["window.title"] = "MyPhone",
            ["window.width"] = "520",
            ["window.height"] = "960",
        });

        Assert.True(fromProduct.AlwaysOnTop);
        Assert.False(fromProduct.FullscreenOnStart);
        Assert.True(fromProduct.Borderless);
        Assert.True(fromProduct.StretchToWindow);
        Assert.Equal("MyPhone", fromProduct.WindowTitle);
        Assert.Equal(520, fromProduct.WindowWidth);
        Assert.Equal(960, fromProduct.WindowHeight);

        var fromLegacy = DetachedPreviewWindowOptions.FromSettings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["always_on_top"] = "true",
            ["fullscreen_on_start"] = "true",
            ["window_borderless"] = "false",
            ["detached_preview_stretch"] = "false",
            ["window_title"] = "LegacyPhone",
            ["window_width"] = "120",   // clamps up to 280
            ["window_height"] = "99999", // clamps down to 4096
        });

        Assert.True(fromLegacy.AlwaysOnTop);
        Assert.True(fromLegacy.FullscreenOnStart);
        Assert.False(fromLegacy.Borderless);
        Assert.False(fromLegacy.StretchToWindow);
        Assert.Equal("LegacyPhone", fromLegacy.WindowTitle);
        Assert.Equal(280, fromLegacy.WindowWidth);
        Assert.Equal(4096, fromLegacy.WindowHeight);
    }

    [Fact]
    public void DeviceInventoryItem_MasksAndRevealsSensitiveFieldsWithGlobalToggle()
    {
        var previous = App.SensitiveDataVisible;
        try
        {
            var item = new DeviceInventoryItem
            {
                Endpoint = "192.168.1.77:5555",
                Serial = "192.168.1.77:5555",
                Subtitle = "Wi-Fi endpoint 192.168.1.77:5555",
                LastResult = "adb connect 192.168.1.77:5555",
            };

            App.SensitiveDataVisible = false;
            Assert.DoesNotContain("192.168.1.77", item.EndpointPrivacyAware, StringComparison.Ordinal);
            Assert.DoesNotContain("192.168.1.77", item.SerialPrivacyAware, StringComparison.Ordinal);
            Assert.DoesNotContain("192.168.1.77", item.SubtitlePrivacyAware, StringComparison.Ordinal);
            Assert.DoesNotContain("192.168.1.77", item.LastResultPrivacyAware, StringComparison.Ordinal);

            App.SensitiveDataVisible = true;
            Assert.Equal("192.168.1.77:5555", item.EndpointPrivacyAware);
            Assert.Equal("192.168.1.77:5555", item.SerialPrivacyAware);
        }
        finally
        {
            App.SensitiveDataVisible = previous;
        }
    }

    [Theory]
    [InlineData(0u, 1080, 640)]
    [InlineData(96u, 1080, 640)]
    [InlineData(120u, 1350, 800)]
    [InlineData(144u, 1620, 960)]
    [InlineData(192u, 2160, 1280)]
    public void WindowChromeHelper_ComputeScaledSize_ScalesAccuratelyAcrossDpiValues(
        uint dpi,
        int expectedWidth,
        int expectedHeight)
    {
        var scaled = MirrlyWindowChromeHelper.ComputeScaledSize(1080, 640, dpi);
        Assert.Equal(expectedWidth, scaled.Width);
        Assert.Equal(expectedHeight, scaled.Height);
    }

    [Theory]
    [InlineData(96u, 800, 500, 1080, 640)]
    [InlineData(96u, 1080, 640, 1080, 640)]
    [InlineData(96u, 1400, 900, 1400, 900)]
    [InlineData(120u, 1200, 700, 1350, 800)]
    [InlineData(144u, 1620, 900, 1620, 960)]
    [InlineData(192u, 2500, 1400, 2500, 1400)]
    public void WindowChromeHelper_ClampToMinimumSize_EnforcesDpiScaledBounds(
        uint dpi,
        int currentWidth,
        int currentHeight,
        int expectedWidth,
        int expectedHeight)
    {
        var clamped = MirrlyWindowChromeHelper.ClampToMinimumSize(
            new SizeInt32(currentWidth, currentHeight),
            1080,
            640,
            dpi);
        Assert.Equal(expectedWidth, clamped.Width);
        Assert.Equal(expectedHeight, clamped.Height);
    }
}
