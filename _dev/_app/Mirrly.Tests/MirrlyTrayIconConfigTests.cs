using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mirrly.Models;
using Xunit;

namespace Mirrly.Tests;

public sealed class MirrlyTrayIconConfigTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Theory]
    [InlineData(null, MirrlyTrayIconStyle.Color)]
    [InlineData("", MirrlyTrayIconStyle.Color)]
    [InlineData("   ", MirrlyTrayIconStyle.Color)]
    [InlineData("color", MirrlyTrayIconStyle.Color)]
    [InlineData("COLOR", MirrlyTrayIconStyle.Color)]
    [InlineData("mono-auto", MirrlyTrayIconStyle.MonoAuto)]
    [InlineData(" MONO-AUTO ", MirrlyTrayIconStyle.MonoAuto)]
    [InlineData("mono-light", MirrlyTrayIconStyle.MonoLight)]
    [InlineData("mono-dark", MirrlyTrayIconStyle.MonoDark)]
    [InlineData("unknown-value", MirrlyTrayIconStyle.Color)]
    public void ParseStyle_HandlesValidAndFallbackValues(string? raw, MirrlyTrayIconStyle expected)
    {
        Assert.Equal(expected, MirrlyTrayIconConfig.ParseStyle(raw));
    }

    [Fact]
    public void FromSettings_ReadsKeyCaseInsensitivelyOrDefaultsToColor()
    {
        Assert.Equal(MirrlyTrayIconStyle.Color, MirrlyTrayIconConfig.FromSettings(null));
        Assert.Equal(
            MirrlyTrayIconStyle.Color,
            MirrlyTrayIconConfig.FromSettings(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)));

        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TRAY.ICON_STYLE"] = "mono-auto",
        };
        Assert.Equal(MirrlyTrayIconStyle.MonoAuto, MirrlyTrayIconConfig.FromSettings(settings));
        Assert.Equal("mono-auto", MirrlyTrayIconConfig.ToSettingValue(MirrlyTrayIconStyle.MonoAuto));
    }

    [Theory]
    [InlineData(MirrlyTrayIconStyle.Color, false, MirrlyTrayIconConfig.ColorIconFileName)]
    [InlineData(MirrlyTrayIconStyle.Color, true, MirrlyTrayIconConfig.ColorIconFileName)]
    [InlineData(MirrlyTrayIconStyle.MonoAuto, false, MirrlyTrayIconConfig.MonoLightIconFileName)]
    [InlineData(MirrlyTrayIconStyle.MonoAuto, true, MirrlyTrayIconConfig.MonoDarkIconFileName)]
    [InlineData(MirrlyTrayIconStyle.MonoLight, false, MirrlyTrayIconConfig.MonoLightIconFileName)]
    [InlineData(MirrlyTrayIconStyle.MonoLight, true, MirrlyTrayIconConfig.MonoLightIconFileName)]
    [InlineData(MirrlyTrayIconStyle.MonoDark, false, MirrlyTrayIconConfig.MonoDarkIconFileName)]
    [InlineData(MirrlyTrayIconStyle.MonoDark, true, MirrlyTrayIconConfig.MonoDarkIconFileName)]
    public void ResolveAssetFileName_CoversAllStylesAndThemeModes(
        MirrlyTrayIconStyle style,
        bool systemUsesLightTheme,
        string expectedFileName)
    {
        Assert.Equal(expectedFileName, MirrlyTrayIconConfig.ResolveAssetFileName(style, systemUsesLightTheme));
    }

    [Fact]
    public void ResolveIconPath_FallsBackToAppIconWhenMonochromeAssetIsMissing()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mirrly-ico-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fallbackPath = Path.Combine(tempDir, MirrlyTrayIconConfig.ColorIconFileName);
            File.WriteAllBytes(fallbackPath, [0x00, 0x00, 0x01, 0x00]);

            var missingResolved = MirrlyTrayIconConfig.ResolveIconPath(
                tempDir,
                MirrlyTrayIconStyle.MonoAuto,
                systemUsesLightTheme: false);
            Assert.Equal(fallbackPath, missingResolved);

            var lightPath = Path.Combine(tempDir, MirrlyTrayIconConfig.MonoLightIconFileName);
            File.WriteAllBytes(lightPath, [0x00, 0x00, 0x01, 0x00]);

            var presentResolved = MirrlyTrayIconConfig.ResolveIconPath(
                tempDir,
                MirrlyTrayIconStyle.MonoAuto,
                systemUsesLightTheme: false);
            Assert.Equal(lightPath, presentResolved);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TryReadStyleFromIniSync_ReadsGlobalOnlyAndHandlesBomCommentsAndMissingFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mirrly-ini-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var missingIni = Path.Combine(tempDir, "missing.ini");
            Assert.Equal(MirrlyTrayIconStyle.Color, MirrlyTrayIconConfig.TryReadStyleFromIniSync(missingIni));

            var iniPath = Path.Combine(tempDir, "mirrly-settings.ini");
            var content = string.Join(
                Environment.NewLine,
                "; leading comment",
                "[profile.standard]",
                "tray.icon_style = mono-dark",
                "[global]",
                "# tray.icon_style = mono-light",
                "tray.icon_style = mono-auto",
                "[profile.low-latency]",
                "tray.icon_style = color");
            File.WriteAllText(iniPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            Assert.Equal(MirrlyTrayIconStyle.MonoAuto, MirrlyTrayIconConfig.TryReadStyleFromIniSync(iniPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(MirrlyTrayIconConfig.MonoLightIconFileName, true)]
    [InlineData(MirrlyTrayIconConfig.MonoDarkIconFileName, false)]
    public void MonochromeTrayIcoAssets_ContainExpectedResolutionsAndCleanMonochromePixels(
        string fileName,
        bool expectHighLuminance)
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
        Assert.True(File.Exists(iconPath), $"Missing packaged asset: {iconPath}");

        var bytes = File.ReadAllBytes(iconPath);
        Assert.True(bytes.Length > 64);

        // ICO header: reserved=0, type=1, count>=6
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2, 2)));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
        Assert.True(count >= 6, $"Expected at least 6 icon frames, found {count}.");

        var sizes = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            var entryOffset = 6 + i * 16;
            var width = bytes[entryOffset] == 0 ? 256 : bytes[entryOffset];
            var height = bytes[entryOffset + 1] == 0 ? 256 : bytes[entryOffset + 1];
            Assert.Equal(width, height);
            sizes.Add(width);

            var dataSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(entryOffset + 8, 4));
            var dataOffset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(entryOffset + 12, 4));
            var pngSlice = bytes.AsSpan(dataOffset, dataSize);
            Assert.True(pngSlice.Length > 24);
            Assert.True(pngSlice[..8].SequenceEqual(PngSignature), $"Frame {width}px must be PNG-encoded.");

            if (width == 16 || width == 32)
            {
                var (w, h, rgba) = DecodeRgbaPng(pngSlice);
                Assert.Equal(width, w);
                Assert.Equal(height, h);

                // Top-left corner pixel must be transparent (no outer square box)
                Assert.Equal(0, rgba[3]);

                var opaqueCount = 0;
                for (var p = 0; p < rgba.Length; p += 4)
                {
                    var alpha = rgba[p + 3];
                    if (alpha == 0)
                    {
                        continue;
                    }

                    opaqueCount++;
                    var r = rgba[p];
                    var g = rgba[p + 1];
                    var b = rgba[p + 2];
                    if (expectHighLuminance)
                    {
                        Assert.True(r >= 245 && g >= 245 && b >= 245, $"Expected near-white monochrome pixel at {width}px, got RGB({r},{g},{b}) A={alpha}.");
                    }
                    else
                    {
                        Assert.True(r <= 35 && g <= 35 && b <= 35, $"Expected near-black monochrome pixel at {width}px, got RGB({r},{g},{b}) A={alpha}.");
                    }
                }

                var totalPixels = width * height;
                Assert.True(opaqueCount > totalPixels / 6, $"Frame {width}px has too few foreground pixels ({opaqueCount}/{totalPixels}).");
                Assert.True(opaqueCount < totalPixels - totalPixels / 4, $"Frame {width}px is overly filled without transparent cutouts ({opaqueCount}/{totalPixels}).");
            }
        }

        Assert.Contains(16, sizes);
        Assert.Contains(20, sizes);
        Assert.Contains(24, sizes);
        Assert.Contains(32, sizes);
        Assert.Contains(48, sizes);
        Assert.Contains(64, sizes);
    }

    private static (int Width, int Height, byte[] Rgba) DecodeRgbaPng(ReadOnlySpan<byte> png)
    {
        var width = 0;
        var height = 0;
        using var compressedIdat = new MemoryStream();

        var offset = 8;
        while (offset + 12 <= png.Length)
        {
            var chunkLen = BinaryPrimitives.ReadInt32BigEndian(png.Slice(offset, 4));
            var chunkType = Encoding.ASCII.GetString(png.Slice(offset + 4, 4));
            var data = png.Slice(offset + 8, chunkLen);
            offset += 12 + chunkLen;

            if (chunkType == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(data[..4]);
                height = BinaryPrimitives.ReadInt32BigEndian(data.Slice(4, 4));
                Assert.Equal(8, data[8]); // 8-bit
                Assert.Equal(6, data[9]); // RGBA
            }
            else if (chunkType == "IDAT")
            {
                compressedIdat.Write(data);
            }
            else if (chunkType == "IEND")
            {
                break;
            }
        }

        compressedIdat.Position = 0;
        using var zlib = new ZLibStream(compressedIdat, CompressionMode.Decompress);
        var stride = width * 4;
        var rawScanlines = new byte[height * (stride + 1)];
        zlib.ReadExactly(rawScanlines);

        var rgba = new byte[height * stride];
        const int bpp = 4;
        for (var y = 0; y < height; y++)
        {
            var srcRow = y * (stride + 1);
            var filter = rawScanlines[srcRow];
            var dstRow = y * stride;
            var prevRow = (y - 1) * stride;

            for (var x = 0; x < stride; x++)
            {
                var raw = rawScanlines[srcRow + 1 + x];
                var a = x >= bpp ? rgba[dstRow + x - bpp] : 0;
                var b = y > 0 ? rgba[prevRow + x] : 0;
                var c = (y > 0 && x >= bpp) ? rgba[prevRow + x - bpp] : 0;

                var decoded = filter switch
                {
                    0 => raw,
                    1 => raw + a,
                    2 => raw + b,
                    3 => raw + ((a + b) >> 1),
                    4 => raw + PaethPredictor(a, b, c),
                    _ => throw new InvalidOperationException($"Unsupported PNG filter {filter}"),
                };
                rgba[dstRow + x] = (byte)(decoded & 0xFF);
            }
        }

        return (width, height, rgba);
    }

    private static int PaethPredictor(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return a;
        }

        return pb <= pc ? b : c;
    }
}
