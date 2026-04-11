using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PhoneDeck.Models;

namespace PhoneDeck.Services;

public sealed class ScrcpyWorkspaceService
{
    private static readonly TimeSpan AdbServerWarmupInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AutoReconnectCooldown = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ExternalAdbSyncCooldown = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ManualDisconnectSuppressDuration = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LaunchProbeDuration = TimeSpan.FromSeconds(2);

    private static readonly Regex DevicesLineRegex = new(
        @"^(?<serial>\S+)\s+(?<status>\S+)(?<details>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MdnsLineRegex = new(
        @"^(?<name>\S+)\s+(?<type>_adb(?:-tls-(?:pairing|connect))?\._tcp)\s+(?<host>\S+):(?<port>\d+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlyDictionary<string, string> EmptySection =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly WorkspaceContext _context;
    private readonly ProcessRunner _processRunner;
    private readonly ErrorLogService? _errorLog;
    private readonly SemaphoreSlim _adbServerLock = new(1, 1);
    private readonly SemaphoreSlim _autoReconnectLock = new(1, 1);
    private readonly SemaphoreSlim _externalAdbSyncLock = new(1, 1);
    private readonly Dictionary<string, DeviceProperties> _devicePropertiesCache = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastAdbServerWarmupUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAutoReconnectAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastExternalAdbSyncAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _suppressAutoReconnectUntilUtc = DateTimeOffset.MinValue;

    public ScrcpyWorkspaceService(
        WorkspaceContext context,
        ProcessRunner processRunner,
        ErrorLogService? errorLog = null)
    {
        _context = context;
        _processRunner = processRunner;
        _errorLog = errorLog;
    }

    public WorkspaceContext Context => _context;

    public async Task<StatusSnapshot> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSettingsFileExistsAsync(cancellationToken);
        await EnsureAdbServerReadyAsync(cancellationToken);

        var devicesTask = GetDevicesAsync(cancellationToken);
        var mdnsTask = GetMdnsServicesAsync(cancellationToken);

        await Task.WhenAll(devicesTask, mdnsTask);

        var devices = CollapseDuplicateDevices(devicesTask.Result, mdnsTask.Result);
        var mdnsServices = mdnsTask.Result;
        var lastDevice = await ReadLastDeviceAsync(cancellationToken);

        var settings = await ReadIniAsync(cancellationToken);
        if (await TryAutoReconnectAsync(devices, mdnsServices, lastDevice, settings, cancellationToken))
        {
            devicesTask = GetDevicesAsync(cancellationToken);
            mdnsTask = GetMdnsServicesAsync(cancellationToken);
            await Task.WhenAll(devicesTask, mdnsTask);

            devices = CollapseDuplicateDevices(devicesTask.Result, mdnsTask.Result);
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

    public async Task<StatusSnapshot> SynchronizeAdbAsync(
        CancellationToken cancellationToken = default,
        bool forceExternalSync = false,
        int externalWaitSeconds = 4)
    {
        var snapshot = await GetStatusAsync(cancellationToken);
        if (forceExternalSync || !snapshot.Devices.Any(IsOnlineNetworkDevice))
        {
            await RunAdbSyncScriptAsync(forceExternalSync, externalWaitSeconds, cancellationToken: cancellationToken);
            snapshot = await GetStatusAsync(cancellationToken);
        }

        return snapshot;
    }

    public async Task<Dictionary<string, Dictionary<string, string>>> ReadIniAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSettingsFileExistsAsync(cancellationToken);

        return ParseIniLines(await File.ReadAllLinesAsync(_context.SettingsPath, cancellationToken));
    }

    public Dictionary<string, string> GetEffectiveSectionSettings(
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections)
    {
        return BuildEffectiveSectionSettings(rawSections, NormalizeSectionName(sectionName));
    }

    public string GetSectionMergeDescription(string sectionName)
    {
        return NormalizeSectionName(sectionName) switch
        {
            "global" => "Показываются глобальные значения поверх встроенных дефолтов PhoneDeck.",
            "standard" => "Показываются итоговые значения: defaults -> global -> standard.",
            "hidden" => "Показываются итоговые значения: defaults -> global -> standard -> hidden.",
            "low-latency" => "Показываются итоговые значения: defaults -> global -> low-latency.",
            "wifi" => "Показываются итоговые значения: defaults -> global -> wifi.",
            _ => "Показываются итоговые значения профиля после объединения секций.",
        };
    }

    public async Task SaveEffectiveSectionAsync(
        string sectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        var normalizedSectionName = NormalizeSectionName(sectionName);
        var rawSections = await ReadIniAsync(cancellationToken);
        IReadOnlyDictionary<string, string?> valuesToPersist = normalizedSectionName.Equals("global", StringComparison.OrdinalIgnoreCase)
            ? values.ToDictionary(
                pair => pair.Key,
                pair => (string?)(pair.Value?.Trim() ?? string.Empty),
                StringComparer.OrdinalIgnoreCase)
            : CalculateSectionOverrides(normalizedSectionName, rawSections, values);

        await SaveIniSectionAsync(normalizedSectionName, valuesToPersist, cancellationToken);
    }

    public async Task SaveIniSectionAsync(
        string sectionName,
        IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        await EnsureSettingsFileExistsAsync(cancellationToken);

        var lines = (await File.ReadAllLinesAsync(_context.SettingsPath, cancellationToken)).ToList();
        var sectionHeader = $"[{sectionName}]";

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

        await File.WriteAllLinesAsync(_context.SettingsPath, lines, new UTF8Encoding(true), cancellationToken);
    }

    public Task<LaunchOutcome> LaunchStandardAsync(string? serial, CancellationToken cancellationToken = default) =>
        LaunchProfileAsync("standard", serial, cancellationToken);

    public Task<LaunchOutcome> LaunchLowLatencyAsync(string? serial, CancellationToken cancellationToken = default) =>
        LaunchProfileAsync("low-latency", serial, cancellationToken);

    public Task<LaunchOutcome> LaunchHiddenAsync(string? serial, CancellationToken cancellationToken = default) =>
        LaunchProfileAsync("hidden", serial, cancellationToken);

    public async Task<LaunchOutcome> LaunchWifiSelectedAsync(string? serial, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            OpenWifiAssistant();
            return new LaunchOutcome(true, "Открыт мастер Wi-Fi подключения.");
        }

        var result = await _processRunner.StartAndProbeAsync(
            "powershell.exe",
            [
                "-NoProfile",
                "-ExecutionPolicy",
                "Bypass",
                "-WindowStyle",
                "Hidden",
                "-File",
                _context.WifiLauncherScriptPath,
                "-RuntimeRoot",
                _context.RootPath,
                "--serial",
                serial
            ],
            _context.RootPath,
            hiddenWindow: true,
            probeDuration: LaunchProbeDuration,
            cancellationToken: cancellationToken);

        return BuildLaunchOutcome(result, "Wi-Fi режим");
    }

    public void LaunchWifiQrPairing()
    {
        StartVisibleWifiConsole("-Mode", "Qr");
    }

    public void LaunchWifiCodePairing()
    {
        StartVisibleWifiConsole("-Mode", "Code");
    }

    public void LaunchWifiReconnect()
    {
        _processRunner.StartDetached(
            "powershell.exe",
            [
                "-NoProfile",
                "-ExecutionPolicy",
                "Bypass",
                "-WindowStyle",
                "Hidden",
                "-File",
                _context.WifiLauncherScriptPath,
                "-RuntimeRoot",
                _context.RootPath,
                "-Mode",
                "Reconnect"
            ],
            _context.RootPath,
            hiddenWindow: true);
    }

    public async Task<bool> AdbConnectAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return false;

        await EnsureAdbServerReadyAsync(cancellationToken);
        var before = await GetDevicesAsync(cancellationToken);
        
        var result = await _processRunner.RunAsync(
            _context.AdbPath,
            ["connect", endpoint],
            _context.RootPath,
            cancellationToken);

        var output = string.Join('\n', result.StdOut, result.StdErr);
        var connected = result.ExitCode == 0 &&
            (output.Contains("connected", StringComparison.OrdinalIgnoreCase) ||
             output.Contains("already", StringComparison.OrdinalIgnoreCase));

        if (connected)
        {
            var serial = await WaitForConnectedSerialAsync(before, endpoint, cancellationToken);
            await SaveLastDeviceAsync(endpoint, serial ?? endpoint, cancellationToken);
        }

        return connected;
    }

    public async Task<bool> AdbDisconnectAsync(string? endpoint = null, CancellationToken cancellationToken = default)
    {
        var arguments = new List<string> { "disconnect" };
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            arguments.Add(endpoint);
        }

        var result = await _processRunner.RunAsync(
            _context.AdbPath,
            arguments,
            _context.RootPath,
            cancellationToken);

        if (result.ExitCode == 0)
        {
            _suppressAutoReconnectUntilUtc = DateTimeOffset.UtcNow.Add(ManualDisconnectSuppressDuration);
            return true;
        }

        return false;
    }

    public async Task<bool> AdbPairAsync(string endpoint, string code, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(code)) return false;

        var result = await _processRunner.RunAsync(
            _context.AdbPath,
            ["pair", endpoint, code.Trim()],
            _context.RootPath,
            cancellationToken);

        var output = string.Join('\n', result.StdOut, result.StdErr);
        return result.ExitCode == 0 && output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<MdnsServiceInfo?> AdbMdnsWaitAsync(
        string type,
        string? preferredName,
        int timeoutSeconds,
        CancellationToken cancellationToken = default,
        string? preferredHost = null)
    {
        var deadline = DateTime.Now.AddSeconds(timeoutSeconds);

        while (DateTime.Now < deadline && !cancellationToken.IsCancellationRequested)
        {
            var result = await _processRunner.RunAsync(
                _context.AdbPath,
                ["mdns", "services"],
                _context.RootPath,
                cancellationToken);

            if (result.ExitCode == 0)
            {
                var services = ParseMdnsServices(result.StdOut);
                var matched = services.FirstOrDefault(s =>
                    s.Type.Equals(type, StringComparison.OrdinalIgnoreCase) &&
                    (preferredName == null || s.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase)) &&
                    (preferredHost == null || s.Host.Equals(preferredHost, StringComparison.OrdinalIgnoreCase)));
                
                if (matched != null) return matched;
            }

            await Task.Delay(2000, cancellationToken);
        }

        return null;
    }

    public string NewRandomToken(int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var random = new Random();
        return new string(Enumerable.Repeat(chars, length)
            .Select(s => s[random.Next(s.Length)]).ToArray());
    }

    public string NewRandomNumericToken(int length)
    {
        const string chars = "0123456789";
        var random = new Random();
        return new string(Enumerable.Repeat(chars, length)
            .Select(s => s[random.Next(s.Length)]).ToArray());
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
        if (!File.Exists(_context.AdbSyncScriptPath) ||
            (!force && DateTimeOffset.UtcNow < _suppressAutoReconnectUntilUtc))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (!force && now - _lastExternalAdbSyncAttemptUtc < ExternalAdbSyncCooldown)
        {
            return;
        }

        if (!await _externalAdbSyncLock.WaitAsync(0, cancellationToken))
        {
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
            var arguments = new List<string>
            {
                    "-NoProfile",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-File",
                    _context.AdbSyncScriptPath,
                    "-RuntimeRoot",
                    _context.RootPath,
                    "-WaitSeconds",
                    Math.Clamp(waitSeconds, 1, 30).ToString()
            };

            if (!string.IsNullOrWhiteSpace(endpoint))
            {
                arguments.Add("-Endpoint");
                arguments.Add(endpoint);
            }

            await _processRunner.RunAsync(
                "powershell.exe",
                arguments,
                _context.RootPath,
                cancellationToken);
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

        _processRunner.StartDetached(
            "powershell.exe",
            [
                "-NoProfile",
                "-ExecutionPolicy",
                "Bypass",
                "-WindowStyle",
                "Hidden",
                "-File",
                _context.WifiLauncherScriptPath,
                "-RuntimeRoot",
                _context.RootPath,
                "-ConnectEndpoint",
                endpoint
            ],
            _context.RootPath,
            hiddenWindow: true);
    }

    public void OpenWifiAssistant()
    {
        StartVisibleWifiConsole();
    }

    public void OpenSettingsEditor()
    {
        _processRunner.StartDetached(
            "notepad.exe",
            [_context.SettingsPath],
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

    public void OpenTerminalHere()
    {
        _processRunner.StartDetached(
            "cmd.exe",
            [],
            _context.RootPath,
            useShellExecute: false);
    }

    private async Task<LaunchOutcome> LaunchProfileAsync(
        string profileName,
        string? serial,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return new LaunchOutcome(false, "Нет выбранного устройства для запуска профиля.");
        }

        var arguments = new List<string>
        {
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-WindowStyle",
            "Hidden",
            "-File",
            _context.ProfileLauncherPath,
            "-RuntimeRoot",
            _context.RootPath,
            "-Profile",
            profileName,
        };

        arguments.Add("--serial");
        arguments.Add(serial);

        var result = await _processRunner.StartAndProbeAsync(
            "powershell.exe",
            arguments,
            _context.RootPath,
            hiddenWindow: true,
            probeDuration: LaunchProbeDuration,
            cancellationToken: cancellationToken);

        return BuildLaunchOutcome(result, profileName);
    }

    private void StartVisibleWifiConsole(params string[] extraArguments)
    {
        var arguments = new List<string>
        {
            "-NoExit",
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            _context.WifiLauncherScriptPath,
            "-RuntimeRoot",
            _context.RootPath,
        };
        arguments.AddRange(extraArguments.Where(static value => !string.IsNullOrWhiteSpace(value)));

        _processRunner.StartDetached(
            "powershell.exe",
            arguments,
            _context.RootPath,
            useShellExecute: false);
    }

    private static Dictionary<string, string?> CalculateSectionOverrides(
        string sectionName,
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        IReadOnlyDictionary<string, string?> values)
    {
        var inheritedValues = BuildInheritedSectionSettings(rawSections, sectionName);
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

    private static Dictionary<string, string> BuildEffectiveSectionSettings(
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        string sectionName)
    {
        var defaults = GetDefaultSettingsMap();
        var effectiveValues = MergeSettingMaps(
            GetSectionValues(defaults, "global"),
            GetSectionValues(rawSections, "global"));

        foreach (var mergeSection in GetProfileMergeOrder(sectionName))
        {
            effectiveValues = MergeSettingMaps(effectiveValues, GetSectionValues(defaults, mergeSection));
            effectiveValues = MergeSettingMaps(effectiveValues, GetSectionValues(rawSections, mergeSection));
        }

        return effectiveValues;
    }

    private static Dictionary<string, string> BuildInheritedSectionSettings(
        IReadOnlyDictionary<string, Dictionary<string, string>> rawSections,
        string sectionName)
    {
        var normalizedSectionName = NormalizeSectionName(sectionName);
        if (normalizedSectionName.Equals("global", StringComparison.OrdinalIgnoreCase))
        {
            return new Dictionary<string, string>(GetSectionValues(GetDefaultSettingsMap(), "global"), StringComparer.OrdinalIgnoreCase);
        }

        var defaults = GetDefaultSettingsMap();
        var inheritedValues = MergeSettingMaps(
            GetSectionValues(defaults, "global"),
            GetSectionValues(rawSections, "global"));

        foreach (var mergeSection in GetProfileMergeOrder(normalizedSectionName))
        {
            inheritedValues = MergeSettingMaps(inheritedValues, GetSectionValues(defaults, mergeSection));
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

    private static IReadOnlyDictionary<string, string> GetSectionValues(
        IReadOnlyDictionary<string, Dictionary<string, string>> sections,
        string sectionName)
    {
        return sections.TryGetValue(sectionName, out var values)
            ? values
            : EmptySection;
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
        ParseIniLines(DefaultSettingsTemplate.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    private static IEnumerable<string> GetProfileMergeOrder(string sectionName)
    {
        return NormalizeSectionName(sectionName) switch
        {
            "global" => [],
            "standard" => ["standard"],
            "hidden" => ["standard", "hidden"],
            "low-latency" => ["low-latency"],
            "wifi" => ["wifi"],
            _ => [],
        };
    }

    private static string NormalizeSectionName(string? sectionName) =>
        (sectionName ?? "global").Trim().ToLowerInvariant();

    private static LaunchOutcome BuildLaunchOutcome(ProcessProbeResult probeResult, string profileName)
    {
        if (probeResult.IsRunningAfterProbe)
        {
            return new LaunchOutcome(true, $"{profileName}: сессия запущена, профиль и звук применяются.");
        }

        var exitSuffix = probeResult.ExitCode.HasValue
            ? $" Код выхода: {probeResult.ExitCode.Value}."
            : string.Empty;

        return new LaunchOutcome(
            false,
            $"{profileName}: запуск завершился слишком быстро.{exitSuffix} Проверьте ADB, профиль и аудио-настройки.",
            probeResult.ExitCode);
    }

    private async Task EnsureSettingsFileExistsAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(_context.SettingsPath))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_context.SettingsPath)!);
        await File.WriteAllTextAsync(_context.SettingsPath, DefaultSettingsTemplate, new UTF8Encoding(true), cancellationToken);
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
                ["start-server"],
                _context.RootPath,
                cancellationToken);

            if (result.ExitCode == 0)
            {
                _lastAdbServerWarmupUtc = DateTimeOffset.UtcNow;
                return true;
            }

            return false;
        }
        finally
        {
            _adbServerLock.Release();
        }
    }

    private async Task<List<DeviceInfo>> GetDevicesAsync(CancellationToken cancellationToken)
    {
        var result = await _processRunner.RunAsync(
            _context.AdbPath,
            ["devices", "-l"],
            _context.RootPath,
            cancellationToken);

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

        if (_devicePropertiesCache.TryGetValue(serial, out var cached))
        {
            return cached;
        }

        try
        {
            var result = await _processRunner.RunAsync(
                _context.AdbPath,
                ["-s", serial, "shell", "getprop"],
                _context.RootPath,
                cancellationToken);

            if (result.ExitCode != 0)
            {
                return DeviceProperties.Empty;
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
                    GetProperty(values, "ro.product.vendor.model")));

            _devicePropertiesCache[serial] = properties;
            return properties;
        }
        catch (Exception ex)
        {
            _errorLog?.LogError(
                "ADB device properties",
                $"Не удалось прочитать свойства устройства {serial}.",
                ex);
            return DeviceProperties.Empty;
        }
    }

    private async Task<List<MdnsServiceInfo>> GetMdnsServicesAsync(CancellationToken cancellationToken)
    {
        var result = await _processRunner.RunAsync(
            _context.AdbPath,
            ["mdns", "services"],
            _context.RootPath,
            cancellationToken);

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
            devices.Any(IsOnlineNetworkDevice) ||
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

            if (GetSettingBool(settings, "reconnect_last_device", defaultValue: true) &&
                lastDevice is not null &&
                !string.IsNullOrWhiteSpace(lastDevice.Endpoint) &&
                await AdbConnectAsync(lastDevice.Endpoint, cancellationToken))
            {
                return true;
            }

            var connectServices = mdnsServices.Where(static service => service.IsConnectService).ToList();
            if (GetSettingBool(settings, "prefer_connected_device", defaultValue: true) &&
                connectServices.Count == 1 &&
                await AdbConnectAsync(connectServices[0].Endpoint, cancellationToken))
            {
                return true;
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
        if (lastDevice is not null &&
            lastDevice.Endpoint.Equals(service.Endpoint, StringComparison.OrdinalIgnoreCase) &&
            lastDevice.Serial.Equals(device.Serial, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await SaveLastDeviceAsync(service.Endpoint, device.Serial, cancellationToken);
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

        return devices
            .OrderBy(static device => IsMdnsAliasSerial(device.Serial) ? 1 : 0)
            .GroupBy(device => GetCanonicalSerial(device.Serial, aliasToEndpoint), StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.First())
            .ToList();
    }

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

    private static bool IsOnlineNetworkDevice(DeviceInfo device) =>
        device.Status.Equals("device", StringComparison.OrdinalIgnoreCase) &&
        device.IsNetworkDevice;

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
            device.Serial.Equals(endpoint, StringComparison.OrdinalIgnoreCase));
        if (endpointMatch is not null)
        {
            return endpointMatch.Serial;
        }

        var host = GetEndpointHost(endpoint);
        if (!string.IsNullOrWhiteSpace(host))
        {
            var hostMatch = networkDevices.FirstOrDefault(device =>
                device.Serial.Contains(host, StringComparison.OrdinalIgnoreCase));
            if (hostMatch is not null)
            {
                return hostMatch.Serial;
            }
        }

        var newNetworkDevice = networkDevices.FirstOrDefault(device => !beforeSerials.Contains(device.Serial));
        if (newNetworkDevice is not null)
        {
            return newNetworkDevice.Serial;
        }

        return networkDevices.Count == 1 ? networkDevices[0].Serial : null;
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

    private async Task SaveLastDeviceAsync(string endpoint, string? serial, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return;
        }

        var stateDirectory = Path.GetDirectoryName(_context.LastDeviceStatePath);
        if (!string.IsNullOrWhiteSpace(stateDirectory))
        {
            Directory.CreateDirectory(stateDirectory);
        }

        var payload = new LastDeviceJson
        {
            Endpoint = endpoint.Trim(),
            Serial = string.IsNullOrWhiteSpace(serial) ? null : serial.Trim(),
            UpdatedAt = DateTime.Now.ToString("s"),
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await File.WriteAllTextAsync(_context.LastDeviceStatePath, json, new UTF8Encoding(true), cancellationToken);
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
            devices.Add(new DeviceInfo
            {
                Serial = match.Groups["serial"].Value,
                Status = match.Groups["status"].Value,
                Product = details.TryGetValue("product", out var product) ? product : string.Empty,
                Model = details.TryGetValue("model", out var model) ? model : string.Empty,
                DeviceName = details.TryGetValue("device", out var deviceName) ? deviceName : string.Empty,
                TransportId = details.TryGetValue("transport_id", out var transportId) ? transportId : string.Empty,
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
            if (!match.Success)
            {
                continue;
            }

            services.Add(new MdnsServiceInfo
            {
                Name = match.Groups["name"].Value,
                Type = match.Groups["type"].Value,
                Host = match.Groups["host"].Value,
                Port = int.Parse(match.Groups["port"].Value),
            });
        }

        return services;
    }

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

    private static string GetProperty(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : string.Empty;

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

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

    private sealed class LastDeviceJson
    {
        [JsonPropertyName("endpoint")]
        public string? Endpoint { get; set; }

        [JsonPropertyName("serial")]
        public string? Serial { get; set; }

        [JsonPropertyName("updated_at")]
        public string? UpdatedAt { get; set; }
    }

    private sealed record DeviceProperties(string Manufacturer, string MarketName, string Model)
    {
        public static DeviceProperties Empty { get; } = new(string.Empty, string.Empty, string.Empty);
    }

    private const string DefaultSettingsTemplate = """
; PhoneDeck settings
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
audio_output_buffer = 5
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
reconnect_last_device = true
prefer_connected_device = true

[standard]
max_fps = 120

[hidden]

[low-latency]
use_usb_by_default = true
force_adb_forward = true
port_range = 27184:27199
max_fps = 120
video_codec = h264
video_bit_rate = 8M
audio_buffer = 30
audio_output_buffer = 10

[wifi]
reconnect_last_device = true
prefer_connected_device = true
max_fps = 120
video_codec = h264
audio_codec = opus
""";
}
