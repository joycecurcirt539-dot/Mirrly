using Mirrly.Models;

namespace Mirrly.Services;

internal interface IMirrlyNativeSessionLease : IDisposable
{
    MirrlyNativeResult Start();

    MirrlyNativeResult Stop();

    MirrlyNativeResult SetDisplayPower(bool displayOn);

    MirrlyNativeResult SetSurface(MirrlyVideoSurfaceInfo surface);

    MirrlyNativeResult ResizeSurface(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale);

    MirrlyNativeResult SendKey(
        int androidKeycode,
        MirrlyNativeKeyAction action,
        uint metaState);

    MirrlyNativeResult SendText(string text);

    MirrlyNativeResult SendPointer(
        long pointerId,
        int action,
        float normalizedX,
        float normalizedY,
        uint buttons);

    MirrlyNativeResult SendScroll(
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta);

    MirrlyNativeResult GetStats(out MirrlyNativeSessionStats stats);
}

internal sealed class MirrlyNativeSessionLease : IMirrlyNativeSessionLease
{
    private readonly MirrlyNativeLibrary _library;
    private readonly IDisposable? _callbackRegistration;
    private int _disposed;

    public MirrlyNativeSessionLease(
        MirrlyNativeLibrary library,
        IntPtr handle,
        IDisposable? callbackRegistration)
    {
        _library = library;
        Handle = handle;
        _callbackRegistration = callbackRegistration;
    }

    public IntPtr Handle { get; private set; }

    public bool Started { get; private set; }

    public MirrlyNativeResult Start()
    {
        ThrowIfDisposed();
        var result = _library.StartSession(Handle);
        if (result == MirrlyNativeResult.Ok)
        {
            Started = true;
        }

        return result;
    }

    public MirrlyNativeResult Stop()
    {
        ThrowIfDisposed();
        var handle = Handle;
        if (handle == IntPtr.Zero)
        {
            return MirrlyNativeResult.InvalidArgument;
        }

        var result = _library.StopSession(handle);
        if (result == MirrlyNativeResult.Ok)
        {
            Started = false;
        }

        return result;
    }

    public MirrlyNativeResult SetDisplayPower(bool displayOn)
    {
        ThrowIfDisposed();
        return _library.SetDisplayPower(Handle, displayOn);
    }

    public MirrlyNativeResult SetSurface(MirrlyVideoSurfaceInfo surface)
    {
        ThrowIfDisposed();
        return _library.SetSurface(Handle, surface);
    }

    public MirrlyNativeResult ResizeSurface(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale)
    {
        ThrowIfDisposed();
        return _library.ResizeSurface(Handle, pixelWidth, pixelHeight, rasterizationScale);
    }

    public MirrlyNativeResult SendKey(
        int androidKeycode,
        MirrlyNativeKeyAction action,
        uint metaState)
    {
        ThrowIfDisposed();
        return _library.SendKey(Handle, androidKeycode, action, metaState);
    }

    public MirrlyNativeResult SendText(string text)
    {
        ThrowIfDisposed();
        return _library.SendText(Handle, text);
    }

    public MirrlyNativeResult SendPointer(
        long pointerId,
        int action,
        float normalizedX,
        float normalizedY,
        uint buttons)
    {
        ThrowIfDisposed();
        return _library.SendPointer(
            Handle,
            pointerId,
            action,
            normalizedX,
            normalizedY,
            buttons);
    }

    public MirrlyNativeResult SendScroll(
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta)
    {
        ThrowIfDisposed();
        return _library.SendScroll(
            Handle,
            normalizedX,
            normalizedY,
            horizontalDelta,
            verticalDelta);
    }

    public MirrlyNativeResult GetStats(out MirrlyNativeSessionStats stats)
    {
        ThrowIfDisposed();
        return _library.GetStats(Handle, out stats);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var handle = Handle;
        Handle = IntPtr.Zero;
        if (handle != IntPtr.Zero)
        {
            if (Started)
            {
                _library.StopSession(handle);
                Started = false;
            }

            _library.DestroySession(handle);
        }

        _callbackRegistration?.Dispose();
        GC.SuppressFinalize(this);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
