using System.Buffers.Binary;
using System.Collections;
using System.IO.Compression;
using System.Reflection;
using QRCoder;

namespace Mirrly.Services;

public enum MirrlyQrStyleKind
{
    WifiPairing,
    CloudTips,
    YandexTips,
    DaLink,
}

public readonly record struct MirrlyQrRgbaImage(int Width, int Height, byte[] RgbaPixels)
{
    public byte[] ToPngBytes() => MirrlyQrCodeRenderer.EncodeRgbaPng(Width, Height, RgbaPixels);
}

public static class MirrlyQrCodeRenderer
{
    private const int QuietModules = 3;
    private const float CenterPlaqueRatioOfMatrix = 0.22f;
    private const int QrEmblemSize = 128;
    private const string QrEmblemResourceName = "Mirrly.Assets.qr-logo-128.zrgba";

    private static readonly Lazy<byte[]?> EmbeddedQrEmblemRgba = new(LoadEmbeddedQrEmblemRgba);

    public static byte[] RenderWifiPairingQrPng(string payload, int pixelSize = 440) =>
        RenderStylizedQr(payload, MirrlyQrStyleKind.WifiPairing, pixelSize).ToPngBytes();

    public static byte[] RenderDonationQrPng(string url, MirrlyQrStyleKind style, int pixelSize = 440) =>
        RenderStylizedQr(url, style, pixelSize).ToPngBytes();

    public static MirrlyQrRgbaImage RenderStylizedQr(string payload, MirrlyQrStyleKind style, int pixelSize = 440)
    {
        ArgumentException.ThrowIfNullOrEmpty(payload);
        pixelSize = Math.Clamp(pixelSize, 160, 2048);

        using var generator = new QRCodeGenerator();
        using var qrData = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.H);
        var matrix = ExtractTrimmedMatrix(qrData.ModuleMatrix);
        var matrixSize = matrix.GetLength(0);
        var totalModules = matrixSize + (QuietModules * 2);

        var (accentR, accentG, accentB, ringR, ringG, ringB) = style switch
        {
            MirrlyQrStyleKind.CloudTips => ((byte)166, (byte)130, (byte)70, (byte)214, (byte)176, (byte)108),
            MirrlyQrStyleKind.YandexTips => ((byte)217, (byte)119, (byte)6, (byte)251, (byte)191, (byte)36),
            MirrlyQrStyleKind.DaLink => ((byte)37, (byte)108, (byte)225, (byte)77, (byte)163, (byte)255),
            _ => ((byte)37, (byte)108, (byte)225, (byte)77, (byte)163, (byte)255),
        };

        // Light matte canvas (#F7F9FC) and deep obsidian ink (#111827)
        const byte bgR = 247, bgG = 249, bgB = 252;
        const byte fgR = 17, fgG = 24, fgB = 39;

        var pixels = new byte[pixelSize * pixelSize * 4];
        var cellSize = (float)pixelSize / totalModules;
        var originOffset = QuietModules * cellSize;
        var matrixPixelSize = matrixSize * cellSize;

        var centerPx = pixelSize * 0.5f;
        var plaqueHalfSize = (matrixPixelSize * CenterPlaqueRatioOfMatrix) * 0.5f;
        var haloHalfSize = plaqueHalfSize + Math.Max(3f, cellSize * 0.48f);
        var plaqueRadius = plaqueHalfSize * 0.42f;
        var haloRadius = haloHalfSize * 0.42f;

        // Precompute quiet margin of center plaque so no clipped data dots peek around the badge.
        var badgeClearHalfModules = (matrixSize * CenterPlaqueRatioOfMatrix) * 0.5f + 0.55f;
        var matrixMid = matrixSize * 0.5f;

        bool IsEffectiveDataModule(int r, int c)
        {
            if (r < 0 || r >= matrixSize || c < 0 || c >= matrixSize)
            {
                return false;
            }

            if (IsInFinderPattern(r, c, matrixSize))
            {
                return false;
            }

            if (MathF.Abs((c + 0.5f) - matrixMid) < badgeClearHalfModules &&
                MathF.Abs((r + 0.5f) - matrixMid) < badgeClearHalfModules)
            {
                return false;
            }

            return matrix[r, c];
        }

        for (var py = 0; py < pixelSize; py++)
        {
            var fy = py + 0.5f;
            var modY = (fy - originOffset) / cellSize;
            var r = (int)MathF.Floor(modY);

            for (var px = 0; px < pixelSize; px++)
            {
                var fx = px + 0.5f;
                var modX = (fx - originOffset) / cellSize;
                var c = (int)MathF.Floor(modX);

                var outR = (float)bgR;
                var outG = (float)bgG;
                var outB = (float)bgB;

                // 1. Check 3 Finder Patterns first (crisp custom squircles)
                if (TryEvalFinderCoverage(modX, modY, matrixSize, cellSize, out var outerCov, out var pupilCov))
                {
                    if (outerCov > 0f)
                    {
                        outR = Lerp(outR, fgR, outerCov);
                        outG = Lerp(outG, fgG, outerCov);
                        outB = Lerp(outB, fgB, outerCov);
                    }

                    if (pupilCov > 0f)
                    {
                        outR = Lerp(outR, accentR, pupilCov);
                        outG = Lerp(outG, accentG, pupilCov);
                        outB = Lerp(outB, accentB, pupilCov);
                    }
                }
                else if (r >= 0 && r < matrixSize && c >= 0 && c < matrixSize && IsEffectiveDataModule(r, c))
                {
                    // 2. Connected organic rounded data module
                    var up = IsEffectiveDataModule(r - 1, c);
                    var down = IsEffectiveDataModule(r + 1, c);
                    var left = IsEffectiveDataModule(r, c - 1);
                    var right = IsEffectiveDataModule(r, c + 1);

                    var u = modX - c;
                    var v = modY - r;
                    var cov = EvalConnectedModuleCoverage(u, v, up, down, left, right, cellSize);
                    if (cov > 0f)
                    {
                        outR = Lerp(outR, fgR, cov);
                        outG = Lerp(outG, fgG, cov);
                        outB = Lerp(outB, fgB, cov);
                    }
                }

                // 3. Center dark obsidian plaque + themed ring + emblem
                var dx = fx - centerPx;
                var dy = fy - centerPx;
                var haloSdf = SignedDistRoundedBox(dx, dy, haloHalfSize, haloHalfSize, haloRadius);
                var haloCov = Math.Clamp(0.5f - haloSdf, 0f, 1f);
                if (haloCov > 0f)
                {
                    outR = Lerp(outR, bgR, haloCov);
                    outG = Lerp(outG, bgG, haloCov);
                    outB = Lerp(outB, bgB, haloCov);

                    var plaqueSdf = SignedDistRoundedBox(dx, dy, plaqueHalfSize, plaqueHalfSize, plaqueRadius);
                    var plaqueCov = Math.Clamp(0.5f - plaqueSdf, 0f, 1f);
                    if (plaqueCov > 0f)
                    {
                        const float cardR = 15f, cardG = 23f, cardB = 42f;
                        var borderDist = MathF.Abs(plaqueSdf + 1.0f);
                        var borderCov = Math.Clamp(1.1f - borderDist, 0f, 1f) * 0.72f;

                        var pr = Lerp(cardR, ringR, borderCov);
                        var pg = Lerp(cardG, ringG, borderCov);
                        var pb = Lerp(cardB, ringB, borderCov);

                        EvalMirrlyIconEmblem(dx, dy, plaqueHalfSize, ringR, ringG, ringB, ref pr, ref pg, ref pb);

                        outR = Lerp(outR, pr, plaqueCov);
                        outG = Lerp(outG, pg, plaqueCov);
                        outB = Lerp(outB, pb, plaqueCov);
                    }
                }

                var offset = ((py * pixelSize) + px) * 4;
                pixels[offset] = ClampByte(outR);
                pixels[offset + 1] = ClampByte(outG);
                pixels[offset + 2] = ClampByte(outB);
                pixels[offset + 3] = 255;
            }
        }

        return new MirrlyQrRgbaImage(pixelSize, pixelSize, pixels);
    }

    public static byte[] EncodeRgbaPng(int width, int height, byte[] rgbaPixels)
    {
        if (rgbaPixels.Length != width * height * 4)
        {
            throw new ArgumentException("Pixel buffer length does not match width * height * 4.", nameof(rgbaPixels));
        }

        var stride = width * 4;
        var scanlines = new byte[(stride + 1) * height];
        for (var y = 0; y < height; y++)
        {
            var dstRow = y * (stride + 1);
            scanlines[dstRow] = 0; // Filter type None
            Buffer.BlockCopy(rgbaPixels, y * stride, scanlines, dstRow + 1, stride);
        }

        byte[] compressedIdat;
        using (var idatStream = new MemoryStream())
        {
            using (var zlib = new ZLibStream(idatStream, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(scanlines, 0, scanlines.Length);
            }

            compressedIdat = idatStream.ToArray();
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 8;  // Bit depth
        ihdr[9] = 6;  // Color type RGBA
        ihdr[10] = 0; // Compression
        ihdr[11] = 0; // Filter
        ihdr[12] = 0; // Interlace
        WritePngChunk(png, "IHDR", ihdr);
        WritePngChunk(png, "IDAT", compressedIdat);
        WritePngChunk(png, "IEND", ReadOnlySpan<byte>.Empty);

        return png.ToArray();
    }

    private static bool[,] ExtractTrimmedMatrix(List<BitArray> moduleMatrix)
    {
        var rawSize = moduleMatrix.Count;
        var minR = rawSize;
        var maxR = -1;
        var minC = rawSize;
        var maxC = -1;

        for (var r = 0; r < rawSize; r++)
        {
            var row = moduleMatrix[r];
            for (var c = 0; c < Math.Min(rawSize, row.Count); c++)
            {
                if (!row[c])
                {
                    continue;
                }

                if (r < minR) minR = r;
                if (r > maxR) maxR = r;
                if (c < minC) minC = c;
                if (c > maxC) maxC = c;
            }
        }

        if (maxR < minR || maxC < minC)
        {
            return new bool[0, 0];
        }

        var size = Math.Max(maxR - minR + 1, maxC - minC + 1);
        var trimmed = new bool[size, size];
        for (var r = 0; r < size; r++)
        {
            var srcR = minR + r;
            if (srcR >= rawSize)
            {
                continue;
            }

            var row = moduleMatrix[srcR];
            for (var c = 0; c < size; c++)
            {
                var srcC = minC + c;
                trimmed[r, c] = srcC < row.Count && row[srcC];
            }
        }

        return trimmed;
    }

    private static bool IsInFinderPattern(int r, int c, int matrixSize) =>
        (r < 7 && c < 7) ||
        (r < 7 && c >= matrixSize - 7) ||
        (r >= matrixSize - 7 && c < 7);

    private static bool TryEvalFinderCoverage(
        float modX,
        float modY,
        int matrixSize,
        float cellSize,
        out float outerCov,
        out float pupilCov)
    {
        outerCov = 0f;
        pupilCov = 0f;

        (float cx, float cy) finderCenter;
        if (modX >= -0.3f && modX <= 7.3f && modY >= -0.3f && modY <= 7.3f)
        {
            finderCenter = (3.5f, 3.5f);
        }
        else if (modX >= matrixSize - 7.3f && modX <= matrixSize + 0.3f && modY >= -0.3f && modY <= 7.3f)
        {
            finderCenter = (matrixSize - 3.5f, 3.5f);
        }
        else if (modX >= -0.3f && modX <= 7.3f && modY >= matrixSize - 7.3f && modY <= matrixSize + 0.3f)
        {
            finderCenter = (3.5f, matrixSize - 3.5f);
        }
        else
        {
            return false;
        }

        var dxPx = (modX - finderCenter.cx) * cellSize;
        var dyPx = (modY - finderCenter.cy) * cellSize;

        var outerHalf = 3.5f * cellSize;
        var innerGapHalf = 2.5f * cellSize;
        var pupilHalf = 1.5f * cellSize;

        var sdfOuter = SignedDistRoundedBox(dxPx, dyPx, outerHalf, outerHalf, cellSize * 1.15f);
        var sdfGap = SignedDistRoundedBox(dxPx, dyPx, innerGapHalf, innerGapHalf, cellSize * 0.72f);
        var ringSdf = MathF.Max(sdfOuter, -sdfGap);
        outerCov = Math.Clamp(0.5f - ringSdf, 0f, 1f);

        var sdfPupil = SignedDistRoundedBox(dxPx, dyPx, pupilHalf, pupilHalf, cellSize * 0.62f);
        pupilCov = Math.Clamp(0.5f - sdfPupil, 0f, 1f);
        return true;
    }

    private static float EvalConnectedModuleCoverage(
        float u,
        float v,
        bool up,
        bool down,
        bool left,
        bool right,
        float cellSize)
    {
        const float edgeInset = 0.055f;
        var minX = left ? 0f : edgeInset;
        var maxX = right ? 1f : 1f - edgeInset;
        var minY = up ? 0f : edgeInset;
        var maxY = down ? 1f : 1f - edgeInset;

        var halfW = (maxX - minX) * 0.5f * cellSize;
        var halfH = (maxY - minY) * 0.5f * cellSize;
        var cx = (minX + maxX) * 0.5f;
        var cy = (minY + maxY) * 0.5f;

        var dx = (u - cx) * cellSize;
        var dy = (v - cy) * cellSize;

        float radiusPx;
        if (dx <= 0f && dy <= 0f)
        {
            radiusPx = (!up && !left) ? cellSize * 0.41f : 0f;
        }
        else if (dx > 0f && dy <= 0f)
        {
            radiusPx = (!up && !right) ? cellSize * 0.41f : 0f;
        }
        else if (dx <= 0f && dy > 0f)
        {
            radiusPx = (!down && !left) ? cellSize * 0.41f : 0f;
        }
        else
        {
            radiusPx = (!down && !right) ? cellSize * 0.41f : 0f;
        }

        var sdf = SignedDistRoundedBox(dx, dy, halfW, halfH, radiusPx);
        return Math.Clamp(0.5f - sdf, 0f, 1f);
    }

    private static void EvalMirrlyIconEmblem(
        float dx,
        float dy,
        float plaqueHalfSize,
        byte ringR,
        byte ringG,
        byte ringB,
        ref float pr,
        ref float pg,
        ref float pb)
    {
        var iconHalfExtent = plaqueHalfSize * 0.88f;
        if (MathF.Abs(dx) > iconHalfExtent || MathF.Abs(dy) > iconHalfExtent)
        {
            return;
        }

        var rgba = EmbeddedQrEmblemRgba.Value;
        if (rgba is { Length: QrEmblemSize * QrEmblemSize * 4 })
        {
            var u = ((dx / (iconHalfExtent * 2f)) + 0.5f) * (QrEmblemSize - 1);
            var v = ((dy / (iconHalfExtent * 2f)) + 0.5f) * (QrEmblemSize - 1);
            u = Math.Clamp(u, 0f, QrEmblemSize - 1.001f);
            v = Math.Clamp(v, 0f, QrEmblemSize - 1.001f);

            var x0 = (int)u;
            var y0 = (int)v;
            var x1 = Math.Min(x0 + 1, QrEmblemSize - 1);
            var y1 = Math.Min(y0 + 1, QrEmblemSize - 1);
            var fx = u - x0;
            var fy = v - y0;

            var i00 = ((y0 * QrEmblemSize) + x0) * 4;
            var i10 = ((y0 * QrEmblemSize) + x1) * 4;
            var i01 = ((y1 * QrEmblemSize) + x0) * 4;
            var i11 = ((y1 * QrEmblemSize) + x1) * 4;

            var w00 = (1f - fx) * (1f - fy);
            var w10 = fx * (1f - fy);
            var w01 = (1f - fx) * fy;
            var w11 = fx * fy;

            var sr = (rgba[i00] * w00) + (rgba[i10] * w10) + (rgba[i01] * w01) + (rgba[i11] * w11);
            var sg = (rgba[i00 + 1] * w00) + (rgba[i10 + 1] * w10) + (rgba[i01 + 1] * w01) + (rgba[i11 + 1] * w11);
            var sb = (rgba[i00 + 2] * w00) + (rgba[i10 + 2] * w10) + (rgba[i01 + 2] * w01) + (rgba[i11 + 2] * w11);
            var sa = ((rgba[i00 + 3] * w00) + (rgba[i10 + 3] * w10) + (rgba[i01 + 3] * w01) + (rgba[i11 + 3] * w11)) / 255f;

            if (sa > 0.005f)
            {
                pr = Lerp(pr, sr, sa);
                pg = Lerp(pg, sg, sa);
                pb = Lerp(pb, sb, sa);
            }

            return;
        }

        // Fallback minimal screen-and-ears icon if embedded emblem is absent.
        var boxSdf = SignedDistRoundedBox(dx, dy, iconHalfExtent * 0.72f, iconHalfExtent * 0.72f, iconHalfExtent * 0.2f);
        var boxCov = Math.Clamp(0.5f - MathF.Abs(boxSdf), 0f, 1f);
        if (boxCov > 0f)
        {
            pr = Lerp(pr, ringR, boxCov);
            pg = Lerp(pg, ringG, boxCov);
            pb = Lerp(pb, ringB, boxCov);
        }
    }

    private static byte[]? LoadEmbeddedQrEmblemRgba()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(QrEmblemResourceName);
            if (stream is null)
            {
                return null;
            }

            const int expectedBytes = QrEmblemSize * QrEmblemSize * 4;
            var buffer = new byte[expectedBytes];
            using var zlib = new ZLibStream(stream, CompressionMode.Decompress);
            var offset = 0;
            while (offset < expectedBytes)
            {
                var read = zlib.Read(buffer, offset, expectedBytes - offset);
                if (read <= 0)
                {
                    break;
                }

                offset += read;
            }

            return offset == expectedBytes ? buffer : null;
        }
        catch
        {
            return null;
        }
    }

    private static float SignedDistRoundedBox(float x, float y, float halfW, float halfH, float radius)
    {
        var maxRadius = MathF.Min(halfW, halfH);
        radius = Math.Clamp(radius, 0f, maxRadius);
        var qx = MathF.Abs(x) - (halfW - radius);
        var qy = MathF.Abs(y) - (halfH - radius);
        var ox = MathF.Max(qx, 0f);
        var oy = MathF.Max(qy, 0f);
        return MathF.Sqrt((ox * ox) + (oy * oy)) + MathF.Min(MathF.Max(qx, qy), 0f) - radius;
    }

    private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

    private static byte ClampByte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(value), 0, 255);

    private static void WritePngChunk(Stream target, string type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], payload.Length);
        header[4] = (byte)type[0];
        header[5] = (byte)type[1];
        header[6] = (byte)type[2];
        header[7] = (byte)type[3];

        target.Write(header);
        if (!payload.IsEmpty)
        {
            target.Write(payload);
        }

        var crc = ComputeCrc32(header[4..8], payload);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        target.Write(crcBytes);
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            }

            table[i] = c;
        }

        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> payload)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in chunkType)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (var b in payload)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
