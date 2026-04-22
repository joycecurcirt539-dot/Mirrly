namespace Mirrly.Models;

public enum MirrlyVideoSurfaceKind
{
    None = 0,
    SwapChainPanel = 1,
    FrameCallbacks = 2,
    Hwnd = 3,
}

public sealed class MirrlyVideoSurfaceInfo
{
    public static MirrlyVideoSurfaceInfo None { get; } = new();

    public MirrlyVideoSurfaceKind Kind { get; init; } = MirrlyVideoSurfaceKind.None;

    public IntPtr NativeTarget { get; init; }

    public int PixelWidth { get; init; }

    public int PixelHeight { get; init; }

    public float RasterizationScale { get; init; } = 1.0f;

    public bool IsValid =>
        Kind == MirrlyVideoSurfaceKind.None ||
        NativeTarget != IntPtr.Zero &&
        PixelWidth > 0 &&
        PixelHeight > 0 &&
        RasterizationScale > 0;
}
