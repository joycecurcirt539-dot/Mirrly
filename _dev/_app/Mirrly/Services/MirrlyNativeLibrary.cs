using System.Runtime.InteropServices;
using Mirrly.Models;

namespace Mirrly.Services;

internal interface IMirrlyNativeLibrary
{
    string LibraryPath { get; }

    MirrlyNativeResult CreateSession(
        MirrlyNativeSessionOptions options,
        MirrlyNativeCallbacks? callbacks,
        out IMirrlyNativeSessionLease? session);
}

internal sealed class MirrlyNativeLibrary : IMirrlyNativeLibrary, IDisposable
{
    private readonly nint _handle;
    private readonly MirrlyGetVersionDelegate _getVersion;
    private readonly MirrlySessionCreateDelegate _sessionCreate;
    private readonly MirrlySessionStartDelegate _sessionStart;
    private readonly MirrlySessionStopDelegate _sessionStop;
    private readonly MirrlySessionDestroyDelegate _sessionDestroy;
    private readonly MirrlySessionSetSurfaceDelegate _sessionSetSurface;
    private readonly MirrlySessionResizeDelegate _sessionResize;
    private readonly MirrlySessionSetDisplayPowerDelegate _sessionSetDisplayPower;
    private readonly MirrlySessionGetStatsDelegate _sessionGetStats;
    private readonly MirrlySessionSendKeyDelegate _sessionSendKey;
    private readonly MirrlySessionSendTextDelegate _sessionSendText;
    private readonly MirrlySessionSendPointerDelegate _sessionSendPointer;
    private readonly MirrlySessionSendScrollDelegate _sessionSendScroll;

    private MirrlyNativeLibrary(
        nint handle,
        string libraryPath,
        MirrlyGetVersionDelegate getVersion,
        MirrlySessionCreateDelegate sessionCreate,
        MirrlySessionStartDelegate sessionStart,
        MirrlySessionStopDelegate sessionStop,
        MirrlySessionDestroyDelegate sessionDestroy,
        MirrlySessionSetSurfaceDelegate sessionSetSurface,
        MirrlySessionResizeDelegate sessionResize,
        MirrlySessionSetDisplayPowerDelegate sessionSetDisplayPower,
        MirrlySessionGetStatsDelegate sessionGetStats,
        MirrlySessionSendKeyDelegate sessionSendKey,
        MirrlySessionSendTextDelegate sessionSendText,
        MirrlySessionSendPointerDelegate sessionSendPointer,
        MirrlySessionSendScrollDelegate sessionSendScroll)
    {
        _handle = handle;
        LibraryPath = libraryPath;
        _getVersion = getVersion;
        _sessionCreate = sessionCreate;
        _sessionStart = sessionStart;
        _sessionStop = sessionStop;
        _sessionDestroy = sessionDestroy;
        _sessionSetSurface = sessionSetSurface;
        _sessionResize = sessionResize;
        _sessionSetDisplayPower = sessionSetDisplayPower;
        _sessionGetStats = sessionGetStats;
        _sessionSendKey = sessionSendKey;
        _sessionSendText = sessionSendText;
        _sessionSendPointer = sessionSendPointer;
        _sessionSendScroll = sessionSendScroll;
    }

    public string LibraryPath { get; }

    public string Version
    {
        get
        {
            var pointer = _getVersion();
            return pointer == IntPtr.Zero
                ? "unknown"
                : Marshal.PtrToStringUTF8(pointer) ?? "unknown";
        }
    }

    internal delegate bool TryLoadNativeHandleDelegate(string path, out nint handle);

    public static bool TryLoad(WorkspaceContext workspace, out MirrlyNativeLibrary? library, out string details) =>
        TryLoadCore(
            GetCandidatePaths(workspace),
            File.Exists,
            NativeLibrary.TryLoad,
            NativeLibrary.Free,
            NativeLibrary.GetExport,
            out library,
            out details);

    internal static bool TryLoadCore(
        IEnumerable<string> candidatePaths,
        Func<string, bool> fileExists,
        TryLoadNativeHandleDelegate tryLoadHandle,
        Action<nint> freeHandle,
        Func<nint, string, nint> getExport,
        out MirrlyNativeLibrary? library,
        out string details)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();

        foreach (var rawCandidatePath in candidatePaths)
        {
            if (string.IsNullOrWhiteSpace(rawCandidatePath))
            {
                continue;
            }

            string candidatePath;
            try
            {
                candidatePath = Path.GetFullPath(rawCandidatePath);
            }
            catch
            {
                candidatePath = rawCandidatePath;
            }

            if (!seen.Add(candidatePath) || !fileExists(candidatePath))
            {
                continue;
            }

            if (!tryLoadHandle(candidatePath, out var handle) || handle == IntPtr.Zero)
            {
                failures.Add($"Найден native backend, но загрузить его не удалось: {candidatePath}");
                continue;
            }

            try
            {
                var loaded = new MirrlyNativeLibrary(
                    handle,
                    candidatePath,
                    GetDelegate<MirrlyGetVersionDelegate>(handle, "mirrly_get_version", getExport),
                    GetDelegate<MirrlySessionCreateDelegate>(handle, "mirrly_session_create", getExport),
                    GetDelegate<MirrlySessionStartDelegate>(handle, "mirrly_session_start", getExport),
                    GetDelegate<MirrlySessionStopDelegate>(handle, "mirrly_session_stop", getExport),
                    GetDelegate<MirrlySessionDestroyDelegate>(handle, "mirrly_session_destroy", getExport),
                    GetDelegate<MirrlySessionSetSurfaceDelegate>(handle, "mirrly_session_set_surface", getExport),
                    GetDelegate<MirrlySessionResizeDelegate>(handle, "mirrly_session_resize", getExport),
                    GetDelegate<MirrlySessionSetDisplayPowerDelegate>(handle, "mirrly_session_set_display_power", getExport),
                    GetDelegate<MirrlySessionGetStatsDelegate>(handle, "mirrly_session_get_stats", getExport),
                    GetDelegate<MirrlySessionSendKeyDelegate>(handle, "mirrly_session_send_key", getExport),
                    GetDelegate<MirrlySessionSendTextDelegate>(handle, "mirrly_session_send_text", getExport),
                    GetDelegate<MirrlySessionSendPointerDelegate>(handle, "mirrly_session_send_pointer", getExport),
                    GetDelegate<MirrlySessionSendScrollDelegate>(handle, "mirrly_session_send_scroll", getExport));

                details = failures.Count == 0
                    ? $"Native backend загружен: {candidatePath}"
                    : $"Native backend загружен: {candidatePath} (пропущено неисправных кандидатов: {failures.Count})";
                library = loaded;
                return true;
            }
            catch (Exception ex)
            {
                freeHandle(handle);
                failures.Add($"Native backend найден, но ABI не совпал ({candidatePath}): {ex.Message}");
            }
        }

        details = failures.Count > 0
            ? string.Join("; ", failures)
            : "Mirrly.Native.dll не найдена в каталогах runtime.";
        library = null;
        return false;
    }

    MirrlyNativeResult IMirrlyNativeLibrary.CreateSession(
        MirrlyNativeSessionOptions options,
        MirrlyNativeCallbacks? callbacks,
        out IMirrlyNativeSessionLease? session)
    {
        var result = CreateSession(options, callbacks, out MirrlyNativeSessionLease? concreteLease);
        session = concreteLease;
        return result;
    }

    public MirrlyNativeResult CreateSession(
        MirrlyNativeSessionOptions options,
        MirrlyNativeCallbacks? callbacks,
        out MirrlyNativeSessionLease? session)
    {
        var nativeOptions = default(MirrlyNativeSessionOptionsNative);
        IntPtr callbacksPointer = IntPtr.Zero;
        CallbackRegistration? callbackRegistration = null;
        IntPtr sessionHandle = IntPtr.Zero;
        session = null;

        try
        {
            nativeOptions.AdbPath = Marshal.StringToCoTaskMemUTF8(options.AdbPath);
            nativeOptions.ServerJarPath = Marshal.StringToCoTaskMemUTF8(options.ServerJarPath);
            nativeOptions.Serial = Marshal.StringToCoTaskMemUTF8(options.Serial);
            nativeOptions.ProfileId = Marshal.StringToCoTaskMemUTF8(options.ProfileId);
            nativeOptions.RecordingPath = string.IsNullOrWhiteSpace(options.RecordingPath)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.RecordingPath);
            nativeOptions.RecordingFormat = string.IsNullOrWhiteSpace(options.RecordingFormat)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.RecordingFormat);
            nativeOptions.AudioSource = string.IsNullOrWhiteSpace(options.AudioSource)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.AudioSource);
            nativeOptions.VideoCodec = Marshal.StringToCoTaskMemUTF8(options.VideoCodec);
            nativeOptions.AudioCodec = Marshal.StringToCoTaskMemUTF8(options.AudioCodec);
            nativeOptions.VideoCodecOptions = string.IsNullOrWhiteSpace(options.VideoCodecOptions)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.VideoCodecOptions);
            nativeOptions.AudioCodecOptions = string.IsNullOrWhiteSpace(options.AudioCodecOptions)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.AudioCodecOptions);
            nativeOptions.VideoEncoder = string.IsNullOrWhiteSpace(options.VideoEncoder)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.VideoEncoder);
            nativeOptions.AudioEncoder = string.IsNullOrWhiteSpace(options.AudioEncoder)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.AudioEncoder);
            nativeOptions.MaxFps = string.IsNullOrWhiteSpace(options.MaxFps)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.MaxFps);
            nativeOptions.PortRange = string.IsNullOrWhiteSpace(options.PortRange)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.PortRange);
            nativeOptions.VideoBitRate = options.VideoBitRate;
            nativeOptions.AudioBitRate = options.AudioBitRate;
            nativeOptions.ScreenOffTimeoutSeconds = options.ScreenOffTimeoutSeconds ?? 0;
            nativeOptions.ForceAdbForward = options.ForceAdbForward;
            nativeOptions.AudioOutputDevice = string.IsNullOrWhiteSpace(options.AudioOutputDevice)
                ? IntPtr.Zero
                : Marshal.StringToCoTaskMemUTF8(options.AudioOutputDevice);
            nativeOptions.AudioOutputBufferMs = options.AudioOutputBufferMs;
            nativeOptions.AudioVolumePercent = options.AudioVolumePercent;
            nativeOptions.AudioMuted = options.AudioMuted;
            nativeOptions.VideoEnabled = options.VideoEnabled;
            nativeOptions.AudioEnabled = options.AudioEnabled;
            nativeOptions.ControlEnabled = options.ControlEnabled;

            if (callbacks is not null)
            {
                callbackRegistration = new CallbackRegistration(callbacks);
                callbacksPointer = callbackRegistration.AllocateNativeStruct();
            }

            var result = _sessionCreate(ref nativeOptions, callbacksPointer, out sessionHandle);
            if (result != MirrlyNativeResult.Ok)
            {
                if (sessionHandle != IntPtr.Zero)
                {
                    _sessionDestroy(sessionHandle);
                }

                callbackRegistration?.Dispose();
                return result;
            }

            session = new MirrlyNativeSessionLease(this, sessionHandle, callbackRegistration);
            return result;
        }
        finally
        {
            if (callbacksPointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(callbacksPointer);
            }

            FreeUtf8(nativeOptions.AdbPath);
            FreeUtf8(nativeOptions.ServerJarPath);
            FreeUtf8(nativeOptions.Serial);
            FreeUtf8(nativeOptions.ProfileId);
            FreeUtf8(nativeOptions.RecordingPath);
            FreeUtf8(nativeOptions.RecordingFormat);
            FreeUtf8(nativeOptions.AudioSource);
            FreeUtf8(nativeOptions.VideoCodec);
            FreeUtf8(nativeOptions.AudioCodec);
            FreeUtf8(nativeOptions.VideoCodecOptions);
            FreeUtf8(nativeOptions.AudioCodecOptions);
            FreeUtf8(nativeOptions.VideoEncoder);
            FreeUtf8(nativeOptions.AudioEncoder);
            FreeUtf8(nativeOptions.MaxFps);
            FreeUtf8(nativeOptions.PortRange);
            FreeUtf8(nativeOptions.AudioOutputDevice);
        }
    }

    public MirrlyNativeResult StartSession(IntPtr sessionHandle) => _sessionStart(sessionHandle);

    public MirrlyNativeResult StopSession(IntPtr sessionHandle) => _sessionStop(sessionHandle);

    public void DestroySession(IntPtr sessionHandle)
    {
        if (sessionHandle != IntPtr.Zero)
        {
            _sessionDestroy(sessionHandle);
        }
    }

    public MirrlyNativeResult SetDisplayPower(IntPtr sessionHandle, bool displayOn) =>
        _sessionSetDisplayPower(sessionHandle, displayOn);

    public MirrlyNativeResult SetSurface(IntPtr sessionHandle, MirrlyVideoSurfaceInfo surface)
    {
        var nativeSurface = new MirrlyNativeSurfaceDesc
        {
            Kind = (MirrlyNativeSurfaceKind)surface.Kind,
            NativeTarget = surface.NativeTarget,
            Width = surface.PixelWidth,
            Height = surface.PixelHeight,
            RasterizationScale = surface.RasterizationScale,
        };

        return _sessionSetSurface(sessionHandle, ref nativeSurface);
    }

    public MirrlyNativeResult ResizeSurface(
        IntPtr sessionHandle,
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale) =>
        _sessionResize(sessionHandle, pixelWidth, pixelHeight, rasterizationScale);

    public MirrlyNativeResult SendKey(
        IntPtr sessionHandle,
        int androidKeycode,
        MirrlyNativeKeyAction action,
        uint metaState) =>
        _sessionSendKey(sessionHandle, androidKeycode, action, metaState);

    public MirrlyNativeResult SendText(IntPtr sessionHandle, string text)
    {
        var textPointer = IntPtr.Zero;
        try
        {
            textPointer = Marshal.StringToCoTaskMemUTF8(text);
            return _sessionSendText(sessionHandle, textPointer);
        }
        finally
        {
            FreeUtf8(textPointer);
        }
    }

    public MirrlyNativeResult SendPointer(
        IntPtr sessionHandle,
        long pointerId,
        int action,
        float normalizedX,
        float normalizedY,
        uint buttons) =>
        _sessionSendPointer(
            sessionHandle,
            pointerId,
            action,
            normalizedX,
            normalizedY,
            buttons);

    public MirrlyNativeResult SendScroll(
        IntPtr sessionHandle,
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta) =>
        _sessionSendScroll(
            sessionHandle,
            normalizedX,
            normalizedY,
            horizontalDelta,
            verticalDelta);

    public MirrlyNativeResult GetStats(IntPtr sessionHandle, out MirrlyNativeSessionStats stats)
    {
        var nativeStats = default(MirrlyNativeSessionStatsNative);
        var result = _sessionGetStats(sessionHandle, ref nativeStats);
        stats = new MirrlyNativeSessionStats(
            nativeStats.VideoFramesDecoded,
            nativeStats.VideoFramesRendered,
            nativeStats.AudioPacketsDecoded,
            nativeStats.AudioFramesRendered,
            nativeStats.AudioFramesDropped,
            nativeStats.AudioRendererUnderruns,
            nativeStats.AudioDeviceReopenCount,
            nativeStats.AudioSyncCorrectionCount,
            nativeStats.ControlMessagesSent,
            nativeStats.AverageVideoLatencyMs,
            nativeStats.AverageAudioLatencyMs,
            nativeStats.CurrentAudioLatencyMs,
            nativeStats.MaxAudioLatencyMs);
        return result;
    }

    public void Dispose()
    {
        NativeLibrary.Free(_handle);
        GC.SuppressFinalize(this);
    }

    private static IEnumerable<string> GetCandidatePaths(WorkspaceContext workspace)
    {
        var scrcpyEnginePaths = GetScrcpyEngineCandidatePaths(workspace);
        var scaffoldAndFallbackPaths = GetScaffoldAndFallbackCandidatePaths(workspace);

        return ShouldPreferScaffold()
            ? scaffoldAndFallbackPaths.Concat(scrcpyEnginePaths)
            : scrcpyEnginePaths.Concat(scaffoldAndFallbackPaths);
    }

    private static IEnumerable<string> GetScrcpyEngineCandidatePaths(WorkspaceContext workspace)
    {
        yield return Path.Combine(workspace.NativeRoot, "scrcpy-engine", "Mirrly.Native.dll");
        foreach (var developerNativeRoot in GetDeveloperNativeRoots())
        {
            yield return Path.Combine(developerNativeRoot, "scrcpy-engine", "Mirrly.Native.dll");
        }
    }

    private static IEnumerable<string> GetScaffoldAndFallbackCandidatePaths(WorkspaceContext workspace)
    {
        yield return Path.Combine(AppContext.BaseDirectory, "Mirrly.Native.dll");
        yield return workspace.MirrlyNativeLibraryPath;
        foreach (var developerNativeRoot in GetDeveloperNativeRoots())
        {
            yield return Path.Combine(developerNativeRoot, "Mirrly.Native.dll");
        }

        yield return Path.Combine(workspace.NativeRoot, "win-x64", "Mirrly.Native.dll");
        yield return Path.Combine(workspace.NativeRoot, "Mirrly.Native", "bin", "x64", "Mirrly.Native.dll");
    }

    private static IEnumerable<string> GetDeveloperNativeRoots()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var directDevNative = Path.Combine(current.FullName, "_native");
            if (Directory.Exists(directDevNative))
            {
                yield return directDevNative;
            }

            var nestedDevNative = Path.Combine(current.FullName, "_dev", "_native");
            if (Directory.Exists(nestedDevNative))
            {
                yield return nestedDevNative;
            }

            current = current.Parent;
        }
    }

    private static bool ShouldPreferScaffold()
    {
        var flavor = Environment.GetEnvironmentVariable("MIRRLY_NATIVE_ENGINE_FLAVOR")?.Trim();
        return string.Equals(
            flavor,
            "scaffold",
            StringComparison.OrdinalIgnoreCase);
    }

    private static TDelegate GetDelegate<TDelegate>(
        nint handle,
        string exportName,
        Func<nint, string, nint> getExport)
        where TDelegate : Delegate
    {
        var export = getExport(handle, exportName);
        if (export == IntPtr.Zero)
        {
            throw new EntryPointNotFoundException($"Unable to find an entry point named '{exportName}'.");
        }

        return Marshal.GetDelegateForFunctionPointer<TDelegate>(export);
    }

    private static void FreeUtf8(IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MirrlyNativeSessionOptionsNative
    {
        public IntPtr AdbPath;
        public IntPtr ServerJarPath;
        public IntPtr Serial;
        public IntPtr ProfileId;
        public IntPtr RecordingPath;
        public IntPtr RecordingFormat;
        public IntPtr AudioSource;
        public IntPtr VideoCodec;
        public IntPtr AudioCodec;
        public IntPtr VideoCodecOptions;
        public IntPtr AudioCodecOptions;
        public IntPtr VideoEncoder;
        public IntPtr AudioEncoder;
        public IntPtr MaxFps;
        public IntPtr PortRange;
        public uint VideoBitRate;
        public uint AudioBitRate;
        public uint ScreenOffTimeoutSeconds;
        [MarshalAs(UnmanagedType.I1)] public bool ForceAdbForward;
        public IntPtr AudioOutputDevice;
        public uint AudioOutputBufferMs;
        public uint AudioVolumePercent;
        [MarshalAs(UnmanagedType.I1)] public bool AudioMuted;
        [MarshalAs(UnmanagedType.I1)] public bool VideoEnabled;
        [MarshalAs(UnmanagedType.I1)] public bool AudioEnabled;
        [MarshalAs(UnmanagedType.I1)] public bool ControlEnabled;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MirrlyNativeCallbacksNative
    {
        public IntPtr Context;
        public IntPtr OnLog;
        public IntPtr OnClipboard;
        public IntPtr OnSessionEvent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MirrlyNativeSessionStatsNative
    {
        public ulong VideoFramesDecoded;
        public ulong VideoFramesRendered;
        public ulong AudioPacketsDecoded;
        public ulong AudioFramesRendered;
        public ulong AudioFramesDropped;
        public ulong AudioRendererUnderruns;
        public ulong AudioDeviceReopenCount;
        public ulong AudioSyncCorrectionCount;
        public ulong ControlMessagesSent;
        public uint AverageVideoLatencyMs;
        public uint AverageAudioLatencyMs;
        public uint CurrentAudioLatencyMs;
        public uint MaxAudioLatencyMs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MirrlyNativeSurfaceDesc
    {
        public MirrlyNativeSurfaceKind Kind;
        public IntPtr NativeTarget;
        public int Width;
        public int Height;
        public float RasterizationScale;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr MirrlyGetVersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionCreateDelegate(
        ref MirrlyNativeSessionOptionsNative options,
        IntPtr callbacks,
        out IntPtr outSession);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionStartDelegate(IntPtr sessionHandle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionStopDelegate(IntPtr sessionHandle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void MirrlySessionDestroyDelegate(IntPtr sessionHandle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionSetSurfaceDelegate(
        IntPtr sessionHandle,
        ref MirrlyNativeSurfaceDesc surface);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionResizeDelegate(
        IntPtr sessionHandle,
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionSetDisplayPowerDelegate(
        IntPtr sessionHandle,
        [MarshalAs(UnmanagedType.I1)] bool displayOn);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionGetStatsDelegate(
        IntPtr sessionHandle,
        ref MirrlyNativeSessionStatsNative stats);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionSendKeyDelegate(
        IntPtr sessionHandle,
        int androidKeycode,
        MirrlyNativeKeyAction action,
        uint metaState);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionSendTextDelegate(
        IntPtr sessionHandle,
        IntPtr utf8Text);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionSendPointerDelegate(
        IntPtr sessionHandle,
        long pointerId,
        int action,
        float normalizedX,
        float normalizedY,
        uint buttons);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate MirrlyNativeResult MirrlySessionSendScrollDelegate(
        IntPtr sessionHandle,
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void MirrlyNativeLogCallbackDelegate(
        IntPtr context,
        MirrlyNativeLogLevelNative level,
        IntPtr message);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void MirrlyNativeClipboardCallbackDelegate(IntPtr context, IntPtr text);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void MirrlyNativeSessionEventCallbackDelegate(IntPtr context, IntPtr eventName);

    private enum MirrlyNativeLogLevelNative
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warn = 3,
        Error = 4,
    }

    private enum MirrlyNativeSurfaceKind
    {
        None = 0,
        SwapChain = 1,
        FrameCallbacks = 2,
        Hwnd = 3,
    }

    internal sealed class CallbackRegistration : IDisposable
    {
        private readonly MirrlyNativeCallbacks _callbacks;
        private readonly GCHandle _selfHandle;
        private readonly MirrlyNativeLogCallbackDelegate _logDelegate;
        private readonly MirrlyNativeClipboardCallbackDelegate _clipboardDelegate;
        private readonly MirrlyNativeSessionEventCallbackDelegate _sessionEventDelegate;
        private bool _disposed;

        public CallbackRegistration(MirrlyNativeCallbacks callbacks)
        {
            _callbacks = callbacks;
            _selfHandle = GCHandle.Alloc(this);
            _logDelegate = ForwardLog;
            _clipboardDelegate = ForwardClipboard;
            _sessionEventDelegate = ForwardSessionEvent;
        }

        public IntPtr AllocateNativeStruct()
        {
            ThrowIfDisposed();

            var nativeCallbacks = new MirrlyNativeCallbacksNative
            {
                Context = GCHandle.ToIntPtr(_selfHandle),
                OnLog = Marshal.GetFunctionPointerForDelegate(_logDelegate),
                OnClipboard = Marshal.GetFunctionPointerForDelegate(_clipboardDelegate),
                OnSessionEvent = Marshal.GetFunctionPointerForDelegate(_sessionEventDelegate),
            };

            var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<MirrlyNativeCallbacksNative>());
            Marshal.StructureToPtr(nativeCallbacks, pointer, false);
            return pointer;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_selfHandle.IsAllocated)
            {
                _selfHandle.Free();
            }
        }

        private void ThrowIfDisposed()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        private static CallbackRegistration? FromContext(IntPtr context)
        {
            if (context == IntPtr.Zero)
            {
                return null;
            }

            var handle = GCHandle.FromIntPtr(context);
            return handle.Target as CallbackRegistration;
        }

        private static void ForwardLog(IntPtr context, MirrlyNativeLogLevelNative level, IntPtr message)
        {
            var registration = FromContext(context);
            registration?._callbacks.OnLog?.Invoke(
                (MirrlyNativeLogLevel)(int) level,
                Marshal.PtrToStringUTF8(message) ?? string.Empty);
        }

        private static void ForwardClipboard(IntPtr context, IntPtr text)
        {
            var registration = FromContext(context);
            registration?._callbacks.OnClipboard?.Invoke(
                Marshal.PtrToStringUTF8(text) ?? string.Empty);
        }

        private static void ForwardSessionEvent(IntPtr context, IntPtr eventName)
        {
            var registration = FromContext(context);
            registration?._callbacks.OnSessionEvent?.Invoke(
                Marshal.PtrToStringUTF8(eventName) ?? string.Empty);
        }
    }
}
