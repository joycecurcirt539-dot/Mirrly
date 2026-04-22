using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using Mirrly.Models;

namespace Mirrly.Services;

internal sealed class MirrlyNativeSessionManager : ISessionManager
{
    private const uint DefaultAudioOutputBufferMs = 45;
    private const uint LowLatencyAudioOutputBufferMs = 20;
    private const uint BitrateModeExperimentAudioOutputBufferMs = 35;
    private const uint MinAudioOutputBufferMs = 20;
    private const uint MaxAudioOutputBufferMs = 250;

    private readonly WorkspaceContext _workspace;
    private readonly MirrlyNativeLibrary _nativeLibrary;
    private readonly ISessionManager _compatibilityFallback;
    private readonly IProfileResolver _profileResolver;
    private readonly ErrorLogService _errorLog;
    private readonly EncoderObservationLogService _encoderObservations;
    private readonly int _adbServerPort;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _launchGate = new(1, 1);

    private NativeSessionSnapshot? _activeNativeSession;

    public MirrlyNativeSessionManager(
        WorkspaceContext workspace,
        MirrlyNativeLibrary nativeLibrary,
        ISessionManager compatibilityFallback,
        IProfileResolver profileResolver,
        ErrorLogService errorLog,
        EncoderObservationLogService encoderObservations,
        int adbServerPort)
    {
        _workspace = workspace;
        _nativeLibrary = nativeLibrary;
        _compatibilityFallback = compatibilityFallback;
        _profileResolver = profileResolver;
        _errorLog = errorLog;
        _encoderObservations = encoderObservations;
        _adbServerPort = adbServerPort;
    }

    public async Task<LaunchOutcome> LaunchProfileAsync(
        string profileId,
        string? serial,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return await _compatibilityFallback.LaunchProfileAsync(profileId, serial, cancellationToken);
        }

        await _launchGate.WaitAsync(cancellationToken);
        try
        {
            var nativeResult = await Task.Run(
                () => TryLaunchNative(profileId, serial),
                cancellationToken);
            if (nativeResult.NativeStarted)
            {
                return nativeResult.Outcome;
            }

            if (!string.IsNullOrWhiteSpace(nativeResult.FailureReason))
            {
                _errorLog.LogError(
                    "Mirrly.Native launch",
                    nativeResult.FailureReason,
                    details: _nativeLibrary.LibraryPath);
            }

            if (!File.Exists(_workspace.ScrcpyPath))
            {
                return nativeResult.Outcome with
                {
                    Message = "Mirrly.Native не стартовал, а совместимый fallback в этом runtime недоступен.",
                    CommandText = _nativeLibrary.LibraryPath,
                    ConsoleText = string.Join(
                        Environment.NewLine + Environment.NewLine,
                        new[]
                        {
                            nativeResult.FailureReason,
                            "Совместимый fallback отключен: scrcpy.exe не входит в portable runtime."
                        }.Where(static value => !string.IsNullOrWhiteSpace(value)))
                };
            }

            var compatibilityOutcome = await _compatibilityFallback.LaunchProfileAsync(profileId, serial, cancellationToken);
            var consoleText = string.IsNullOrWhiteSpace(compatibilityOutcome.ConsoleText)
                ? nativeResult.FailureReason
                : string.Join(
                    Environment.NewLine + Environment.NewLine,
                    new[] { nativeResult.FailureReason, compatibilityOutcome.ConsoleText }
                        .Where(static value => !string.IsNullOrWhiteSpace(value)));

            return compatibilityOutcome with
            {
                ConsoleText = consoleText,
                Message = compatibilityOutcome.Succeeded
                    ? $"{compatibilityOutcome.Message} Native backend пока не готов, выполнен совместимый fallback."
                    : compatibilityOutcome.Message,
            };
        }
        finally
        {
            _launchGate.Release();
        }
    }

    public async Task<LaunchOutcome> LaunchDiagnosticScenarioAsync(
        MirrlyDiagnosticScenario scenario,
        string? serial,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return new LaunchOutcome(
                false,
                "Диагностика требует выбранный ADB serial. Подключите телефон и повторите запуск.");
        }

        await _launchGate.WaitAsync(cancellationToken);
        try
        {
            var nativeResult = await Task.Run(
                () => TryLaunchNative(scenario.ProfileId, serial, scenario),
                cancellationToken);
            if (nativeResult.NativeStarted)
            {
                return nativeResult.Outcome;
            }

            if (!string.IsNullOrWhiteSpace(nativeResult.FailureReason))
            {
                _errorLog.LogError(
                    "Mirrly.Native diagnostics launch",
                    nativeResult.FailureReason,
                    details: $"{scenario.Id}; {_nativeLibrary.LibraryPath}");
            }

            return nativeResult.Outcome with
            {
                Message = $"Диагностический сценарий не стартовал: {scenario.Label}",
                CommandText = _nativeLibrary.LibraryPath,
                ConsoleText = nativeResult.FailureReason,
            };
        }
        finally
        {
            _launchGate.Release();
        }
    }

    public Task<MirrlySessionInfo?> GetActiveSessionAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = RefreshNativeSnapshotWithStats();
        if (snapshot?.State == MirrlySessionState.Faulted)
        {
            TryCloseNativeSession();
            return _compatibilityFallback.GetActiveSessionAsync(cancellationToken);
        }

        if (snapshot is not null)
        {
            return Task.FromResult<MirrlySessionInfo?>(new MirrlySessionInfo
            {
                SessionId = snapshot.SessionId,
                Serial = snapshot.Serial,
                DeviceStableIdentity = snapshot.Serial,
                ProfileId = snapshot.ProfileId,
                ProfileLabel = snapshot.ProfileLabel,
                State = snapshot.State,
                StartedAt = snapshot.StartedAt,
                LastSeenAt = snapshot.LastSeenAt,
                DisplayInfo = snapshot.DisplayInfo,
                SupportsEmbeddedVideoSurface = true,
                SupportsNativeInputPlane = true,
                LastEventName = snapshot.LastEventName,
                VideoFramesDecoded = snapshot.Stats.VideoFramesDecoded,
                VideoFramesRendered = snapshot.Stats.VideoFramesRendered,
                AudioPacketsDecoded = snapshot.Stats.AudioPacketsDecoded,
                AudioFramesRendered = snapshot.Stats.AudioFramesRendered,
                AudioFramesDropped = snapshot.Stats.AudioFramesDropped,
                AudioRendererUnderruns = snapshot.Stats.AudioRendererUnderruns,
                AudioDeviceReopenCount = snapshot.Stats.AudioDeviceReopenCount,
                AudioSyncCorrectionCount = snapshot.Stats.AudioSyncCorrectionCount,
                ControlMessagesSent = snapshot.Stats.ControlMessagesSent,
                AverageVideoLatencyMs = snapshot.Stats.AverageVideoLatencyMs,
                AverageAudioLatencyMs = snapshot.Stats.AverageAudioLatencyMs,
                CurrentAudioLatencyMs = snapshot.Stats.CurrentAudioLatencyMs,
                MaxAudioLatencyMs = snapshot.Stats.MaxAudioLatencyMs,
            });
        }

        return _compatibilityFallback.GetActiveSessionAsync(cancellationToken);
    }

    public Task<bool> BringActiveSessionToFrontAsync(CancellationToken cancellationToken = default)
    {
        if (GetNativeSnapshot() is not null)
        {
            return Task.FromResult(false);
        }

        return _compatibilityFallback.BringActiveSessionToFrontAsync(cancellationToken);
    }

    public Task<bool> CloseActiveSessionAsync(CancellationToken cancellationToken = default)
    {
        if (TryCloseNativeSession())
        {
            return Task.FromResult(true);
        }

        return _compatibilityFallback.CloseActiveSessionAsync(cancellationToken);
    }

    public Task<OperationOutcome> SetVideoSurfaceAsync(
        MirrlyVideoSurfaceInfo surface,
        CancellationToken cancellationToken = default)
    {
        var session = GetNativeSnapshot();
        if (session is null)
        {
            return _compatibilityFallback.SetVideoSurfaceAsync(surface, cancellationToken);
        }

        if (!surface.IsValid)
        {
            return Task.FromResult(new OperationOutcome(
                false,
                "Native video surface некорректен: нет target, размера или DPI scale."));
        }

        var result = session.Lease.SetSurface(surface);
        if (result == MirrlyNativeResult.Ok)
        {
            UpdateNativeState(surface.Kind == MirrlyVideoSurfaceKind.None
                ? "surface-cleared"
                : "surface-updated");
            return Task.FromResult(new OperationOutcome(
                true,
                "Mirrly.Native принял embedded video surface от WinUI."));
        }

        _errorLog.LogError(
            "Mirrly.Native surface",
            $"Native surface registration failed: {result}.",
            details: $"kind={surface.Kind}; size={surface.PixelWidth}x{surface.PixelHeight}; scale={surface.RasterizationScale}");

        return Task.FromResult(new OperationOutcome(
            false,
            $"Mirrly.Native не принял embedded video surface: {result}."));
    }

    public Task<OperationOutcome> ResizeVideoSurfaceAsync(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale,
        CancellationToken cancellationToken = default)
    {
        var session = GetNativeSnapshot();
        if (session is null)
        {
            return _compatibilityFallback.ResizeVideoSurfaceAsync(
                pixelWidth,
                pixelHeight,
                rasterizationScale,
                cancellationToken);
        }

        if (pixelWidth <= 0 || pixelHeight <= 0 || rasterizationScale <= 0)
        {
            return Task.FromResult(new OperationOutcome(
                false,
                "Native video surface resize некорректен: размер или DPI scale меньше нуля."));
        }

        var result = session.Lease.ResizeSurface(pixelWidth, pixelHeight, rasterizationScale);
        if (result == MirrlyNativeResult.Ok)
        {
            UpdateNativeState("surface-resized");
            return Task.FromResult(new OperationOutcome(
                true,
                "Mirrly.Native обновил размер embedded video surface."));
        }

        _errorLog.LogError(
            "Mirrly.Native surface",
            $"Native surface resize failed: {result}.",
            details: $"size={pixelWidth}x{pixelHeight}; scale={rasterizationScale}");

        return Task.FromResult(new OperationOutcome(
            false,
            $"Mirrly.Native не обновил размер embedded video surface: {result}."));
    }

    public Task<OperationOutcome> CaptureScreenshotAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        _compatibilityFallback.CaptureScreenshotAsync(serial, cancellationToken);

    public Task<OperationOutcome> SendBackAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        SendAndroidKeyOrFallbackAsync(
            serial,
            androidKeycode: 4,
            metaState: 0,
            successMessage: "Mirrly.Native отправил Back через session control plane.",
            fallback: _compatibilityFallback.SendBackAsync,
            cancellationToken);

    public Task<OperationOutcome> SendHomeAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        SendAndroidKeyOrFallbackAsync(
            serial,
            androidKeycode: 3,
            metaState: 0,
            successMessage: "Mirrly.Native отправил Home через session control plane.",
            fallback: _compatibilityFallback.SendHomeAsync,
            cancellationToken);

    public Task<OperationOutcome> SendAppSwitchAsync(
        string? serial,
        CancellationToken cancellationToken = default) =>
        SendAndroidKeyOrFallbackAsync(
            serial,
            androidKeycode: 187,
            metaState: 0,
            successMessage: "Mirrly.Native отправил App Switch через session control plane.",
            fallback: _compatibilityFallback.SendAppSwitchAsync,
            cancellationToken);

    public Task<OperationOutcome> SendAndroidKeyAsync(
        string? serial,
        int androidKeycode,
        uint metaState = 0,
        CancellationToken cancellationToken = default) =>
        SendAndroidKeyOrFallbackAsync(
            serial,
            androidKeycode,
            metaState,
            successMessage: $"Mirrly.Native отправил Android keycode {androidKeycode} через session control plane.",
            fallback: (fallbackSerial, fallbackCancellationToken) =>
                _compatibilityFallback.SendAndroidKeyAsync(
                    fallbackSerial,
                    androidKeycode,
                    metaState,
                    fallbackCancellationToken),
            cancellationToken);

    public Task<OperationOutcome> SendTextAsync(
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Task.FromResult(new OperationOutcome(false, "Текстовая команда пустая."));
        }

        var session = GetNativeSnapshot();
        if (session is null)
        {
            return _compatibilityFallback.SendTextAsync(text, cancellationToken);
        }

        var result = session.Lease.SendText(text);
        if (result == MirrlyNativeResult.Ok)
        {
            UpdateNativeState("control-text-sent");
            return Task.FromResult(new OperationOutcome(
                true,
                "Mirrly.Native отправил текст через session control plane."));
        }

        _errorLog.LogError(
            "Mirrly.Native control",
            $"Native text injection failed: {result}.",
            details: $"session={session.SessionId}; chars={text.Length.ToString(CultureInfo.InvariantCulture)}");

        return Task.FromResult(new OperationOutcome(
            false,
            $"Mirrly.Native не отправил текст: {result}."));
    }

    public Task<OperationOutcome> SendPointerAsync(
        long pointerId,
        MirrlyPointerAction action,
        float normalizedX,
        float normalizedY,
        uint buttons,
        CancellationToken cancellationToken = default)
    {
        var session = GetNativeSnapshot();
        if (session is null)
        {
            return _compatibilityFallback.SendPointerAsync(
                pointerId,
                action,
                normalizedX,
                normalizedY,
                buttons,
                cancellationToken);
        }

        if (!IsNormalizedCoordinate(normalizedX) || !IsNormalizedCoordinate(normalizedY))
        {
            return Task.FromResult(new OperationOutcome(
                false,
                "Pointer coordinate должен быть нормализован в диапазоне 0..1."));
        }

        var result = session.Lease.SendPointer(
            pointerId,
            (int)action,
            normalizedX,
            normalizedY,
            buttons);
        if (result == MirrlyNativeResult.Ok)
        {
            UpdateNativeState("control-pointer-sent");
            return Task.FromResult(new OperationOutcome(
                true,
                "Mirrly.Native отправил pointer-событие через session control plane."));
        }

        _errorLog.LogError(
            "Mirrly.Native control",
            $"Native pointer injection failed: {result}.",
            details: $"session={session.SessionId}; action={action}; x={normalizedX}; y={normalizedY}");

        return Task.FromResult(new OperationOutcome(
            false,
            $"Mirrly.Native не отправил pointer-событие: {result}."));
    }

    public Task<OperationOutcome> SendScrollAsync(
        float normalizedX,
        float normalizedY,
        float horizontalDelta,
        float verticalDelta,
        CancellationToken cancellationToken = default)
    {
        var session = GetNativeSnapshot();
        if (session is null)
        {
            return _compatibilityFallback.SendScrollAsync(
                normalizedX,
                normalizedY,
                horizontalDelta,
                verticalDelta,
                cancellationToken);
        }

        if (!IsNormalizedCoordinate(normalizedX) || !IsNormalizedCoordinate(normalizedY))
        {
            return Task.FromResult(new OperationOutcome(
                false,
                "Scroll coordinate должен быть нормализован в диапазоне 0..1."));
        }

        var result = session.Lease.SendScroll(
            normalizedX,
            normalizedY,
            horizontalDelta,
            verticalDelta);
        if (result == MirrlyNativeResult.Ok)
        {
            UpdateNativeState("control-scroll-sent");
            return Task.FromResult(new OperationOutcome(
                true,
                "Mirrly.Native отправил scroll через session control plane."));
        }

        _errorLog.LogError(
            "Mirrly.Native control",
            $"Native scroll injection failed: {result}.",
            details: $"session={session.SessionId}; x={normalizedX}; y={normalizedY}; h={horizontalDelta}; v={verticalDelta}");

        return Task.FromResult(new OperationOutcome(
            false,
            $"Mirrly.Native не отправил scroll: {result}."));
    }

    public async Task<OperationOutcome> SetDisplayBlankAsync(
        bool blank,
        CancellationToken cancellationToken = default)
    {
        var session = GetNativeSnapshot();
        if (session is not null)
        {
            var result = session.Lease.SetDisplayPower(!blank);
            if (result == MirrlyNativeResult.Ok)
            {
                UpdateNativeState(blank ? "display-off" : "display-on");
                return new OperationOutcome(
                    true,
                    blank
                        ? "Mirrly.Native отключил подсветку экрана."
                        : "Mirrly.Native включил подсветку экрана.");
            }
        }

        return await _compatibilityFallback.SetDisplayBlankAsync(blank, cancellationToken);
    }

    private NativeLaunchAttemptResult TryLaunchNative(
        string profileId,
        string serial,
        MirrlyDiagnosticScenario? diagnosticScenario = null)
    {
        TryCloseNativeSession();

        try
        {
            var normalizedProfileId = NormalizeProfileId(profileId);
            var profileSnapshot = _profileResolver
                .GetProfileSnapshotAsync(normalizedProfileId)
                .GetAwaiter()
                .GetResult();
            var settings = profileSnapshot.EffectiveSettings;
            var recordingPath = ResolveRecordingPath(GetSettingValue(settings, "record_path"));
            var recordingFormat = GetSettingValue(settings, "record_format");
            var videoCodec = diagnosticScenario is null
                ? MirrlySettingsGuard.NormalizeVideoCodec(GetSettingValue(settings, "video_codec"))
                : MirrlySettingsGuard.NormalizeVideoCodec(diagnosticScenario.VideoCodec);
            var audioCodec = diagnosticScenario is null
                ? MirrlySettingsGuard.NormalizeAudioCodec(GetSettingValue(settings, "audio_codec"))
                : MirrlySettingsGuard.NormalizeAudioCodec(diagnosticScenario.AudioCodec);
            var resolvedVideoCodecOptions = MirrlyStreamingTuning.ResolveVideoCodecOptions(
                normalizedProfileId,
                videoCodec,
                diagnosticScenario?.VideoCodecOptions ?? GetSettingValue(settings, "video_codec_options"),
                diagnosticScenario?.MaxFps ?? GetSettingValue(settings, "max_fps"),
                diagnosticScenario is null ? GetSettingValue(settings, "mirrly.video.bitrate_mode_experiment") : string.Empty);
            var resolvedAudioCodecOptions = MirrlyStreamingTuning.ResolveAudioCodecOptions(
                audioCodec,
                diagnosticScenario?.AudioCodecOptions ?? GetSettingValue(settings, "audio_codec_options"),
                diagnosticScenario is null ? GetSettingValue(settings, "mirrly.audio.flac_compression_experiment") : string.Empty);
            var audioOutputBufferMs = diagnosticScenario is null
                ? ResolveAudioOutputBufferMs(
                    normalizedProfileId,
                    settings,
                    resolvedVideoCodecOptions.Value)
                : ClampAudioOutputBufferMs(diagnosticScenario.AudioOutputBufferMs);
            var sessionIdProfileKey = diagnosticScenario is null
                ? normalizedProfileId
                : $"diagnostics-{diagnosticScenario.Id}";
            var sessionProfileLabel = diagnosticScenario?.Label ?? GetProfileLabel(normalizedProfileId);

            var nativeAssets = ResolveNativeScrcpyAssets();
            ConfigureNativeAdbEnvironment();
            var options = new MirrlyNativeSessionOptions
            {
                AdbPath = nativeAssets.AdbPath,
                ServerJarPath = nativeAssets.ServerJarPath,
                Serial = serial,
                ProfileId = normalizedProfileId,
                RecordingPath = recordingPath,
                RecordingFormat = recordingFormat,
                AudioSource = GetSettingValue(settings, "audio_source"),
                VideoCodec = videoCodec,
                AudioCodec = audioCodec,
                VideoCodecOptions = resolvedVideoCodecOptions.Value,
                VideoCodecOptionsSource = diagnosticScenario is null ? resolvedVideoCodecOptions.Source : "diagnostics",
                VideoCodecOptionsRules = diagnosticScenario?.WhatToCheck ?? resolvedVideoCodecOptions.Rules,
                AudioCodecOptions = resolvedAudioCodecOptions.Value,
                AudioCodecOptionsSource = diagnosticScenario is null ? resolvedAudioCodecOptions.Source : "diagnostics",
                AudioCodecOptionsRules = diagnosticScenario?.WhatToCheck ?? resolvedAudioCodecOptions.Rules,
                VideoEncoder = GetSettingValue(settings, "video_encoder"),
                VideoEncoderSource = string.IsNullOrWhiteSpace(GetSettingValue(settings, "video_encoder")) ? "default" : "profile",
                AudioEncoder = GetSettingValue(settings, "audio_encoder"),
                AudioEncoderSource = string.IsNullOrWhiteSpace(GetSettingValue(settings, "audio_encoder")) ? "default" : "profile",
                MaxFps = diagnosticScenario?.MaxFps ?? GetSettingValue(settings, "max_fps"),
                PortRange = MirrlySettingsGuard.NormalizePortRange(diagnosticScenario?.PortRange ?? GetSettingValue(settings, "port_range")),
                VideoBitRate = diagnosticScenario?.VideoBitRate ?? ParseBitRate(GetSettingValue(settings, "video_bit_rate")),
                AudioBitRate = diagnosticScenario?.AudioBitRate ?? ParseBitRate(GetSettingValue(settings, "audio_bit_rate")),
                ScreenOffTimeoutSeconds = GetSettingOptionalUInt32(settings, "screen_off_timeout"),
                ForceAdbForward = diagnosticScenario?.ForceAdbForward ?? GetSettingBool(settings, "force_adb_forward", defaultValue: false),
                AudioOutputDevice = GetSettingValue(settings, "audio_output_device"),
                AudioOutputBufferMs = audioOutputBufferMs,
                AudioVolumePercent = GetSettingUInt32(settings, "audio_volume_percent", defaultValue: 100),
                AudioMuted = GetSettingBool(settings, "audio_muted", defaultValue: false),
                VideoEnabled = GetSettingBool(settings, "enable_video", defaultValue: true),
                AudioEnabled = GetSettingBool(settings, "enable_audio", defaultValue: true),
                ControlEnabled = true,
            };

            options = ApplyEncoderPreferenceHints(options);

            if (recordingPath is not null && !options.VideoEnabled && !options.AudioEnabled)
            {
                return NativeLaunchAttemptResult.Failed(
                    "Запись включена, но в профиле отключены и видео, и аудио.");
            }

            var attempts = BuildNativeLaunchAttempts(options);
            var callbacks = new MirrlyNativeCallbacks
            {
                OnLog = HandleNativeLog,
                OnClipboard = HandleNativeClipboard,
                OnSessionEvent = HandleNativeSessionEvent,
            };

            var failureLog = new List<string>();

            foreach (var attempt in attempts)
            {
                var createResult = _nativeLibrary.CreateSession(attempt.Options, callbacks, out var lease);
                if (createResult != MirrlyNativeResult.Ok || lease is null)
                {
                    var createFailure = $"[{attempt.Label}] Mirrly.Native session_create вернул {createResult}.";
                    failureLog.Add(createFailure);
                    continue;
                }

                var snapshot = new NativeSessionSnapshot(
                    SessionId: ComputeNativeSessionId(serial, sessionIdProfileKey),
                    Serial: serial,
                    ProfileId: normalizedProfileId,
                    ProfileLabel: sessionProfileLabel,
                    StartedAt: DateTimeOffset.Now,
                    LastSeenAt: DateTimeOffset.Now,
                State: MirrlySessionState.Starting,
                DisplayInfo: DeviceDisplayInfo.Empty,
                Stats: default,
                Lease: lease,
                ServerDeviceName: string.Empty,
                RequestedVideoCodec: attempt.Options.VideoCodec,
                RequestedAudioCodec: attempt.Options.AudioCodec,
                RequestedVideoCodecOptions: attempt.Options.VideoCodecOptions ?? string.Empty,
                RequestedAudioCodecOptions: attempt.Options.AudioCodecOptions ?? string.Empty,
                RequestedVideoCodecOptionsRules: attempt.Options.VideoCodecOptionsRules,
                RequestedAudioCodecOptionsRules: attempt.Options.AudioCodecOptionsRules,
                RequestedVideoEnabled: attempt.Options.VideoEnabled,
                RequestedAudioEnabled: attempt.Options.AudioEnabled,
                ForceAdbForward: attempt.Options.ForceAdbForward,
                PortRange: attempt.Options.PortRange ?? string.Empty,
                NegotiatedVideoCodec: string.Empty,
                NegotiatedAudioCodec: string.Empty,
                VideoEncoderName: string.Empty,
                AudioEncoderName: string.Empty,
                AppliedVideoCodecOptions: string.Empty,
                AppliedAudioCodecOptions: string.Empty,
                EncoderObservationCaptured: false,
                LastEventName: "session-created");

                SetActiveNativeSnapshot(snapshot);

                var startResult = lease.Start();
                if (startResult != MirrlyNativeResult.Ok)
                {
                    var failureDetails = $"[{attempt.Label}] {BuildNativeStartFailureDetails(lease, snapshot, startResult)}";
                    failureLog.Add(failureDetails);
                    TryCloseNativeSession();
                    continue;
                }

                UpdateNativeState("session-started", MirrlySessionState.Running);
                var startedSnapshot = RefreshNativeSnapshotWithStats() ?? snapshot;
                return NativeLaunchAttemptResult.Started(new LaunchOutcome(
                    true,
                    diagnosticScenario is null
                        ? "Mirrly.Native поднял экран телефона внутри приложения."
                        : $"Диагностика подняла сценарий внутри вкладки: {diagnosticScenario.Label}.",
                    CommandText: _nativeLibrary.LibraryPath,
                    ConsoleText: BuildNativeLaunchTranscript(
                        profileSnapshot,
                        attempt,
                        nativeAssets,
                        startedSnapshot,
                        createResult,
                        startResult,
                        failureLog)));
            }

            return NativeLaunchAttemptResult.Failed(string.Join(
                Environment.NewLine + Environment.NewLine,
                failureLog.Count == 0
                    ? [$"Mirrly.Native не стартовал для профиля {normalizedProfileId}."]
                    : failureLog));
        }
        catch (Exception ex)
        {
            TryCloseNativeSession();
            return NativeLaunchAttemptResult.Failed($"Mirrly.Native не стартовал: {ex.Message}");
        }
    }

    private static IReadOnlyList<NativeLaunchAttempt> BuildNativeLaunchAttempts(MirrlyNativeSessionOptions baseOptions)
    {
        var attempts = new List<NativeLaunchAttempt>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        AddAttempt(
            attempts,
            seenKeys,
            "requested",
            "Точный профильный server-side запуск без ослаблений.",
            baseOptions);

        if (HasCodecOptions(baseOptions))
        {
            AddAttempt(
                attempts,
                seenKeys,
                "safe-codec-options-off",
                "Если advanced codec options ломают старт, повторяем запуск без них.",
                CloneOptions(
                    baseOptions,
                    clearVideoCodecOptions: true,
                    clearAudioCodecOptions: true));
        }

        if (HasCodecOptions(baseOptions) || HasEncoderOverrides(baseOptions))
        {
            AddAttempt(
                attempts,
                seenKeys,
                "safe-encoders-default",
                "Если encoder override или codec options нестабильны, возвращаем системный выбор encoder.",
                CloneOptions(
                    baseOptions,
                    clearVideoCodecOptions: true,
                    clearAudioCodecOptions: true,
                    clearVideoEncoder: true,
                    clearAudioEncoder: true));
        }

        if (HasCodecOptions(baseOptions)
            || HasEncoderOverrides(baseOptions)
            || baseOptions.ForceAdbForward
            || !string.IsNullOrWhiteSpace(baseOptions.PortRange))
        {
            AddAttempt(
                attempts,
                seenKeys,
                "safe-transport-default",
                "Последний soft fallback: дефолтный tunnel policy без pinning порта и forced forward.",
                CloneOptions(
                    baseOptions,
                    clearVideoCodecOptions: true,
                    clearAudioCodecOptions: true,
                    clearVideoEncoder: true,
                    clearAudioEncoder: true,
                    clearPortRange: true,
                    forceAdbForward: false));
        }

        return attempts;
    }

    private static void AddAttempt(
        ICollection<NativeLaunchAttempt> attempts,
        ISet<string> seenKeys,
        string label,
        string description,
        MirrlyNativeSessionOptions options)
    {
        var key = BuildNativeLaunchAttemptKey(options);
        if (!seenKeys.Add(key))
        {
            return;
        }

        attempts.Add(new NativeLaunchAttempt(label, description, options));
    }

    private static string BuildNativeLaunchAttemptKey(MirrlyNativeSessionOptions options) =>
        string.Join(
            "|",
            [
                options.VideoCodec,
                options.AudioCodec,
                options.VideoCodecOptions ?? string.Empty,
                options.AudioCodecOptions ?? string.Empty,
                options.VideoEncoder ?? string.Empty,
                options.AudioEncoder ?? string.Empty,
                options.MaxFps ?? string.Empty,
                options.PortRange ?? string.Empty,
                options.VideoBitRate.ToString(CultureInfo.InvariantCulture),
                options.AudioBitRate.ToString(CultureInfo.InvariantCulture),
                options.ScreenOffTimeoutSeconds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                options.ForceAdbForward ? "1" : "0",
                options.VideoEnabled ? "1" : "0",
                options.AudioEnabled ? "1" : "0",
            ]);

    private static MirrlyNativeSessionOptions CloneOptions(
        MirrlyNativeSessionOptions source,
        string? videoCodecOptions = null,
        string? audioCodecOptions = null,
        string? videoEncoder = null,
        string? audioEncoder = null,
        string? portRange = null,
        bool clearVideoCodecOptions = false,
        bool clearAudioCodecOptions = false,
        bool clearVideoEncoder = false,
        bool clearAudioEncoder = false,
        bool clearPortRange = false,
        bool? forceAdbForward = null)
    {
        return new MirrlyNativeSessionOptions
        {
            AdbPath = source.AdbPath,
            ServerJarPath = source.ServerJarPath,
            Serial = source.Serial,
            ProfileId = source.ProfileId,
            RecordingPath = source.RecordingPath,
            RecordingFormat = source.RecordingFormat,
            AudioSource = source.AudioSource,
            VideoCodec = source.VideoCodec,
            AudioCodec = source.AudioCodec,
            VideoCodecOptions = clearVideoCodecOptions ? null : videoCodecOptions ?? source.VideoCodecOptions,
            VideoCodecOptionsSource = clearVideoCodecOptions
                ? "fallback-cleared"
                : source.VideoCodecOptionsSource,
            VideoCodecOptionsRules = clearVideoCodecOptions
                ? string.Empty
                : source.VideoCodecOptionsRules,
            AudioCodecOptions = clearAudioCodecOptions ? null : audioCodecOptions ?? source.AudioCodecOptions,
            AudioCodecOptionsSource = clearAudioCodecOptions
                ? "fallback-cleared"
                : source.AudioCodecOptionsSource,
            AudioCodecOptionsRules = clearAudioCodecOptions
                ? string.Empty
                : source.AudioCodecOptionsRules,
            VideoEncoder = clearVideoEncoder ? null : videoEncoder ?? source.VideoEncoder,
            VideoEncoderSource = clearVideoEncoder
                ? "fallback-cleared"
                : source.VideoEncoderSource,
            AudioEncoder = clearAudioEncoder ? null : audioEncoder ?? source.AudioEncoder,
            AudioEncoderSource = clearAudioEncoder
                ? "fallback-cleared"
                : source.AudioEncoderSource,
            MaxFps = source.MaxFps,
            PortRange = clearPortRange ? null : portRange ?? source.PortRange,
            VideoBitRate = source.VideoBitRate,
            AudioBitRate = source.AudioBitRate,
            ScreenOffTimeoutSeconds = source.ScreenOffTimeoutSeconds,
            ForceAdbForward = forceAdbForward ?? source.ForceAdbForward,
            AudioOutputDevice = source.AudioOutputDevice,
            AudioOutputBufferMs = source.AudioOutputBufferMs,
            AudioVolumePercent = source.AudioVolumePercent,
            AudioMuted = source.AudioMuted,
            VideoEnabled = source.VideoEnabled,
            AudioEnabled = source.AudioEnabled,
            ControlEnabled = source.ControlEnabled,
        };
    }

    private static bool HasCodecOptions(MirrlyNativeSessionOptions options) =>
        !string.IsNullOrWhiteSpace(options.VideoCodecOptions) ||
        !string.IsNullOrWhiteSpace(options.AudioCodecOptions);

    private static bool HasEncoderOverrides(MirrlyNativeSessionOptions options) =>
        !string.IsNullOrWhiteSpace(options.VideoEncoder) ||
        !string.IsNullOrWhiteSpace(options.AudioEncoder);

    private MirrlyNativeSessionOptions ApplyEncoderPreferenceHints(MirrlyNativeSessionOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.VideoEncoder) || !string.IsNullOrWhiteSpace(options.AudioEncoder))
        {
            return options;
        }

        var hint = _encoderObservations.ResolvePreferredEncoders(
            options.Serial,
            options.VideoCodec,
            options.AudioCodec,
            options.VideoEnabled,
            options.AudioEnabled);
        if (!hint.HasAnyHint)
        {
            return options;
        }

        return new MirrlyNativeSessionOptions
        {
            AdbPath = options.AdbPath,
            ServerJarPath = options.ServerJarPath,
            Serial = options.Serial,
            ProfileId = options.ProfileId,
            RecordingPath = options.RecordingPath,
            RecordingFormat = options.RecordingFormat,
            AudioSource = options.AudioSource,
            VideoCodec = options.VideoCodec,
            AudioCodec = options.AudioCodec,
            VideoCodecOptions = options.VideoCodecOptions,
            VideoCodecOptionsSource = options.VideoCodecOptionsSource,
            VideoCodecOptionsRules = options.VideoCodecOptionsRules,
            AudioCodecOptions = options.AudioCodecOptions,
            AudioCodecOptionsSource = options.AudioCodecOptionsSource,
            AudioCodecOptionsRules = options.AudioCodecOptionsRules,
            VideoEncoder = hint.VideoEncoder,
            VideoEncoderSource = string.IsNullOrWhiteSpace(hint.VideoEncoder) ? options.VideoEncoderSource : hint.Source,
            AudioEncoder = hint.AudioEncoder,
            AudioEncoderSource = string.IsNullOrWhiteSpace(hint.AudioEncoder) ? options.AudioEncoderSource : hint.Source,
            MaxFps = options.MaxFps,
            PortRange = options.PortRange,
            VideoBitRate = options.VideoBitRate,
            AudioBitRate = options.AudioBitRate,
            ScreenOffTimeoutSeconds = options.ScreenOffTimeoutSeconds,
            ForceAdbForward = options.ForceAdbForward,
            AudioOutputDevice = options.AudioOutputDevice,
            AudioOutputBufferMs = options.AudioOutputBufferMs,
            AudioVolumePercent = options.AudioVolumePercent,
            AudioMuted = options.AudioMuted,
            VideoEnabled = options.VideoEnabled,
            AudioEnabled = options.AudioEnabled,
            ControlEnabled = options.ControlEnabled,
        };
    }

    private void HandleNativeLog(MirrlyNativeLogLevel level, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        if (TryParseNativeEncoderLog(message, out var streamKind, out var encoderName))
        {
            UpdateNativeEncoderInfo($"log-{streamKind}-encoder", streamKind, encoderName);
        }

        if (TryParseNativeCodecOptionLog(message, out var optionStreamKind, out var optionDetail))
        {
            UpdateNativeAppliedCodecOptionInfo($"log-{optionStreamKind}-codec-option", optionStreamKind, optionDetail);
        }

        if (level < MirrlyNativeLogLevel.Error)
        {
            return;
        }

        _errorLog.LogError("Mirrly.Native runtime", message, details: _nativeLibrary.LibraryPath);
    }

    private void HandleNativeClipboard(string text)
    {
        UpdateNativeState("clipboard-update");
        if (!string.IsNullOrWhiteSpace(text))
        {
            _errorLog.LogError("Mirrly.Native clipboard", "Получено clipboard-событие от native backend.", details: text);
        }
    }

    private void HandleNativeSessionEvent(string eventName)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return;
        }

        if (TryParseNativeVideoSizeEvent(eventName, out var displayInfo))
        {
            UpdateNativeDisplayInfo(eventName, displayInfo);
            return;
        }

        if (TryParseNativeServerDeviceEvent(eventName, out var serverDeviceName))
        {
            UpdateNativeServerDeviceInfo(eventName, serverDeviceName);
            return;
        }

        if (TryParseNativeNegotiatedCodecEvent(eventName, out var streamKind, out var codecName))
        {
            UpdateNativeNegotiatedCodecInfo(eventName, streamKind, codecName);
            return;
        }

        var faultCause = string.Empty;
        if (string.Equals(eventName, "session-faulted", StringComparison.OrdinalIgnoreCase))
        {
            faultCause = GetNativeSnapshot()?.LastEventName ?? string.Empty;
        }

        UpdateNativeState(eventName, eventName switch
        {
            "session-started" => MirrlySessionState.Running,
            "session-stopped" => MirrlySessionState.Closed,
            "session-faulted" => MirrlySessionState.Faulted,
            _ => null,
        });

        if (string.Equals(eventName, "session-faulted", StringComparison.OrdinalIgnoreCase))
        {
            LogNativeFaultDiagnostics(string.IsNullOrWhiteSpace(faultCause) ? eventName : faultCause);
        }
    }

    private void UpdateNativeDisplayInfo(string eventName, DeviceDisplayInfo displayInfo)
    {
        lock (_sync)
        {
            if (_activeNativeSession is null)
            {
                return;
            }

            _activeNativeSession = _activeNativeSession with
            {
                LastSeenAt = DateTimeOffset.Now,
                LastEventName = eventName,
                DisplayInfo = MergeDisplayInfo(_activeNativeSession.DisplayInfo, displayInfo),
            };
        }

        TryCaptureEncoderObservation();
    }

    private void UpdateNativeServerDeviceInfo(string eventName, string serverDeviceName)
    {
        lock (_sync)
        {
            if (_activeNativeSession is null)
            {
                return;
            }

            _activeNativeSession = _activeNativeSession with
            {
                LastSeenAt = DateTimeOffset.Now,
                LastEventName = eventName,
                ServerDeviceName = serverDeviceName,
            };
        }
    }

    private void UpdateNativeNegotiatedCodecInfo(string eventName, string streamKind, string codecName)
    {
        lock (_sync)
        {
            if (_activeNativeSession is null)
            {
                return;
            }

            _activeNativeSession = _activeNativeSession with
            {
                LastSeenAt = DateTimeOffset.Now,
                LastEventName = eventName,
                NegotiatedVideoCodec = string.Equals(streamKind, "video", StringComparison.OrdinalIgnoreCase)
                    ? codecName
                    : _activeNativeSession.NegotiatedVideoCodec,
                NegotiatedAudioCodec = string.Equals(streamKind, "audio", StringComparison.OrdinalIgnoreCase)
                    ? codecName
                    : _activeNativeSession.NegotiatedAudioCodec,
            };
        }
    }

    private void UpdateNativeEncoderInfo(string eventName, string streamKind, string encoderName)
    {
        lock (_sync)
        {
            if (_activeNativeSession is null)
            {
                return;
            }

            _activeNativeSession = _activeNativeSession with
            {
                LastSeenAt = DateTimeOffset.Now,
                LastEventName = eventName,
                VideoEncoderName = string.Equals(streamKind, "video", StringComparison.OrdinalIgnoreCase)
                    ? encoderName
                    : _activeNativeSession.VideoEncoderName,
                AudioEncoderName = string.Equals(streamKind, "audio", StringComparison.OrdinalIgnoreCase)
                    ? encoderName
                    : _activeNativeSession.AudioEncoderName,
            };
        }

        TryCaptureEncoderObservation();
    }

    private void UpdateNativeAppliedCodecOptionInfo(string eventName, string streamKind, string optionDetail)
    {
        lock (_sync)
        {
            if (_activeNativeSession is null)
            {
                return;
            }

            _activeNativeSession = _activeNativeSession with
            {
                LastSeenAt = DateTimeOffset.Now,
                LastEventName = eventName,
                AppliedVideoCodecOptions = string.Equals(streamKind, "video", StringComparison.OrdinalIgnoreCase)
                    ? AppendUniqueDetail(_activeNativeSession.AppliedVideoCodecOptions, optionDetail)
                    : _activeNativeSession.AppliedVideoCodecOptions,
                AppliedAudioCodecOptions = string.Equals(streamKind, "audio", StringComparison.OrdinalIgnoreCase)
                    ? AppendUniqueDetail(_activeNativeSession.AppliedAudioCodecOptions, optionDetail)
                    : _activeNativeSession.AppliedAudioCodecOptions,
            };
        }

        TryCaptureEncoderObservation();
    }

    private static bool TryParseNativeVideoSizeEvent(string eventName, out DeviceDisplayInfo displayInfo)
    {
        displayInfo = DeviceDisplayInfo.Empty;
        const string prefix = "video-size=";
        if (!eventName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = eventName[prefix.Length..];
        var parts = value.Split('x', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var width) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var height) ||
            width <= 0 ||
            height <= 0)
        {
            return false;
        }

        displayInfo = new DeviceDisplayInfo
        {
            Width = width,
            Height = height,
        };
        return true;
    }

    private static bool TryParseNativeServerDeviceEvent(string eventName, out string serverDeviceName)
    {
        serverDeviceName = string.Empty;
        const string prefix = "server-device=";
        if (!eventName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        serverDeviceName = eventName[prefix.Length..].Trim();
        return !string.IsNullOrWhiteSpace(serverDeviceName);
    }

    private static bool TryParseNativeNegotiatedCodecEvent(
        string eventName,
        out string streamKind,
        out string codecName)
    {
        streamKind = string.Empty;
        codecName = string.Empty;

        var separatorIndex = eventName.IndexOf("-codec=", StringComparison.OrdinalIgnoreCase);
        if (separatorIndex <= 0)
        {
            return false;
        }

        streamKind = eventName[..separatorIndex].Trim();
        codecName = eventName[(separatorIndex + "-codec=".Length)..].Trim();
        if (string.IsNullOrWhiteSpace(streamKind) || string.IsNullOrWhiteSpace(codecName))
        {
            streamKind = string.Empty;
            codecName = string.Empty;
            return false;
        }

        return string.Equals(streamKind, "video", StringComparison.OrdinalIgnoreCase)
            || string.Equals(streamKind, "audio", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseNativeEncoderLog(
        string message,
        out string streamKind,
        out string encoderName)
    {
        streamKind = string.Empty;
        encoderName = string.Empty;

        var marker = "Using ";
        var markerIndex = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return false;
        }

        var suffix = message[(markerIndex + marker.Length)..].Trim();
        if (suffix.StartsWith("video encoder:", StringComparison.OrdinalIgnoreCase))
        {
            streamKind = "video";
            encoderName = ExtractQuotedValue(suffix["video encoder:".Length..]);
        }
        else if (suffix.StartsWith("audio encoder:", StringComparison.OrdinalIgnoreCase))
        {
            streamKind = "audio";
            encoderName = ExtractQuotedValue(suffix["audio encoder:".Length..]);
        }

        return !string.IsNullOrWhiteSpace(streamKind) && !string.IsNullOrWhiteSpace(encoderName);
    }

    private static bool TryParseNativeCodecOptionLog(
        string message,
        out string streamKind,
        out string optionDetail)
    {
        streamKind = string.Empty;
        optionDetail = string.Empty;

        var marker = "codec option set:";
        var markerIndex = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (markerIndex < 0)
        {
            return false;
        }

        if (message.Contains("Video codec option set:", StringComparison.OrdinalIgnoreCase))
        {
            streamKind = "video";
        }
        else if (message.Contains("Audio codec option set:", StringComparison.OrdinalIgnoreCase))
        {
            streamKind = "audio";
        }
        else
        {
            return false;
        }

        optionDetail = message[(markerIndex + marker.Length)..].Trim();
        return !string.IsNullOrWhiteSpace(optionDetail);
    }

    private static string ExtractQuotedValue(string value)
    {
        var trimmed = value.Trim();
        var firstQuote = trimmed.IndexOf('\'');
        var lastQuote = trimmed.LastIndexOf('\'');
        if (firstQuote >= 0 && lastQuote > firstQuote)
        {
            return trimmed[(firstQuote + 1)..lastQuote].Trim();
        }

        return trimmed.Trim();
    }

    private static string AppendUniqueDetail(string current, string detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return current;
        }

        if (string.IsNullOrWhiteSpace(current))
        {
            return detail.Trim();
        }

        var existing = current
            .Split(" | ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (existing.Contains(detail, StringComparer.OrdinalIgnoreCase))
        {
            return current;
        }

        return $"{current} | {detail.Trim()}";
    }

    private void TryCaptureEncoderObservation()
    {
        NativeSessionSnapshot? snapshot;
        lock (_sync)
        {
            snapshot = _activeNativeSession;
            if (snapshot is null || snapshot.EncoderObservationCaptured)
            {
                return;
            }

            if (snapshot.RequestedVideoEnabled && string.IsNullOrWhiteSpace(snapshot.VideoEncoderName))
            {
                return;
            }

            if (snapshot.RequestedAudioEnabled && string.IsNullOrWhiteSpace(snapshot.AudioEncoderName))
            {
                return;
            }

            if (snapshot.RequestedVideoEnabled && string.IsNullOrWhiteSpace(snapshot.NegotiatedVideoCodec))
            {
                return;
            }

            if (snapshot.RequestedAudioEnabled && string.IsNullOrWhiteSpace(snapshot.NegotiatedAudioCodec))
            {
                return;
            }
        }

        try
        {
            _encoderObservations.Append(new EncoderObservationEntry
            {
                Timestamp = DateTimeOffset.Now,
                SessionId = snapshot.SessionId,
                Serial = snapshot.Serial,
                ProfileId = snapshot.ProfileId,
                ProfileLabel = snapshot.ProfileLabel,
                ServerDeviceName = snapshot.ServerDeviceName,
                RequestedVideoCodec = snapshot.RequestedVideoCodec,
                RequestedAudioCodec = snapshot.RequestedAudioCodec,
                NegotiatedVideoCodec = snapshot.NegotiatedVideoCodec,
                NegotiatedAudioCodec = snapshot.NegotiatedAudioCodec,
                VideoEncoderName = snapshot.VideoEncoderName,
                AudioEncoderName = snapshot.AudioEncoderName,
                RequestedVideoCodecOptions = snapshot.RequestedVideoCodecOptions,
                RequestedAudioCodecOptions = snapshot.RequestedAudioCodecOptions,
                AppliedVideoCodecOptions = snapshot.AppliedVideoCodecOptions,
                AppliedAudioCodecOptions = snapshot.AppliedAudioCodecOptions,
                VideoCodecOptionsRules = snapshot.RequestedVideoCodecOptionsRules,
                AudioCodecOptionsRules = snapshot.RequestedAudioCodecOptionsRules,
                VideoEnabled = snapshot.RequestedVideoEnabled,
                AudioEnabled = snapshot.RequestedAudioEnabled,
                ForceAdbForward = snapshot.ForceAdbForward,
                PortRange = snapshot.PortRange,
            });

            lock (_sync)
            {
                if (_activeNativeSession is null
                    || !string.Equals(_activeNativeSession.SessionId, snapshot.SessionId, StringComparison.Ordinal))
                {
                    return;
                }

                _activeNativeSession = _activeNativeSession with
                {
                    EncoderObservationCaptured = true,
                };
            }
        }
        catch (Exception ex)
        {
            _errorLog.LogError(
                "Mirrly encoder observations",
                "Не удалось записать подтвержденное encoder-наблюдение.",
                ex,
                details: snapshot.SessionId);
        }
    }

    private static DeviceDisplayInfo MergeDisplayInfo(DeviceDisplayInfo current, DeviceDisplayInfo incoming)
    {
        if (!incoming.IsValid)
        {
            return current;
        }

        return new DeviceDisplayInfo
        {
            Width = incoming.Width,
            Height = incoming.Height,
            DensityDpi = current.DensityDpi,
            Xdpi = current.Xdpi,
            Ydpi = current.Ydpi,
        };
    }

    private async Task<OperationOutcome> SendAndroidKeyOrFallbackAsync(
        string? serial,
        int androidKeycode,
        uint metaState,
        string successMessage,
        Func<string?, CancellationToken, Task<OperationOutcome>> fallback,
        CancellationToken cancellationToken)
    {
        var session = GetNativeSnapshot();
        if (session is not null
            && (string.IsNullOrWhiteSpace(serial)
                || string.Equals(serial, session.Serial, StringComparison.OrdinalIgnoreCase)))
        {
            var downResult = session.Lease.SendKey(androidKeycode, MirrlyNativeKeyAction.Down, metaState);
            var upResult = session.Lease.SendKey(androidKeycode, MirrlyNativeKeyAction.Up, metaState);
            if (downResult == MirrlyNativeResult.Ok && upResult == MirrlyNativeResult.Ok)
            {
                UpdateNativeState("control-key-sent");
                return new OperationOutcome(true, successMessage);
            }

            _errorLog.LogError(
                "Mirrly.Native control",
                $"Native key injection failed: down={downResult}, up={upResult}.",
                details: $"keycode={androidKeycode}; serial={session.Serial}");
        }

        return await fallback(serial, cancellationToken);
    }

    private static bool IsNormalizedCoordinate(float value) =>
        !float.IsNaN(value) &&
        !float.IsInfinity(value) &&
        value >= 0f &&
        value <= 1f;

    private static bool GetSettingBool(
        IReadOnlyDictionary<string, string> settings,
        string key,
        bool defaultValue)
    {
        if (!settings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return bool.TryParse(value, out var parsed) ? parsed : defaultValue;
    }

    private static string? GetSettingValue(
        IReadOnlyDictionary<string, string> settings,
        string key) =>
        settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    private static uint GetSettingUInt32(
        IReadOnlyDictionary<string, string> settings,
        string key,
        uint defaultValue)
    {
        if (!settings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return uint.TryParse(value.Trim(), CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : defaultValue;
    }

    private static uint? GetSettingOptionalUInt32(
        IReadOnlyDictionary<string, string> settings,
        string key)
    {
        if (!settings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return uint.TryParse(value.Trim(), CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static uint ParseBitRate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        var normalized = value.Trim();
        var multiplier = 1u;
        if (normalized.EndsWith("K", StringComparison.OrdinalIgnoreCase))
        {
            multiplier = 1000u;
            normalized = normalized[..^1];
        }
        else if (normalized.EndsWith("M", StringComparison.OrdinalIgnoreCase))
        {
            multiplier = 1000u * 1000u;
            normalized = normalized[..^1];
        }
        else if (normalized.EndsWith("G", StringComparison.OrdinalIgnoreCase))
        {
            multiplier = 1000u * 1000u * 1000u;
            normalized = normalized[..^1];
        }

        if (!uint.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return 0;
        }

        try
        {
            checked
            {
                return parsed * multiplier;
            }
        }
        catch (OverflowException)
        {
            return 0;
        }
    }

    private static uint ResolveAudioOutputBufferMs(
        string normalizedProfileId,
        IReadOnlyDictionary<string, string> settings,
        string? resolvedVideoCodecOptions)
    {
        var defaultValue = string.Equals(normalizedProfileId, "low-latency", StringComparison.OrdinalIgnoreCase)
            ? LowLatencyAudioOutputBufferMs
            : DefaultAudioOutputBufferMs;
        var configuredValue = GetSettingUInt32(settings, "audio_output_buffer", defaultValue);
        if (ContainsBitrateModeOption(resolvedVideoCodecOptions)
                && configuredValue < BitrateModeExperimentAudioOutputBufferMs)
        {
            configuredValue = BitrateModeExperimentAudioOutputBufferMs;
        }

        return ClampAudioOutputBufferMs(configuredValue);
    }

    private static bool ContainsBitrateModeOption(string? codecOptions)
    {
        if (string.IsNullOrWhiteSpace(codecOptions))
        {
            return false;
        }

        return codecOptions
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(static option => option.StartsWith("bitrate-mode:", StringComparison.OrdinalIgnoreCase));
    }

    private static uint ClampAudioOutputBufferMs(uint value)
    {
        if (value < MinAudioOutputBufferMs)
        {
            return MinAudioOutputBufferMs;
        }

        return value > MaxAudioOutputBufferMs ? MaxAudioOutputBufferMs : value;
    }

    private string? ResolveRecordingPath(string? recordingPath)
    {
        if (string.IsNullOrWhiteSpace(recordingPath))
        {
            return null;
        }

        var resolvedPath = Path.GetFullPath(recordingPath, _workspace.BinRoot);
        var parentDirectory = Path.GetDirectoryName(resolvedPath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        return resolvedPath;
    }

    private NativeSessionSnapshot? GetNativeSnapshot()
    {
        lock (_sync)
        {
            return _activeNativeSession;
        }
    }

    private void SetActiveNativeSnapshot(NativeSessionSnapshot snapshot)
    {
        lock (_sync)
        {
            _activeNativeSession = snapshot;
        }
    }

    private void UpdateNativeState(string eventName, MirrlySessionState? state = null)
    {
        lock (_sync)
        {
            if (_activeNativeSession is null)
            {
                return;
            }

            _activeNativeSession = _activeNativeSession with
            {
                LastSeenAt = DateTimeOffset.Now,
                LastEventName = eventName,
                State = state ?? _activeNativeSession.State,
            };
        }
    }

    private NativeSessionSnapshot? RefreshNativeSnapshotWithStats()
    {
        var snapshot = GetNativeSnapshot();
        if (snapshot is null)
        {
            return null;
        }

        MirrlyNativeSessionStats stats;
        try
        {
            if (snapshot.Lease.GetStats(out stats) != MirrlyNativeResult.Ok)
            {
                return snapshot;
            }
        }
        catch (ObjectDisposedException)
        {
            return snapshot;
        }

        lock (_sync)
        {
            if (_activeNativeSession is null
                || !string.Equals(_activeNativeSession.SessionId, snapshot.SessionId, StringComparison.Ordinal))
            {
                return _activeNativeSession;
            }

            _activeNativeSession = _activeNativeSession with
            {
                LastSeenAt = DateTimeOffset.Now,
                Stats = stats,
            };
            return _activeNativeSession;
        }
    }

    private static string BuildNativeStartFailureDetails(
        MirrlyNativeSessionLease lease,
        NativeSessionSnapshot snapshot,
        MirrlyNativeResult startResult)
    {
        MirrlyNativeSessionStats stats;
        try
        {
            if (lease.GetStats(out stats) != MirrlyNativeResult.Ok)
            {
                return $"Mirrly.Native session_start вернул {startResult}. Last event: {snapshot.LastEventName}.";
            }
        }
        catch (ObjectDisposedException)
        {
            return $"Mirrly.Native session_start вернул {startResult}, но session lease уже был закрыт. Last event: {snapshot.LastEventName}.";
        }

        return string.Join(
            " ",
            $"Mirrly.Native session_start вернул {startResult}.",
            $"Last event: {snapshot.LastEventName}.",
            $"Video={stats.VideoFramesRendered}/{stats.VideoFramesDecoded}.",
            $"AudioPackets={stats.AudioPacketsDecoded}.",
            $"AudioUnderruns={stats.AudioRendererUnderruns}.",
            $"AudioSyncCorrections={stats.AudioSyncCorrectionCount}.",
            $"AvgAudioLatencyMs={stats.AverageAudioLatencyMs}.",
            $"CurrentAudioLatencyMs={stats.CurrentAudioLatencyMs}.");
    }

    private void LogNativeFaultDiagnostics(string eventName)
    {
        var snapshot = RefreshNativeSnapshotWithStats();
        if (snapshot is null)
        {
            return;
        }

        var stats = snapshot.Stats;
        var details = string.Join(
            "; ",
            [
                $"session={snapshot.SessionId}",
                $"serial={snapshot.Serial}",
                $"profile={snapshot.ProfileId}",
                $"lastEvent={snapshot.LastEventName}",
                $"videoFramesDecoded={stats.VideoFramesDecoded.ToString(CultureInfo.InvariantCulture)}",
                $"videoFramesRendered={stats.VideoFramesRendered.ToString(CultureInfo.InvariantCulture)}",
                $"audioPacketsDecoded={stats.AudioPacketsDecoded.ToString(CultureInfo.InvariantCulture)}",
                $"audioFramesRendered={stats.AudioFramesRendered.ToString(CultureInfo.InvariantCulture)}",
                $"audioFramesDropped={stats.AudioFramesDropped.ToString(CultureInfo.InvariantCulture)}",
                $"audioRendererUnderruns={stats.AudioRendererUnderruns.ToString(CultureInfo.InvariantCulture)}",
                $"audioDeviceReopenCount={stats.AudioDeviceReopenCount.ToString(CultureInfo.InvariantCulture)}",
                $"audioSyncCorrectionCount={stats.AudioSyncCorrectionCount.ToString(CultureInfo.InvariantCulture)}",
                $"controlMessagesSent={stats.ControlMessagesSent.ToString(CultureInfo.InvariantCulture)}",
                $"avgVideoLatencyMs={stats.AverageVideoLatencyMs.ToString(CultureInfo.InvariantCulture)}",
                $"avgAudioLatencyMs={stats.AverageAudioLatencyMs.ToString(CultureInfo.InvariantCulture)}",
                $"currentAudioLatencyMs={stats.CurrentAudioLatencyMs.ToString(CultureInfo.InvariantCulture)}",
                $"maxAudioLatencyMs={stats.MaxAudioLatencyMs.ToString(CultureInfo.InvariantCulture)}"
            ]);

        _errorLog.LogError(
            "Mirrly.Native session",
            $"Native session faulted after unexpected runtime event: {eventName}.",
            details: details);
    }

    private bool TryCloseNativeSession()
    {
        NativeSessionSnapshot? snapshot;
        lock (_sync)
        {
            snapshot = _activeNativeSession;
            _activeNativeSession = null;
        }

        if (snapshot is null)
        {
            return false;
        }

        snapshot.Lease.Dispose();
        return true;
    }

    private static string NormalizeProfileId(string? profileId) =>
        MirrlyProfileCatalog.Normalize(profileId);

    private static string GetProfileLabel(string normalizedProfileId) =>
        MirrlyProfileCatalog.GetUserLabel(normalizedProfileId);

    private string BuildNativeLaunchTranscript(
        MirrlyProfileSnapshot profileSnapshot,
        NativeLaunchAttempt attempt,
        NativeScrcpyAssets nativeAssets,
        NativeSessionSnapshot snapshot,
        MirrlyNativeResult createResult,
        MirrlyNativeResult startResult,
        IReadOnlyList<string> previousFailures)
    {
        var options = attempt.Options;
        var stats = snapshot.Stats;
        var lines = new List<string>
        {
            "Журнал запуска Mirrly.Native",
            "============================",
            "Статус: экран телефона поднят внутри Mirrly.exe через Mirrly.Native.",
            $"Профиль: {profileSnapshot.DisplayName} ({profileSnapshot.ProfileId})",
            $"Настройки: {profileSnapshot.MergeDescription}",
            $"ADB serial: {options.Serial}",
            $"Session: {snapshot.SessionId}",
            string.Empty,
            "Цепочка запуска:",
            "1. UI Mirrly выбрал продуктовый профиль.",
            "2. Managed session layer собрал настройки Mirrly и compatibility-ключи.",
            "3. Mirrly настроил ADB окружение для выбранного server port.",
            "4. Mirrly.Native получил adb.exe, scrcpy-server, опции профиля и callbacks.",
            "5. Mirrly.Native запустил Android server, demux/decode, WASAPI audio, D3D surface и control plane.",
            string.Empty,
            "Внешние launch-скрипты:",
            "не используются; их ответственность теперь внутри app session layer.",
            string.Empty,
            "Native DLL:",
            _nativeLibrary.LibraryPath,
            string.Empty,
            "Launch safety:",
            $"attempt={attempt.Label}",
            $"strategy={attempt.Description}",
            string.Empty,
            "ADB:",
            $"{nativeAssets.AdbPath} -P {_adbServerPort.ToString(CultureInfo.InvariantCulture)} -s {options.Serial}",
            $"ADB_SERVER_SOCKET=tcp:127.0.0.1:{_adbServerPort.ToString(CultureInfo.InvariantCulture)}",
            string.Empty,
            "Android server:",
            nativeAssets.ServerJarPath,
            string.IsNullOrWhiteSpace(snapshot.ServerDeviceName)
                ? "[server] INFO: Device: waiting for native server info"
                : $"[server] INFO: Device: {snapshot.ServerDeviceName}",
            string.Empty,
        };

        if (previousFailures.Count > 0)
        {
            lines.Add("Предыдущие неудачные попытки:");
            lines.AddRange(previousFailures);
            lines.Add(string.Empty);
        }

        lines.AddRange(
        [
            "Опции сессии:",
            $"video.enabled={FormatBool(options.VideoEnabled)}",
            $"audio.enabled={FormatBool(options.AudioEnabled)}",
            $"control.enabled={FormatBool(options.ControlEnabled)}",
            $"video.codec={FormatValue(options.VideoCodec, "h264")}",
            $"video.codec.negotiated={FormatValue(snapshot.NegotiatedVideoCodec, "pending")}",
            $"video.codec_options={FormatValue(options.VideoCodecOptions, "default")}",
            $"video.codec_options.source={FormatValue(options.VideoCodecOptionsSource, "default")}",
            $"video.codec_options.rules={FormatValue(options.VideoCodecOptionsRules, "none")}",
            $"video.encoder={FormatValue(options.VideoEncoder, "default")}",
            $"video.encoder.source={FormatValue(options.VideoEncoderSource, "default")}",
            $"video.encoder.selected={FormatValue(snapshot.VideoEncoderName, "pending")}",
            $"video.codec_options.applied={FormatValue(snapshot.AppliedVideoCodecOptions, "pending")}",
            $"video.bit_rate={options.VideoBitRate.ToString(CultureInfo.InvariantCulture)}",
            $"video.max_fps={FormatValue(options.MaxFps, "default")}",
            $"audio.codec={FormatValue(options.AudioCodec, "opus")}",
            $"audio.codec.negotiated={FormatValue(snapshot.NegotiatedAudioCodec, "pending")}",
            $"audio.source={FormatValue(options.AudioSource, "default")}",
            $"audio.codec_options={FormatValue(options.AudioCodecOptions, "default")}",
            $"audio.codec_options.source={FormatValue(options.AudioCodecOptionsSource, "default")}",
            $"audio.codec_options.rules={FormatValue(options.AudioCodecOptionsRules, "none")}",
            $"audio.encoder={FormatValue(options.AudioEncoder, "default")}",
            $"audio.encoder.source={FormatValue(options.AudioEncoderSource, "default")}",
            $"audio.encoder.selected={FormatValue(snapshot.AudioEncoderName, "pending")}",
            $"audio.codec_options.applied={FormatValue(snapshot.AppliedAudioCodecOptions, "pending")}",
            $"audio.bit_rate={options.AudioBitRate.ToString(CultureInfo.InvariantCulture)}",
            $"audio.output_device={FormatValue(options.AudioOutputDevice, "default")}",
            $"audio.output_buffer_ms={options.AudioOutputBufferMs.ToString(CultureInfo.InvariantCulture)}",
            $"audio.volume_percent={options.AudioVolumePercent.ToString(CultureInfo.InvariantCulture)}",
            $"audio.muted={FormatBool(options.AudioMuted)}",
            $"transport.force_adb_forward={FormatBool(options.ForceAdbForward)}",
            $"transport.port_range={FormatValue(options.PortRange, "default")}",
            $"device.screen_off_timeout_s={(options.ScreenOffTimeoutSeconds?.ToString(CultureInfo.InvariantCulture) ?? "default")}",
            string.IsNullOrWhiteSpace(options.RecordingPath)
                ? "recording.path=disabled"
                : $"recording.path={options.RecordingPath}",
            $"recording.format={FormatValue(options.RecordingFormat, "auto")}",
            string.Empty,
            "Результат native запуска:",
            $"session_create={createResult}",
            $"session_start={startResult}",
            $"last_event={snapshot.LastEventName}",
            $"state={snapshot.State}",
        ]);

        if (snapshot.DisplayInfo.IsValid)
        {
            lines.Add($"display={snapshot.DisplayInfo.ResolutionText}");
        }

        lines.AddRange(new[]
        {
            $"video_frames={stats.VideoFramesRendered.ToString(CultureInfo.InvariantCulture)}/{stats.VideoFramesDecoded.ToString(CultureInfo.InvariantCulture)}",
            $"audio_packets={stats.AudioPacketsDecoded.ToString(CultureInfo.InvariantCulture)}",
            $"audio_frames={stats.AudioFramesRendered.ToString(CultureInfo.InvariantCulture)} rendered, {stats.AudioFramesDropped.ToString(CultureInfo.InvariantCulture)} dropped",
            $"audio_underruns={stats.AudioRendererUnderruns.ToString(CultureInfo.InvariantCulture)}",
            $"audio_sync_corrections={stats.AudioSyncCorrectionCount.ToString(CultureInfo.InvariantCulture)}",
            $"audio_latency_ms=current {stats.CurrentAudioLatencyMs.ToString(CultureInfo.InvariantCulture)}, average {stats.AverageAudioLatencyMs.ToString(CultureInfo.InvariantCulture)}, max {stats.MaxAudioLatencyMs.ToString(CultureInfo.InvariantCulture)}",
        });

        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatBool(bool value) => value ? "true" : "false";

    private static string FormatValue(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string ComputeNativeSessionId(string serial, string profileId)
    {
        var payload = $"{serial}|{profileId}|native";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return $"native-{Convert.ToHexString(bytes[..8]).ToLowerInvariant()}";
    }

    private NativeScrcpyAssets ResolveNativeScrcpyAssets()
    {
        foreach (var root in EnumerateNativeAssetProbeRoots())
        {
            var binRoot = Path.Combine(root, "_bin", "scrcpy");
            var adbPath = Path.Combine(binRoot, "adb.exe");
            var serverJarPath = Path.Combine(binRoot, "scrcpy-server");
            if (File.Exists(adbPath) && File.Exists(serverJarPath))
            {
                return new NativeScrcpyAssets(adbPath, serverJarPath);
            }
        }

        return new NativeScrcpyAssets(_workspace.AdbPath, _workspace.ScrcpyServerPath);
    }

    private IEnumerable<string> EnumerateNativeAssetProbeRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in EnumerateNativeAssetProbeRootsCore())
        {
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root) && seen.Add(root))
            {
                yield return root;
            }
        }
    }

    private IEnumerable<string> EnumerateNativeAssetProbeRootsCore()
    {
        var current = new DirectoryInfo(Path.GetDirectoryName(_nativeLibrary.LibraryPath) ?? _workspace.RootPath);
        while (current is not null)
        {
            yield return current.FullName;

            var nestedDevRoot = Path.Combine(current.FullName, "_dev");
            if (Directory.Exists(nestedDevRoot))
            {
                yield return nestedDevRoot;
            }

            current = current.Parent;
        }

        yield return _workspace.RootPath;
    }

    private void ConfigureNativeAdbEnvironment()
    {
        var port = _adbServerPort.ToString(CultureInfo.InvariantCulture);
        Environment.SetEnvironmentVariable("ADB_SERVER_PORT", port);
        Environment.SetEnvironmentVariable("ANDROID_ADB_SERVER_PORT", port);
        Environment.SetEnvironmentVariable("ADB_SERVER_SOCKET", $"tcp:127.0.0.1:{port}");
    }

    private readonly record struct NativeLaunchAttemptResult(
        bool NativeStarted,
        LaunchOutcome Outcome,
        string FailureReason)
    {
        public static NativeLaunchAttemptResult Started(LaunchOutcome outcome) =>
            new(true, outcome, string.Empty);

        public static NativeLaunchAttemptResult Failed(string reason) =>
            new(false, new LaunchOutcome(false, "Mirrly.Native headless session не стартовал."), reason);
    }

    private readonly record struct NativeLaunchAttempt(
        string Label,
        string Description,
        MirrlyNativeSessionOptions Options);

    private readonly record struct NativeScrcpyAssets(string AdbPath, string ServerJarPath);

    private sealed record NativeSessionSnapshot(
        string SessionId,
        string Serial,
        string ProfileId,
        string ProfileLabel,
        DateTimeOffset StartedAt,
        DateTimeOffset LastSeenAt,
        MirrlySessionState State,
        DeviceDisplayInfo DisplayInfo,
        MirrlyNativeSessionStats Stats,
        MirrlyNativeSessionLease Lease,
        string ServerDeviceName,
        string RequestedVideoCodec,
        string RequestedAudioCodec,
        string RequestedVideoCodecOptions,
        string RequestedAudioCodecOptions,
        string RequestedVideoCodecOptionsRules,
        string RequestedAudioCodecOptionsRules,
        bool RequestedVideoEnabled,
        bool RequestedAudioEnabled,
        bool ForceAdbForward,
        string PortRange,
        string NegotiatedVideoCodec,
        string NegotiatedAudioCodec,
        string VideoEncoderName,
        string AudioEncoderName,
        string AppliedVideoCodecOptions,
        string AppliedAudioCodecOptions,
        bool EncoderObservationCaptured,
        string LastEventName);
}
