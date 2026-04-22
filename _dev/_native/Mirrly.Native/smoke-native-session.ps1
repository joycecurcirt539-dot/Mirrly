param(
    [string] $Serial,

    [string] $ProfileId = "standard",

    [string] $VideoCodec = "h264",

    [string] $AudioCodec = "opus",

    [string] $VideoCodecOptions,

    [string] $AudioCodecOptions,

    [string] $VideoEncoder,

    [string] $AudioEncoder,

    [string] $MaxFps,

    [string] $PortRange,

    [string] $LibraryPath,

    [string] $AdbPath,

    [string] $ServerJarPath,

    [ValidateSet("Scaffold", "ScrcpyEngine")]
    [string] $Flavor = "ScrcpyEngine",

    [int] $HoldSeconds = 5,

    [int] $StatsIntervalSeconds = 0,

    [ValidateRange(20, 250)]
    [int] $AudioOutputBufferMs = 45,

    [ValidateRange(0, [int]::MaxValue)]
    [int] $VideoBitRate = 0,

    [ValidateRange(0, [int]::MaxValue)]
    [int] $AudioBitRate = 0,

    [ValidateRange(0, [int]::MaxValue)]
    [int] $ScreenOffTimeoutSeconds = 0,

    [switch] $ForceAdbForward,

    [switch] $NoVideo,

    [switch] $NoAudio,

    [switch] $NoControl,

    [switch] $ExerciseInput,

    [string] $ScenarioLabel,

    [string] $RecordPath,

    [string] $RecordFormat
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$scrcpyRoot = Join-Path $repoRoot "_dev\_bin\scrcpy"
$resolvedAdbPath = if ([string]::IsNullOrWhiteSpace($AdbPath)) {
    Join-Path $scrcpyRoot "adb.exe"
} else {
    $AdbPath
}
$resolvedServerJarPath = if ([string]::IsNullOrWhiteSpace($ServerJarPath)) {
    Join-Path $scrcpyRoot "scrcpy-server"
} else {
    $ServerJarPath
}
$nativeRoot = Join-Path $repoRoot "_dev\_native"
$resolvedLibraryPath = if (-not [string]::IsNullOrWhiteSpace($LibraryPath)) {
    $LibraryPath
} elseif ($Flavor -eq "ScrcpyEngine") {
    Join-Path $nativeRoot "scrcpy-engine\Mirrly.Native.dll"
} else {
    Join-Path $nativeRoot "Mirrly.Native.dll"
}

if (-not (Test-Path $resolvedAdbPath)) {
    throw "adb.exe was not found: $resolvedAdbPath"
}

if (-not (Test-Path $resolvedServerJarPath)) {
    throw "scrcpy-server was not found: $resolvedServerJarPath"
}

if (-not (Test-Path $resolvedLibraryPath)) {
    throw "Mirrly.Native.dll was not found: $resolvedLibraryPath"
}

if ([string]::IsNullOrWhiteSpace($Serial)) {
    $devicesOutput = & $resolvedAdbPath devices
    if ($LASTEXITCODE -ne 0) {
        throw "adb devices failed with exit code $LASTEXITCODE"
    }

    $Serial = $devicesOutput |
        Where-Object { $_ -match "^\S+\s+device$" } |
        ForEach-Object { ($_ -split "\s+")[0] } |
        Select-Object -First 1
}

if ([string]::IsNullOrWhiteSpace($Serial)) {
    throw "No authorized Android device is connected. Connect a phone, authorize USB debugging, then rerun this smoke test."
}

if (-not [string]::IsNullOrWhiteSpace($RecordPath)) {
    $recordDirectory = Split-Path -Path $RecordPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($recordDirectory)) {
        New-Item -ItemType Directory -Force -Path $recordDirectory | Out-Null
    }
}

$source = @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class MirrlyNativeSessionSmoke
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [StructLayout(LayoutKind.Sequential)]
    private struct Options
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
    private struct Callbacks
    {
        public IntPtr Context;
        public IntPtr OnLog;
        public IntPtr OnClipboard;
        public IntPtr OnSessionEvent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Stats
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

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetVersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionCreateDelegate(ref Options options, IntPtr callbacks, out IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionStartDelegate(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionStopDelegate(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SessionDestroyDelegate(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionGetStatsDelegate(IntPtr session, ref Stats stats);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionSetDisplayPowerDelegate(IntPtr session, [MarshalAs(UnmanagedType.I1)] bool displayOn);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionSendKeyDelegate(IntPtr session, int androidKeycode, int action, uint metaState);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionSendPointerDelegate(
        IntPtr session,
        long pointerId,
        int action,
        float normalizedX,
        float normalizedY,
        uint buttons);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionSendScrollDelegate(
        IntPtr session,
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void LogCallbackDelegate(IntPtr context, int level, IntPtr message);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ClipboardCallbackDelegate(IntPtr context, IntPtr text);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SessionEventCallbackDelegate(IntPtr context, IntPtr eventName);

    private static readonly LogCallbackDelegate LogCallback = OnLog;
    private static readonly ClipboardCallbackDelegate ClipboardCallback = OnClipboard;
    private static readonly SessionEventCallbackDelegate SessionEventCallback = OnSessionEvent;

    public static string Run(
        string libraryPath,
        string adbPath,
        string serverJarPath,
        string serial,
        string profileId,
        string recordingPath,
        string recordingFormat,
        int holdSeconds,
        int statsIntervalSeconds,
        string scenarioLabel,
        string videoCodec,
        string audioCodec,
        string videoCodecOptions,
        string audioCodecOptions,
        string videoEncoder,
        string audioEncoder,
        string maxFps,
        string portRange,
        int audioOutputBufferMs,
        int videoBitRate,
        int audioBitRate,
        int screenOffTimeoutSeconds,
        bool forceAdbForward,
        bool videoEnabled,
        bool audioEnabled,
        bool controlEnabled,
        bool exerciseInput)
    {
        string libraryDirectory = System.IO.Path.GetDirectoryName(libraryPath);
        if (!string.IsNullOrEmpty(libraryDirectory))
        {
            SetDllDirectoryW(libraryDirectory);
        }

        IntPtr handle = LoadLibraryW(libraryPath);
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("LoadLibraryW failed: " + Marshal.GetLastWin32Error());
        }

        var getVersion = Resolve<GetVersionDelegate>(handle, "mirrly_get_version");
        var create = Resolve<SessionCreateDelegate>(handle, "mirrly_session_create");
        var start = Resolve<SessionStartDelegate>(handle, "mirrly_session_start");
        var stop = Resolve<SessionStopDelegate>(handle, "mirrly_session_stop");
        var destroy = Resolve<SessionDestroyDelegate>(handle, "mirrly_session_destroy");
        var getStats = Resolve<SessionGetStatsDelegate>(handle, "mirrly_session_get_stats");
        var setDisplayPower = Resolve<SessionSetDisplayPowerDelegate>(handle, "mirrly_session_set_display_power");
        var sendKey = Resolve<SessionSendKeyDelegate>(handle, "mirrly_session_send_key");
        var sendPointer = Resolve<SessionSendPointerDelegate>(handle, "mirrly_session_send_pointer");
        var sendScroll = Resolve<SessionSendScrollDelegate>(handle, "mirrly_session_send_scroll");

        var options = new Options
        {
            AdbPath = StringToUtf8(adbPath),
            ServerJarPath = StringToUtf8(serverJarPath),
            Serial = StringToUtf8(serial),
            ProfileId = StringToUtf8(profileId),
            RecordingPath = string.IsNullOrEmpty(recordingPath) ? IntPtr.Zero : StringToUtf8(recordingPath),
            RecordingFormat = string.IsNullOrEmpty(recordingFormat) ? IntPtr.Zero : StringToUtf8(recordingFormat),
            AudioSource = IntPtr.Zero,
            VideoCodec = StringToUtf8(videoCodec),
            AudioCodec = StringToUtf8(audioCodec),
            VideoCodecOptions = string.IsNullOrEmpty(videoCodecOptions) ? IntPtr.Zero : StringToUtf8(videoCodecOptions),
            AudioCodecOptions = string.IsNullOrEmpty(audioCodecOptions) ? IntPtr.Zero : StringToUtf8(audioCodecOptions),
            VideoEncoder = string.IsNullOrEmpty(videoEncoder) ? IntPtr.Zero : StringToUtf8(videoEncoder),
            AudioEncoder = string.IsNullOrEmpty(audioEncoder) ? IntPtr.Zero : StringToUtf8(audioEncoder),
            MaxFps = string.IsNullOrEmpty(maxFps) ? IntPtr.Zero : StringToUtf8(maxFps),
            PortRange = string.IsNullOrEmpty(portRange) ? IntPtr.Zero : StringToUtf8(portRange),
            VideoBitRate = (uint)Math.Max(0, videoBitRate),
            AudioBitRate = (uint)Math.Max(0, audioBitRate),
            ScreenOffTimeoutSeconds = (uint)Math.Max(0, screenOffTimeoutSeconds),
            ForceAdbForward = forceAdbForward,
            AudioOutputDevice = IntPtr.Zero,
            AudioOutputBufferMs = (uint)Math.Max(20, Math.Min(250, audioOutputBufferMs)),
            AudioVolumePercent = 100,
            AudioMuted = false,
            VideoEnabled = videoEnabled,
            AudioEnabled = audioEnabled,
            ControlEnabled = controlEnabled,
        };

        var callbacks = new Callbacks
        {
            Context = IntPtr.Zero,
            OnLog = Marshal.GetFunctionPointerForDelegate(LogCallback),
            OnClipboard = Marshal.GetFunctionPointerForDelegate(ClipboardCallback),
            OnSessionEvent = Marshal.GetFunctionPointerForDelegate(SessionEventCallback),
        };

        IntPtr session = IntPtr.Zero;
        try
        {
            string version = PtrToUtf8(getVersion());
            IntPtr callbacksPointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Callbacks)));
            Marshal.StructureToPtr(callbacks, callbacksPointer, false);

            int createResult = create(ref options, callbacksPointer, out session);
            Marshal.FreeHGlobal(callbacksPointer);
            if (createResult != 0)
            {
                return string.Format("version={0}; create={1}", version, createResult);
            }

            int startResult = start(session);
            Stats stats = default(Stats);
            if (startResult == 0 && holdSeconds > 0)
            {
                if (controlEnabled)
                {
                    setDisplayPower(session, true);
                    if (exerciseInput)
                    {
                        sendKey(session, 3, 0, 0);
                        sendKey(session, 3, 1, 0);
                        sendPointer(session, 0, 0, 0.5f, 0.5f, 0);
                        sendPointer(session, 0, 1, 0.5f, 0.5f, 0);
                        sendScroll(session, 0.5f, 0.5f, 0, -1.0f);
                    }
                }

                if (statsIntervalSeconds > 0)
                {
                    DateTime startedAt = DateTime.UtcNow;
                    DateTime deadline = startedAt.AddSeconds(holdSeconds);
                    int sampleIndex = 1;
                    while (DateTime.UtcNow < deadline)
                    {
                        TimeSpan remaining = deadline - DateTime.UtcNow;
                        if (remaining <= TimeSpan.Zero)
                        {
                            break;
                        }

                        TimeSpan delay = TimeSpan.FromSeconds(statsIntervalSeconds);
                        if (remaining < delay)
                        {
                            delay = remaining;
                        }

                        if (delay > TimeSpan.Zero)
                        {
                            System.Threading.Thread.Sleep(delay);
                        }

                        getStats(session, ref stats);
                        Console.Error.WriteLine(
                            "native-sample[{0}]: scenario={1}; t={2}s; video={3}; audioPackets={4}; audioFramesRendered={5}; audioFramesDropped={6}; audioUnderruns={7}; audioSyncCorrections={8}; avgAudioLatencyMs={9}; currentAudioLatencyMs={10}; maxAudioLatencyMs={11}; controlMessages={12}",
                            sampleIndex++,
                            string.IsNullOrWhiteSpace(scenarioLabel) ? "unspecified" : scenarioLabel,
                            (int)Math.Round((DateTime.UtcNow - startedAt).TotalSeconds),
                            stats.VideoFramesDecoded,
                            stats.AudioPacketsDecoded,
                            stats.AudioFramesRendered,
                            stats.AudioFramesDropped,
                            stats.AudioRendererUnderruns,
                            stats.AudioSyncCorrectionCount,
                            stats.AverageAudioLatencyMs,
                            stats.CurrentAudioLatencyMs,
                            stats.MaxAudioLatencyMs,
                            stats.ControlMessagesSent);

                        if ((deadline - DateTime.UtcNow) <= TimeSpan.FromMilliseconds(250))
                        {
                            break;
                        }
                    }
                }
                else
                {
                    System.Threading.Thread.Sleep(TimeSpan.FromSeconds(holdSeconds));
                    getStats(session, ref stats);
                }
            }

            int stopResult = stop(session);
            long recordBytes = 0;
            if (!string.IsNullOrEmpty(recordingPath) && System.IO.File.Exists(recordingPath))
            {
                recordBytes = new System.IO.FileInfo(recordingPath).Length;
            }

            return string.Format(
                "version={0}; create={1}; start={2}; stop={3}; videoFrames={4}; audioPackets={5}; audioFramesRendered={6}; audioFramesDropped={7}; audioUnderruns={8}; audioSyncCorrections={9}; avgAudioLatencyMs={10}; maxAudioLatencyMs={11}; controlMessages={12}; recordBytes={13}",
                version,
                createResult,
                startResult,
                stopResult,
                stats.VideoFramesDecoded,
                stats.AudioPacketsDecoded,
                stats.AudioFramesRendered,
                stats.AudioFramesDropped,
                stats.AudioRendererUnderruns,
                stats.AudioSyncCorrectionCount,
                stats.AverageAudioLatencyMs,
                stats.MaxAudioLatencyMs,
                stats.ControlMessagesSent,
                recordBytes);
        }
        finally
        {
            if (session != IntPtr.Zero)
            {
                destroy(session);
            }

            Marshal.FreeHGlobal(options.AdbPath);
            Marshal.FreeHGlobal(options.ServerJarPath);
            Marshal.FreeHGlobal(options.Serial);
            Marshal.FreeHGlobal(options.ProfileId);
            if (options.RecordingPath != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.RecordingPath);
            }

            if (options.RecordingFormat != IntPtr.Zero)
            {
            Marshal.FreeHGlobal(options.RecordingFormat);
            }

            if (options.AudioSource != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.AudioSource);
            }

            if (options.VideoCodec != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.VideoCodec);
            }

            if (options.AudioCodec != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.AudioCodec);
            }

            if (options.VideoCodecOptions != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.VideoCodecOptions);
            }

            if (options.AudioCodecOptions != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.AudioCodecOptions);
            }

            if (options.VideoEncoder != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.VideoEncoder);
            }

            if (options.AudioEncoder != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.AudioEncoder);
            }

            if (options.MaxFps != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.MaxFps);
            }

            if (options.PortRange != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.PortRange);
            }

            if (options.AudioOutputDevice != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(options.AudioOutputDevice);
            }
        }
    }

    private static IntPtr StringToUtf8(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        IntPtr pointer = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        Marshal.WriteByte(pointer, bytes.Length, 0);
        return pointer;
    }

    private static string PtrToUtf8(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero)
        {
            return "unknown";
        }

        int length = 0;
        while (Marshal.ReadByte(pointer, length) != 0)
        {
            ++length;
        }

        byte[] bytes = new byte[length];
        Marshal.Copy(pointer, bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }

    private static T Resolve<T>(IntPtr handle, string name) where T : class
    {
        IntPtr export = GetProcAddress(handle, name);
        if (export == IntPtr.Zero)
        {
            throw new MissingMethodException("Native export was not found: " + name);
        }

        return Marshal.GetDelegateForFunctionPointer(export, typeof(T)) as T;
    }

    private static void OnLog(IntPtr context, int level, IntPtr message)
    {
        Console.Error.WriteLine("native-log[{0}]: {1}", level, PtrToUtf8(message));
    }

    private static void OnClipboard(IntPtr context, IntPtr text)
    {
        Console.Error.WriteLine("native-clipboard: {0}", PtrToUtf8(text));
    }

    private static void OnSessionEvent(IntPtr context, IntPtr eventName)
    {
        Console.Error.WriteLine("native-event: {0}", PtrToUtf8(eventName));
    }
}
'@

Add-Type -TypeDefinition $source

    [MirrlyNativeSessionSmoke]::Run(
    (Resolve-Path $resolvedLibraryPath).Path,
    (Resolve-Path $resolvedAdbPath).Path,
    (Resolve-Path $resolvedServerJarPath).Path,
    $Serial,
    $ProfileId,
    $RecordPath,
    $RecordFormat,
    $HoldSeconds,
    $StatsIntervalSeconds,
    $ScenarioLabel,
    $VideoCodec,
    $AudioCodec,
    $VideoCodecOptions,
    $AudioCodecOptions,
    $VideoEncoder,
    $AudioEncoder,
    $MaxFps,
    $PortRange,
    $AudioOutputBufferMs,
    $VideoBitRate,
    $AudioBitRate,
    $ScreenOffTimeoutSeconds,
    $ForceAdbForward.IsPresent,
    -not $NoVideo.IsPresent,
    -not $NoAudio.IsPresent,
    -not $NoControl.IsPresent,
    $ExerciseInput.IsPresent)
