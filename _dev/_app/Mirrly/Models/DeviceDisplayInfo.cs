namespace Mirrly.Models;

public sealed class DeviceDisplayInfo
{
    public static DeviceDisplayInfo Empty { get; } = new();

    public int Width { get; init; }

    public int Height { get; init; }

    public int DensityDpi { get; init; }

    public double Xdpi { get; init; }

    public double Ydpi { get; init; }

    public bool IsValid => Width > 0 && Height > 0;

    public double AspectRatio => IsValid ? (double)Width / Height : 0;

    public string ResolutionText => IsValid ? $"{Width}x{Height}" : string.Empty;

    public string DensityText => DensityDpi > 0 ? $"{DensityDpi} dpi" : string.Empty;

    public string SummaryText
    {
        get
        {
            var parts = new List<string>();
            if (IsValid)
            {
                parts.Add(ResolutionText);
            }

            if (DensityDpi > 0)
            {
                parts.Add(DensityText);
            }

            return string.Join("  •  ", parts);
        }
    }
}
