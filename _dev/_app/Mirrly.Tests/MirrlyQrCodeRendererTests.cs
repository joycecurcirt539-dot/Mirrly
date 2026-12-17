using System.Buffers.Binary;
using Mirrly.Services;
using Xunit;

namespace Mirrly.Tests;

public sealed class MirrlyQrCodeRendererTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Theory]
    [InlineData("WIFI:T:ADB;S:MirrlyPair01;P:123456;;", MirrlyQrStyleKind.WifiPairing)]
    [InlineData("https://pay.cloudtips.ru/p/e8c24aee", MirrlyQrStyleKind.CloudTips)]
    [InlineData("https://tips.yandex.ru/guest/payment/3754149", MirrlyQrStyleKind.YandexTips)]
    [InlineData("https://dalink.to/cartneyzix", MirrlyQrStyleKind.DaLink)]
    public void RenderStylizedQr_ProducesValidPngAndPreservesQuietZone(string payload, MirrlyQrStyleKind style)
    {
        const int targetSize = 360;
        var rgba = MirrlyQrCodeRenderer.RenderStylizedQr(payload, style, targetSize);

        Assert.Equal(targetSize, rgba.Width);
        Assert.Equal(targetSize, rgba.Height);
        Assert.Equal(targetSize * targetSize * 4, rgba.RgbaPixels.Length);

        // Top-left corner pixel must remain pure canvas background (quiet zone)
        Assert.Equal(247, rgba.RgbaPixels[0]);
        Assert.Equal(249, rgba.RgbaPixels[1]);
        Assert.Equal(252, rgba.RgbaPixels[2]);
        Assert.Equal(255, rgba.RgbaPixels[3]);

        // Center pixel must belong to dark center plaque (#0F172A or emblem overlay)
        var midOffset = ((targetSize / 2) * targetSize + (targetSize / 2)) * 4;
        var luma = (rgba.RgbaPixels[midOffset] + rgba.RgbaPixels[midOffset + 1] + rgba.RgbaPixels[midOffset + 2]) / 3;
        Assert.True(luma < 245, "Center badge pixel should differ from empty white quiet background.");

        var png = rgba.ToPngBytes();
        Assert.True(png.Length > 100);
        Assert.Equal(PngSignature, png.Take(8).ToArray());

        // Verify IHDR chunk dimensions
        Assert.Equal((byte)'I', png[12]);
        Assert.Equal((byte)'H', png[13]);
        Assert.Equal((byte)'D', png[14]);
        Assert.Equal((byte)'R', png[15]);
        Assert.Equal(targetSize, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(targetSize, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
    }

    [Fact]
    public void RenderWifiPairingQrPng_DiffersForDistinctPayloads()
    {
        var first = MirrlyQrCodeRenderer.RenderWifiPairingQrPng("WIFI:T:ADB;S:Alpha12345;P:111111;;", 320);
        var second = MirrlyQrCodeRenderer.RenderWifiPairingQrPng("WIFI:T:ADB;S:Beta987654;P:999999;;", 320);

        Assert.False(first.SequenceEqual(second));
    }
}
