using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Mirrly.Models;
using Mirrly.Services.Compatibility;

namespace Mirrly.Services;

public sealed class ScrcpyWorkspaceService : IDisposable
{
    internal static string DefaultSettingsTemplateContent => DefaultSettingsTemplate;

    internal static string DefaultMirrlySettingsTemplateContent => DefaultMirrlySettingsTemplate;

    private static readonly TimeSpan AdbServerWarmupInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AutoReconnectCooldown = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AdbConnectTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SmartProbeConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ExternalAdbSyncCooldown = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ManualDisconnectSuppressDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LaunchProbeDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StatusSnapshotCooldown = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DevicePropertiesCacheLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SessionWindowProbeDuration = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MdnsPollInterval = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan MdnsWarmupRetryDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan PairingConnectLoopDelay = TimeSpan.FromMilliseconds(250);

    private static readonly Regex DevicesLineRegex = new(
        @"^(?<serial>\S+)\s+(?<status>\S+)(?<details>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MdnsLineRegex = new(
        @"^(?<name>\S+)\s+(?<type>_adb(?:-tls-(?:pairing|connect))?\._tcp)\s+(?<host>\S+):(?<port>\d+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlyDictionary<string, string> EmptySection =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static readonly IReadOnlyDictionary<string, string> ProductToLegacySettingsMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["preview.detached.stretch"] = "detached_preview_stretch",
            ["preview.fullscreen_on_start"] = "fullscreen_on_start",
            ["video.enabled"] = "enable_video",
            ["video.codec"] = "video_codec",
            ["video.codec_options"] = "video_codec_options",
            ["video.bit_rate"] = "video_bit_rate",
            ["video.max_fps"] = "max_fps",
            ["video.max_size"] = "max_size",
            ["video.buffer_ms"] = "video_buffer",
            ["audio.enabled"] = "enable_audio",
            ["audio.codec"] = "audio_codec",
            ["audio.source"] = "audio_source",
            ["audio.duplicate_on_device"] = "audio_dup",
            ["audio.required"] = "require_audio",
            ["audio.codec_options"] = "audio_codec_options",
            ["audio.bit_rate"] = "audio_bit_rate",
            ["audio.input_buffer_ms"] = "audio_buffer",
            ["audio.output_buffer_ms"] = "audio_output_buffer",
            ["audio.output_device"] = "audio_output_device",
            ["audio.volume_percent"] = "audio_volume_percent",
            ["audio.muted"] = "audio_muted",
            ["input.keyboard_mode"] = "keyboard_mode",
            ["input.mouse_mode"] = "mouse_mode",
            ["input.prefer_text"] = "prefer_text",
            ["input.show_ime_with_hard_keyboard"] = "show_ime_with_hard_keyboard",
            ["input.display_ime_policy"] = "display_ime_policy",
            ["clipboard.disable_autosync"] = "no_clipboard_autosync",
            ["window.always_on_top"] = "always_on_top",
            ["window.borderless"] = "window_borderless",
            ["window.title"] = "window_title",
            ["window.shortcut_mod"] = "shortcut_mod",
            ["window.width"] = "window_width",
            ["window.height"] = "window_height",
            ["device.stay_awake"] = "stay_awake",
            ["device.turn_screen_off_on_start"] = "turn_screen_off_start",
            ["device.show_touches"] = "show_touches",
            ["device.screen_off_timeout"] = "screen_off_timeout",
            ["system.disable_screensaver"] = "disable_screensaver",
            ["diagnostics.print_fps"] = "print_fps",
            ["recording.path"] = "record_path",
            ["recording.format"] = "record_format",
            ["transport.force_adb_forward"] = "force_adb_forward",
            ["transport.port_range"] = "port_range",
            ["transport.use_usb_by_default"] = "use_usb_by_default",
            ["transport.ignore_device_filters"] = "ignore_device_filters",
            ["transport.reconnect_last_device"] = "reconnect_last_device",
            ["transport.prefer_connected_device"] = "prefer_connected_device",
            ["legacy.pause_on_exit"] = "pause_on_exit",
        };
    private static readonly IReadOnlyDictionary<string, string> LegacyToProductSettingsMap =
        ProductToLegacySettingsMap.ToDictionary(
            static pair => pair.Value,
            static pair => pair.Key,
            StringComparer.OrdinalIgnoreCase);

    private readonly WorkspaceContext _context;
    private readonly ProcessRunner _processRunner;
    private readonly ErrorLogService? _errorLog;
    private readonly int _adbServerPort;
    private readonly PrivateAdbPortLease? _privateAdbPortLease;
    private readonly IReadOnlyDictionary<string, string> _adbEnvironment;
    private readonly object _wifiTraceSync = new();
    private readonly SemaphoreSlim _adbServerLock = new(1, 1);
    private readonly SemaphoreSlim _autoReconnectLock = new(1, 1);
    private readonly SemaphoreSlim _externalAdbSyncLock = new(1, 1);
    private readonly SemaphoreSlim _statusSnapshotLock = new(1, 1);
    private readonly SemaphoreSlim _launchLock = new(1, 1);
    private readonly SemaphoreSlim _windowHostLock = new(1, 1);
    private readonly SemaphoreSlim _settingsFileLock = new(1, 1);
    private readonly Dictionary<string, CachedDeviceProperties> _devicePropertiesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedDeviceDisplayInfo> _deviceDisplayInfoCache = new(StringComparer.OrdinalIgnoreCase);
    private CachedStatusSnapshot? _cachedStatusSnapshot;
    private EmbeddedSessionHostState? _embeddedSessionHost;
    private DateTimeOffset _lastAdbServerWarmupUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAutoReconnectAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastExternalAdbSyncAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _suppressAutoReconnectUntilUtc = DateTimeOffset.MinValue;
    private int _wifiTraceCompactionCount;

    private const int DefaultAdbServerPort = 5037;
    private const long DefaultWifiTraceMaxBytes = 1024L * 1024;
    private const long DefaultWifiTraceRetainBytes = 512L * 1024;
    private const int MaxWifiTraceDetailsChars = 16 * 1024;
    private static readonly UTF8Encoding WifiTraceUtf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const string AdbServerPortEnvironmentVariable = "MIRRLY_ADB_SERVER_PORT";
    private const string PrivateAdbServerPortMode = "private";
    private const int RestoreWindowCommand = 9;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int ShowWindowCommand = 5;
    private const int GwlStyle = -16;
    private const long WsChild = 0x40000000L;
    private const long WsVisible = 0x10000000L;
    private const long WsCaption = 0x00C00000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsMinimizeBox = 0x00020000L;
    private const long WsMaximizeBox = 0x00010000L;
    private const long WsSysMenu = 0x00080000L;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;
    private const int VkShift = 0x10;
    private const int VkMenu = 0x12;
    private const int VkO = 0x4F;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref PointNative lpPoint);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    public ScrcpyWorkspaceService(
        WorkspaceContext context,
        ProcessRunner processRunner,
        ErrorLogService? errorLog = null)
        : this(context, processRunner, errorLog, getEnvironmentVariable: null, privatePortLockDirectory: null)
    {
    }

    internal ScrcpyWorkspaceService(
        WorkspaceContext context,
        ProcessRunner processRunner,
        ErrorLogService? errorLog,
        Func<string, string?>? getEnvironmentVariable,
        string? privatePortLockDirectory = null)
    {
        _context = context;
        _processRunner = processRunner;
        _errorLog = errorLog;
        _adbServerPort = ResolveAdbServerPort(
            context.RootPath,
            getEnvironmentVariable ?? Environment.GetEnvironmentVariable,
            privatePortLockDirectory,
            out _privateAdbPortLease);
        _adbEnvironment = BuildAdbEnvironment(_adbServerPort);
    }

    public WorkspaceContext Context => _context;

    public int AdbServerPort => _adbServerPort;

    public string WifiTraceLogPath => _context.WifiTraceLogPath;

    internal int WifiTraceCompactionCount
    {
        get
        {
            lock (_wifiTraceSync)
            {
                return _wifiTraceCompactionCount;
            }
        }
    }

    public IReadOnlyList<AudioRenderDeviceInfo> GetAudioRenderDevices() =>
        WindowsAudioRenderDeviceCatalog.GetRenderDevices();

    public void LogWifiTrace(string phase, string message, string? details = null) =>
        LogWifiTraceCore(
            phase,
            message,
            details,
            DefaultWifiTraceMaxBytes,
            DefaultWifiTraceRetainBytes);

    internal void LogWifiTraceCore(
        string phase,
        string message,
        string? details,
        long maxBytes,
        long retainBytes)
    {
        try
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retainBytes);

            var builder = new StringBuilder()
                .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
                .Append(" [")
                .Append(SensitiveDataMasker.Mask(phase))
                .Append("] ")
                .Append(SensitiveDataMasker.Mask(message));

            var maskedDetails = SensitiveDataMasker.MaskOrNull(details?.Trim());
            if (!string.IsNullOrWhiteSpace(maskedDetails))
            {
                if (maskedDetails.Length > MaxWifiTraceDetailsChars)
                {
                    maskedDetails = string.Concat(
                        maskedDetails.AsSpan(0, MaxWifiTraceDetailsChars),
                        "\n...[truncated]");
                }

                builder.AppendLine();
                builder.Append(maskedDetails);
            }

            builder.AppendLine();
            builder.AppendLine();
            var payloadBytes = WifiTraceUtf8NoBom.GetBytes(builder.ToString());

            lock (_wifiTraceSync)
            {
                if (!Directory.Exists(_context.WifiDebugLogDirectory))
                {
                    Directory.CreateDirectory(_context.WifiDebugLogDirectory);
                }

                long fileLength;
                using (var stream = new FileStream(_context.WifiTraceLogPath, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 4096))
                {
                    stream.Write(payloadBytes, 0, payloadBytes.Length);
                    fileLength = stream.Position;
                }

                if (fileLength >= maxBytes)
                {
                    CompactWifiTraceLocked(fileLength, retainBytes);
                }
            }
        }
        catch
        {
            // Trace logging must never break the Wi-Fi flow.
        }
    }

    private void CompactWifiTraceLocked(long currentFileLength, long retainBytes)
    {
        _wifiTraceCompactionCount++;

        var bytesToRead = (int)Math.Min(currentFileLength, Math.Max(1024L, retainBytes));
        var seekOffset = currentFileLength - bytesToRead;
        var tail = new byte[bytesToRead];

        int totalRead;
        using (var readStream = new FileStream(_context.WifiTraceLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 8192))
        {
            if (seekOffset > 0)
            {
                readStream.Seek(seekOffset, SeekOrigin.Begin);
            }

            totalRead = readStream.ReadAtLeast(tail, tail.Length, throwOnEndOfStream: false);
        }

        if (totalRead <= 0)
        {
            return;
        }

        var validTail = tail.AsSpan(0, totalRead);
        var startIndex = seekOffset > 0 ? FindTailStartOffset(validTail) : 0;
        var tempPath = Path.Combine(_context.WifiDebugLogDirectory, $"wifi-connect.log.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var tempStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 8192))
            {
                tempStream.Write(validTail[startIndex..]);
                tempStream.Flush(flushToDisk: true);
            }

            if (File.Exists(_context.WifiTraceLogPath))
            {
                File.Replace(tempPath, _context.WifiTraceLogPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, _context.WifiTraceLogPath, overwrite: true);
            }
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup errors.
            }

            throw;
        }
    }

    private static int FindTailStartOffset(ReadOnlySpan<byte> tail)
    {
        for (var i = 0; i < tail.Length; i++)
        {
            if (i + 3 < tail.Length &&
                tail[i] == (byte)'\r' &&
                tail[i + 1] == (byte)'\n' &&
                tail[i + 2] == (byte)'\r' &&
                tail[i + 3] == (byte)'\n')
            {
                var candidate = i + 4;
                if (HasNonWhitespaceRemainder(tail, candidate))
                {
                    return candidate;
                }
            }

            if (i + 1 < tail.Length &&
                tail[i] == (byte)'\n' &&
                tail[i + 1] == (byte)'\n')
            {
                var candidate = i + 2;
                if (HasNonWhitespaceRemainder(tail, candidate))
                {
                    return candidate;
                }
            }
        }

        for (var i = 0; i < tail.Length; i++)
        {
            if (tail[i] == (byte)'\n')
            {
                var candidate = i + 1;
                if (HasNonWhitespaceRemainder(tail, candidate))
                {
                    return candidate;
                }
            }
        }

        var utf8Start = 0;
        while (utf8Start < tail.Length && (tail[utf8Start] & 0xC0) == 0x80)
        {
            utf8Start++;
        }

        return utf8Start < tail.Length ? utf8Start : 0;
    }

    private static bool HasNonWhitespaceRemainder(ReadOnlySpan<byte> tail, int startIndex)
    {
        for (var i = startIndex; i < tail.Length; i++)
        {
            if (tail[i] is not ((byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t'))
            {
                return true;
            }
        }

        return false;
    }

    private static int ResolveAdbServerPort(
        string rootPath,
        Func<string, string?> getEnvironmentVariable,
        string? privatePortLockDirectory,
        out PrivateAdbPortLease? privateLease)
    {
        var configuredPort = getEnvironmentVariable(AdbServerPortEnvironmentVariable);
        if (string.Equals(configuredPort?.Trim(), PrivateAdbServerPortMode, StringComparison.OrdinalIgnoreCase))
        {
            privateLease = PrivateAdbPortAllocator.Acquire(rootPath, privatePortLockDirectory);
            return privateLease.Port;
        }

        privateLease = null;
        if (int.TryParse(configuredPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var adbServerPort) &&
            adbServerPort is > 0 and <= 65535)
        {
            return adbServerPort;
        }

        return DefaultAdbServerPort;
    }

    private static IReadOnlyDictionary<string, string> BuildAdbEnvironment(int adbServerPort)
    {
        var port = adbServerPort.ToString(CultureInfo.InvariantCulture);
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ADB_SERVER_PORT"] = port,
            ["ANDROID_ADB_SERVER_PORT"] = port,
            ["ADB_SERVER_SOCKET"] = $"tcp:127.0.0.1:{port}",
        };
    }

    private List<string> BuildAdbArguments(IEnumerable<string> arguments)
    {
        var adbArguments = new List<string>
        {
            "-P",
            _adbServerPort.ToString(CultureInfo.InvariantCulture),
        };
        adbArguments.AddRange(arguments);
        return adbArguments;
    }

    public async Task<StatusSnapshot> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSettingsFileExistsAsync(cancellationToken);
        await EnsureAdbServerReadyAsync(cancellationToken);

        var devicesTask = GetDevicesAsync(cancellationToken);
        var mdnsTask = GetMdnsServicesAsync(cancellationToken);

        await Task.WhenAll(devicesTask, mdnsTask);

        var settings = await ReadIniAsync(cancellationToken);
        var ignoreDeviceFilters = GetSettingBool(settings, "ignore_device_filters", defaultValue: false);
        var devices = ignoreDeviceFilters
            ? devicesTask.Result
            : CollapseDuplicateDevices(devicesTask.Result, mdnsTask.Result);
        var mdnsServices = mdnsTask.Result;
        var lastDevice = await ReadLastDeviceAsync(cancellationToken);
        if (await TryAutoReconnectAsync(devices, mdnsServices, lastDevice, settings, cancellationToken))
        {
            devicesTask = GetDevicesAsync(cancellationToken);
            mdnsTask = GetMdnsServicesAsync(cancellationToken);
            await Task.WhenAll(devicesTask, mdnsTask);

            devices = ignoreDeviceFilters
                ? devicesTask.Result
                : CollapseDuplicateDevices(devicesTask.Result, mdnsTask.Result);
            mdnsServices = mdnsTask.Result;
            lastDevice = await ReadLastDeviceAsync(cancellationToken);
        }

        if (await RememberActiveNetworkDeviceAsync(devices, mdnsServices, lastDevice, cancellationToken))
        {
            lastDevice = await ReadLastDeviceAsync(cancellationToken);
        }

        return new StatusSnapshot
        {
            Devices = devices,
            MdnsServices = mdnsServices,
            LastDevice = lastDevice,
            Settings = settings.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(pair.Value, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase),
        };
    }

    public async Task<StatusSnapshot> GetDiscoverySnapshotAsync(
        bool warmupMdns = false,
        CancellationToken cancellationToken = default)
    {
        await EnsureSettingsFileExistsAsync(cancellationToken);
        await EnsureAdbServerReadyAsync(cancellationToken);

        var devicesTask = GetDevicesAsync(cancellationToken);
        Task<IReadOnlyList<MdnsServiceInfo>> mdnsTask = warmupMdns
            ? GetMdnsServicesWithWarmupAsync(cancellationToken)
            : GetMdnsServicesAsync(cancellationToken).ContinueWith(
                static task => (IReadOnlyList<MdnsServiceInfo>)task.Result,
                cancellationToken,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        var settingsTask = ReadIniAsync(cancellationToken);
        var lastDeviceTask = ReadLastDeviceAsync(cancellationToken);

        await Task.WhenAll(devicesTask, mdnsTask, settingsTask, lastDeviceTask);

        var settings = settingsTask.Result;
        var ignoreDeviceFilters = GetSettingBool(settings, "ignore_device_filters", defaultValue: false);
        var devices = ignoreDeviceFilters
            ? devicesTask.Result
            : CollapseDuplicateDevices(devicesTask.Result, mdnsTask.Result);
        var mdnsServices = mdnsTask.Result;
        var lastDevice = lastDeviceTask.Result;

        if (await RememberActiveNetworkDeviceAsync(devices, mdnsServices, lastDevice, cancellationToken))
        {
            lastDevice = await ReadLastDeviceAsync(cancellationToken);
        }

        return new StatusSnapshot
        {
            Devices = devices,
            MdnsServices = mdnsServices,
            LastDevice = lastDevice,
            Settings = settings.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(pair.Value, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase),
        };
    }

    public async Task<StatusSnapshot> SynchronizeAdbAsync(
        CancellationToken cancellationToken = default,
        bool forceExternalSync = false,
        int externalWaitSeconds = 10)
    {
        if (!forceExternalSync && TryGetCachedStatusSnapshot(out var cachedSnapshot))
        {
            return cachedSnapshot;
        }

        await _statusSnapshotLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceExternalSync && TryGetCachedStatusSnapshot(out cachedSnapshot))
            {
                return cachedSnapshot;
            }

            var snapshot = await GetStatusAsync(cancellationToken);
            if (forceExternalSync && !snapshot.Devices.Any(IsOnlineDevice))
            {
                await RunAdbSyncScriptAsync(force: true, waitSeconds: externalWaitSeconds, cancellationToken: cancellationToken);
                snapshot = await GetStatusAsync(cancellationToken);

                if (!snapshot.Devices.Any(IsOnlineDevice))
                {
                    var history = await ReadDeviceInventoryStateAsync(cancellationToken);
                    var attempts = await SmartProbeKnownDevicesAsync(history, cancellationToken);
                    if (attempts.Any(static attempt => attempt.Succeeded))
                    {
                        snapshot = await GetStatusAsync(cancellationToken);
                    }
                }
            }

            CacheStatusSnapshot(snapshot);
            return snapshot;
        }
        finally
        {
            _statusSnapshotLock.Release();
        }
    }

    public async Task<IReadOnlyList<DeviceInventoryItem>> GetDeviceInventoryAsync(
        bool forceProbe = false,
        CancellationToken cancellationToken = default)
    {
        var history = await ReadDeviceInventoryStateAsync(cancellationToken);
        var probeAttempts = forceProbe
            ? await SmartProbeKnownDevicesAsync(history, cancellationToken)
            : Array.Empty<SmartProbeAttempt>();

        var snapshot = forceProbe
            ? await GetStatusAsync(cancellationToken)
            : await SynchronizeAdbAsync(cancellationToken, forceExternalSync: false, externalWaitSeconds: 6);

        if (forceProbe)
        {
            CacheStatusSnapshot(snapshot);
        }

        var inventory = BuildDeviceInventory(snapshot, history, probeAttempts, DateTimeOffset.Now);
        await SaveDeviceInventoryStateAsync(inventory, cancellationToken);
        return inventory;
    }

    public Task ClearDeviceInventoryAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TryDeleteFile(_context.DeviceInventoryStatePath);
        TryDeleteFile(_context.LastDeviceStatePath);
        InvalidateStatusSnapshot();
        return Task.CompletedTask;
    }

    public async Task<Dictionary<string, Dictionary<string, string>>> ReadIniAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSettingsFileExistsAsync(cancellationToken);
        return await ReadIniCoreAsync(cancellationToken);
    }

    public async Task<Dictionary<string, Dictionary<string, string>>> ReadProductIniAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSettingsFileExistsAsync(cancellationToken);
        return await ReadProductIniCoreAsync(cancellationToken);
    }

    private async Task<Dictionary<string, Dictionary<string, string>>> ReadIniCoreAsync(CancellationToken cancellationToken)
    {
        var legacySections = ParseIniLines(await File.ReadAllLinesAsync(_context.SettingsPath, cancellationToken));
        var productSections = ParseIniLines(await File.ReadAllLinesAsync(_context.MirrlySettingsPath, cancellationToken));
        return MergeSectionMaps(legacySections, TranslateProductSettings(productSections));
    }

    private async Task<Dictionary<string, Dictionary<string, string>>> ReadProductIniCoreAsync(CancellationToken cancellationToken)
    {
        var legacySections = ParseIniLines(await File.ReadAllLinesAsync(_context.SettingsPath, cancellationToken));
        var productSections = NormalizeProductSections(
            ParseIniLines(await File.ReadAllLinesAsync(_context.MirrlySettingsPath, cancellationToken)));
        return MergeSectionMaps(TranslateLegacySettings(legacySections), productSections);
    }

    internal async Task<LegacySessionProcessState?> GetLegacySessionProcessStateAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_context.ActiveSessionStatePath))
        {
            var runtimeSession = FindRunningRuntimeScrcpyProcess();
            if (runtimeSession is null)
            {
                return null;
            }

            await UpdateActiveSessionStateAsync(
                runtimeSession.Id,
                "standard",
                string.Empty,
                Array.Empty<string>(),
                DeviceDisplayInfo.Empty,
                cancellationToken);

            return await GetLegacySessionProcessStateAsync(cancellationToken);
        }

        try
        {
            await using var stream = new FileStream(
                _context.ActiveSessionStatePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var session = await JsonSerializer.DeserializeAsync<LegacySessionProcessState>(stream, JsonOptions, cancellationToken);
            if (session is null || session.ProcessId <= 0)
            {
                TryDeleteActiveSessionState();
                return null;
            }

            if (TryGetValidatedSessionProcess(session, out _))
            {
                return session;
            }

            TryDeleteActiveSessionState();
            return null;
        }
        catch (JsonException ex)
        {
            _errorLog?.LogError(
                "Active scrcpy session",
                "Файл состояния активной сессии повреждён и будет очищен.",
                ex,
                details: _context.ActiveSessionStatePath);
            TryDeleteActiveSessionState();
            return null;
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Active scrcpy session",
                "Не удалось прочитать состояние активной сессии.",
                ex,
                details: _context.ActiveSessionStatePath);
            return null;
        }
    }

    internal async Task<bool> BringLegacySessionToFrontAsync(CancellationToken cancellationToken = default)
    {
        var session = await GetLegacySessionProcessStateAsync(cancellationToken);
        if (session is null)
        {
            return false;
        }

        try
        {
            if (!TryGetValidatedSessionProcess(session, out var process))
            {
                TryDeleteActiveSessionState();
                return false;
            }

            using (process)
            {
            var windowHandle = ResolveWindowHandle(process, session.WindowHandle);

            if (windowHandle == IntPtr.Zero)
            {
                return false;
            }

            return TryActivateWindow(windowHandle);
            }
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Active scrcpy session",
                "Не удалось вернуть окно телефона на экран.",
                ex);
            return false;
        }
    }

    internal async Task<bool> CloseLegacySessionAsync(CancellationToken cancellationToken = default)
    {
        await DetachEmbeddedSessionAsync(cancellationToken: cancellationToken);

        var session = await GetLegacySessionProcessStateAsync(cancellationToken);
        if (session is null)
        {
            var runtimeScrcpyProcess = FindRunningRuntimeScrcpyProcess();
            if (runtimeScrcpyProcess is null)
            {
                return false;
            }

            return TryTerminateDetachedProcess(runtimeScrcpyProcess);
        }

        try
        {
            if (!TryGetValidatedSessionProcess(session, out var process))
            {
                TryDeleteActiveSessionState();
                return true;
            }

            using (process)
            {
            if (!process.CloseMainWindow())
            {
                process.Kill(entireProcessTree: false);
            }

            var exitTask = process.WaitForExitAsync(cancellationToken);
            var completedTask = await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
            if (completedTask != exitTask && !process.HasExited)
            {
                process.Kill(entireProcessTree: false);
                await process.WaitForExitAsync(cancellationToken);
            }

            TryDeleteActiveSessionState();
            return true;
            }
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Active scrcpy session",
                "Не удалось закрыть окно телефона.",
                ex);
            return false;
        }
    }

    public async Task<bool> EmbedActiveSessionIntoWindowAsync(
        IntPtr parentWindowHandle,
        int x,
        int y,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        if (parentWindowHandle == IntPtr.Zero || width <= 0 || height <= 0)
        {
            return false;
        }

        var session = await GetLegacySessionProcessStateAsync(cancellationToken);
        if (session is null)
        {
            return false;
        }

        await _windowHostLock.WaitAsync(cancellationToken);
        try
        {
            if (!TryGetValidatedSessionProcess(session, out var process))
            {
                TryDeleteActiveSessionState();
                ClearEmbeddedSessionHostState();
                return false;
            }

            using (process)
            {
                var windowHandle = ResolveWindowHandle(process, session.WindowHandle);
                if (windowHandle == IntPtr.Zero)
                {
                    ClearEmbeddedSessionHostState();
                    return false;
                }

                if (_embeddedSessionHost is null ||
                    _embeddedSessionHost.ProcessId != process.Id ||
                    _embeddedSessionHost.WindowHandle != windowHandle.ToInt64())
                {
                    if (!TryCaptureEmbeddedSessionHostState(process.Id, windowHandle))
                    {
                        return false;
                    }
                }

                var overlayStyle = (((_embeddedSessionHost?.OriginalStyle) ?? GetWindowStyle(windowHandle)) | WsVisible) &
                    ~(WsChild | WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu);

                var screenPoint = new PointNative
                {
                    X = x,
                    Y = y,
                };

                if (!ClientToScreen(parentWindowHandle, ref screenPoint))
                {
                    return false;
                }

                SetParent(windowHandle, IntPtr.Zero);
                SetWindowStyle(windowHandle, overlayStyle);
                ShowWindow(windowHandle, ShowWindowCommand);

                return SetWindowPos(
                    windowHandle,
                    IntPtr.Zero,
                    screenPoint.X,
                    screenPoint.Y,
                    width,
                    height,
                    SwpNoActivate | SwpShowWindow);
            }
        }
        finally
        {
            _windowHostLock.Release();
        }
    }

    public async Task<bool> DetachEmbeddedSessionAsync(
        bool activateWindow = false,
        CancellationToken cancellationToken = default)
    {
        await _windowHostLock.WaitAsync(cancellationToken);
        try
        {
            if (_embeddedSessionHost is null)
            {
                return false;
            }

            if (!TryRestoreEmbeddedSessionHost(_embeddedSessionHost, activateWindow))
            {
                ClearEmbeddedSessionHostState();
                return false;
            }

            ClearEmbeddedSessionHostState();
            return true;
        }
        finally
        {
            _windowHostLock.Release();
        }
    }

    public async Task<bool> OpenActiveSessionInSeparateWindowAsync(CancellationToken cancellationToken = default)
    {
        if (await DetachEmbeddedSessionAsync(activateWindow: true, cancellationToken))
        {
            return true;
        }

        return await BringLegacySessionToFrontAsync(cancellationToken);
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await CloseLegacySessionAsync(cancellationToken);
            TerminateRuntimeProcesses("scrcpy");
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Mirrly shutdown",
                "Не удалось закрыть активную сессию scrcpy при выходе.",
                ex);
        }

        try
        {
            await StopPrivateAdbServerAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Mirrly shutdown",
                "Не удалось остановить private ADB server Mirrly при выходе.",
                ex);
        }
        finally
        {
            _privateAdbPortLease?.Dispose();
        }
    }

    public void Dispose()
    {
        _privateAdbPortLease?.Dispose();
    }

    public Dictionary<string, string> GetEffectiveSectionSettings(
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections)
    {
        return SanitizeResolvedSettings(
            NormalizeSectionName(sectionName),
            rawSections,
            GetDefaultSettingsMap());
    }

    public Dictionary<string, string> GetEffectiveProductSectionSettings(
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections)
    {
        return SanitizeResolvedSettings(
            NormalizeSectionName(sectionName),
            rawSections,
            GetDefaultProductSettingsMap());
    }

    public string GetSectionMergeDescription(string sectionName)
    {
        return NormalizeSectionName(sectionName) switch
        {
            "global" => "Показываются глобальные значения поверх встроенных дефолтов Mirrly.",
            "standard" => "Показываются итоговые значения: defaults -> global -> баланс.",
            "max-quality" => "Показываются итоговые значения: defaults -> global -> максимальное качество.",
            "low-latency" => "Показываются итоговые значения: defaults -> global -> низкая задержка.",
            "hidden" => "Служебный скрытый режим наследует итоговые значения Баланса.",
            "wifi" => "Wi-Fi запуск использует итоговые значения Баланса поверх транспортных настроек.",
            _ => "Показываются итоговые значения профиля после объединения секций.",
        };
    }

    public async Task SaveEffectiveSectionAsync(
        string sectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        var normalizedSectionName = NormalizeSectionName(sectionName);

        await _settingsFileLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureSettingsFileExistsCoreAsync(cancellationToken);
            var rawSections = await ReadIniCoreAsync(cancellationToken);
            var valuesToPersist = ComputeEffectiveLegacyValuesToPersist(normalizedSectionName, rawSections, values);
            var currentLines = await File.ReadAllLinesAsync(_context.SettingsPath, cancellationToken);
            var updatedLines = PatchIniSectionLines(currentLines, normalizedSectionName, valuesToPersist);

            await AtomicFileWriter.WriteAllLinesAtomicallyAsync(
                _context.SettingsPath,
                updatedLines,
                new UTF8Encoding(true),
                cancellationToken);
            InvalidateStatusSnapshot();
        }
        finally
        {
            _settingsFileLock.Release();
        }
    }

    public async Task SaveEffectiveProductSectionAsync(
        string sectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        var normalizedSectionName = NormalizeSectionName(sectionName);

        await _settingsFileLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureSettingsFileExistsCoreAsync(cancellationToken);
            var rawSections = await ReadProductIniCoreAsync(cancellationToken);
            var valuesToPersist = ComputeEffectiveProductValuesToPersist(normalizedSectionName, rawSections, values);
            var targetSectionName = TranslateUiSectionNameToProductSection(normalizedSectionName);
            var currentLines = await File.ReadAllLinesAsync(_context.MirrlySettingsPath, cancellationToken);
            var updatedLines = PatchIniSectionLines(currentLines, targetSectionName, valuesToPersist);

            await AtomicFileWriter.WriteAllLinesAtomicallyAsync(
                _context.MirrlySettingsPath,
                updatedLines,
                new UTF8Encoding(true),
                cancellationToken);
            InvalidateStatusSnapshot();
        }
        finally
        {
            _settingsFileLock.Release();
        }
    }

    public async Task SaveMirroredProductSectionAsync(
        string sectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        var normalizedSectionName = NormalizeSectionName(sectionName);
        var productSectionName = TranslateUiSectionNameToProductSection(normalizedSectionName);

        await _settingsFileLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureSettingsFileExistsCoreAsync(cancellationToken);

            var currentLegacyLines = await File.ReadAllLinesAsync(_context.SettingsPath, cancellationToken);
            var currentProductLines = await File.ReadAllLinesAsync(_context.MirrlySettingsPath, cancellationToken);

            var legacySections = ParseIniLines(currentLegacyLines);
            var normalizedProductSections = NormalizeProductSections(ParseIniLines(currentProductLines));
            var rawProductSections = MergeSectionMaps(TranslateLegacySettings(legacySections), normalizedProductSections);
            var productValuesToPersist = ComputeEffectiveProductValuesToPersist(normalizedSectionName, rawProductSections, values);
            var updatedProductLines = PatchIniSectionLines(currentProductLines, productSectionName, productValuesToPersist);

            var filesToWrite = new List<(string DestinationPath, IReadOnlyList<string> Lines)>
            {
                (_context.MirrlySettingsPath, updatedProductLines),
            };

            var legacyValues = TranslateProductValuesToLegacy(values);
            if (legacyValues.Count > 0)
            {
                var updatedProductSections = ParseIniLines(updatedProductLines);
                var rawLegacySections = MergeSectionMaps(legacySections, TranslateProductSettings(updatedProductSections));
                var legacyValuesToPersist = ComputeEffectiveLegacyValuesToPersist(normalizedSectionName, rawLegacySections, legacyValues);
                var updatedLegacyLines = PatchIniSectionLines(currentLegacyLines, normalizedSectionName, legacyValuesToPersist);
                filesToWrite.Add((_context.SettingsPath, updatedLegacyLines));
            }

            await AtomicFileWriter.WriteAllLinesBatchAtomicallyAsync(
                filesToWrite,
                new UTF8Encoding(true),
                cancellationToken);
            InvalidateStatusSnapshot();
        }
        finally
        {
            _settingsFileLock.Release();
        }
    }

    private IReadOnlyDictionary<string, string?> ComputeEffectiveLegacyValuesToPersist(
        string normalizedSectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        IReadOnlyDictionary<string, string?> values) =>
        ComputeEffectiveValuesToPersist(normalizedSectionName, rawSections, values, GetDefaultSettingsMap());

    private IReadOnlyDictionary<string, string?> ComputeEffectiveProductValuesToPersist(
        string normalizedSectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        IReadOnlyDictionary<string, string?> values) =>
        ComputeEffectiveValuesToPersist(normalizedSectionName, rawSections, values, GetDefaultProductSettingsMap());

    private IReadOnlyDictionary<string, string?> ComputeEffectiveValuesToPersist(
        string normalizedSectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        IReadOnlyDictionary<string, string?> values,
        IReadOnlyDictionary<string, Dictionary<string, string>> defaultSections)
    {
        var inheritedValues = BuildInheritedSectionSettings(rawSections, normalizedSectionName, defaultSections);
        var candidateValues = BuildCandidateValuesMap(inheritedValues, values);
        var sanitizedValues = SanitizeResolvedSettings(normalizedSectionName, candidateValues);
        var sanitizedNullableValues = sanitizedValues.ToDictionary(
            pair => pair.Key,
            pair => (string?)pair.Value,
            StringComparer.OrdinalIgnoreCase);

        return normalizedSectionName.Equals("global", StringComparison.OrdinalIgnoreCase)
            ? sanitizedNullableValues
            : CalculateSectionOverrides(normalizedSectionName, rawSections, sanitizedNullableValues, defaultSections);
    }

    public Task SaveIniSectionAsync(
        string sectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default) =>
        SaveIniSectionCoreAsync(_context.SettingsPath, sectionName, values, cancellationToken);

    public Task SaveProductIniSectionAsync(
        string sectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default) =>
        SaveIniSectionCoreAsync(
            _context.MirrlySettingsPath,
            TranslateUiSectionNameToProductSection(sectionName),
            values,
            cancellationToken);

    private async Task SaveIniSectionCoreAsync(
        string filePath,
        string targetSectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken)
    {
        await _settingsFileLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureSettingsFileExistsCoreAsync(cancellationToken);

            var currentLines = await File.ReadAllLinesAsync(filePath, cancellationToken);
            var updatedLines = PatchIniSectionLines(currentLines, targetSectionName, values);

            await AtomicFileWriter.WriteAllLinesAtomicallyAsync(filePath, updatedLines, new UTF8Encoding(true), cancellationToken);
            InvalidateStatusSnapshot();
        }
        finally
        {
            _settingsFileLock.Release();
        }
    }

    private static List<string> PatchIniSectionLines(
        IReadOnlyList<string> sourceLines,
        string targetSectionName,
        IReadOnlyDictionary<string, string?> values)
    {
        var lines = sourceLines.ToList();
        var sectionHeader = $"[{targetSectionName}]";

        var sectionStart = lines.FindIndex(line => line.Trim().Equals(sectionHeader, StringComparison.OrdinalIgnoreCase));
        if (sectionStart < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.Add(string.Empty);
            }

            lines.Add(sectionHeader);
            sectionStart = lines.Count - 1;
            lines.Add(string.Empty);
        }

        var sectionEnd = lines.Count;
        for (var index = sectionStart + 1; index < lines.Count; index++)
        {
            var trimmed = lines[index].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                sectionEnd = index;
                break;
            }
        }

        var updatedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = sectionStart + 1; index < sectionEnd; index++)
        {
            var trimmed = lines[index].Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                continue;
            }

            var separatorIndex = trimmed.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var key = trimmed[..separatorIndex].Trim();
            if (!values.TryGetValue(key, out var value))
            {
                continue;
            }

            lines[index] = $"{key} = {value ?? string.Empty}";
            updatedKeys.Add(key);
        }

        var insertionIndex = sectionEnd;
        foreach (var pair in values)
        {
            if (updatedKeys.Contains(pair.Key))
            {
                continue;
            }

            lines.Insert(insertionIndex, $"{pair.Key} = {pair.Value ?? string.Empty}");
            insertionIndex++;
        }

        return lines;
    }

    public Task<LaunchOutcome> LaunchStandardAsync(string? serial, CancellationToken cancellationToken = default) =>
        LaunchProfileAsync("standard", serial, cancellationToken);

    public Task<LaunchOutcome> LaunchMaxQualityAsync(string? serial, CancellationToken cancellationToken = default) =>
        LaunchProfileAsync("max-quality", serial, cancellationToken);

    public Task<LaunchOutcome> LaunchLowLatencyAsync(string? serial, CancellationToken cancellationToken = default) =>
        LaunchProfileAsync("low-latency", serial, cancellationToken);

    public Task<LaunchOutcome> LaunchHiddenAsync(string? serial, CancellationToken cancellationToken = default) =>
        LaunchProfileAsync("hidden", serial, cancellationToken);

    public async Task<OperationOutcome> CaptureScreenshotAsync(
        string? serial,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return new OperationOutcome(false, "Сначала выберите устройство.");
        }

        await EnsureAdbServerReadyAsync(cancellationToken);

        Directory.CreateDirectory(_context.ScreenshotCapturesPath);

        var filePath = Path.Combine(
            _context.ScreenshotCapturesPath,
            $"{BuildSafeFileName(serial)}-{DateTime.Now:yyyyMMdd-HHmmss}.png");

        var result = await _processRunner.RunToFileAsync(
            _context.AdbPath,
            BuildAdbArguments(BuildTargetedAdbArguments(serial, "exec-out", "screencap", "-p")),
            filePath,
            _context.RootPath,
            _adbEnvironment,
            cancellationToken);

        var fileInfo = new FileInfo(filePath);
        var succeeded = result.ExitCode == 0 && fileInfo.Exists && fileInfo.Length > 0;
        if (succeeded)
        {
            return new OperationOutcome(true, $"Скриншот сохранен: {fileInfo.Name}", result.ExitCode, filePath);
        }

        TryDeleteFile(filePath);
        var error = string.IsNullOrWhiteSpace(result.StdErr)
            ? "ADB не вернул изображение."
            : result.StdErr;

        return new OperationOutcome(false, $"Не удалось сделать скриншот: {error}", result.ExitCode);
    }

    public Task<OperationOutcome> SendBackAsync(string? serial, CancellationToken cancellationToken = default) =>
        SendKeyEventAsync(serial, 4, "Назад", cancellationToken);

    public Task<OperationOutcome> SendHomeAsync(string? serial, CancellationToken cancellationToken = default) =>
        SendKeyEventAsync(serial, 3, "Домой", cancellationToken);

    public Task<OperationOutcome> SendAppSwitchAsync(string? serial, CancellationToken cancellationToken = default) =>
        SendKeyEventAsync(serial, 187, "Окна", cancellationToken);

    public Task<OperationOutcome> ToggleScreenPowerAsync(string? serial, CancellationToken cancellationToken = default) =>
        SendKeyEventAsync(serial, 26, "Экран", cancellationToken);

    internal async Task<OperationOutcome> SetLegacySessionDisplayBlankAsync(
        bool blank,
        CancellationToken cancellationToken = default)
    {
        var session = await GetLegacySessionProcessStateAsync(cancellationToken);
        if (session is null)
        {
            return new OperationOutcome(false, "Сначала запустите трансляцию телефона.");
        }

        try
        {
            if (!TryGetValidatedSessionProcess(session, out var process))
            {
                TryDeleteActiveSessionState();
                return new OperationOutcome(false, "Активная сессия scrcpy больше не найдена.");
            }

            using (process)
            {
                var windowHandle = ResolveWindowHandle(process, session.WindowHandle);
                if (windowHandle == IntPtr.Zero)
                {
                    return new OperationOutcome(false, "Окно телефона пока не найдено.");
                }

                var sent = TrySendScrcpyDisplayShortcut(windowHandle, blank);
                return sent
                    ? new OperationOutcome(true, blank ? "Экран телефона погашен, трансляция оставлена." : "Экран телефона снова включен.", 0)
                    : new OperationOutcome(false, "Не удалось отправить команду окну телефона.");
            }
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Active scrcpy session",
                "Не удалось отправить команду управления экраном в scrcpy.",
                ex);

            return new OperationOutcome(false, $"Экран: {ex.Message}");
        }
    }

    public Task<DeviceDisplayInfo> GetDeviceDisplayInfoAsync(
        string? serial,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return Task.FromResult(DeviceDisplayInfo.Empty);
        }

        return ReadDeviceDisplayInfoAsync(serial, cancellationToken);
    }

    private async Task<OperationOutcome> SendKeyEventAsync(
        string? serial,
        int keyCode,
        string actionName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return new OperationOutcome(false, "Сначала выберите устройство или запустите трансляцию.");
        }

        await EnsureAdbServerReadyAsync(cancellationToken);
        var result = await RunAdbCommandAsync(["-s", serial, "shell", "input", "keyevent", keyCode.ToString(CultureInfo.InvariantCulture)], cancellationToken);
        if (result.ExitCode == 0)
        {
            return new OperationOutcome(true, $"{actionName}: команда отправлена.", result.ExitCode);
        }

        var output = CombineCommandOutput(result.StdOut, result.StdErr);
        return new OperationOutcome(
            false,
            string.IsNullOrWhiteSpace(output)
                ? $"{actionName}: ADB не принял команду."
                : $"{actionName}: {output}",
            result.ExitCode);
    }

    public async Task<LaunchOutcome> LaunchWifiSelectedAsync(string? serial, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            OpenWifiAssistant();
            return new LaunchOutcome(true, "Открыт мастер Wi-Fi подключения.");
        }

        return await LaunchProfileFromSectionAsync("standard", "Баланс по Wi-Fi", serial, cancellationToken);
    }

    public void LaunchWifiQrPairing()
    {
        OpenWifiAssistant();
    }

    public void LaunchWifiCodePairing()
    {
        OpenWifiAssistant();
    }

    public void LaunchWifiReconnect()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAdbSyncScriptAsync(force: true, waitSeconds: 10);
            }
            catch (Exception ex)
            {
                _errorLog?.LogError(
                    "Wi-Fi reconnect",
                    "Не удалось выполнить быстрый Wi-Fi reconnect внутри Mirrly.",
                    ex);
            }
        });
    }

    public async Task<bool> AdbConnectAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        var outcome = await AdbConnectDetailedAsync(endpoint, cancellationToken);
        return outcome.Succeeded;
    }

    public async Task<AdbConnectionOutcome> AdbConnectDetailedAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return new AdbConnectionOutcome(false, "Нужен адрес устройства в формате IP:порт.");
        }

        LogWifiTrace("adb-connect", $"Пробую подключиться к {endpoint}.");
        await EnsureAdbServerReadyAsync(cancellationToken);
        var before = await GetDevicesAsync(cancellationToken);

        ProcessResult result;
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connectTimeout.CancelAfter(AdbConnectTimeout);
            try
            {
                result = await RunAdbCommandAsync(["connect", endpoint], connectTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new AdbConnectionOutcome(
                    false,
                    $"ADB не ответил на подключение к {endpoint} за {AdbConnectTimeout.TotalSeconds:0} сек.",
                    endpoint);
            }
        }

        var output = string.Join('\n', result.StdOut, result.StdErr);
        var connected = result.ExitCode == 0 &&
            (output.Contains("connected", StringComparison.OrdinalIgnoreCase) ||
             output.Contains("already", StringComparison.OrdinalIgnoreCase));

        if (connected)
        {
            var serial = await WaitForConnectedSerialAsync(before, endpoint, cancellationToken);
            await SaveLastDeviceAsync(endpoint, serial ?? endpoint, cancellationToken);
            await RememberInventoryEndpointAsync(
                endpoint,
                serial ?? endpoint,
                "Wi-Fi ADB устройство",
                "Подключено",
                "Wi-Fi",
                "adb connect",
                $"ADB подключил устройство: {serial ?? endpoint}.",
                isMdns: false,
                isSeen: true,
                cancellationToken);
            InvalidateStatusSnapshot();

            LogWifiTrace(
                "adb-connect",
                $"ADB подключил {endpoint}.",
                string.IsNullOrWhiteSpace(output) ? serial ?? endpoint : output.Trim());
            return new AdbConnectionOutcome(
                true,
                $"ADB подключил устройство: {serial ?? endpoint}.",
                endpoint,
                serial ?? endpoint,
                result.ExitCode,
                output.Trim());
        }

        var message = string.IsNullOrWhiteSpace(output)
            ? "ADB не вернул ответ на подключение."
            : output.Trim();

        await RememberInventoryEndpointAsync(
            endpoint,
            string.Empty,
            "Wi-Fi ADB endpoint",
            "Проверено",
            "Wi-Fi",
            "adb connect",
            $"ADB не подключился: {message}",
            isMdns: false,
            isSeen: false,
            cancellationToken);

        var failedOutcome = new AdbConnectionOutcome(
            false,
            $"ADB не подключился к {endpoint}: {message}",
            endpoint,
            ExitCode: result.ExitCode,
            ConsoleText: output.Trim());
        LogWifiTrace(
            "adb-connect",
            failedOutcome.Succeeded
                ? $"ADB подключил {endpoint}."
                : $"ADB не подключил {endpoint}.",
            failedOutcome.ConsoleText);
        return failedOutcome;
    }

    public async Task<string?> ResolvePreferredWifiHostAsync(CancellationToken cancellationToken = default)
    {
        await EnsureAdbServerReadyAsync(cancellationToken);

        var devices = await GetDevicesAsync(cancellationToken);
        var mdnsServices = await GetMdnsServicesWithWarmupAsync(cancellationToken);
        var lastDevice = await ReadLastDeviceAsync(cancellationToken);
        var history = await ReadDeviceInventoryStateAsync(cancellationToken);

        return GetPreferredWifiHosts(devices, mdnsServices, lastDevice, history).FirstOrDefault();
    }

    public async Task<AdbConnectionOutcome> AdbConnectByPortAsync(
        int port,
        string? preferredHost = null,
        CancellationToken cancellationToken = default)
    {
        if (port is <= 0 or > 65535)
        {
            return new AdbConnectionOutcome(false, "Нужен корректный порт ADB Wi-Fi.");
        }

        var host = NormalizeManualWifiHost(preferredHost);
        if (string.IsNullOrWhiteSpace(host))
        {
            host = await ResolvePreferredWifiHostAsync(cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            return new AdbConnectionOutcome(
                false,
                "Mirrly пока не смог определить IP телефона. Сначала подключи телефон по USB, через QR, по коду или обнови список устройств.");
        }

        var endpoint = $"{host}:{port.ToString(CultureInfo.InvariantCulture)}";
        var outcome = await AdbConnectDetailedAsync(endpoint, cancellationToken);
        return outcome with
        {
            Message = outcome.Succeeded
                ? $"Подключено по новому порту: {endpoint}."
                : $"Не удалось подключиться по новому порту {endpoint}. {outcome.Message}",
        };
    }

    public async Task<AdbConnectionOutcome> ConnectAfterPairingAsync(
        string pairingEndpoint,
        int timeoutSeconds = 35,
        CancellationToken cancellationToken = default)
    {
        LogWifiTrace("pair-connect", $"Старт поиска основного Wi-Fi порта после pairing {pairingEndpoint}.");
        var pairingHost = GetEndpointHost(pairingEndpoint);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(timeoutSeconds, 5, 90));
        var attemptedEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var diagnostic = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(pairingHost))
        {
            diagnostic.AppendLine($"Сопряжение прошло. Ищу рабочий Wi-Fi порт для {pairingHost}.");
        }

        while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            var services = await GetMdnsServicesWithWarmupAsync(cancellationToken);
            var connectServices = services
                .Where(service =>
                    service.IsConnectService &&
                    (string.IsNullOrWhiteSpace(pairingHost) ||
                     NormalizeEndpointHost(service.Host).Equals(NormalizeEndpointHost(pairingHost), StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var lastDevice = await ReadLastDeviceAsync(cancellationToken);
            var history = await ReadDeviceInventoryStateAsync(cancellationToken);
            var devices = await GetDevicesAsync(cancellationToken);

            var endpointCandidates = new List<string>();
            endpointCandidates.AddRange(OrderConnectCandidates(connectServices, pairingHost).Select(static service => service.Endpoint));
            endpointCandidates.AddRange(devices
                .Where(device =>
                    device.HasNetworkTransport &&
                    HostMatches(GetNetworkSerial(device), pairingHost))
                .Select(GetNetworkSerial));
            endpointCandidates.AddRange(GetRememberedDeviceTargets(lastDevice)
                .Where(target => HostMatches(target, pairingHost)));
            endpointCandidates.AddRange(history
                .Where(record =>
                    !string.Equals(record.ConnectionLabel, "Pairing", StringComparison.OrdinalIgnoreCase) &&
                    HostMatches(record.Endpoint ?? string.Empty, pairingHost))
                .Select(record => record.Endpoint ?? string.Empty));

            var candidates = endpointCandidates
                .Where(static endpoint => !string.IsNullOrWhiteSpace(endpoint))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (candidates.Count > 0)
            {
                diagnostic.AppendLine("Найдены основные Wi-Fi порты:");
                foreach (var endpoint in candidates)
                {
                    diagnostic.AppendLine($"- {endpoint}");
                }
            }

            foreach (var endpoint in candidates)
            {
                if (!attemptedEndpoints.Add(endpoint))
                {
                    continue;
                }

                var outcome = await AdbConnectDetailedAsync(endpoint, cancellationToken);
                if (!string.IsNullOrWhiteSpace(outcome.ConsoleText))
                {
                    diagnostic.AppendLine(outcome.ConsoleText);
                }

                if (outcome.Succeeded)
                {
                    LogWifiTrace("pair-connect", $"Основной Wi-Fi порт найден: {endpoint}.", diagnostic.ToString().Trim());
                    return outcome with
                    {
                        Message = $"Сопряжение прошло, основной Wi-Fi порт подключен: {endpoint}.",
                        ConsoleText = diagnostic.ToString().Trim(),
                    };
                }
            }

            await Task.Delay(PairingConnectLoopDelay, cancellationToken);
        }

        var timeoutOutcome = new AdbConnectionOutcome(
            false,
            string.IsNullOrWhiteSpace(pairingHost)
                ? "Сопряжение прошло, но основной Wi-Fi порт не найден."
                : $"Сопряжение прошло, но основной Wi-Fi порт для {pairingHost} не найден.",
            ConsoleText: diagnostic.ToString().Trim());
        LogWifiTrace("pair-connect", timeoutOutcome.Message, timeoutOutcome.ConsoleText);
        return timeoutOutcome;
    }

    public async Task<AdbConnectionOutcome> ConnectUsbAsync(
        string? serial = null,
        bool allowServerRestart = true,
        CancellationToken cancellationToken = default)
    {
        var requestedSerial = string.IsNullOrWhiteSpace(serial) || DeviceInfo.IsNetworkSerial(serial)
            ? null
            : serial.Trim();

        LogWifiTrace(
            "usb-connect",
            "Запускаю поиск и подключение телефона по USB.",
            $"serial={requestedSerial ?? "<any>"}, allowServerRestart={allowServerRestart}");

        await EnsureAdbServerReadyAsync(cancellationToken);

        var devices = await GetDevicesAsync(cancellationToken);
        var targetUsb = SelectUsbCandidate(devices, requestedSerial);
        if (targetUsb is not null && IsOnlineDevice(targetUsb))
        {
            InvalidateStatusSnapshot();
            LogWifiTrace("usb-connect", $"USB-устройство уже готово: {targetUsb.Serial}.");
            return new AdbConnectionOutcome(
                true,
                $"Телефон подключён по USB: {targetUsb.FriendlyModelName}.",
                Serial: targetUsb.Serial,
                ExitCode: 0);
        }

        if (devices.Any(static device => !device.IsNetworkDevice && !IsOnlineDevice(device)))
        {
            using var reconnectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            reconnectTimeout.CancelAfter(AdbConnectTimeout);
            try
            {
                await RunAdbCommandAsync(["reconnect", "offline"], reconnectTimeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                LogWifiTrace("usb-connect", "Команда adb reconnect offline превысила таймаут.");
            }

            await Task.Delay(800, cancellationToken);
            devices = await GetDevicesAsync(cancellationToken);
            targetUsb = SelectUsbCandidate(devices, requestedSerial);
        }

        if ((targetUsb is null || !IsOnlineDevice(targetUsb)) &&
            allowServerRestart &&
            !devices.Any(IsOnlineDevice))
        {
            LogWifiTrace("usb-connect", "Готовое USB-устройство не найдено, перезапускаю private ADB server.");
            await RestartPrivateAdbServerAsync(cancellationToken);
            await Task.Delay(1000, cancellationToken);
            devices = await GetDevicesAsync(cancellationToken);
            targetUsb = SelectUsbCandidate(devices, requestedSerial);
        }

        InvalidateStatusSnapshot();

        if (targetUsb is not null && IsOnlineDevice(targetUsb))
        {
            LogWifiTrace("usb-connect", $"USB-устройство подключено: {targetUsb.Serial}.");
            return new AdbConnectionOutcome(
                true,
                "Телефон подключён по USB и готов к запуску.",
                Serial: targetUsb.Serial,
                ExitCode: 0);
        }

        if (targetUsb is not null)
        {
            var normalizedStatus = targetUsb.Status.Trim().ToLowerInvariant();
            var statusMessage = normalizedStatus switch
            {
                "unauthorized" => "Телефон найден по USB, но отладка не подтверждена. Разблокируйте экран телефона и нажмите «Разрешить отладку по USB» (отметьте «Всегда разрешать для этого компьютера»), затем повторите.",
                "offline" => "USB-соединение в статусе offline. Переподключите кабель или выберите на телефоне режим USB «Передача файлов» и повторите.",
                "no permissions" => "Нет прав доступа к USB-устройству ADB. Проверьте USB-драйвер телефона и режим «Передача файлов».",
                _ => $"Телефон найден по USB, но статус сейчас: {targetUsb.Status}. Проверьте разрешение отладки и режим USB на телефоне.",
            };

            LogWifiTrace("usb-connect", $"USB-устройство в статусе {targetUsb.Status}.", targetUsb.Serial);
            return new AdbConnectionOutcome(
                false,
                statusMessage,
                Serial: targetUsb.Serial);
        }

        LogWifiTrace("usb-connect", "USB-устройство не обнаружено.");
        return new AdbConnectionOutcome(
            false,
            "Телефон по USB не найден. Проверьте кабель с передачей данных, включите «Отладка по USB» в меню «Для разработчиков» и выберите режим «Передача файлов».");
    }

    private static DeviceInfo? SelectUsbCandidate(IReadOnlyList<DeviceInfo> devices, string? preferredSerial)
    {
        var usbDevices = devices
            .Where(static device => !device.IsNetworkDevice)
            .ToList();

        if (usbDevices.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredSerial))
        {
            var exact = usbDevices.FirstOrDefault(device =>
                device.Serial.Equals(preferredSerial, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
        }

        return usbDevices
            .OrderByDescending(IsOnlineDevice)
            .ThenByDescending(static device => device.Status.Equals("unauthorized", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(static device => device.Status.Equals("offline", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    public async Task<bool> AdbDisconnectAsync(string? endpoint = null, CancellationToken cancellationToken = default)
    {
        LogWifiTrace("adb-disconnect", string.IsNullOrWhiteSpace(endpoint) ? "Отключаю все сетевые устройства." : $"Отключаю {endpoint}.");
        var arguments = new List<string> { "disconnect" };
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            arguments.Add(endpoint);
        }

        var result = await RunAdbCommandAsync(arguments, cancellationToken);

        if (result.ExitCode == 0)
        {
            _suppressAutoReconnectUntilUtc = DateTimeOffset.UtcNow.Add(ManualDisconnectSuppressDuration);
            InvalidateStatusSnapshot();
            LogWifiTrace("adb-disconnect", "ADB disconnect завершился успешно.", string.Join('\n', result.StdOut, result.StdErr).Trim());
            return true;
        }

        LogWifiTrace("adb-disconnect", "ADB disconnect завершился с ошибкой.", string.Join('\n', result.StdOut, result.StdErr).Trim());
        return false;
    }

    public async Task<bool> AdbPairAsync(string endpoint, string code, CancellationToken cancellationToken = default)
    {
        var normalizedEndpoint = endpoint?.Trim() ?? string.Empty;
        var normalizedCode = code?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedEndpoint) ||
            string.IsNullOrWhiteSpace(normalizedCode) ||
            normalizedEndpoint.StartsWith('-') ||
            normalizedCode.IndexOfAny(['\r', '\n']) >= 0)
        {
            return false;
        }

        LogWifiTrace("adb-pair", $"Пробую pairing для {normalizedEndpoint}.");
        var result = await RunAdbCommandAsync(
            ["pair", normalizedEndpoint],
            cancellationToken,
            standardInput: string.Concat(normalizedCode, "\n"));

        var output = string.Join('\n', result.StdOut, result.StdErr);
        var paired = result.ExitCode == 0 && output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase);
        if (paired)
        {
            await RememberInventoryEndpointAsync(
                normalizedEndpoint,
                string.Empty,
                "ADB pairing endpoint",
                "Сопряжено",
                "Pairing",
                "adb pair",
                "Сопряжение прошло. Mirly будет искать основной Wi-Fi порт через mDNS и историю.",
                isMdns: false,
                isSeen: true,
                cancellationToken);
            InvalidateStatusSnapshot();
        }

        var sanitizedOutput = output
            .Replace(normalizedCode, "***", StringComparison.Ordinal)
            .Trim();

        LogWifiTrace(
            "adb-pair",
            paired ? $"Pairing прошел для {normalizedEndpoint}." : $"Pairing не прошел для {normalizedEndpoint}.",
            sanitizedOutput);

        return paired;
    }

    public async Task<MdnsServiceInfo?> AdbMdnsWaitAsync(
        string type,
        string? preferredName,
        int timeoutSeconds,
        CancellationToken cancellationToken = default,
        string? preferredHost = null)
    {
        LogWifiTrace("mdns-wait", $"Жду mDNS сервис {type}.", $"preferredName={preferredName ?? "<any>"}, preferredHost={preferredHost ?? "<any>"}, timeout={timeoutSeconds}s");
        var deadline = DateTime.Now.AddSeconds(timeoutSeconds);

        while (DateTime.Now < deadline && !cancellationToken.IsCancellationRequested)
        {
            var result = await RunAdbCommandAsync(["mdns", "services"], cancellationToken);

            if (result.ExitCode == 0)
            {
                var services = ParseMdnsServices(result.StdOut);
                var matched = services.FirstOrDefault(s =>
                    s.Type.Equals(type, StringComparison.OrdinalIgnoreCase) &&
                    (preferredName == null || s.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase)) &&
                    (preferredHost == null || s.Host.Equals(preferredHost, StringComparison.OrdinalIgnoreCase)));

                if (matched != null)
                {
                    LogWifiTrace("mdns-wait", $"mDNS сервис найден: {matched.Endpoint}.", matched.Name);
                    return matched;
                }
            }

            await Task.Delay(MdnsPollInterval, cancellationToken);
        }

        LogWifiTrace("mdns-wait", $"mDNS сервис {type} не найден за {timeoutSeconds} сек.");
        return null;
    }

    public string NewRandomToken(int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        return new string(Enumerable.Range(0, length)
            .Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)])
            .ToArray());
    }

    public string NewRandomNumericToken(int length)
    {
        const string chars = "0123456789";
        return new string(Enumerable.Range(0, length)
            .Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)])
            .ToArray());
    }

    public async Task<bool> IsAdbServerRunningAsync(CancellationToken cancellationToken = default)
    {
        return await EnsureAdbServerReadyAsync(cancellationToken);
    }

    public async Task RunAdbSyncScriptAsync(
        bool force = false,
        int waitSeconds = 8,
        string? endpoint = null,
        CancellationToken cancellationToken = default)
    {
        LogWifiTrace(
            "adb-sync",
            "Запускаю внутренний Wi-Fi sync.",
            $"force={force}, waitSeconds={waitSeconds}, endpoint={endpoint ?? "<none>"}");
        if (!force && DateTimeOffset.UtcNow < _suppressAutoReconnectUntilUtc)
        {
            LogWifiTrace("adb-sync", "Sync пропущен из-за suppress window после disconnect.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (!force && now - _lastExternalAdbSyncAttemptUtc < ExternalAdbSyncCooldown)
        {
            LogWifiTrace("adb-sync", "Sync пропущен из-за cooldown.");
            return;
        }

        if (!await _externalAdbSyncLock.WaitAsync(0, cancellationToken))
        {
            LogWifiTrace("adb-sync", "Sync пропущен: уже идет другой sync.");
            return;
        }

        try
        {
            now = DateTimeOffset.UtcNow;
            if (!force && now - _lastExternalAdbSyncAttemptUtc < ExternalAdbSyncCooldown)
            {
                return;
            }

            _lastExternalAdbSyncAttemptUtc = now;
            await EnsureAdbServerReadyAsync(cancellationToken);

            var syncDeadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(waitSeconds, 1, 30));
            var lastDevice = await ReadLastDeviceAsync(cancellationToken);

            while (DateTimeOffset.UtcNow < syncDeadline && !cancellationToken.IsCancellationRequested)
            {
                var devices = await GetDevicesAsync(cancellationToken);
                if (string.IsNullOrWhiteSpace(endpoint) && devices.Any(IsOnlineUsbDevice))
                {
                    InvalidateStatusSnapshot();
                    LogWifiTrace("adb-sync", "Sync увидел активное USB-устройство.");
                    return;
                }

                var onlineNetworkDevices = devices.Where(IsOnlineNetworkDevice).ToList();
                if (onlineNetworkDevices.Count > 0)
                {
                    var networkSerial = GetNetworkSerial(onlineNetworkDevices[0]);
                    var rememberedEndpoint = FirstNonEmpty(endpoint ?? string.Empty, networkSerial, lastDevice?.Endpoint ?? string.Empty);
                    if (!string.IsNullOrWhiteSpace(rememberedEndpoint))
                    {
                        await SaveLastDeviceAsync(
                            rememberedEndpoint,
                            networkSerial,
                            cancellationToken);
                    }

                    InvalidateStatusSnapshot();
                    LogWifiTrace("adb-sync", $"Sync увидел активное сетевое устройство: {networkSerial}.");
                    return;
                }

                var mdnsServices = await GetMdnsServicesWithWarmupAsync(cancellationToken);
                var targets = new List<string>();
                targets.AddRange(mdnsServices
                    .Where(static service => service.IsConnectService)
                    .Select(static service => service.Endpoint));

                if (!string.IsNullOrWhiteSpace(endpoint))
                {
                    targets.Add(endpoint);
                }

                targets.AddRange(GetRememberedDeviceTargets(lastDevice));

                foreach (var target in targets
                    .Where(static target => !string.IsNullOrWhiteSpace(target))
                    .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (await AdbConnectAsync(target, cancellationToken))
                    {
                        InvalidateStatusSnapshot();
                        LogWifiTrace("adb-sync", $"Sync переподключил устройство через {target}.");
                        return;
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }
        finally
        {
            _externalAdbSyncLock.Release();
        }
    }

    public void LaunchWifiConnectService(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            OpenWifiAssistant();
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await AdbConnectAsync(endpoint);
                await RunAdbSyncScriptAsync(force: true, waitSeconds: 10, endpoint: endpoint);
            }
            catch (Exception ex)
            {
                _errorLog?.LogError(
                    "Wi-Fi connect service",
                    $"Не удалось подключиться к Wi-Fi endpoint {endpoint} внутри Mirrly.",
                    ex);
            }
        });
    }

    public void OpenWifiAssistant()
    {
        if (MainWindow.Instance?.DispatcherQueue is null)
        {
            return;
        }

        MainWindow.Instance.DispatcherQueue.TryEnqueue(() => MainWindow.Instance.NavigateToTag("wifi"));
    }

    public void OpenSettingsEditor()
    {
        _processRunner.StartDetached(
            "notepad.exe",
            [_context.MirrlySettingsPath],
            _context.RootPath,
            useShellExecute: false);
    }

    public void OpenProjectFolder()
    {
        _processRunner.StartDetached(
            "explorer.exe",
            [_context.RootExplorerPath],
            _context.RootPath,
            useShellExecute: true);
    }

    public void OpenScreenshotCapturesFolder()
    {
        Directory.CreateDirectory(_context.ScreenshotCapturesPath);
        _processRunner.StartDetached(
            "explorer.exe",
            [_context.ScreenshotCapturesPath],
            _context.RootPath,
            useShellExecute: true);
    }

    private async Task<LaunchOutcome> LaunchProfileAsync(
        string profileName,
        string? serial,
        CancellationToken cancellationToken)
    {
        return await LaunchProfileFromSectionAsync(profileName, profileName, serial, cancellationToken);
    }

    private async Task<LaunchOutcome> LaunchProfileFromSectionAsync(
        string settingsSectionName,
        string launchName,
        string? serial,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return new LaunchOutcome(false, "Нет выбранного устройства для запуска профиля.", ConsoleText: "Устройство не выбрано. Mirrly не сформировал команду запуска.");
        }

        await _launchLock.WaitAsync(cancellationToken);
        try
        {
            var activeSession = await GetLegacySessionProcessStateAsync(cancellationToken);
            if (activeSession is not null)
            {
                if (await BringLegacySessionToFrontAsync(cancellationToken))
                {
                    return new LaunchOutcome(
                        true,
                        "Сессия уже запущена. Возвращаю активное окно телефона.",
                        CommandText: "Активная сессия уже существует. Новый запуск scrcpy не выполнялся.",
                        ConsoleText: "Mirrly обнаружил уже запущенный процесс scrcpy и попытался вернуть его окно на передний план.");
                }

                TryDeleteActiveSessionState();
            }

            await EnsureSettingsFileExistsAsync(cancellationToken);
            if (!File.Exists(_context.ScrcpyPath))
            {
                return new LaunchOutcome(
                    false,
                    "Совместимый внешний runtime удален из portable bundle. Запуск должен идти через Mirrly.Native.",
                    CommandText: _context.ScrcpyPath,
                    ConsoleText: "Mirrly не нашел scrcpy.exe. Это ожидаемо для native runtime; совместимый fallback доступен только в dev-сборках, где scrcpy.exe физически присутствует.");
            }

            var profileSettings = GetEffectiveSectionSettings(settingsSectionName, await ReadIniAsync(cancellationToken));
            var displayInfo = await ReadDeviceDisplayInfoAsync(serial, cancellationToken);
            var arguments = BuildScrcpyArguments(settingsSectionName, serial, profileSettings, displayInfo);
            var commandText = BuildCommandText(_context.ScrcpyPath, arguments);

            var result = await _processRunner.StartAndProbeAsync(
                _context.ScrcpyPath,
                arguments,
                _context.BinRoot,
                hiddenWindow: false,
                suppressConsoleWindow: true,
                environmentVariables: _adbEnvironment,
                probeDuration: LaunchProbeDuration,
                cancellationToken: cancellationToken);

            var activeSessionTracking = result.IsRunningAfterProbe
                ? await UpdateActiveSessionStateAsync(result.ProcessId, settingsSectionName, serial, arguments, displayInfo, cancellationToken)
                : ActiveSessionTrackingResult.ProcessExited(result.ProcessId, result.ExitCode);

            return BuildLaunchOutcome(result, activeSessionTracking, launchName, commandText);
        }
        finally
        {
            _launchLock.Release();
        }
    }

    private static List<string> BuildTargetedAdbArguments(string serial, params string[] extraArguments)
    {
        var arguments = new List<string> { "-s", serial };
        arguments.AddRange(extraArguments);
        return arguments;
    }

    private List<string> BuildScrcpyArguments(
        string profileName,
        string serial,
        IReadOnlyDictionary<string, string> settings,
        DeviceDisplayInfo displayInfo)
    {
        var arguments = new List<string>
        {
            "--serial",
            serial,
        };

        AddMappedArgument(arguments, settings, "pause_on_exit", "--pause-on-exit");

        AddSwitchArgument(arguments, settings, "always_on_top", "--always-on-top");
        AddSwitchArgument(arguments, settings, "fullscreen_on_start", "-f");
        AddSwitchArgument(arguments, settings, "stay_awake", "-w");
        AddSwitchArgument(arguments, settings, "turn_screen_off_start", "-S");
        AddSwitchArgument(arguments, settings, "show_touches", "-t");
        AddSwitchArgument(arguments, settings, "window_borderless", "--window-borderless");
        AddSwitchArgument(arguments, settings, "print_fps", "--print-fps");
        AddSwitchArgument(arguments, settings, "disable_screensaver", "--disable-screensaver");
        AddSwitchArgument(arguments, settings, "no_clipboard_autosync", "--no-clipboard-autosync");
        AddSwitchArgument(arguments, settings, "force_adb_forward", "--force-adb-forward");

        var keyboardMode = GetSettingValue(settings, "keyboard_mode");
        var sdkCompatibleKeyboardMode = string.IsNullOrWhiteSpace(keyboardMode) ||
            keyboardMode.Equals("sdk", StringComparison.OrdinalIgnoreCase);
        if (sdkCompatibleKeyboardMode)
        {
            AddSwitchArgument(arguments, settings, "prefer_text", "--prefer-text");
        }

        AddMappedArgument(arguments, settings, "keyboard_mode", "--keyboard");
        AddMappedArgument(arguments, settings, "mouse_mode", "--mouse");
        AddMappedArgument(arguments, settings, "display_ime_policy", "--display-ime-policy");

        var videoEnabled = GetSettingBool(settings, "enable_video", defaultValue: true);
        if (!videoEnabled)
        {
            arguments.Add("--no-video");
        }
        else
        {
            AddMappedArgument(arguments, settings, "video_codec", "--video-codec");
            AddMappedArgument(arguments, settings, "video_codec_options", "--video-codec-options");
            AddMappedArgument(arguments, settings, "video_bit_rate", "--video-bit-rate");
            AddMappedArgument(arguments, settings, "max_fps", "--max-fps", skipZero: true);
            AddMappedArgument(arguments, settings, "max_size", "--max-size", skipZero: true);
            AddMappedArgument(arguments, settings, "video_buffer", "--video-buffer", skipZero: true);
        }

        var audioEnabled = GetSettingBool(settings, "enable_audio", defaultValue: true);
        if (!audioEnabled)
        {
            arguments.Add("--no-audio");
        }
        else
        {
            AddMappedArgument(arguments, settings, "audio_codec", "--audio-codec");
            AddMappedArgument(arguments, settings, "audio_source", "--audio-source");
            AddMappedArgument(arguments, settings, "audio_codec_options", "--audio-codec-options");
            AddMappedArgument(arguments, settings, "audio_bit_rate", "--audio-bit-rate");
            AddMappedArgument(arguments, settings, "audio_buffer", "--audio-buffer");
            AddMappedArgument(arguments, settings, "audio_output_buffer", "--audio-output-buffer");
            AddSwitchArgument(arguments, settings, "audio_dup", "--audio-dup");
            AddSwitchArgument(arguments, settings, "require_audio", "--require-audio");
        }

        var configuredWindowWidth = GetSettingValue(settings, "window_width");
        var configuredWindowHeight = GetSettingValue(settings, "window_height");
        if (!string.IsNullOrWhiteSpace(configuredWindowWidth) && configuredWindowWidth != "0")
        {
            arguments.Add($"--window-width={configuredWindowWidth}");
        }

        if (!string.IsNullOrWhiteSpace(configuredWindowHeight) && configuredWindowHeight != "0")
        {
            arguments.Add($"--window-height={configuredWindowHeight}");
        }

        if ((string.IsNullOrWhiteSpace(configuredWindowWidth) || configuredWindowWidth == "0") &&
            (string.IsNullOrWhiteSpace(configuredWindowHeight) || configuredWindowHeight == "0") &&
            displayInfo.IsValid)
        {
            var launchWindowSize = GetRecommendedLaunchWindowSize(displayInfo);
            arguments.Add($"--window-width={launchWindowSize.Width.ToString(CultureInfo.InvariantCulture)}");
            arguments.Add($"--window-height={launchWindowSize.Height.ToString(CultureInfo.InvariantCulture)}");
        }

        AddMappedArgument(arguments, settings, "screen_off_timeout", "--screen-off-timeout");
        AddMappedArgument(arguments, settings, "record_path", "--record");
        AddMappedArgument(arguments, settings, "record_format", "--record-format");
        AddMappedArgument(arguments, settings, "window_title", "--window-title");
        AddMappedArgument(arguments, settings, "shortcut_mod", "--shortcut-mod");
        AddMappedArgument(arguments, settings, "port_range", "--port");

        if (profileName.Equals("hidden", StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add("--window-title=Mirrly Hidden");
        }

        return arguments;
    }

    private async Task<ActiveSessionTrackingResult> UpdateActiveSessionStateAsync(
        int processId,
        string profileName,
        string serial,
        IReadOnlyList<string> arguments,
        DeviceDisplayInfo displayInfo,
        CancellationToken cancellationToken)
    {
        try
        {
            using var process = Process.GetProcessById(processId);

            var deadline = DateTimeOffset.UtcNow.Add(SessionWindowProbeDuration);
            while (!process.HasExited && DateTimeOffset.UtcNow < deadline)
            {
                process.Refresh();
                var windowHandle = ResolveWindowHandle(process);
                if (windowHandle != IntPtr.Zero)
                {
                    TryEnableDarkTitleBar(windowHandle);
                    TryActivateWindow(windowHandle);

                    var session = new LegacySessionProcessState
                    {
                        ProcessId = process.Id,
                        WindowHandle = windowHandle.ToInt64(),
                        Serial = serial,
                        Profile = profileName,
                        StartedAt = GetProcessStartTime(process),
                        LastSeenAt = DateTimeOffset.UtcNow,
                        Arguments = arguments.ToArray(),
                        DisplayWidth = displayInfo.Width,
                        DisplayHeight = displayInfo.Height,
                        DensityDpi = displayInfo.DensityDpi,
                        Xdpi = displayInfo.Xdpi,
                        Ydpi = displayInfo.Ydpi,
                    };

                    await WriteActiveSessionStateAtomicallyAsync(session, cancellationToken);

                    return ActiveSessionTrackingResult.WindowReady(process.Id, windowHandle.ToInt64());
                }

                await Task.Delay(250, cancellationToken);
            }

            if (process.HasExited)
            {
                TryDeleteActiveSessionState();
                return ActiveSessionTrackingResult.ProcessExited(process.Id, SafeGetExitCode(process));
            }

            var terminatedExitCode = TryTerminateProcess(process);
            TryDeleteActiveSessionState();
            return ActiveSessionTrackingResult.ProcessExited(process.Id, terminatedExitCode, terminatedByMirrly: true);
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Active scrcpy session",
                "Не удалось сохранить состояние активной сессии после прямого запуска scrcpy.",
                ex);

            TryDeleteActiveSessionState();
            return ActiveSessionTrackingResult.Unknown(processId);
        }
    }

    internal Task WriteActiveSessionStateAtomicallyAsync(
        LegacySessionProcessState session,
        CancellationToken cancellationToken = default) =>
        AtomicFileWriter.WriteJsonAtomicallyAsync(
            _context.ActiveSessionStatePath,
            session,
            JsonOptions,
            cancellationToken);

    private static Dictionary<string, string?> CalculateSectionOverrides(
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        IReadOnlyDictionary<string, string?> values,
        IReadOnlyDictionary<string, Dictionary<string, string>> defaultSections)
    {
        var inheritedValues = BuildInheritedSectionSettings(rawSections, sectionName, defaultSections);
        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in values)
        {
            var candidateValue = pair.Value?.Trim() ?? string.Empty;
            var inheritedValue = inheritedValues.TryGetValue(pair.Key, out var value) ? value : string.Empty;

            overrides[pair.Key] = string.Equals(candidateValue, inheritedValue, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : candidateValue;
        }

        return overrides;
    }

    private static Dictionary<string, string> BuildCandidateValuesMap(
        IReadOnlyDictionary<string, string> inheritedValues,
        IReadOnlyDictionary<string, string?> values)
    {
        var candidateValues = new Dictionary<string, string>(inheritedValues, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            if (!string.IsNullOrWhiteSpace(pair.Value))
            {
                candidateValues[pair.Key] = pair.Value.Trim();
            }
        }

        return candidateValues;
    }

    private static Dictionary<string, string> BuildEffectiveSectionSettings(
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> defaultSections)
    {
        var effectiveValues = MergeSettingMaps(
            GetSectionValues(defaultSections, "global"),
            GetSectionValues(rawSections, "global"));

        foreach (var mergeSection in GetProfileMergeOrder(sectionName))
        {
            effectiveValues = MergeSettingMaps(effectiveValues, GetSectionValues(defaultSections, mergeSection));
            effectiveValues = MergeSettingMaps(effectiveValues, GetSectionValues(rawSections, mergeSection));
        }

        return effectiveValues;
    }

    private static Dictionary<string, string> SanitizeResolvedSettings(
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        IReadOnlyDictionary<string, Dictionary<string, string>> defaultSections)
    {
        return SanitizeResolvedSettings(
            sectionName,
            BuildEffectiveSectionSettings(rawSections, sectionName, defaultSections));
    }

    private static Dictionary<string, string> SanitizeResolvedSettings(
        string sectionName,
        IReadOnlyDictionary<string, string> settings)
    {
        var sanitized = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase);

        var videoCodec = MirrlySettingsGuard.NormalizeVideoCodec(GetSettingOrFallback(sanitized, "video.codec", "h264"));
        sanitized["video.codec"] = videoCodec;
        sanitized["video.bit_rate"] = MirrlySettingsGuard.NormalizeVideoBitRate(
            GetSettingOrFallback(sanitized, "video.bit_rate", "8M"),
            videoCodec,
            "8M");
        sanitized["video.max_fps"] = MirrlySettingsGuard.NormalizeVideoMaxFps(
            GetSettingOrFallback(sanitized, "video.max_fps", "60"),
            videoCodec,
            "60");
        sanitized["video.buffer_ms"] = MirrlySettingsGuard.NormalizeVideoBufferMs(
            GetSettingOrFallback(sanitized, "video.buffer_ms", "0"),
            "0");
        sanitized["video.max_size"] = MirrlySettingsGuard.NormalizeMaxSize(
            GetSettingOrFallback(sanitized, "video.max_size", "0"),
            "0");

        var audioCodec = MirrlySettingsGuard.NormalizeAudioCodec(GetSettingOrFallback(sanitized, "audio.codec", "opus"));
        sanitized["audio.codec"] = audioCodec;
        sanitized["audio.source"] = MirrlySettingsGuard.NormalizeAudioSource(GetSettingOrFallback(sanitized, "audio.source", string.Empty));
        sanitized["audio.bit_rate"] = MirrlySettingsGuard.NormalizeAudioBitRate(
            GetSettingOrFallback(sanitized, "audio.bit_rate", "128K"),
            audioCodec,
            "128K");
        sanitized["audio.codec_options"] = MirrlySettingsGuard.SupportsAudioCodecOptions(audioCodec)
            ? GetSettingOrFallback(sanitized, "audio.codec_options", string.Empty)
            : string.Empty;
        sanitized["audio.input_buffer_ms"] = MirrlySettingsGuard.NormalizeAudioInputBufferMs(
            GetSettingOrFallback(sanitized, "audio.input_buffer_ms", "45"),
            sectionName.Equals("low-latency", StringComparison.OrdinalIgnoreCase) ? "30" : "45");
        sanitized["audio.output_buffer_ms"] = MirrlySettingsGuard.NormalizeAudioOutputBufferMs(
            GetSettingOrFallback(sanitized, "audio.output_buffer_ms", "45"),
            sectionName.Equals("low-latency", StringComparison.OrdinalIgnoreCase) ? "20" : "45");
        sanitized["audio.volume_percent"] = MirrlySettingsGuard.NormalizeAudioVolumePercent(
            GetSettingOrFallback(sanitized, "audio.volume_percent", "100"),
            "100");

        sanitized["video.enabled"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "video.enabled", "true"), fallbackValue: true);
        sanitized["audio.enabled"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "audio.enabled", "true"), fallbackValue: true);
        sanitized["audio.duplicate_on_device"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "audio.duplicate_on_device", "false"), fallbackValue: false);
        sanitized["audio.required"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "audio.required", "false"), fallbackValue: false);
        sanitized["audio.muted"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "audio.muted", "false"), fallbackValue: false);

        sanitized["input.keyboard_mode"] = MirrlySettingsGuard.NormalizeKeyboardMode(GetSettingOrFallback(sanitized, "input.keyboard_mode", string.Empty));
        sanitized["input.mouse_mode"] = MirrlySettingsGuard.NormalizeMouseMode(GetSettingOrFallback(sanitized, "input.mouse_mode", string.Empty));
        sanitized["input.display_ime_policy"] = MirrlySettingsGuard.NormalizeDisplayImePolicy(GetSettingOrFallback(sanitized, "input.display_ime_policy", string.Empty));
        sanitized["input.prefer_text"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "input.prefer_text", "false"), fallbackValue: false);
        sanitized["input.show_ime_with_hard_keyboard"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "input.show_ime_with_hard_keyboard", "true"), fallbackValue: true);
        sanitized["clipboard.disable_autosync"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "clipboard.disable_autosync", "false"), fallbackValue: false);

        sanitized["window.always_on_top"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "window.always_on_top", "false"), fallbackValue: false);
        sanitized["window.borderless"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "window.borderless", "false"), fallbackValue: false);
        sanitized["preview.fullscreen_on_start"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "preview.fullscreen_on_start", "false"), fallbackValue: false);
        sanitized["preview.detached.stretch"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "preview.detached.stretch", "false"), fallbackValue: false);
        sanitized["window.width"] = MirrlySettingsGuard.NormalizeWindowDimension(GetSettingOrFallback(sanitized, "window.width", "0"));
        sanitized["window.height"] = MirrlySettingsGuard.NormalizeWindowDimension(GetSettingOrFallback(sanitized, "window.height", "0"));
        sanitized["window.shortcut_mod"] = MirrlySettingsGuard.NormalizeShortcutModifiers(GetSettingOrFallback(sanitized, "window.shortcut_mod", string.Empty));

        sanitized["device.stay_awake"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "device.stay_awake", "false"), fallbackValue: false);
        sanitized["device.turn_screen_off_on_start"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "device.turn_screen_off_on_start", "false"), fallbackValue: false);
        sanitized["device.show_touches"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "device.show_touches", "false"), fallbackValue: false);
        sanitized["device.screen_off_timeout"] = MirrlySettingsGuard.NormalizeScreenOffTimeout(GetSettingOrFallback(sanitized, "device.screen_off_timeout", string.Empty));
        sanitized["system.disable_screensaver"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "system.disable_screensaver", "false"), fallbackValue: false);
        sanitized["diagnostics.print_fps"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "diagnostics.print_fps", "false"), fallbackValue: false);

        sanitized["recording.format"] = MirrlySettingsGuard.NormalizeRecordFormat(
            GetSettingOrFallback(sanitized, "recording.format", string.Empty),
            audioCodec,
            GetSettingOrFallback(sanitized, "recording.path", string.Empty));
        sanitized["transport.force_adb_forward"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "transport.force_adb_forward", "false"), fallbackValue: false);
        sanitized["transport.use_usb_by_default"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "transport.use_usb_by_default", "false"), fallbackValue: false);
        sanitized["transport.ignore_device_filters"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "transport.ignore_device_filters", "false"), fallbackValue: false);
        sanitized["transport.reconnect_last_device"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "transport.reconnect_last_device", "true"), fallbackValue: true);
        sanitized["transport.prefer_connected_device"] = MirrlySettingsGuard.NormalizeBooleanString(GetSettingOrFallback(sanitized, "transport.prefer_connected_device", "true"), fallbackValue: true);
        sanitized["transport.port_range"] = MirrlySettingsGuard.NormalizePortRange(GetSettingOrFallback(sanitized, "transport.port_range", string.Empty));
        sanitized["legacy.pause_on_exit"] = MirrlySettingsGuard.NormalizePauseOnExit(GetSettingOrFallback(sanitized, "legacy.pause_on_exit", string.Empty));

        return sanitized;
    }

    private static string GetSettingOrFallback(
        IReadOnlyDictionary<string, string> settings,
        string key,
        string fallbackValue) =>
        settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : fallbackValue;

    private static Dictionary<string, string> BuildInheritedSectionSettings(
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> defaultSections)
    {
        var normalizedSectionName = NormalizeSectionName(sectionName);
        if (normalizedSectionName.Equals("global", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, string>(GetSectionValues(defaultSections, "global"), StringComparer.OrdinalIgnoreCase);
        }

        var inheritedValues = MergeSettingMaps(
            GetSectionValues(defaultSections, "global"),
            GetSectionValues(rawSections, "global"));

        foreach (var mergeSection in GetProfileMergeOrder(normalizedSectionName))
        {
            inheritedValues = MergeSettingMaps(inheritedValues, GetSectionValues(defaultSections, mergeSection));
            if (!mergeSection.Equals(normalizedSectionName, StringComparison.OrdinalIgnoreCase))
            {
                inheritedValues = MergeSettingMaps(inheritedValues, GetSectionValues(rawSections, mergeSection));
            }
        }

        return inheritedValues;
    }

    private static Dictionary<string, string> MergeSettingMaps(
        IReadOnlyDictionary<string, string> baseValues,
        IReadOnlyDictionary<string, string> overrideValues)
    {
        var merged = new Dictionary<string, string>(baseValues, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in overrideValues)
        {
            if (!string.IsNullOrWhiteSpace(pair.Value))
            {
                merged[pair.Key] = pair.Value;
            }
        }

        return merged;
    }

    private static Dictionary<string, string?> TranslateProductValuesToLegacy(
        IReadOnlyDictionary<string, string?> productValues)
    {
        var translated = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in productValues)
        {
            if (ProductToLegacySettingsMap.TryGetValue(pair.Key, out var legacyKey))
            {
                translated[legacyKey] = pair.Value;
            }
        }

        return translated;
    }

    private static IReadOnlyDictionary<string, string> GetSectionValues(
        IReadOnlyDictionary<string, Dictionary<string, string>> sections,
        string sectionName)
    {
        return sections.TryGetValue(sectionName, out var values)
            ? values
            : EmptySection;
    }

    private static Dictionary<string, Dictionary<string, string>> MergeSectionMaps(
        IReadOnlyDictionary<string, Dictionary<string, string>> baseSections,
        IReadOnlyDictionary<string, Dictionary<string, string>> overrideSections)
    {
        var merged = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in baseSections)
        {
            merged[section.Key] = new Dictionary<string, string>(section.Value, StringComparer.OrdinalIgnoreCase);
        }

        foreach (var section in overrideSections)
        {
            if (!merged.TryGetValue(section.Key, out var values))
            {
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                merged[section.Key] = values;
            }

            foreach (var pair in section.Value)
            {
                if (!string.IsNullOrWhiteSpace(pair.Value))
                {
                    values[pair.Key] = pair.Value;
                }
            }
        }

        return merged;
    }

    private static Dictionary<string, Dictionary<string, string>> TranslateProductSettings(
        IReadOnlyDictionary<string, Dictionary<string, string>> productSections)
    {
        var translated = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var productSection in productSections)
        {
            var legacySection = TranslateProductSectionName(productSection.Key);
            if (legacySection is null)
            {
                continue;
            }

            if (!translated.TryGetValue(legacySection, out var values))
            {
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                translated[legacySection] = values;
            }

            foreach (var pair in productSection.Value)
            {
                if (ProductToLegacySettingsMap.TryGetValue(pair.Key, out var legacyKey))
                {
                    values[legacyKey] = pair.Value;
                }
            }
        }

        return translated;
    }

    private static Dictionary<string, Dictionary<string, string>> TranslateLegacySettings(
        IReadOnlyDictionary<string, Dictionary<string, string>> legacySections)
    {
        var translated = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var legacySection in legacySections)
        {
            var uiSectionName = NormalizeSectionName(legacySection.Key);
            if (!translated.TryGetValue(uiSectionName, out var values))
            {
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                translated[uiSectionName] = values;
            }

            foreach (var pair in legacySection.Value)
            {
                if (LegacyToProductSettingsMap.TryGetValue(pair.Key, out var productKey))
                {
                    values[productKey] = pair.Value;
                }
            }
        }

        return translated;
    }

    private static Dictionary<string, Dictionary<string, string>> NormalizeProductSections(
        IReadOnlyDictionary<string, Dictionary<string, string>> productSections)
    {
        var normalized = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var productSection in productSections)
        {
            var uiSectionName = TranslateProductSectionName(productSection.Key)
                ?? NormalizeSectionName(productSection.Key);
            normalized[uiSectionName] = new Dictionary<string, string>(
                productSection.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        return normalized;
    }

    private static string? TranslateProductSectionName(string sectionName)
    {
        var normalized = NormalizeSectionName(sectionName);
        if (normalized.Equals("global", StringComparison.OrdinalIgnoreCase))
        {
            return "global";
        }

        const string profilePrefix = "profile.";
        if (normalized.StartsWith(profilePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeSectionName(normalized[profilePrefix.Length..]);
        }

        return null;
    }

    private static string TranslateUiSectionNameToProductSection(string sectionName)
    {
        var normalized = NormalizeSectionName(sectionName);
        if (normalized.Equals("global", StringComparison.OrdinalIgnoreCase))
        {
            return "global";
        }

        return $"profile.{normalized}";
    }

    private static Dictionary<string, Dictionary<string, string>> ParseIniLines(IEnumerable<string> rawLines)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        string? currentSection = null;

        foreach (var rawLine in rawLines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = NormalizeSectionName(line[1..^1]);
                if (!sections.ContainsKey(currentSection))
                {
                    sections[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                continue;
            }

            if (currentSection is null)
            {
                continue;
            }

            var separatorIndex = line.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var key = line[..separatorIndex].Trim();
            var value = line[(separatorIndex + 1)..].Trim();
            sections[currentSection][key] = value;
        }

        return sections;
    }

    private static Dictionary<string, Dictionary<string, string>> GetDefaultSettingsMap() =>
        MergeSectionMaps(
            ParseIniLines(DefaultSettingsTemplate.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)),
            TranslateProductSettings(ParseIniLines(DefaultMirrlySettingsTemplate.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))));

    private static Dictionary<string, Dictionary<string, string>> GetDefaultProductSettingsMap() =>
        NormalizeProductSections(
            ParseIniLines(DefaultMirrlySettingsTemplate.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)));

    private static IEnumerable<string> GetProfileMergeOrder(string sectionName)
    {
        return NormalizeSectionName(sectionName) switch
        {
            "global" => [],
            "standard" => ["standard"],
            "max-quality" => ["max-quality"],
            "hidden" => ["standard"],
            "low-latency" => ["low-latency"],
            "wifi" => ["standard"],
            _ => [],
        };
    }

    private static string NormalizeSectionName(string? sectionName)
    {
        var normalized = (sectionName ?? "global").Trim().ToLowerInvariant();
        if (normalized == "global")
        {
            return normalized;
        }

        return MirrlyProfileCatalog.Normalize(normalized);
    }

    private static LaunchOutcome BuildLaunchOutcome(
        ProcessProbeResult probeResult,
        ActiveSessionTrackingResult trackingResult,
        string profileName,
        string commandText)
    {
        var consoleText = BuildLaunchConsoleText(probeResult, trackingResult, commandText);

        if (!probeResult.IsRunningAfterProbe)
        {
            return new LaunchOutcome(
                false,
                $"{profileName}: запуск завершился слишком быстро.{(probeResult.ExitCode.HasValue ? $" Код выхода: {probeResult.ExitCode.Value}." : string.Empty)} Проверьте ADB, профиль и аудио-настройки.",
                probeResult.ExitCode,
                CommandText: commandText,
                ConsoleText: consoleText);
        }

        if (trackingResult.WindowDetected)
        {
            return new LaunchOutcome(
                true,
                $"{profileName}: окно телефона найдено и трансляция запущена.",
                CommandText: commandText,
                ConsoleText: consoleText);
        }

            return new LaunchOutcome(
                false,
            trackingResult.ProcessStillRunning
                ? $"{profileName}: scrcpy запустился, но окно телефона не появилось за {SessionWindowProbeDuration.TotalSeconds:0} сек."
                : trackingResult.TerminatedByMirrly
                    ? $"{profileName}: scrcpy не показал окно телефона, и Mirrly остановил зависший процесс, чтобы не оставить пустую сессию."
                : $"{profileName}: процесс scrcpy завершился до появления окна телефона{(trackingResult.ExitCode.HasValue ? $" с кодом {trackingResult.ExitCode.Value}" : string.Empty)}.",
            trackingResult.ExitCode ?? probeResult.ExitCode,
            commandText,
            consoleText);
    }

    private static string BuildLaunchConsoleText(
        ProcessProbeResult probeResult,
        ActiveSessionTrackingResult trackingResult,
        string commandText)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"> {commandText}");
        builder.AppendLine();

        if (!probeResult.IsRunningAfterProbe)
        {
            builder.AppendLine($"Mirrly: процесс завершился в течение {LaunchProbeDuration.TotalSeconds:0} сек. PID {probeResult.ProcessId}.");
            if (probeResult.ExitCode.HasValue)
            {
                builder.AppendLine($"Mirrly: код выхода {probeResult.ExitCode.Value}.");
            }
        }
        else if (trackingResult.WindowDetected)
        {
            builder.AppendLine($"Mirrly: процесс жив спустя {LaunchProbeDuration.TotalSeconds:0} сек. PID {probeResult.ProcessId}.");
            builder.AppendLine($"Mirrly: окно телефона найдено в течение {SessionWindowProbeDuration.TotalSeconds:0} сек.");
        }
        else if (trackingResult.ProcessStillRunning)
        {
            builder.AppendLine($"Mirrly: процесс жив спустя {LaunchProbeDuration.TotalSeconds:0} сек. PID {probeResult.ProcessId}.");
            builder.AppendLine($"Mirrly: окно телефона не найдено за {SessionWindowProbeDuration.TotalSeconds:0} сек.");
            builder.AppendLine("Mirrly: это уже похоже не на мгновенный вылет, а на проблему с показом окна или профилем запуска.");
        }
        else if (trackingResult.TerminatedByMirrly)
        {
            builder.AppendLine($"Mirrly: окно телефона не найдено за {SessionWindowProbeDuration.TotalSeconds:0} сек.");
            builder.AppendLine("Mirrly: headless-процесс scrcpy был остановлен автоматически, чтобы не оставить зависшую сессию.");
            if (trackingResult.ExitCode.HasValue)
            {
                builder.AppendLine($"Mirrly: код выхода после остановки {trackingResult.ExitCode.Value}.");
            }
        }
        else
        {
            builder.AppendLine($"Mirrly: процесс завершился до появления окна. PID {probeResult.ProcessId}.");
            if (trackingResult.ExitCode.HasValue)
            {
                builder.AppendLine($"Mirrly: код выхода {trackingResult.ExitCode.Value}.");
            }
        }

        var combinedOutput = CombineCommandOutput(probeResult.StdOut, probeResult.StdErr);
        if (!string.IsNullOrWhiteSpace(combinedOutput))
        {
            builder.AppendLine();
            builder.AppendLine(combinedOutput);
        }

        return builder.ToString().Trim();
    }

    private static string BuildCommandText(string executablePath, IReadOnlyList<string> arguments) =>
        $"{executablePath} {string.Join(' ', arguments.Select(QuoteArgumentIfNeeded))}".Trim();

    private static string QuoteArgumentIfNeeded(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "\"\"";
        }

        return value.Any(char.IsWhiteSpace) ? $"\"{value}\"" : value;
    }

    private async Task EnsureSettingsFileExistsAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(_context.SettingsPath) && File.Exists(_context.MirrlySettingsPath))
        {
            return;
        }

        await _settingsFileLock.WaitAsync(cancellationToken);
        try
        {
            await EnsureSettingsFileExistsCoreAsync(cancellationToken);
        }
        finally
        {
            _settingsFileLock.Release();
        }
    }

    private async Task EnsureSettingsFileExistsCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_context.SettingsPath))
        {
            await AtomicFileWriter.WriteAllTextAtomicallyAsync(
                _context.SettingsPath,
                DefaultSettingsTemplate,
                new UTF8Encoding(true),
                cancellationToken);
        }

        if (!File.Exists(_context.MirrlySettingsPath))
        {
            await AtomicFileWriter.WriteAllTextAtomicallyAsync(
                _context.MirrlySettingsPath,
                DefaultMirrlySettingsTemplate,
                new UTF8Encoding(true),
                cancellationToken);
        }
    }

    private async Task<bool> EnsureAdbServerReadyAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastAdbServerWarmupUtc < AdbServerWarmupInterval)
        {
            return true;
        }

        await _adbServerLock.WaitAsync(cancellationToken);
        try
        {
            now = DateTimeOffset.UtcNow;
            if (now - _lastAdbServerWarmupUtc < AdbServerWarmupInterval)
            {
                return true;
            }

            var result = await _processRunner.RunAsync(
                _context.AdbPath,
                BuildAdbArguments(["start-server"]),
                _context.RootPath,
                _adbEnvironment,
                cancellationToken);

            if (result.ExitCode == 0)
            {
                _lastAdbServerWarmupUtc = DateTimeOffset.UtcNow;
                LogWifiTrace("adb", "ADB start-server завершился успешно.", string.Join('\n', result.StdOut, result.StdErr).Trim());
                return true;
            }

            LogWifiTrace("adb", "ADB start-server завершился с ошибкой.", string.Join('\n', result.StdOut, result.StdErr).Trim());
            return false;
        }
        finally
        {
            _adbServerLock.Release();
        }
    }

    private async Task<ProcessResult> RunAdbCommandAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        bool allowRecovery = true,
        string? standardInput = null)
    {
        var result = await _processRunner.RunAsync(
            _context.AdbPath,
            BuildAdbArguments(arguments),
            _context.RootPath,
            _adbEnvironment,
            standardInput,
            cancellationToken);

        if (!allowRecovery || !ShouldRecoverAdbCommand(result))
        {
            return result;
        }

        await RestartPrivateAdbServerAsync(cancellationToken);
        return await _processRunner.RunAsync(
            _context.AdbPath,
            BuildAdbArguments(arguments),
            _context.RootPath,
            _adbEnvironment,
            standardInput,
            cancellationToken);
    }

    private async Task RestartPrivateAdbServerAsync(CancellationToken cancellationToken)
    {
        await _adbServerLock.WaitAsync(cancellationToken);
        try
        {
            await _processRunner.RunAsync(
                _context.AdbPath,
                BuildAdbArguments(["kill-server"]),
                _context.RootPath,
                _adbEnvironment,
                cancellationToken);

            await Task.Delay(250, cancellationToken);
            TerminateRuntimeProcesses("adb");

            await Task.Delay(250, cancellationToken);
            var result = await _processRunner.RunAsync(
                _context.AdbPath,
                BuildAdbArguments(["start-server"]),
                _context.RootPath,
                _adbEnvironment,
                cancellationToken);

            _lastAdbServerWarmupUtc = result.ExitCode == 0
                ? DateTimeOffset.UtcNow
                : DateTimeOffset.MinValue;
        }
        finally
        {
            _adbServerLock.Release();
        }
    }

    private static bool ShouldRecoverAdbCommand(ProcessResult result)
    {
        if (result.ExitCode == 0)
        {
            return false;
        }

        var output = string.Join('\n', result.StdOut, result.StdErr);
        if (string.IsNullOrWhiteSpace(output))
        {
            return true;
        }

        return output.Contains("cannot connect to daemon", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("failed to start daemon", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("could not read ok from ADB Server", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("server didn't ACK", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("protocol fault", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<List<DeviceInfo>> GetDevicesAsync(CancellationToken cancellationToken)
    {
        var result = await RunAdbCommandAsync(["devices", "-l"], cancellationToken);

        return await EnrichDeviceNamesAsync(ParseDevices(result.StdOut), cancellationToken);
    }

    private async Task<List<DeviceInfo>> EnrichDeviceNamesAsync(
        List<DeviceInfo> devices,
        CancellationToken cancellationToken)
    {
        var enriched = new List<DeviceInfo>(devices.Count);
        foreach (var device in devices)
        {
            if (!device.Status.Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                enriched.Add(device);
                continue;
            }

            var properties = await ReadDevicePropertiesAsync(device.Serial, cancellationToken);
            enriched.Add(new DeviceInfo
            {
                Serial = device.Serial,
                Status = device.Status,
                Product = device.Product,
                Model = FirstNonEmpty(properties.Model, device.Model),
                DeviceName = device.DeviceName,
                TransportId = device.TransportId,
                Manufacturer = properties.Manufacturer,
                MarketName = properties.MarketName,
                HardwareSerial = properties.HardwareSerial,
                UsbSerial = device.IsNetworkDevice ? string.Empty : device.Serial,
                NetworkSerial = device.IsNetworkDevice ? device.Serial : string.Empty,
            });
        }

        return enriched;
    }

    private async Task<DeviceProperties> ReadDevicePropertiesAsync(string serial, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return DeviceProperties.Empty;
        }

        CachedDeviceProperties? staleCache = null;
        if (_devicePropertiesCache.TryGetValue(serial, out var cached))
        {
            if (DateTimeOffset.UtcNow - cached.CachedAtUtc < DevicePropertiesCacheLifetime)
            {
                return cached.Properties;
            }

            staleCache = cached;
        }

        try
        {
            var result = await RunAdbCommandAsync(["-s", serial, "shell", "getprop"], cancellationToken);

            if (result.ExitCode != 0)
            {
                return staleCache?.Properties ?? DeviceProperties.Empty;
            }

            var values = ParseGetPropOutput(result.StdOut);
            var properties = new DeviceProperties(
                Manufacturer: FirstNonEmpty(
                    GetProperty(values, "ro.product.marketname.manufacturer"),
                    GetProperty(values, "ro.product.manufacturer"),
                    GetProperty(values, "ro.product.vendor.manufacturer")),
                MarketName: FirstNonEmpty(
                    GetProperty(values, "ro.product.marketname"),
                    GetProperty(values, "ro.product.odm.marketname"),
                    GetProperty(values, "ro.product.vendor.marketname")),
                Model: FirstNonEmpty(
                    GetProperty(values, "ro.product.model"),
                    GetProperty(values, "ro.product.vendor.model")),
                HardwareSerial: FirstNonEmpty(
                    GetProperty(values, "ro.serialno"),
                    GetProperty(values, "ro.boot.serialno"),
                    GetProperty(values, "ro.boot.em.serialno"),
                    GetProperty(values, "ro.vendor.serialno"),
                    GetProperty(values, "vendor.serialno")));

            _devicePropertiesCache[serial] = new CachedDeviceProperties(properties, DateTimeOffset.UtcNow);
            return properties;
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "ADB device properties",
                $"Не удалось прочитать свойства устройства {serial}.",
                ex);
            return staleCache?.Properties ?? DeviceProperties.Empty;
        }
    }

    private async Task<DeviceDisplayInfo> ReadDeviceDisplayInfoAsync(string serial, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return DeviceDisplayInfo.Empty;
        }

        CachedDeviceDisplayInfo? staleCache = null;
        if (_deviceDisplayInfoCache.TryGetValue(serial, out var cached))
        {
            if (DateTimeOffset.UtcNow - cached.CachedAtUtc < DevicePropertiesCacheLifetime)
            {
                return cached.Info;
            }

            staleCache = cached;
        }

        try
        {
            var sizeResult = await RunAdbCommandAsync(["-s", serial, "shell", "wm", "size"], cancellationToken);
            var densityResult = await RunAdbCommandAsync(["-s", serial, "shell", "wm", "density"], cancellationToken);
            var displayDumpResult = await RunAdbCommandAsync(["-s", serial, "shell", "dumpsys", "display"], cancellationToken);

            if (sizeResult.ExitCode != 0 || densityResult.ExitCode != 0)
            {
                return staleCache?.Info ?? DeviceDisplayInfo.Empty;
            }

            var size = ParseWmSizeOutput(sizeResult.StdOut);
            var density = ParseWmDensityOutput(densityResult.StdOut);
            var dpi = ParseDisplayDpiOutput(displayDumpResult.ExitCode == 0 ? displayDumpResult.StdOut : string.Empty);

            var info = new DeviceDisplayInfo
            {
                Width = size.Width,
                Height = size.Height,
                DensityDpi = density,
                Xdpi = dpi.Xdpi > 0 ? dpi.Xdpi : density,
                Ydpi = dpi.Ydpi > 0 ? dpi.Ydpi : density,
            };

            if (!info.IsValid)
            {
                return staleCache?.Info ?? DeviceDisplayInfo.Empty;
            }

            _deviceDisplayInfoCache[serial] = new CachedDeviceDisplayInfo(info, DateTimeOffset.UtcNow);
            return info;
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "ADB display metrics",
                $"Не удалось прочитать геометрию экрана устройства {serial}.",
                ex);
            return staleCache?.Info ?? DeviceDisplayInfo.Empty;
        }
    }

    private async Task<List<MdnsServiceInfo>> GetMdnsServicesAsync(CancellationToken cancellationToken)
    {
        var result = await RunAdbCommandAsync(["mdns", "services"], cancellationToken);

        return result.ExitCode == 0 ? ParseMdnsServices(result.StdOut) : [];
    }

    private async Task<bool> TryAutoReconnectAsync(
        IReadOnlyList<DeviceInfo> devices,
        IReadOnlyList<MdnsServiceInfo> mdnsServices,
        LastDeviceInfo? lastDevice,
        IReadOnlyDictionary<string, Dictionary<string, string>> settings,
        CancellationToken cancellationToken)
    {
        if (DateTimeOffset.UtcNow < _suppressAutoReconnectUntilUtc ||
            devices.Any(IsOnlineDevice) ||
            DateTimeOffset.UtcNow - _lastAutoReconnectAttemptUtc < AutoReconnectCooldown)
        {
            return false;
        }

        if (!await _autoReconnectLock.WaitAsync(0, cancellationToken))
        {
            return false;
        }

        try
        {
            if (DateTimeOffset.UtcNow - _lastAutoReconnectAttemptUtc < AutoReconnectCooldown)
            {
                return false;
            }

            _lastAutoReconnectAttemptUtc = DateTimeOffset.UtcNow;

            var connectServices = mdnsServices.Where(static service => service.IsConnectService).ToList();
            if (connectServices.Count == 0)
            {
                connectServices = (await GetMdnsServicesWithWarmupAsync(cancellationToken))
                    .Where(static service => service.IsConnectService)
                    .ToList();
            }

            if (GetSettingBool(settings, "prefer_connected_device", defaultValue: true))
            {
                foreach (var service in OrderConnectCandidates(connectServices, GetEndpointHost(lastDevice?.Endpoint ?? string.Empty)))
                {
                    if (await AdbConnectAsync(service.Endpoint, cancellationToken))
                    {
                        return true;
                    }
                }
            }

            if (GetSettingBool(settings, "reconnect_last_device", defaultValue: true))
            {
                foreach (var rememberedTarget in GetRememberedDeviceTargets(lastDevice))
                {
                    if (await AdbConnectAsync(rememberedTarget, cancellationToken))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        finally
        {
            _autoReconnectLock.Release();
        }
    }

    private async Task<bool> RememberActiveNetworkDeviceAsync(
        IReadOnlyList<DeviceInfo> devices,
        IReadOnlyList<MdnsServiceInfo> mdnsServices,
        LastDeviceInfo? lastDevice,
        CancellationToken cancellationToken)
    {
        var activeNetworkDevices = devices.Where(IsOnlineNetworkDevice).ToList();
        var connectServices = mdnsServices.Where(static service => service.IsConnectService).ToList();

        if (activeNetworkDevices.Count != 1 || connectServices.Count != 1)
        {
            return false;
        }

        var device = activeNetworkDevices[0];
        var service = connectServices[0];
        var serial = GetNetworkSerial(device);
        var endpoint = DeviceInfo.IsNetworkSerial(serial) ? serial : service.Endpoint;
        if (lastDevice is not null &&
            lastDevice.Endpoint.Equals(endpoint, StringComparison.OrdinalIgnoreCase) &&
            lastDevice.Serial.Equals(serial, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await SaveLastDeviceAsync(endpoint, serial, cancellationToken);
        return true;
    }

    private static bool GetSettingBool(
        IReadOnlyDictionary<string, Dictionary<string, string>> settings,
        string key,
        bool defaultValue)
    {
        foreach (var section in new[] { "wifi", "global" })
        {
            if (settings.TryGetValue(section, out var values) &&
                values.TryGetValue(key, out var value) &&
                bool.TryParse(value, out var parsed))
            {
                return parsed;
            }
        }

        return defaultValue;
    }

    private static List<DeviceInfo> CollapseDuplicateDevices(
        IReadOnlyList<DeviceInfo> devices,
        IReadOnlyList<MdnsServiceInfo> mdnsServices)
    {
        var aliasToEndpoint = mdnsServices
            .Where(static service => service.IsConnectService)
            .ToDictionary(
                static service => $"{service.Name}.{service.Type}",
                static service => service.Endpoint,
                StringComparer.OrdinalIgnoreCase);

        var groups = devices
            .GroupBy(device => GetStrongDeviceKey(device, aliasToEndpoint), StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.ToList())
            .ToList();

        MergeMatchingTransportGroups(groups);

        return groups
            .Where(static group => group.Count > 0)
            .Select(group => MergeDeviceGroup(group, aliasToEndpoint))
            .ToList();
    }

    private static string GetStrongDeviceKey(
        DeviceInfo device,
        IReadOnlyDictionary<string, string> aliasToEndpoint)
    {
        if (IsMeaningfulHardwareSerial(device.HardwareSerial))
        {
            return $"hardware:{NormalizeIdentityValue(device.HardwareSerial)}";
        }

        return $"serial:{NormalizeIdentityValue(GetCanonicalSerial(device.Serial, aliasToEndpoint))}";
    }

    private static void MergeMatchingTransportGroups(List<List<DeviceInfo>> groups)
    {
        var signatureBuckets = groups
            .Select(static (group, index) => new
            {
                Group = group,
                Index = index,
                Signature = GetDeviceSignature(group),
            })
            .Where(static item =>
                item.Group.Count > 0 &&
                !HasHardwareIdentity(item.Group) &&
                !string.IsNullOrWhiteSpace(item.Signature))
            .GroupBy(static item => item.Signature, StringComparer.OrdinalIgnoreCase);

        foreach (var bucket in signatureBuckets)
        {
            var usbOnlyGroups = bucket
                .Where(static item => GroupHasUsbTransport(item.Group) && !GroupHasNetworkTransport(item.Group))
                .ToList();
            var networkOnlyGroups = bucket
                .Where(static item => GroupHasNetworkTransport(item.Group) && !GroupHasUsbTransport(item.Group))
                .ToList();

            if (usbOnlyGroups.Count != 1 || networkOnlyGroups.Count != 1)
            {
                continue;
            }

            groups[usbOnlyGroups[0].Index].AddRange(groups[networkOnlyGroups[0].Index]);
            groups[networkOnlyGroups[0].Index].Clear();
        }
    }

    private static DeviceInfo MergeDeviceGroup(
        IReadOnlyList<DeviceInfo> group,
        IReadOnlyDictionary<string, string> aliasToEndpoint)
    {
        var primary = group
            .OrderByDescending(static device => device.Status.Equals("device", StringComparison.OrdinalIgnoreCase))
            .ThenBy(static device => device.IsNetworkDevice ? 1 : 0)
            .ThenBy(static device => IsMdnsAliasSerial(device.Serial) ? 1 : 0)
            .First();

        var hardwareSerial = FirstMeaningfulHardwareSerial(group.Select(static device => device.HardwareSerial));
        var usbSerial = FirstNonEmpty(group
            .Select(static device => !string.IsNullOrWhiteSpace(device.UsbSerial)
                ? device.UsbSerial
                : device.IsNetworkDevice ? string.Empty : device.Serial)
            .ToArray());
        var networkSerial = FirstNonEmpty(group
            .Select(device => GetCanonicalNetworkSerial(device, aliasToEndpoint))
            .Where(static serial => !string.IsNullOrWhiteSpace(serial))
            .ToArray());

        return new DeviceInfo
        {
            Serial = primary.Serial,
            Status = primary.Status,
            Product = FirstNonEmptyFromGroup(group, static device => device.Product),
            Model = FirstNonEmptyFromGroup(group, static device => device.Model),
            DeviceName = FirstNonEmptyFromGroup(group, static device => device.DeviceName),
            TransportId = primary.TransportId,
            Manufacturer = FirstNonEmptyFromGroup(group, static device => device.Manufacturer),
            MarketName = FirstNonEmptyFromGroup(group, static device => device.MarketName),
            HardwareSerial = hardwareSerial,
            UsbSerial = usbSerial,
            NetworkSerial = networkSerial,
            PhysicalDeviceId = GetPhysicalDeviceId(primary, hardwareSerial, usbSerial, networkSerial, aliasToEndpoint),
        };
    }

    private static string GetPhysicalDeviceId(
        DeviceInfo primary,
        string hardwareSerial,
        string usbSerial,
        string networkSerial,
        IReadOnlyDictionary<string, string> aliasToEndpoint)
    {
        if (IsMeaningfulHardwareSerial(hardwareSerial))
        {
            return $"hardware:{NormalizeIdentityValue(hardwareSerial)}";
        }

        if (!string.IsNullOrWhiteSpace(usbSerial) &&
            !string.IsNullOrWhiteSpace(networkSerial))
        {
            var signature = GetDeviceSignature(new[] { primary });
            if (!string.IsNullOrWhiteSpace(signature))
            {
                return $"device:{signature}";
            }
        }

        if (!string.IsNullOrWhiteSpace(usbSerial))
        {
            return $"usb:{NormalizeIdentityValue(usbSerial)}";
        }

        if (!string.IsNullOrWhiteSpace(networkSerial))
        {
            return $"network:{NormalizeIdentityValue(networkSerial)}";
        }

        return $"serial:{NormalizeIdentityValue(GetCanonicalSerial(primary.Serial, aliasToEndpoint))}";
    }

    private static string GetCanonicalNetworkSerial(
        DeviceInfo device,
        IReadOnlyDictionary<string, string> aliasToEndpoint)
    {
        var serial = FirstNonEmpty(
            device.NetworkSerial,
            device.IsNetworkDevice ? device.Serial : string.Empty);

        return string.IsNullOrWhiteSpace(serial)
            ? string.Empty
            : GetCanonicalSerial(serial, aliasToEndpoint);
    }

    private static string FirstNonEmptyFromGroup(
        IReadOnlyList<DeviceInfo> group,
        Func<DeviceInfo, string> selector) =>
        FirstNonEmpty(group.Select(selector).ToArray());

    private static string FirstMeaningfulHardwareSerial(IEnumerable<string> values) =>
        values.FirstOrDefault(IsMeaningfulHardwareSerial) ?? string.Empty;

    private static bool HasHardwareIdentity(IReadOnlyList<DeviceInfo> group) =>
        group.Any(static device => IsMeaningfulHardwareSerial(device.HardwareSerial));

    private static bool GroupHasUsbTransport(IReadOnlyList<DeviceInfo> group) =>
        group.Any(static device => device.HasUsbTransport);

    private static bool GroupHasNetworkTransport(IReadOnlyList<DeviceInfo> group) =>
        group.Any(static device => device.HasNetworkTransport);

    private static string GetDeviceSignature(IReadOnlyList<DeviceInfo> group)
    {
        var parts = group
            .SelectMany(static device => new[]
            {
                device.Manufacturer,
                device.MarketName,
                device.Model,
                device.DeviceName,
                device.Product,
            })
            .Select(NormalizeIdentityValue)
            .Where(IsMeaningfulIdentityValue)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return parts.Count >= 2 ? string.Join("|", parts) : string.Empty;
    }

    private static bool IsMeaningfulHardwareSerial(string value)
    {
        var normalized = NormalizeIdentityValue(value);
        return IsMeaningfulIdentityValue(normalized) &&
            normalized.Trim('0').Length > 0 &&
            normalized is not "unknown" and not "null" and not "none" and not "notfound";
    }

    private static bool IsMeaningfulIdentityValue(string value)
    {
        var normalized = NormalizeIdentityValue(value);
        return !string.IsNullOrWhiteSpace(normalized) &&
            normalized is not "unknown" and not "null" and not "none" and not "notfound";
    }

    private static string NormalizeIdentityValue(string value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static string GetCanonicalSerial(
        string serial,
        IReadOnlyDictionary<string, string> aliasToEndpoint)
    {
        return aliasToEndpoint.TryGetValue(serial, out var endpoint)
            ? endpoint
            : serial;
    }

    private static bool IsMdnsAliasSerial(string serial) =>
        serial.Contains("._adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase);

    private static bool IsOnlineDevice(DeviceInfo device) =>
        device.Status.Equals("device", StringComparison.OrdinalIgnoreCase);

    private static bool IsOnlineUsbDevice(DeviceInfo device) =>
        IsOnlineDevice(device) && device.HasUsbTransport;

    private static bool IsOnlineNetworkDevice(DeviceInfo device) =>
        IsOnlineDevice(device) && device.HasNetworkTransport;

    private static string GetNetworkSerial(DeviceInfo device) =>
        FirstNonEmpty(device.NetworkSerial, device.IsNetworkDevice ? device.Serial : string.Empty, device.Serial);

    private static string? ResolveConnectedSerial(
        IReadOnlyList<DeviceInfo> before,
        IReadOnlyList<DeviceInfo> after,
        string endpoint)
    {
        var beforeSerials = before
            .Select(static device => device.Serial)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var networkDevices = after
            .Where(IsOnlineNetworkDevice)
            .ToList();

        var endpointMatch = networkDevices.FirstOrDefault(device =>
            GetNetworkSerial(device).Equals(endpoint, StringComparison.OrdinalIgnoreCase));
        if (endpointMatch is not null)
        {
            return GetNetworkSerial(endpointMatch);
        }

        var host = GetEndpointHost(endpoint);
        if (!string.IsNullOrWhiteSpace(host))
        {
            var hostMatch = networkDevices.FirstOrDefault(device =>
                GetNetworkSerial(device).Contains(host, StringComparison.OrdinalIgnoreCase));
            if (hostMatch is not null)
            {
                return GetNetworkSerial(hostMatch);
            }
        }

        var newNetworkDevice = networkDevices.FirstOrDefault(device => !beforeSerials.Contains(device.Serial));
        if (newNetworkDevice is not null)
        {
            return GetNetworkSerial(newNetworkDevice);
        }

        return networkDevices.Count == 1 ? GetNetworkSerial(networkDevices[0]) : null;
    }

    private async Task<string?> WaitForConnectedSerialAsync(
        IReadOnlyList<DeviceInfo> before,
        string endpoint,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var after = await GetDevicesAsync(cancellationToken);
            var serial = ResolveConnectedSerial(before, after, endpoint);
            if (!string.IsNullOrWhiteSpace(serial))
            {
                return serial;
            }

            await Task.Delay(500, cancellationToken);
        }

        return null;
    }

    private static string? GetEndpointHost(string endpoint)
    {
        var separatorIndex = endpoint.LastIndexOf(':');
        return separatorIndex > 0 ? endpoint[..separatorIndex] : null;
    }

    private static IEnumerable<string> GetRememberedDeviceTargets(LastDeviceInfo? lastDevice)
    {
        if (lastDevice is null)
        {
            yield break;
        }

        if (DeviceInfo.IsNetworkSerial(lastDevice.Serial))
        {
            yield return lastDevice.Serial;
        }

        if (!string.IsNullOrWhiteSpace(lastDevice.Endpoint))
        {
            yield return lastDevice.Endpoint;
        }
    }

    private static bool HostMatches(string endpoint, string? expectedHost)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(expectedHost))
        {
            return true;
        }

        var endpointHost = GetEndpointHost(endpoint);
        return !string.IsNullOrWhiteSpace(endpointHost) &&
               NormalizeEndpointHost(endpointHost).Equals(NormalizeEndpointHost(expectedHost), StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> GetPreferredWifiHosts(
        IReadOnlyList<DeviceInfo> devices,
        IReadOnlyList<MdnsServiceInfo> mdnsServices,
        LastDeviceInfo? lastDevice,
        IReadOnlyList<DeviceInventoryRecord> history)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static bool TryAddHost(HashSet<string> seenHosts, string? candidate, out string normalized)
        {
            normalized = NormalizeEndpointHost(candidate);
            return !string.IsNullOrWhiteSpace(normalized) && seenHosts.Add(normalized);
        }

        foreach (var device in devices.Where(IsOnlineNetworkDevice))
        {
            if (TryAddHost(seen, GetEndpointHost(GetNetworkSerial(device)), out var host))
            {
                yield return host;
            }
        }

        foreach (var device in devices.Where(static device => device.HasNetworkTransport))
        {
            if (TryAddHost(seen, GetEndpointHost(GetNetworkSerial(device)), out var host))
            {
                yield return host;
            }
        }

        if (lastDevice is not null &&
            TryAddHost(seen, GetEndpointHost(lastDevice.Endpoint), out var rememberedHost))
        {
            yield return rememberedHost;
        }

        foreach (var service in mdnsServices.Where(static service => service.IsConnectService))
        {
            if (TryAddHost(seen, FirstNonEmpty(service.Host ?? string.Empty, GetEndpointHost(service.Endpoint) ?? string.Empty), out var host))
            {
                yield return host;
            }
        }

        foreach (var record in history.Where(static record =>
                     !string.Equals(record.ConnectionLabel, "Pairing", StringComparison.OrdinalIgnoreCase)))
        {
            if (TryAddHost(seen, GetEndpointHost(record.Endpoint ?? string.Empty), out var host))
            {
                yield return host;
            }
        }

        foreach (var record in history)
        {
            if (TryAddHost(seen, GetEndpointHost(record.Endpoint ?? string.Empty), out var host))
            {
                yield return host;
            }
        }
    }

    private static string NormalizeManualWifiHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return string.Empty;
        }

        var trimmed = host.Trim().Trim('[', ']').TrimEnd('.');
        if (trimmed.Contains(':', StringComparison.Ordinal) &&
            !TrySplitEndpoint(trimmed, out var endpointHost, out _))
        {
            return trimmed;
        }

        return GetEndpointHost(trimmed) ?? trimmed;
    }

    private static IEnumerable<MdnsServiceInfo> OrderConnectCandidates(
        IReadOnlyList<MdnsServiceInfo> services,
        string? preferredHost)
    {
        var normalizedPreferredHost = NormalizeEndpointHost(preferredHost);

        return services
            .Select(static (service, index) => new { Service = service, Index = index })
            .OrderByDescending(service =>
                !string.IsNullOrWhiteSpace(normalizedPreferredHost) &&
                NormalizeEndpointHost(service.Service.Host).Equals(normalizedPreferredHost, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(service =>
                !string.IsNullOrWhiteSpace(normalizedPreferredHost) &&
                service.Service.Endpoint.Contains(normalizedPreferredHost, StringComparison.OrdinalIgnoreCase))
            .ThenBy(static service => service.Index)
            .Select(static service => service.Service);
    }

    private static string NormalizeEndpointHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return string.Empty;
        }

        return host
            .Trim()
            .Trim('[', ']')
            .TrimEnd('.')
            .ToLowerInvariant();
    }

    private async Task<IReadOnlyList<SmartProbeAttempt>> SmartProbeKnownDevicesAsync(
        IReadOnlyList<DeviceInventoryRecord> history,
        CancellationToken cancellationToken)
    {
        if (DateTimeOffset.UtcNow < _suppressAutoReconnectUntilUtc)
        {
            return Array.Empty<SmartProbeAttempt>();
        }

        await EnsureAdbServerReadyAsync(cancellationToken);

        var observedDevices = await GetDevicesAsync(cancellationToken);
        var mdnsServices = await GetMdnsServicesWithWarmupAsync(cancellationToken);
        var lastDevice = await ReadLastDeviceAsync(cancellationToken);
        var candidates = BuildSmartProbeCandidates(mdnsServices, lastDevice, history, observedDevices).ToList();
        if (candidates.Count == 0)
        {
            return Array.Empty<SmartProbeAttempt>();
        }

        using var probeGate = new SemaphoreSlim(4, 4);
        var probeTasks = candidates.Select(async candidate =>
        {
            await probeGate.WaitAsync(cancellationToken);
            try
            {
                return await ProbeAdbEndpointAsync(candidate, cancellationToken);
            }
            finally
            {
                probeGate.Release();
            }
        });

        var attempts = await Task.WhenAll(probeTasks);
        var successfulAttempts = attempts
            .Where(static attempt => attempt.Succeeded)
            .OrderBy(static attempt => attempt.Rank)
            .ThenBy(static attempt => attempt.Endpoint, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var attempt in successfulAttempts)
        {
            await RememberInventoryEndpointAsync(
                attempt.Endpoint,
                FirstNonEmpty(attempt.Serial, attempt.Endpoint),
                "Wi-Fi ADB устройство",
                "Подключено",
                "Wi-Fi",
                "smart probe",
                attempt.Message,
                isMdns: attempt.Source.Contains("mDNS", StringComparison.OrdinalIgnoreCase),
                isSeen: true,
                cancellationToken);
        }

        var primary = successfulAttempts.FirstOrDefault();
        if (primary is not null)
        {
            await SaveLastDeviceAsync(
                primary.Endpoint,
                FirstNonEmpty(primary.Serial, primary.Endpoint),
                cancellationToken);
            InvalidateStatusSnapshot();
        }

        return attempts
            .OrderBy(static attempt => attempt.Rank)
            .ThenBy(static attempt => attempt.Endpoint, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<IReadOnlyList<MdnsServiceInfo>> GetMdnsServicesWithWarmupAsync(
        CancellationToken cancellationToken)
    {
        var services = new List<MdnsServiceInfo>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            services.AddRange(await GetMdnsServicesAsync(cancellationToken));
            if (services.Any(static service => service.IsConnectService))
            {
                break;
            }

            await Task.Delay(MdnsWarmupRetryDelay, cancellationToken);
        }

        return services
            .GroupBy(static service => $"{service.Type}|{service.Endpoint}", StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .ToList();
    }

    private async Task<SmartProbeAttempt> ProbeAdbEndpointAsync(
        SmartProbeCandidate candidate,
        CancellationToken cancellationToken)
    {
        var attemptedAt = DateTimeOffset.Now;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SmartProbeConnectTimeout);

        try
        {
            var result = await RunAdbCommandAsync(["connect", candidate.Endpoint], timeout.Token);
            var output = string.Join('\n', result.StdOut, result.StdErr).Trim();
            var connected = result.ExitCode == 0 &&
                (output.Contains("connected", StringComparison.OrdinalIgnoreCase) ||
                 output.Contains("already", StringComparison.OrdinalIgnoreCase));

            return new SmartProbeAttempt(
                candidate.Endpoint,
                connected,
                candidate.Source,
                connected
                    ? $"Smart probe подключил {SensitiveDataMasker.Mask(candidate.Endpoint)} через {candidate.Source}."
                    : $"Проверил {SensitiveDataMasker.Mask(candidate.Endpoint)} через {candidate.Source}: {SensitiveDataMasker.Mask(FirstNonEmpty(output, "нет ответа ADB"))}",
                attemptedAt,
                connected ? candidate.Endpoint : string.Empty,
                candidate.Rank,
                result.ExitCode,
                output);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SmartProbeAttempt(
                candidate.Endpoint,
                false,
                candidate.Source,
                $"Проверил {SensitiveDataMasker.Mask(candidate.Endpoint)} через {candidate.Source}: таймаут {SmartProbeConnectTimeout.TotalSeconds:0} сек.",
                attemptedAt,
                string.Empty,
                candidate.Rank,
                null,
                string.Empty);
        }
        catch (Exception ex)
        {
            return new SmartProbeAttempt(
                candidate.Endpoint,
                false,
                candidate.Source,
                $"Проверил {SensitiveDataMasker.Mask(candidate.Endpoint)} через {candidate.Source}: {SensitiveDataMasker.Mask(ex.Message)}",
                attemptedAt,
                string.Empty,
                candidate.Rank,
                null,
                ex.ToString());
        }
    }

    private static IEnumerable<SmartProbeCandidate> BuildSmartProbeCandidates(
        IReadOnlyList<MdnsServiceInfo> mdnsServices,
        LastDeviceInfo? lastDevice,
        IReadOnlyList<DeviceInventoryRecord> history,
        IReadOnlyList<DeviceInfo> observedDevices)
    {
        var candidates = new Dictionary<string, SmartProbeCandidate>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string endpoint, string source, int rank)
        {
            endpoint = NormalizeAdbEndpoint(endpoint);
            if (!IsConnectableEndpoint(endpoint))
            {
                return;
            }

            if (!candidates.TryGetValue(endpoint, out var existing) || rank < existing.Rank)
            {
                candidates[endpoint] = new SmartProbeCandidate(endpoint, source, rank);
            }
        }

        foreach (var service in mdnsServices.Where(static service => service.IsConnectService))
        {
            AddCandidate(service.Endpoint, "mDNS connect", 0);
        }

        foreach (var device in observedDevices.Where(static device => device.HasNetworkTransport))
        {
            AddCandidate(FirstNonEmpty(device.NetworkSerial, device.IsNetworkDevice ? device.Serial : string.Empty), "current adb device", 2);
        }

        foreach (var target in GetRememberedDeviceTargets(lastDevice))
        {
            AddCandidate(target, "last-device", 5);
        }

        foreach (var record in history.Where(static record =>
                     !string.Equals(record.ConnectionLabel, "Pairing", StringComparison.OrdinalIgnoreCase)))
        {
            AddCandidate(record.Endpoint ?? string.Empty, "inventory endpoint", 10);
            AddCandidate(record.Serial ?? string.Empty, "inventory serial", 12);
        }

        foreach (var endpoint in candidates.Keys.ToList())
        {
            foreach (var derived in DeriveEndpointCandidates(endpoint))
            {
                AddCandidate(derived.Endpoint, derived.Source, derived.Rank);
            }
        }

        return candidates.Values
            .OrderBy(static candidate => candidate.Rank)
            .ThenBy(static candidate => candidate.Endpoint, StringComparer.OrdinalIgnoreCase)
            .Take(48);
    }

    private static IEnumerable<SmartProbeCandidate> DeriveEndpointCandidates(string endpoint)
    {
        if (!TrySplitHostAndPort(endpoint, out var host, out var port))
        {
            yield break;
        }

        if (port != 5555)
        {
            yield return new SmartProbeCandidate($"{host}:5555", "history host + tcpip 5555", 24);
        }

        for (var delta = -3; delta <= 3; delta++)
        {
            if (delta == 0)
            {
                continue;
            }

            var candidatePort = port + delta;
            if (candidatePort is > 0 and <= 65535)
            {
                yield return new SmartProbeCandidate($"{host}:{candidatePort}", "history port neighborhood", 35);
            }
        }
    }

    private static bool IsConnectableEndpoint(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !DeviceInfo.IsNetworkSerial(endpoint))
        {
            return false;
        }

        return TrySplitHostAndPort(endpoint, out var host, out var port) &&
            !string.IsNullOrWhiteSpace(host) &&
            port is > 0 and <= 65535;
    }

    private static string NormalizeAdbEndpoint(string endpoint) =>
        endpoint.Trim().TrimEnd('.');

    private static bool TrySplitHostAndPort(string endpoint, out string host, out int port)
    {
        host = string.Empty;
        port = 0;

        endpoint = NormalizeAdbEndpoint(endpoint);
        var separatorIndex = endpoint.LastIndexOf(':');
        if (separatorIndex <= 0 || separatorIndex >= endpoint.Length - 1)
        {
            return false;
        }

        if (!int.TryParse(endpoint[(separatorIndex + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
        {
            return false;
        }

        host = endpoint[..separatorIndex].Trim('[', ']');
        return !string.IsNullOrWhiteSpace(host);
    }

    private static IReadOnlyList<DeviceInventoryItem> BuildDeviceInventory(
        StatusSnapshot snapshot,
        IReadOnlyList<DeviceInventoryRecord> history,
        IReadOnlyList<SmartProbeAttempt> probeAttempts,
        DateTimeOffset observedAt)
    {
        var attemptsByEndpoint = probeAttempts
            .Where(static attempt => !string.IsNullOrWhiteSpace(attempt.Endpoint))
            .GroupBy(static attempt => attempt.Endpoint, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                static group => group.Key,
                static group => group.OrderByDescending(static attempt => attempt.AttemptedAt).First(),
                StringComparer.OrdinalIgnoreCase);

        var previous = history
            .Where(static record => !string.IsNullOrWhiteSpace(record.InventoryId))
            .GroupBy(static record => record.InventoryId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                static group => group.Key,
                static group => group.OrderByDescending(static record => record.LastSeenAt ?? DateTimeOffset.MinValue).First(),
                StringComparer.OrdinalIgnoreCase);

        var items = new Dictionary<string, DeviceInventoryItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var device in snapshot.Devices)
        {
            var identity = FirstNonEmpty(device.StableIdentity, device.Serial);
            var endpoint = FirstNonEmpty(device.NetworkSerial, device.IsNetworkDevice ? device.Serial : string.Empty);
            var isOnline = device.Status.Equals("device", StringComparison.OrdinalIgnoreCase);
            var canReconnectUsb = !device.IsNetworkDevice && !isOnline;
            var lastResult = isOnline
                ? "Телефон сейчас виден ADB и готов к запуску."
                : !device.IsNetworkDevice
                    ? device.Status.Trim().ToLowerInvariant() switch
                    {
                        "unauthorized" => "Телефон виден по USB, но ждёт подтверждения отладки на экране. Разрешите отладку и нажмите «Подключить».",
                        "offline" => "USB-соединение в статусе offline. Нажмите «Подключить» для adb reconnect или переподключите кабель.",
                        _ => $"ADB видит телефон по USB, но статус сейчас: {device.Status}."
                    }
                    : $"ADB видит телефон, но статус сейчас: {device.Status}.";

            var item = new DeviceInventoryItem
            {
                InventoryId = $"adb:{identity}",
                Title = device.DisplayTitle,
                Subtitle = string.IsNullOrWhiteSpace(device.DisplaySubtitle)
                    ? "ADB устройство"
                    : device.DisplaySubtitle,
                StatusLabel = GetDeviceStatusLabel(device.Status),
                ConnectionLabel = device.TransportLabel,
                SourceLabel = "adb devices -l",
                Endpoint = endpoint,
                Serial = device.Serial,
                StableIdentity = identity,
                LastResult = lastResult,
                FirstSeenAt = observedAt,
                LastSeenAt = observedAt,
                IsCurrent = isOnline,
                IsAvailable = true,
                IsRemembered = false,
                IsMdns = false,
                CanConnect = canReconnectUsb,
                CanLaunch = isOnline,
                StatusRank = isOnline ? 0 : 15,
            };

            UpsertDeviceInventoryItem(items, previous, item, observedAt);
            ApplyProbeAttempt(item, attemptsByEndpoint);
        }

        foreach (var service in snapshot.MdnsServices)
        {
            var existing = FindInventoryItemByEndpoint(items.Values, service.Endpoint);
            if (existing is not null)
            {
                existing.IsMdns = true;
                existing.SourceLabel = AppendLabel(existing.SourceLabel, "ADB mDNS");
                existing.LastResult = $"Это же подключение дополнительно объявляется через {service.KindLabel}.";
                ApplyProbeAttempt(existing, attemptsByEndpoint);
                continue;
            }

            var item = new DeviceInventoryItem
            {
                InventoryId = $"mdns:{service.Name}|{service.Type}|{service.Endpoint}",
                Title = service.DisplayTitle,
                Subtitle = service.DisplaySubtitle,
                StatusLabel = service.IsConnectService ? "Можно подключить" : service.IsPairingService ? "Можно связать" : "mDNS",
                ConnectionLabel = service.KindLabel,
                SourceLabel = "ADB mDNS",
                Endpoint = service.Endpoint,
                Serial = string.Empty,
                StableIdentity = FirstNonEmpty(service.Name, service.Endpoint),
                LastResult = service.IsConnectService
                    ? "Телефон объявил Wi-Fi debug endpoint. Можно пробовать adb connect."
                    : "Телефон объявил pairing endpoint. Нужен код сопряжения.",
                FirstSeenAt = observedAt,
                LastSeenAt = observedAt,
                IsCurrent = false,
                IsAvailable = true,
                IsRemembered = false,
                IsMdns = true,
                CanConnect = service.IsConnectService,
                CanLaunch = false,
                StatusRank = service.IsConnectService ? 5 : 10,
            };

            UpsertDeviceInventoryItem(items, previous, item, observedAt);
            ApplyProbeAttempt(item, attemptsByEndpoint);
        }

        if (snapshot.LastDevice is { } lastDevice)
        {
            var endpoint = FirstNonEmpty(lastDevice.Endpoint, DeviceInfo.IsNetworkSerial(lastDevice.Serial) ? lastDevice.Serial : string.Empty);
            var serial = lastDevice.Serial ?? string.Empty;
            var existing = FindInventoryItemByEndpoint(items.Values, endpoint) ?? FindInventoryItemBySerial(items.Values, serial);
            if (existing is not null)
            {
                existing.IsRemembered = true;
                existing.SourceLabel = AppendLabel(existing.SourceLabel, "last-device");
                ApplyProbeAttempt(existing, attemptsByEndpoint);
            }
            else if (!string.IsNullOrWhiteSpace(endpoint) || !string.IsNullOrWhiteSpace(serial))
            {
                var updatedAt = ParseInventoryTimestamp(lastDevice.UpdatedAt) ?? observedAt;
                var item = new DeviceInventoryItem
                {
                    InventoryId = $"remembered:{FirstNonEmpty(endpoint, serial)}",
                    Title = "Последнее Wi-Fi устройство",
                    Subtitle = FirstNonEmpty(endpoint, serial),
                    StatusLabel = "Последнее известное",
                    ConnectionLabel = "Wi-Fi remembered",
                    SourceLabel = "last-device",
                    Endpoint = endpoint,
                    Serial = serial,
                    StableIdentity = FirstNonEmpty(serial, endpoint),
                    LastResult = "Mirly видел это устройство раньше и будет пробовать переподключение.",
                    FirstSeenAt = updatedAt,
                    LastSeenAt = updatedAt,
                    IsCurrent = false,
                    IsAvailable = false,
                    IsRemembered = true,
                    IsMdns = false,
                    CanConnect = DeviceInfo.IsNetworkSerial(endpoint),
                    CanLaunch = false,
                    StatusRank = 30,
                };

                UpsertDeviceInventoryItem(items, previous, item, observedAt);
                ApplyProbeAttempt(item, attemptsByEndpoint);
            }
        }

        foreach (var record in previous.Values)
        {
            if (string.IsNullOrWhiteSpace(record.InventoryId) || items.ContainsKey(record.InventoryId))
            {
                continue;
            }

            var historical = new DeviceInventoryItem
            {
                InventoryId = record.InventoryId,
                Title = string.IsNullOrWhiteSpace(record.Title) ? "Устройство из истории" : record.Title,
                Subtitle = FirstNonEmpty(
                    record.Endpoint ?? string.Empty,
                    record.Serial ?? string.Empty,
                    record.StableIdentity ?? string.Empty,
                    record.Subtitle ?? string.Empty,
                    "Раньше Mirly его видел, сейчас нет."),
                StatusLabel = "Не найдено сейчас",
                ConnectionLabel = record.ConnectionLabel ?? string.Empty,
                SourceLabel = AppendLabel(record.SourceLabel ?? string.Empty, "history"),
                Endpoint = record.Endpoint ?? string.Empty,
                Serial = record.Serial ?? string.Empty,
                StableIdentity = record.StableIdentity ?? string.Empty,
                LastResult = "Осталось в истории. Глубокий поиск попробует снова пройти mDNS и remembered endpoints.",
                FirstSeenAt = record.FirstSeenAt,
                LastSeenAt = record.LastSeenAt,
                LastAttemptAt = record.LastAttemptAt,
                IsCurrent = false,
                IsAvailable = false,
                IsRemembered = true,
                IsMdns = record.IsMdns,
                CanConnect = DeviceInfo.IsNetworkSerial(record.Endpoint ?? string.Empty),
                CanLaunch = false,
                StatusRank = 60,
            };

            items[historical.InventoryId] = historical;
            ApplyProbeAttempt(historical, attemptsByEndpoint);
        }

        foreach (var attempt in attemptsByEndpoint.Values)
        {
            if (items.Values.Any(item =>
                attempt.Endpoint.Equals(item.Endpoint, StringComparison.OrdinalIgnoreCase) ||
                attempt.Endpoint.Equals(item.Serial, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            items[$"probe:{attempt.Endpoint}"] = new DeviceInventoryItem
            {
                InventoryId = $"probe:{attempt.Endpoint}",
                Title = "Проверенный endpoint",
                Subtitle = attempt.Endpoint,
                StatusLabel = attempt.Succeeded ? "Подключено" : "Проверено",
                ConnectionLabel = "Smart probe",
                SourceLabel = attempt.Source,
                Endpoint = attempt.Endpoint,
                Serial = attempt.Serial,
                StableIdentity = FirstNonEmpty(attempt.Serial, attempt.Endpoint),
                LastResult = attempt.Message,
                FirstSeenAt = attempt.AttemptedAt,
                LastSeenAt = attempt.Succeeded ? attempt.AttemptedAt : null,
                LastAttemptAt = attempt.AttemptedAt,
                IsCurrent = attempt.Succeeded,
                IsAvailable = attempt.Succeeded,
                IsRemembered = true,
                IsMdns = attempt.Source.Contains("mDNS", StringComparison.OrdinalIgnoreCase),
                CanConnect = !attempt.Succeeded,
                CanLaunch = attempt.Succeeded,
                StatusRank = attempt.Succeeded ? 3 : 70,
            };
        }

        return items.Values
            .OrderBy(static item => item.StatusRank)
            .ThenByDescending(static item => item.LastSeenAt ?? DateTimeOffset.MinValue)
            .ThenBy(static item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void ApplyProbeAttempt(
        DeviceInventoryItem item,
        IReadOnlyDictionary<string, SmartProbeAttempt> attemptsByEndpoint)
    {
        var attempt = FirstNonEmpty(item.Endpoint, item.Serial) is { Length: > 0 } key &&
            attemptsByEndpoint.TryGetValue(key, out var exactAttempt)
                ? exactAttempt
                : attemptsByEndpoint.Values.FirstOrDefault(candidate =>
                    candidate.Endpoint.Equals(item.Endpoint, StringComparison.OrdinalIgnoreCase) ||
                    candidate.Endpoint.Equals(item.Serial, StringComparison.OrdinalIgnoreCase));

        if (attempt is null)
        {
            return;
        }

        item.LastAttemptAt = attempt.AttemptedAt;
        item.LastResult = attempt.Message;
        item.SourceLabel = AppendLabel(item.SourceLabel, attempt.Source);
        if (attempt.Succeeded)
        {
            item.StatusLabel = "Подключено";
            item.IsAvailable = true;
            item.IsCurrent = true;
            item.CanLaunch = true;
            item.CanConnect = false;
            item.StatusRank = Math.Min(item.StatusRank, 2);
            if (string.IsNullOrWhiteSpace(item.Serial))
            {
                item.Serial = attempt.Serial;
            }
        }
    }

    private static void UpsertDeviceInventoryItem(
        IDictionary<string, DeviceInventoryItem> items,
        IReadOnlyDictionary<string, DeviceInventoryRecord> previous,
        DeviceInventoryItem item,
        DateTimeOffset observedAt)
    {
        if (previous.TryGetValue(item.InventoryId, out var record))
        {
            item.FirstSeenAt = record.FirstSeenAt ?? item.FirstSeenAt ?? observedAt;
            item.LastAttemptAt = record.LastAttemptAt;
        }

        item.LastSeenAt ??= observedAt;
        items[item.InventoryId] = item;
    }

    private static DeviceInventoryItem? FindInventoryItemByEndpoint(
        IEnumerable<DeviceInventoryItem> items,
        string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return null;
        }

        return items.FirstOrDefault(item =>
            endpoint.Equals(item.Endpoint, StringComparison.OrdinalIgnoreCase) ||
            endpoint.Equals(item.Serial, StringComparison.OrdinalIgnoreCase));
    }

    private static DeviceInventoryItem? FindInventoryItemBySerial(
        IEnumerable<DeviceInventoryItem> items,
        string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return null;
        }

        return items.FirstOrDefault(item =>
            serial.Equals(item.Serial, StringComparison.OrdinalIgnoreCase) ||
            serial.Equals(item.StableIdentity, StringComparison.OrdinalIgnoreCase));
    }

    private static string GetDeviceStatusLabel(string status) => status.ToLowerInvariant() switch
    {
        "device" => "Подключено",
        "offline" => "Offline",
        "unauthorized" => "Нет разрешения",
        "no permissions" => "Нет прав",
        _ => string.IsNullOrWhiteSpace(status) ? "Неизвестно" : status,
    };

    private static string AppendLabel(string current, string addition)
    {
        if (string.IsNullOrWhiteSpace(addition))
        {
            return current;
        }

        if (string.IsNullOrWhiteSpace(current))
        {
            return addition;
        }

        return current.Contains(addition, StringComparison.OrdinalIgnoreCase)
            ? current
            : $"{current} + {addition}";
    }

    private async Task<IReadOnlyList<DeviceInventoryRecord>> ReadDeviceInventoryStateAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_context.DeviceInventoryStatePath))
        {
            return Array.Empty<DeviceInventoryRecord>();
        }

        try
        {
            await using var stream = new FileStream(
                _context.DeviceInventoryStatePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var payload = await JsonSerializer.DeserializeAsync<DeviceInventoryStateJson>(
                stream,
                JsonOptions,
                cancellationToken);
            return payload?.Devices is { } devices
                ? devices
                : Array.Empty<DeviceInventoryRecord>();
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Device inventory",
                "Не удалось прочитать историю устройств.",
                ex,
                details: _context.DeviceInventoryStatePath);
            return Array.Empty<DeviceInventoryRecord>();
        }
    }

    private async Task SaveDeviceInventoryStateAsync(
        IReadOnlyList<DeviceInventoryItem> items,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = new DeviceInventoryStateJson
            {
                Devices = items
                    .Select(static item => new DeviceInventoryRecord
                    {
                        InventoryId = item.InventoryId,
                        Title = item.Title,
                        Subtitle = item.Subtitle,
                        StatusLabel = item.StatusLabel,
                        ConnectionLabel = item.ConnectionLabel,
                        SourceLabel = item.SourceLabel,
                        Endpoint = item.Endpoint,
                        Serial = item.Serial,
                        StableIdentity = item.StableIdentity,
                        LastResult = item.LastResult,
                        FirstSeenAt = item.FirstSeenAt,
                        LastSeenAt = item.LastSeenAt,
                        LastAttemptAt = item.LastAttemptAt,
                        IsMdns = item.IsMdns,
                    })
                    .Take(100)
                    .ToList(),
            };

            await AtomicFileWriter.WriteJsonAtomicallyAsync(
                _context.DeviceInventoryStatePath,
                payload,
                JsonOptions,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Device inventory",
                "Не удалось сохранить историю устройств.",
                ex,
                details: _context.DeviceInventoryStatePath);
        }
    }

    private async Task RememberInventoryEndpointAsync(
        string endpoint,
        string serial,
        string title,
        string statusLabel,
        string connectionLabel,
        string sourceLabel,
        string result,
        bool isMdns,
        bool isSeen,
        CancellationToken cancellationToken)
    {
        endpoint = NormalizeAdbEndpoint(endpoint);
        serial = serial.Trim();
        if (string.IsNullOrWhiteSpace(endpoint) && string.IsNullOrWhiteSpace(serial))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var records = (await ReadDeviceInventoryStateAsync(cancellationToken)).ToList();
        var key = FirstNonEmpty(endpoint, serial);
        var record = records.FirstOrDefault(item =>
            (!string.IsNullOrWhiteSpace(endpoint) && endpoint.Equals(item.Endpoint, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(serial) && serial.Equals(item.Serial, StringComparison.OrdinalIgnoreCase)));

        if (record is null)
        {
            record = new DeviceInventoryRecord
            {
                InventoryId = $"remembered:{key}",
                FirstSeenAt = now,
            };
            records.Add(record);
        }

        record.Title = title;
        record.Subtitle = FirstNonEmpty(endpoint, serial);
        record.StatusLabel = statusLabel;
        record.ConnectionLabel = connectionLabel;
        record.SourceLabel = AppendLabel(record.SourceLabel ?? string.Empty, sourceLabel);
        record.Endpoint = endpoint;
        record.Serial = serial;
        record.StableIdentity = FirstNonEmpty(serial, endpoint);
        record.LastResult = result;
        record.FirstSeenAt ??= now;
        if (isSeen)
        {
            record.LastSeenAt = now;
        }

        record.LastAttemptAt = now;
        record.IsMdns = record.IsMdns || isMdns;

        await SaveDeviceInventoryRecordsAsync(records, cancellationToken);
    }

    private async Task SaveDeviceInventoryRecordsAsync(
        IReadOnlyList<DeviceInventoryRecord> records,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = new DeviceInventoryStateJson
            {
                Devices = records
                    .Where(static record => !string.IsNullOrWhiteSpace(record.InventoryId))
                    .OrderByDescending(static record => record.LastSeenAt ?? record.LastAttemptAt ?? DateTimeOffset.MinValue)
                    .Take(100)
                    .ToList(),
            };

            await AtomicFileWriter.WriteJsonAtomicallyAsync(
                _context.DeviceInventoryStatePath,
                payload,
                JsonOptions,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Device inventory",
                "Не удалось сохранить наблюдение устройства.",
                ex,
                details: _context.DeviceInventoryStatePath);
        }
    }

    private static DateTimeOffset? ParseInventoryTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var offset))
        {
            return offset;
        }

        return DateTime.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var dateTime)
            ? new DateTimeOffset(dateTime)
            : null;
    }

    private async Task SaveLastDeviceAsync(string endpoint, string? serial, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return;
        }

        var payload = new LastDeviceJson
        {
            Endpoint = endpoint.Trim(),
            Serial = string.IsNullOrWhiteSpace(serial) ? null : serial.Trim(),
            UpdatedAt = DateTime.Now.ToString("s"),
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await AtomicFileWriter.WriteAllTextAtomicallyAsync(
            _context.LastDeviceStatePath,
            json,
            new UTF8Encoding(true),
            cancellationToken);
    }

    private static List<DeviceInfo> ParseDevices(string output)
    {
        var devices = new List<DeviceInfo>();

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith("List of devices attached", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = DevicesLineRegex.Match(rawLine);
            if (!match.Success)
            {
                continue;
            }

            var details = ParseDetails(match.Groups["details"].Value);
            var serial = match.Groups["serial"].Value;
            var isNetworkSerial = DeviceInfo.IsNetworkSerial(serial);
            devices.Add(new DeviceInfo
            {
                Serial = serial,
                Status = match.Groups["status"].Value,
                Product = details.TryGetValue("product", out var product) ? product : string.Empty,
                Model = details.TryGetValue("model", out var model) ? model : string.Empty,
                DeviceName = details.TryGetValue("device", out var deviceName) ? deviceName : string.Empty,
                TransportId = details.TryGetValue("transport_id", out var transportId) ? transportId : string.Empty,
                UsbSerial = isNetworkSerial ? string.Empty : serial,
                NetworkSerial = isNetworkSerial ? serial : string.Empty,
            });
        }

        return devices;
    }

    private static List<MdnsServiceInfo> ParseMdnsServices(string output)
    {
        var services = new List<MdnsServiceInfo>();

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith("List of discovered mdns services", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = MdnsLineRegex.Match(rawLine);
            if (match.Success)
            {
                services.Add(new MdnsServiceInfo
                {
                    Name = match.Groups["name"].Value.TrimEnd('.'),
                    Type = match.Groups["type"].Value.TrimEnd('.'),
                    Host = NormalizeMdnsHost(match.Groups["host"].Value),
                    Port = int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture),
                });
                continue;
            }

            var parts = rawLine.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var typeIndex = Array.FindIndex(parts, static part =>
                part.TrimEnd('.').Equals("_adb._tcp", StringComparison.OrdinalIgnoreCase) ||
                part.TrimEnd('.').Equals("_adb-tls-pairing._tcp", StringComparison.OrdinalIgnoreCase) ||
                part.TrimEnd('.').Equals("_adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase));

            if (typeIndex <= 0 || typeIndex >= parts.Length - 1)
            {
                continue;
            }

            var endpoint = parts[^1];
            if (!TrySplitEndpoint(endpoint, out var host, out var port))
            {
                continue;
            }

            services.Add(new MdnsServiceInfo
            {
                Name = parts[typeIndex - 1].TrimEnd('.'),
                Type = parts[typeIndex].TrimEnd('.'),
                Host = host,
                Port = port,
            });
        }

        return services;
    }

    private static bool TrySplitEndpoint(string endpoint, out string host, out int port)
    {
        host = string.Empty;
        port = 0;

        var separatorIndex = endpoint.LastIndexOf(':');
        if (separatorIndex <= 0 || separatorIndex >= endpoint.Length - 1)
        {
            return false;
        }

        if (!int.TryParse(endpoint[(separatorIndex + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
        {
            return false;
        }

        host = NormalizeMdnsHost(endpoint[..separatorIndex]);
        return !string.IsNullOrWhiteSpace(host);
    }

    private static string NormalizeMdnsHost(string host) =>
        host.Trim().Trim('[', ']').TrimEnd('.');

    private static Dictionary<string, string> ParseDetails(string details)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in details.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separatorIndex = chunk.IndexOf(':');
            if (separatorIndex <= 0)
            {
                continue;
            }

            result[chunk[..separatorIndex]] = chunk[(separatorIndex + 1)..];
        }

        return result;
    }

    private static Dictionary<string, string> ParseGetPropOutput(string output)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(rawLine, @"^\[(?<key>[^\]]+)\]:\s+\[(?<value>[^\]]*)\]$");
            if (!match.Success)
            {
                continue;
            }

            values[match.Groups["key"].Value] = match.Groups["value"].Value;
        }

        return values;
    }

    private static (int Width, int Height) ParseWmSizeOutput(string output)
    {
        (int Width, int Height) fallback = default;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(rawLine, @"(?<width>\d+)\s*x\s*(?<height>\d+)", RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            var width = int.Parse(match.Groups["width"].Value, CultureInfo.InvariantCulture);
            var height = int.Parse(match.Groups["height"].Value, CultureInfo.InvariantCulture);
            if (width <= 0 || height <= 0)
            {
                continue;
            }

            if (rawLine.Contains("Override", StringComparison.OrdinalIgnoreCase))
            {
                return (width, height);
            }

            fallback = (width, height);
        }

        return fallback;
    }

    private static int ParseWmDensityOutput(string output)
    {
        var fallback = 0;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(rawLine, @"(?<density>\d+)", RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            var density = int.Parse(match.Groups["density"].Value, CultureInfo.InvariantCulture);
            if (density <= 0)
            {
                continue;
            }

            if (rawLine.Contains("Override", StringComparison.OrdinalIgnoreCase))
            {
                return density;
            }

            fallback = density;
        }

        return fallback;
    }

    private static (double Xdpi, double Ydpi) ParseDisplayDpiOutput(string output)
    {
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(
                rawLine,
                @"(?<xdpi>\d+(?:\.\d+)?)\s*x\s*(?<ydpi>\d+(?:\.\d+)?)\s*dpi",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                continue;
            }

            return (
                double.Parse(match.Groups["xdpi"].Value, CultureInfo.InvariantCulture),
                double.Parse(match.Groups["ydpi"].Value, CultureInfo.InvariantCulture));
        }

        return default;
    }

    private static string GetProperty(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;

    private static (int Width, int Height) GetRecommendedLaunchWindowSize(DeviceDisplayInfo displayInfo)
    {
        if (!displayInfo.IsValid)
        {
            return (420, 900);
        }

        const int targetLongEdge = 900;
        const int minimumShortEdge = 260;
        var ratio = displayInfo.AspectRatio;
        if (ratio <= 0)
        {
            return (420, 900);
        }

        if (ratio <= 1)
        {
            var height = targetLongEdge;
            var width = Math.Max(minimumShortEdge, (int)Math.Round(height * ratio));
            return (width, height);
        }

        var widthLandscape = targetLongEdge;
        var heightLandscape = Math.Max(minimumShortEdge, (int)Math.Round(widthLandscape / ratio));
        return (widthLandscape, heightLandscape);
    }

    private static string GetSettingValue(IReadOnlyDictionary<string, string> settings, string name)
    {
        if (!settings.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value.Trim();
    }

    private static bool GetSettingBool(
        IReadOnlyDictionary<string, string> settings,
        string name,
        bool defaultValue = false)
    {
        var value = GetSettingValue(settings, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return value.ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => defaultValue,
        };
    }

    private static void AddMappedArgument(
        ICollection<string> arguments,
        IReadOnlyDictionary<string, string> settings,
        string name,
        string flag,
        bool skipZero = false)
    {
        var value = GetSettingValue(settings, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (skipZero && value == "0")
        {
            return;
        }

        arguments.Add($"{flag}={value}");
    }

    private static void AddSwitchArgument(
        ICollection<string> arguments,
        IReadOnlyDictionary<string, string> settings,
        string name,
        string flag)
    {
        if (GetSettingBool(settings, name))
        {
            arguments.Add(flag);
        }
    }

    private static string CombineCommandOutput(string stdOut, string stdErr) =>
        string.Join(Environment.NewLine, new[] { stdOut, stdErr }.Where(static value => !string.IsNullOrWhiteSpace(value))).Trim();

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    private static string BuildSafeFileName(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(Path.GetInvalidFileNameChars().Contains(character) ? '-' : character);
        }

        return builder.ToString().Trim('-', ' ');
    }

    private bool TryGetValidatedSessionProcess(LegacySessionProcessState session, out Process process)
    {
        process = null!;

        try
        {
            process = Process.GetProcessById(session.ProcessId);
            process.Refresh();
            if (process.HasExited)
            {
                process.Dispose();
                return false;
            }

            string? processPath = null;
            try
            {
                processPath = process.MainModule?.FileName;
            }
            catch
            {
                // Accessing MainModule can fail transiently; treat it as an invalid tracked session.
            }

            if (!string.Equals(processPath, _context.ScrcpyPath, StringComparison.OrdinalIgnoreCase))
            {
                process.Dispose();
                return false;
            }

            if (session.StartedAt != default)
            {
                var actualStartTime = GetProcessStartTime(process);
                if (Math.Abs((actualStartTime - session.StartedAt).TotalSeconds) > 5)
                {
                    process.Dispose();
                    return false;
                }
            }

            return true;
        }
        catch
        {
            try
            {
                process?.Dispose();
            }
            catch
            {
            }

            return false;
        }
    }

    private bool TryCaptureEmbeddedSessionHostState(int processId, IntPtr windowHandle)
    {
        var originalParent = GetParent(windowHandle);
        var originalStyle = GetWindowStyle(windowHandle);
        if (!GetWindowRect(windowHandle, out var originalBounds))
        {
            return false;
        }

        _embeddedSessionHost = new EmbeddedSessionHostState(
            processId,
            windowHandle.ToInt64(),
            originalParent,
            originalStyle,
            originalBounds);

        return true;
    }

    private bool TryRestoreEmbeddedSessionHost(EmbeddedSessionHostState hostState, bool activateWindow)
    {
        try
        {
            using var process = Process.GetProcessById(hostState.ProcessId);
            process.Refresh();
            if (process.HasExited)
            {
                return false;
            }

            var windowHandle = ResolveWindowHandle(process, hostState.WindowHandle);
            if (windowHandle == IntPtr.Zero)
            {
                return false;
            }

            SetParent(windowHandle, hostState.OriginalParent);
            SetWindowStyle(windowHandle, hostState.OriginalStyle);
            ShowWindow(windowHandle, ShowWindowCommand);

            var width = Math.Max(320, hostState.Bounds.Right - hostState.Bounds.Left);
            var height = Math.Max(240, hostState.Bounds.Bottom - hostState.Bounds.Top);

            SetWindowPos(
                windowHandle,
                IntPtr.Zero,
                hostState.Bounds.Left,
                hostState.Bounds.Top,
                width,
                height,
                SwpNoZOrder | SwpShowWindow);

            if (activateWindow)
            {
                TryActivateWindow(windowHandle);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ClearEmbeddedSessionHostState() => _embeddedSessionHost = null;

    private static long GetWindowStyle(IntPtr windowHandle)
    {
        if (IntPtr.Size == 8)
        {
            return GetWindowLongPtr64(windowHandle, GwlStyle).ToInt64();
        }

        return GetWindowLong32(windowHandle, GwlStyle);
    }

    private static void SetWindowStyle(IntPtr windowHandle, long style)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(windowHandle, GwlStyle, new IntPtr(style));
            return;
        }

        SetWindowLong32(windowHandle, GwlStyle, unchecked((int)style));
    }

    private static DateTimeOffset GetProcessStartTime(Process process)
    {
        try
        {
            return process.StartTime.ToUniversalTime();
        }
        catch
        {
            return DateTimeOffset.UtcNow;
        }
    }

    private static bool TrySendScrcpyDisplayShortcut(IntPtr windowHandle, bool blank)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        var messagesSent = true;
        messagesSent &= PostMessage(windowHandle, WmSysKeyDown, new IntPtr(VkMenu), IntPtr.Zero);
        if (!blank)
        {
            messagesSent &= PostMessage(windowHandle, WmKeyDown, new IntPtr(VkShift), IntPtr.Zero);
        }

        messagesSent &= PostMessage(windowHandle, WmSysKeyDown, new IntPtr(VkO), IntPtr.Zero);
        messagesSent &= PostMessage(windowHandle, WmSysKeyUp, new IntPtr(VkO), IntPtr.Zero);

        if (!blank)
        {
            messagesSent &= PostMessage(windowHandle, WmKeyUp, new IntPtr(VkShift), IntPtr.Zero);
        }

        messagesSent &= PostMessage(windowHandle, WmSysKeyUp, new IntPtr(VkMenu), IntPtr.Zero);
        return messagesSent;
    }

    private static bool TryEnableDarkTitleBar(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        var enabled = 1;
        var hr = DwmSetWindowAttribute(windowHandle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
        if (hr == 0)
        {
            return true;
        }

        hr = DwmSetWindowAttribute(windowHandle, DwmwaUseImmersiveDarkModeLegacy, ref enabled, sizeof(int));
        return hr == 0;
    }

    private static IntPtr ResolveWindowHandle(Process process, long fallbackWindowHandle = 0)
    {
        var mainWindowHandle = process.MainWindowHandle;
        if (mainWindowHandle != IntPtr.Zero)
        {
            return mainWindowHandle;
        }

        var enumeratedHandle = FindVisibleTopLevelWindow(process.Id);
        if (enumeratedHandle != IntPtr.Zero)
        {
            return enumeratedHandle;
        }

        return fallbackWindowHandle != 0 ? new IntPtr(fallbackWindowHandle) : IntPtr.Zero;
    }

    private static IntPtr FindVisibleTopLevelWindow(int processId)
    {
        var foundWindowHandle = IntPtr.Zero;

        EnumWindows(
            (windowHandle, _) =>
            {
                if (!IsWindowVisible(windowHandle))
                {
                    return true;
                }

                GetWindowThreadProcessId(windowHandle, out var windowProcessId);
                if (windowProcessId != (uint)processId)
                {
                    return true;
                }

                foundWindowHandle = windowHandle;
                return false;
            },
            IntPtr.Zero);

        return foundWindowHandle;
    }

    private static bool TryActivateWindow(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            return false;
        }

        if (IsIconic(windowHandle))
        {
            ShowWindow(windowHandle, RestoreWindowCommand);
        }

        return SetForegroundWindow(windowHandle);
    }

    private static int? SafeGetExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : null;
        }
        catch
        {
            return null;
        }
    }

    private static int? TryTerminateProcess(Process process)
    {
        try
        {
            process.Refresh();
            if (!process.HasExited)
            {
                if (!process.CloseMainWindow())
                {
                    process.Kill(entireProcessTree: false);
                }

                if (!process.WaitForExit(2000) && !process.HasExited)
                {
                    process.Kill(entireProcessTree: false);
                    process.WaitForExit(2000);
                }
            }

            return SafeGetExitCode(process);
        }
        catch
        {
            return null;
        }
    }

    private void TryDeleteActiveSessionState()
    {
        try
        {
            if (File.Exists(_context.ActiveSessionStatePath))
            {
                File.Delete(_context.ActiveSessionStatePath);
            }
        }
        catch
        {
            // Stale runtime state should not make the app noisy.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup should not surface a second error.
        }
    }

    private bool TryGetCachedStatusSnapshot(out StatusSnapshot snapshot)
    {
        if (_cachedStatusSnapshot is not null &&
            DateTimeOffset.UtcNow - _cachedStatusSnapshot.CachedAtUtc < StatusSnapshotCooldown)
        {
            snapshot = _cachedStatusSnapshot.Snapshot;
            return true;
        }

        snapshot = null!;
        return false;
    }

    private void CacheStatusSnapshot(StatusSnapshot snapshot)
    {
        _cachedStatusSnapshot = new CachedStatusSnapshot(snapshot, DateTimeOffset.UtcNow);
    }

    private void InvalidateStatusSnapshot()
    {
        _cachedStatusSnapshot = null;
    }

    private async Task<LastDeviceInfo?> ReadLastDeviceAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_context.LastDeviceStatePath))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                _context.LastDeviceStatePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var payload = await JsonSerializer.DeserializeAsync<LastDeviceJson>(stream, JsonOptions, cancellationToken);
            if (payload is null || string.IsNullOrWhiteSpace(payload.Endpoint))
            {
                return null;
            }

            return new LastDeviceInfo
            {
                Endpoint = payload.Endpoint ?? string.Empty,
                Serial = payload.Serial ?? string.Empty,
                UpdatedAt = payload.UpdatedAt ?? string.Empty,
            };
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "Last device state",
                "Не удалось прочитать файл последнего Wi-Fi устройства.",
                ex,
                details: _context.LastDeviceStatePath);
            return null;
        }
    }

    private async Task StopPrivateAdbServerAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_context.AdbPath))
        {
            return;
        }

        await _processRunner.RunAsync(
            _context.AdbPath,
            BuildAdbArguments(["kill-server"]),
            _context.RootPath,
            _adbEnvironment,
            cancellationToken);

        await Task.Delay(250, cancellationToken);
        TerminateRuntimeProcesses("adb");
    }

    private Process? FindRunningRuntimeScrcpyProcess()
    {
        return EnumerateRuntimeProcesses("scrcpy").FirstOrDefault();
    }

    private bool TryTerminateDetachedProcess(Process process)
    {
        try
        {
            process.Refresh();
            if (process.HasExited)
            {
                TryDeleteActiveSessionState();
                return true;
            }

            if (!process.CloseMainWindow())
            {
                process.Kill(entireProcessTree: false);
            }

            if (!process.WaitForExit(2000) && !process.HasExited)
            {
                process.Kill(entireProcessTree: false);
                process.WaitForExit(2000);
            }

            TryDeleteActiveSessionState();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            process.Dispose();
        }
    }

    private IReadOnlyList<Process> EnumerateRuntimeProcesses(string processName)
    {
        var matches = new List<Process>();
        foreach (var process in Process.GetProcessesByName(processName))
        {
            try
            {
                var path = process.MainModule?.FileName;
                var targetPath = processName.Equals("adb", StringComparison.OrdinalIgnoreCase)
                    ? _context.AdbPath
                    : _context.ScrcpyPath;

                if (string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(process);
                    continue;
                }
            }
            catch
            {
            }

            process.Dispose();
        }

        return matches;
    }

    private void TerminateRuntimeProcesses(string processName)
    {
        foreach (var process in EnumerateRuntimeProcesses(processName))
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: false);
                    process.WaitForExit(2000);
                }
            }
            catch
            {
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private sealed class LastDeviceJson
    {
        [JsonPropertyName("endpoint")]
        public string? Endpoint { get; set; }

        [JsonPropertyName("serial")]
        public string? Serial { get; set; }

        [JsonPropertyName("updated_at")]
        public string? UpdatedAt { get; set; }
    }

    private sealed class DeviceInventoryStateJson
    {
        [JsonPropertyName("devices")]
        public List<DeviceInventoryRecord> Devices { get; set; } = [];
    }

    private sealed class DeviceInventoryRecord
    {
        [JsonPropertyName("inventory_id")]
        public string? InventoryId { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("subtitle")]
        public string? Subtitle { get; set; }

        [JsonPropertyName("status_label")]
        public string? StatusLabel { get; set; }

        [JsonPropertyName("connection_label")]
        public string? ConnectionLabel { get; set; }

        [JsonPropertyName("source_label")]
        public string? SourceLabel { get; set; }

        [JsonPropertyName("endpoint")]
        public string? Endpoint { get; set; }

        [JsonPropertyName("serial")]
        public string? Serial { get; set; }

        [JsonPropertyName("stable_identity")]
        public string? StableIdentity { get; set; }

        [JsonPropertyName("last_result")]
        public string? LastResult { get; set; }

        [JsonPropertyName("first_seen_at")]
        public DateTimeOffset? FirstSeenAt { get; set; }

        [JsonPropertyName("last_seen_at")]
        public DateTimeOffset? LastSeenAt { get; set; }

        [JsonPropertyName("last_attempt_at")]
        public DateTimeOffset? LastAttemptAt { get; set; }

        [JsonPropertyName("is_mdns")]
        public bool IsMdns { get; set; }
    }

    private sealed record DeviceProperties(string Manufacturer, string MarketName, string Model, string HardwareSerial)
    {
        public static DeviceProperties Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty);
    }

    private sealed record CachedDeviceProperties(DeviceProperties Properties, DateTimeOffset CachedAtUtc);

    private sealed record CachedDeviceDisplayInfo(DeviceDisplayInfo Info, DateTimeOffset CachedAtUtc);

    private sealed record CachedStatusSnapshot(StatusSnapshot Snapshot, DateTimeOffset CachedAtUtc);

    private sealed record SmartProbeCandidate(string Endpoint, string Source, int Rank);

    private sealed record SmartProbeAttempt(
        string Endpoint,
        bool Succeeded,
        string Source,
        string Message,
        DateTimeOffset AttemptedAt,
        string Serial,
        int Rank,
        int? ExitCode,
        string ConsoleText);

    private sealed record EmbeddedSessionHostState(
        int ProcessId,
        long WindowHandle,
        IntPtr OriginalParent,
        long OriginalStyle,
        Rect Bounds);

    private sealed record ActiveSessionTrackingResult(bool WindowDetected, bool ProcessStillRunning, int ProcessId, int? ExitCode, long WindowHandle, bool TerminatedByMirrly)
    {
        public static ActiveSessionTrackingResult WindowReady(int processId, long windowHandle) =>
            new(true, true, processId, null, windowHandle, false);

        public static ActiveSessionTrackingResult ProcessRunningWithoutWindow(int processId) =>
            new(false, true, processId, null, 0, false);

        public static ActiveSessionTrackingResult ProcessExited(int processId, int? exitCode, bool terminatedByMirrly = false) =>
            new(false, false, processId, exitCode, 0, terminatedByMirrly);

        public static ActiveSessionTrackingResult Unknown(int processId) =>
            new(false, false, processId, null, 0, false);
    }

    private const string DefaultMirrlySettingsTemplate = """
; Mirrly product settings
; This is the product-owned config. scrcpy-settings.ini is kept as a legacy compatibility layer.
; Section order: [global] -> [profile.standard]/[profile.max-quality]/[profile.low-latency].

[global]
backend.prefer_native = true
preview.detached.stretch = false
preview.fullscreen_on_start = false
video.enabled = true
video.codec = h264
video.codec_options =
; Developer-only Mirrly experiment. Leave empty for all normal profiles.
; Allowed values: vbr, cbr. These are not product defaults.
mirrly.video.bitrate_mode_experiment =
video.bit_rate = 8M
video.max_fps = 120
video.max_size = 0
video.buffer_ms = 0
audio.enabled = true
audio.codec = opus
audio.source =
audio.duplicate_on_device = false
audio.required = false
audio.codec_options =
; Developer-only Mirrly experiment for FLAC only. Leave empty for normal use.
; Allowed values: 0..8. These are not product defaults.
mirrly.audio.flac_compression_experiment =
audio.bit_rate = 128K
audio.input_buffer_ms = 50
audio.output_buffer_ms = 45
audio.output_device =
audio.volume_percent = 100
audio.muted = false
input.keyboard_mode = uhid
input.mouse_mode =
input.prefer_text = false
input.show_ime_with_hard_keyboard = true
input.display_ime_policy =
clipboard.disable_autosync = false
window.always_on_top = false
window.borderless = false
window.title =
window.shortcut_mod =
hotkeys.enabled = true
hotkeys.toggle_window = Ctrl+Alt+M
hotkeys.toggle_stream = Ctrl+Alt+S
hotkeys.screenshot = Ctrl+Alt+P
hotkeys.toggle_phone_screen = Ctrl+Alt+O
hotkeys.detached_fullscreen = F11
hotkeys.detached_always_on_top = Ctrl+Alt+T
window.width = 0
window.height = 0
device.stay_awake = false
device.turn_screen_off_on_start = false
device.show_touches = false
device.screen_off_timeout =
system.disable_screensaver = false
tray.icon_style = color
updates.auto_check = true
updates.skipped_version =
updates.skipped_version_utc =
diagnostics.print_fps = false
recording.path =
recording.format =
transport.force_adb_forward = false
transport.port_range =
transport.use_usb_by_default = false
transport.ignore_device_filters = false
transport.reconnect_last_device = true
transport.prefer_connected_device = true
legacy.pause_on_exit = if-error

[profile.standard]
video.bit_rate = 10M
video.max_fps = 90
audio.input_buffer_ms = 45
audio.output_buffer_ms = 45

[profile.max-quality]
video.codec = h264
video.bit_rate = 20M
video.max_fps = 120
audio.bit_rate = 192K
audio.output_buffer_ms = 50

[profile.low-latency]
transport.use_usb_by_default = true
transport.force_adb_forward = true
transport.port_range = 27184:27199
video.max_fps = 120
video.codec = h264
video.bit_rate = 6M
audio.bit_rate = 96K
audio.input_buffer_ms = 30
audio.output_buffer_ms = 20
""";

    private const string DefaultSettingsTemplate = """
; Mirrly legacy scrcpy compatibility settings
; Prefer editing mirrly-settings.ini. This file stays as a translator/fallback for old profiles.
[global]
pause_on_exit = if-error
always_on_top = false
fullscreen_on_start = false
stay_awake = false
turn_screen_off_start = false
show_touches = false
window_borderless = false
print_fps = false
disable_screensaver = false
no_clipboard_autosync = false
detached_preview_stretch = false
prefer_text = false
keyboard_mode = uhid
mouse_mode =
show_ime_with_hard_keyboard = true
display_ime_policy =
enable_video = true
video_codec = h264
video_codec_options =
video_bit_rate = 8M
max_fps = 120
max_size = 0
video_buffer = 0
enable_audio = true
audio_codec = opus
audio_source =
audio_dup = false
require_audio = false
audio_codec_options =
audio_bit_rate = 128K
audio_buffer = 50
audio_output_buffer = 20
audio_output_device =
audio_volume_percent = 100
audio_muted = false
window_width = 0
window_height = 0
window_title =
shortcut_mod =
screen_off_timeout =
record_path =
record_format =
force_adb_forward = false
port_range =
use_usb_by_default = false
ignore_device_filters = false
reconnect_last_device = true
prefer_connected_device = true

[standard]
video_bit_rate = 10M
max_fps = 90
audio_buffer = 45
audio_output_buffer = 45

[max-quality]
video_codec = h264
video_bit_rate = 20M
max_fps = 120
audio_bit_rate = 192K
audio_output_buffer = 50

[low-latency]
use_usb_by_default = true
force_adb_forward = true
port_range = 27184:27199
max_fps = 120
video_codec = h264
video_bit_rate = 6M
audio_bit_rate = 96K
audio_buffer = 30
audio_output_buffer = 20
""";
}
