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
    private readonly IMirrlyNativeLibrary _nativeLibrary;
    private readonly ISessionManager _compatibilityFallback;
    private readonly IProfileResolver _profileResolver;
    private readonly ErrorLogService _errorLog;
    private readonly EncoderObservationLogService _encoderObservations;
    private readonly int _adbServerPort;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _launchGate = new(1, 1);
    private readonly SemaphoreSlim _diagnosticGate = new(1, 1);

    private NativeSessionSnapshot? _activeNativeSession;
    private NativeSessionSnapshot? _pendingNativeSession;
    private NativeSessionSnapshot? _activeDiagnosticSession;
    private NativeSessionSnapshot? _pendingDiagnosticSession;

    public MirrlyNativeSessionManager(
        WorkspaceContext workspace,
        IMirrlyNativeLibrary nativeLibrary,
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
            return File.Exists(_workspace.ScrcpyPath)
                ? await _compatibilityFallback.LaunchProfileAsync(profileId, serial, cancellationToken)
                : new LaunchOutcome(false, "Выберите подключённый Android-телефон перед запуском трансляции.");
        }

        await _launchGate.WaitAsync(cancellationToken);
        try
        {
            TryCloseDiagnosticSessionForSerial(serial);
            var nativeResult = await Task.Run(
                () => TryLaunchNative(profileId, serial, diagnosticScenario: null, cancellationToken),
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

            if (!File.Exists(_workspace.ScrcpyPath) || HasRunningNativeSession())
            {
                var preservedExistingSession = HasRunningNativeSession();
                return nativeResult.Outcome with
                {
                    Message = preservedExistingSession
                        ? "Новый профиль не запустился; предыдущая рабочая трансляция сохранена."
                        : "Mirrly.Native не смог запустить трансляцию даже в безопасном режиме.",
                    CommandText = _nativeLibrary.LibraryPath,
                    ConsoleText = string.Join(
                        Environment.NewLine + Environment.NewLine,
                        new[]
                        {
                            nativeResult.FailureReason,
                            preservedExistingSession
                                ? "Активная native-сессия осталась работать без перерыва."
                                : "Portable runtime работает через Mirrly.Native без внешнего scrcpy.exe."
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

        if (HasUserSessionOnSerial(serial, out var conflictingUserSession))
        {
            return new LaunchOutcome(
                false,
                $"На устройстве {serial} уже идёт пользовательская трансляция («{conflictingUserSession!.ProfileLabel}»). Остановите её или подтвердите временную паузу с автовосстановлением перед запуском диагностики.",
                CommandText: _nativeLibrary.LibraryPath);
        }

        await _diagnosticGate.WaitAsync(cancellationToken);
        try
        {
            if (HasUserSessionOnSerial(serial, out conflictingUserSession))
            {
                return new LaunchOutcome(
                    false,
                    $"На устройстве {serial} уже идёт пользовательская трансляция («{conflictingUserSession!.ProfileLabel}»). Остановите её или подтвердите временную паузу с автовосстановлением перед запуском диагностики.",
                    CommandText: _nativeLibrary.LibraryPath);
            }

            var nativeResult = await Task.Run(
                () => TryLaunchNative(scenario.ProfileId, serial, scenario, cancellationToken),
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
            _diagnosticGate.Release();
        }
    }

    public Task<MirrlySessionInfo?> GetActiveSessionAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = RefreshNativeSnapshotWithStats(isDiagnostic: false);
        if (snapshot?.State == MirrlySessionState.Faulted)
        {
            TryCloseNativeSession(isDiagnostic: false);
            return _compatibilityFallback.GetActiveSessionAsync(cancellationToken);
        }

        if (snapshot is not null)
        {
            return Task.FromResult<MirrlySessionInfo?>(MapSnapshotToSessionInfo(snapshot));
        }

        return _compatibilityFallback.GetActiveSessionAsync(cancellationToken);
    }

    public Task<MirrlySessionInfo?> GetActiveDiagnosticSessionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = RefreshNativeSnapshotWithStats(isDiagnostic: true);
        if (snapshot?.State == MirrlySessionState.Faulted)
        {
            TryCloseNativeSession(isDiagnostic: true);
            return Task.FromResult<MirrlySessionInfo?>(null);
        }

        return Task.FromResult<MirrlySessionInfo?>(
            snapshot is null ? null : MapSnapshotToSessionInfo(snapshot));
    }

    public Task<bool> BringActiveSessionToFrontAsync(CancellationToken cancellationToken = default)
    {
        if (GetNativeSnapshot(isDiagnostic: false) is not null)
        {
            return Task.FromResult(false);
        }

        return _compatibilityFallback.BringActiveSessionToFrontAsync(cancellationToken);
    }

    public Task<bool> CloseActiveSessionAsync(CancellationToken cancellationToken = default)
    {
        if (TryCloseNativeSession(isDiagnostic: false))
        {
            return Task.FromResult(true);
        }

        return _compatibilityFallback.CloseActiveSessionAsync(cancellationToken);
    }

    public Task<bool> CloseDiagnosticSessionAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(TryCloseNativeSession(isDiagnostic: true));
    }

    public Task<OperationOutcome> SetVideoSurfaceAsync(
        MirrlyVideoSurfaceInfo surface,
        CancellationToken cancellationToken = default)
    {
        var session = GetNativeSnapshot(isDiagnostic: false);
        if (session is null)
        {
            return _compatibilityFallback.SetVideoSurfaceAsync(surface, cancellationToken);
        }

        return SetVideoSurfaceForSessionAsync(session, surface);
    }

    public Task<OperationOutcome> SetDiagnosticVideoSurfaceAsync(
        MirrlyVideoSurfaceInfo surface,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var session = GetNativeSnapshot(isDiagnostic: true);
        if (session is null)
        {
            return Task.FromResult(new OperationOutcome(false, "Диагностическая сессия не активна."));
        }

        return SetVideoSurfaceForSessionAsync(session, surface);
    }

    public Task<OperationOutcome> ResizeVideoSurfaceAsync(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale,
        CancellationToken cancellationToken = default)
    {
        var session = GetNativeSnapshot(isDiagnostic: false);
        if (session is null)
        {
            return _compatibilityFallback.ResizeVideoSurfaceAsync(
                pixelWidth,
                pixelHeight,
                rasterizationScale,
                cancellationToken);
        }

        return ResizeVideoSurfaceForSessionAsync(session, pixelWidth, pixelHeight, rasterizationScale);
    }

    public Task<OperationOutcome> ResizeDiagnosticVideoSurfaceAsync(
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var session = GetNativeSnapshot(isDiagnostic: true);
        if (session is null)
        {
            return Task.FromResult(new OperationOutcome(false, "Диагностическая сессия не активна."));
        }

        return ResizeVideoSurfaceForSessionAsync(session, pixelWidth, pixelHeight, rasterizationScale);
    }

    public async Task<MirrlySuspendedUserSession?> GetConflictingUserSessionAsync(
        string? serial,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return null;
        }

        if (HasUserSessionOnSerial(serial, out var nativeConflict) && nativeConflict is not null)
        {
            return new MirrlySuspendedUserSession(
                nativeConflict.SessionId,
                nativeConflict.Serial,
                nativeConflict.ProfileId,
                nativeConflict.ProfileLabel);
        }

        var compatibilitySession = await _compatibilityFallback.GetActiveSessionAsync(cancellationToken);
        if (compatibilitySession is not null &&
            AreSerialsEquivalent(compatibilitySession.Serial, serial))
        {
            return new MirrlySuspendedUserSession(
                compatibilitySession.SessionId,
                compatibilitySession.Serial,
                compatibilitySession.ProfileId,
                compatibilitySession.ProfileLabel);
        }

        return null;
    }

    public async Task<MirrlySuspendedUserSession?> SuspendUserSessionForDiagnosticsAsync(
        string? serial,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            return null;
        }

        await _launchGate.WaitAsync(cancellationToken);
        try
        {
            NativeSessionSnapshot? suspendedNative = null;
            lock (_sync)
            {
                if (_activeNativeSession is { State: MirrlySessionState.Running or MirrlySessionState.Starting } active &&
                    AreSerialsEquivalent(active.Serial, serial))
                {
                    suspendedNative = active;
                    _activeNativeSession = null;
                }
            }

            if (suspendedNative is not null)
            {
                suspendedNative.Lease.Dispose();
                return new MirrlySuspendedUserSession(
                    suspendedNative.SessionId,
                    suspendedNative.Serial,
                    suspendedNative.ProfileId,
                    suspendedNative.ProfileLabel);
            }

            var compatibilitySession = await _compatibilityFallback.GetActiveSessionAsync(cancellationToken);
            if (compatibilitySession is not null &&
                AreSerialsEquivalent(compatibilitySession.Serial, serial))
            {
                var closed = await _compatibilityFallback.CloseActiveSessionAsync(cancellationToken);
                if (closed)
                {
                    return new MirrlySuspendedUserSession(
                        compatibilitySession.SessionId,
                        compatibilitySession.Serial,
                        compatibilitySession.ProfileId,
                        compatibilitySession.ProfileLabel);
                }
            }

            return null;
        }
        finally
        {
            _launchGate.Release();
        }
    }

    public async Task<MirrlyDiagnosticRestoreResult> RestoreUserSessionAfterDiagnosticsAsync(
        MirrlySuspendedUserSession? suspendedSession,
        CancellationToken cancellationToken = default)
    {
        if (suspendedSession is null)
        {
            return new MirrlyDiagnosticRestoreResult(false, false, string.Empty);
        }

        TryCloseNativeSession(isDiagnostic: true);

        if (HasRunningNativeSession())
        {
            return new MirrlyDiagnosticRestoreResult(
                Attempted: false,
                Restored: true,
                Message: "Пользовательская трансляция уже активна.");
        }

        var outcome = await LaunchProfileAsync(
            suspendedSession.ProfileId,
            suspendedSession.Serial,
            cancellationToken);

        if (outcome.Succeeded)
        {
            return new MirrlyDiagnosticRestoreResult(
                Attempted: true,
                Restored: true,
                Message: $"Предыдущая трансляция «{suspendedSession.ProfileLabel}» автоматически восстановлена.",
                LaunchOutcome: outcome);
        }

        _errorLog.LogError(
            "Mirrly.Native diagnostics restore",
            $"Не удалось автоматически восстановить профиль «{suspendedSession.ProfileId}» после диагностики: {outcome.Message}",
            details: $"serial={suspendedSession.Serial}; session={suspendedSession.SessionId}");

        return new MirrlyDiagnosticRestoreResult(
            Attempted: true,
            Restored: false,
            Message: $"Не удалось автоматически восстановить трансляцию «{suspendedSession.ProfileLabel}»: {outcome.Message}",
            LaunchOutcome: outcome);
    }

    private Task<OperationOutcome> SetVideoSurfaceForSessionAsync(
        NativeSessionSnapshot session,
        MirrlyVideoSurfaceInfo surface)
    {
        if (!surface.IsValid)
        {
            return Task.FromResult(new OperationOutcome(
                false,
                "Native video surface некорректен: нет target, размера или DPI scale."));
        }

        var result = session.Lease.SetSurface(surface);
        if (result == MirrlyNativeResult.Ok)
        {
            UpdateNativeState(
                session.SessionId,
                surface.Kind == MirrlyVideoSurfaceKind.None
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

    private Task<OperationOutcome> ResizeVideoSurfaceForSessionAsync(
        NativeSessionSnapshot session,
        int pixelWidth,
        int pixelHeight,
        float rasterizationScale)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0 || rasterizationScale <= 0)
        {
            return Task.FromResult(new OperationOutcome(
                false,
                "Native video surface resize некорректен: размер или DPI scale меньше нуля."));
        }

        var result = session.Lease.ResizeSurface(pixelWidth, pixelHeight, rasterizationScale);
        if (result == MirrlyNativeResult.Ok)
        {
            UpdateNativeState(session.SessionId, "surface-resized");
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

    private static MirrlySessionInfo MapSnapshotToSessionInfo(NativeSessionSnapshot snapshot) =>
        new()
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
        };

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
            UpdateNativeState(session.SessionId, "control-text-sent");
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
            UpdateNativeState(session.SessionId, "control-pointer-sent");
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
            UpdateNativeState(session.SessionId, "control-scroll-sent");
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
                UpdateNativeState(session.SessionId, blank ? "display-off" : "display-on");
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
        MirrlyDiagnosticScenario? diagnosticScenario = null,
        CancellationToken cancellationToken = default)
    {
        var isDiagnostic = diagnosticScenario is not null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (isDiagnostic && HasUserSessionOnSerial(serial, out var initialConflict))
            {
                return NativeLaunchAttemptResult.Failed(BuildDiagnosticConflictMessage(serial, initialConflict!));
            }

            var normalizedProfileId = NormalizeProfileId(profileId);
            var profileSnapshot = _profileResolver
                .GetProfileSnapshotAsync(normalizedProfileId, cancellationToken)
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

            var attempts = BuildNativeLaunchAttempts(options, allowCodecFallback: diagnosticScenario is null);
            TryCloseDeadNativeSession(isDiagnostic);

            var failureLog = new List<string>();

            foreach (var attempt in attempts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (isDiagnostic && HasUserSessionOnSerial(serial, out var preCreateConflict))
                {
                    return NativeLaunchAttemptResult.Failed(BuildDiagnosticConflictMessage(serial, preCreateConflict!));
                }

                var candidateSessionId = ComputeNativeSessionId(serial, sessionIdProfileKey);
                var callbacks = new MirrlyNativeCallbacks
                {
                    OnLog = (level, message) => HandleNativeLog(candidateSessionId, level, message),
                    OnClipboard = text => HandleNativeClipboard(candidateSessionId, text),
                    OnSessionEvent = eventName => HandleNativeSessionEvent(candidateSessionId, eventName),
                };

                var createResult = _nativeLibrary.CreateSession(attempt.Options, callbacks, out var lease);
                if (createResult != MirrlyNativeResult.Ok || lease is null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var createFailure = $"[{attempt.Label}] Mirrly.Native session_create вернул {createResult}.";
                    failureLog.Add(createFailure);
                    continue;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    lease.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var candidateSnapshot = new NativeSessionSnapshot(
                    SessionId: candidateSessionId,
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

                SetPendingNativeSnapshot(candidateSnapshot, isDiagnostic);

                MirrlyNativeResult startResult;
                using (cancellationToken.Register(
                    static state =>
                    {
                        var activeLease = (IMirrlyNativeSessionLease)state!;
                        try
                        {
                            activeLease.Stop();
                        }
                        catch (ObjectDisposedException)
                        {
                            // Lease may already be disposed if start completed concurrently.
                        }
                    },
                    lease))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    startResult = lease.Start();
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    var cancelledPending = ClearPendingNativeSnapshot(candidateSessionId, isDiagnostic);
                    (cancelledPending?.Lease ?? lease).Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (startResult != MirrlyNativeResult.Ok)
                {
                    var latestPending = ClearPendingNativeSnapshot(candidateSessionId, isDiagnostic) ?? candidateSnapshot;
                    var failureDetails = $"[{attempt.Label}] {BuildNativeStartFailureDetails(lease, latestPending, startResult)}";
                    failureLog.Add(failureDetails);
                    lease.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                    continue;
                }

                if (!TryPromotePendingNativeSession(
                    candidateSnapshot,
                    isDiagnostic,
                    out var promotedSnapshot,
                    out var previousSession,
                    out var promoteConflict))
                {
                    lease.Dispose();
                    return NativeLaunchAttemptResult.Failed(BuildDiagnosticConflictMessage(serial, promoteConflict!));
                }

                previousSession?.Lease.Dispose();

                var startedSnapshot = RefreshSnapshotByIdWithStats(promotedSnapshot.SessionId) ?? promotedSnapshot;
                TryCaptureEncoderObservation(promotedSnapshot.SessionId);
                var launchMessage = diagnosticScenario is not null
                    ? $"Диагностика подняла сценарий внутри вкладки: {diagnosticScenario.Label}."
                    : attempt.Label switch
                    {
                        "safe-video-only" => "Mirrly.Native поднял экран телефона в безопасном режиме (h264 без аудио).",
                        "requested" => "Mirrly.Native поднял экран телефона внутри приложения.",
                        _ => "Mirrly.Native поднял экран телефона в безопасном режиме (native fallback)."
                    };

                return NativeLaunchAttemptResult.Started(new LaunchOutcome(
                    true,
                    launchMessage,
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            DisposePendingNativeSession(isDiagnostic);
            throw;
        }
        catch (Exception ex)
        {
            DisposePendingNativeSession(isDiagnostic);
            return NativeLaunchAttemptResult.Failed($"Mirrly.Native не стартовал: {ex.Message}");
        }
    }

    internal static IReadOnlyList<NativeLaunchAttempt> BuildNativeLaunchAttempts(
        MirrlyNativeSessionOptions baseOptions,
        bool allowCodecFallback = true)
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

        if (allowCodecFallback && baseOptions.VideoEnabled)
        {
            var safeVideoBitRate = baseOptions.VideoBitRate == 0
                ? 8_000_000u
                : Math.Min(baseOptions.VideoBitRate, 8_000_000u);
            var safeAudioBitRate = baseOptions.AudioEnabled
                ? 128_000u
                : baseOptions.AudioBitRate;

            AddAttempt(
                attempts,
                seenKeys,
                "safe-h264-opus",
                "Встроенный native fallback: стандартные H.264 + Opus (до 8 Мбит/с, 60 FPS) без pinning порта.",
                CloneOptions(
                    baseOptions,
                    videoCodec: "h264",
                    audioCodec: "opus",
                    maxFps: "60",
                    videoBitRate: safeVideoBitRate,
                    audioBitRate: safeAudioBitRate,
                    clearVideoCodecOptions: true,
                    clearAudioCodecOptions: true,
                    clearVideoEncoder: true,
                    clearAudioEncoder: true,
                    clearPortRange: true,
                    forceAdbForward: false));

            if (baseOptions.AudioEnabled)
            {
                AddAttempt(
                    attempts,
                    seenKeys,
                    "safe-video-only",
                    "Последний native fallback: H.264 видеопоток (до 8 Мбит/с, 60 FPS) с отключённым аудио.",
                    CloneOptions(
                        baseOptions,
                        videoCodec: "h264",
                        audioCodec: "opus",
                        maxFps: "60",
                        videoBitRate: safeVideoBitRate,
                        audioBitRate: safeAudioBitRate,
                        clearVideoCodecOptions: true,
                        clearAudioCodecOptions: true,
                        clearVideoEncoder: true,
                        clearAudioEncoder: true,
                        clearPortRange: true,
                        forceAdbForward: false,
                        audioEnabled: false));
            }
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
        string? videoCodec = null,
        string? audioCodec = null,
        string? videoCodecOptions = null,
        string? audioCodecOptions = null,
        string? videoEncoder = null,
        string? audioEncoder = null,
        string? maxFps = null,
        string? portRange = null,
        uint? videoBitRate = null,
        uint? audioBitRate = null,
        bool clearVideoCodecOptions = false,
        bool clearAudioCodecOptions = false,
        bool clearVideoEncoder = false,
        bool clearAudioEncoder = false,
        bool clearPortRange = false,
        bool? forceAdbForward = null,
        bool? audioEnabled = null)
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
            VideoCodec = videoCodec ?? source.VideoCodec,
            AudioCodec = audioCodec ?? source.AudioCodec,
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
            MaxFps = maxFps ?? source.MaxFps,
            PortRange = clearPortRange ? null : portRange ?? source.PortRange,
            VideoBitRate = videoBitRate ?? source.VideoBitRate,
            AudioBitRate = audioBitRate ?? source.AudioBitRate,
            ScreenOffTimeoutSeconds = source.ScreenOffTimeoutSeconds,
            ForceAdbForward = forceAdbForward ?? source.ForceAdbForward,
            AudioOutputDevice = source.AudioOutputDevice,
            AudioOutputBufferMs = source.AudioOutputBufferMs,
            AudioVolumePercent = source.AudioVolumePercent,
            AudioMuted = source.AudioMuted,
            VideoEnabled = source.VideoEnabled,
            AudioEnabled = audioEnabled ?? source.AudioEnabled,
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

    private void HandleNativeLog(string sessionId, MirrlyNativeLogLevel level, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        if (TryParseNativeEncoderLog(message, out var streamKind, out var encoderName))
        {
            UpdateNativeEncoderInfo(sessionId, $"log-{streamKind}-encoder", streamKind, encoderName);
        }

        if (TryParseNativeCodecOptionLog(message, out var optionStreamKind, out var optionDetail))
        {
            UpdateNativeAppliedCodecOptionInfo(sessionId, $"log-{optionStreamKind}-codec-option", optionStreamKind, optionDetail);
        }

        if (level < MirrlyNativeLogLevel.Error)
        {
            return;
        }

        _errorLog.LogError("Mirrly.Native runtime", message, details: _nativeLibrary.LibraryPath);
    }

    private void HandleNativeClipboard(string sessionId, string text)
    {
        if (!UpdateNativeState(sessionId, "clipboard-update"))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            _errorLog.LogError("Mirrly.Native clipboard", "Получено clipboard-событие от native backend.", details: text);
        }
    }

    private void HandleNativeSessionEvent(string sessionId, string eventName)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            return;
        }

        if (TryParseNativeVideoSizeEvent(eventName, out var displayInfo))
        {
            UpdateNativeDisplayInfo(sessionId, eventName, displayInfo);
            return;
        }

        if (TryParseNativeServerDeviceEvent(eventName, out var serverDeviceName))
        {
            UpdateNativeServerDeviceInfo(sessionId, eventName, serverDeviceName);
            return;
        }

        if (TryParseNativeNegotiatedCodecEvent(eventName, out var streamKind, out var codecName))
        {
            UpdateNativeNegotiatedCodecInfo(sessionId, eventName, streamKind, codecName);
            return;
        }

        var faultCause = string.Empty;
        if (string.Equals(eventName, "session-faulted", StringComparison.OrdinalIgnoreCase))
        {
            faultCause = GetSessionSnapshotById(sessionId)?.LastEventName ?? string.Empty;
        }

        var updated = UpdateNativeState(sessionId, eventName, eventName switch
        {
            "session-started" => MirrlySessionState.Running,
            "session-stopped" => MirrlySessionState.Closed,
            "session-faulted" => MirrlySessionState.Faulted,
            _ => null,
        });

        if (updated && string.Equals(eventName, "session-faulted", StringComparison.OrdinalIgnoreCase))
        {
            LogNativeFaultDiagnostics(sessionId, string.IsNullOrWhiteSpace(faultCause) ? eventName : faultCause);
        }
    }

    private void UpdateNativeDisplayInfo(string sessionId, string eventName, DeviceDisplayInfo displayInfo)
    {
        if (!UpdateSessionSnapshot(sessionId, snapshot => snapshot with
        {
            LastSeenAt = DateTimeOffset.Now,
            LastEventName = eventName,
            DisplayInfo = MergeDisplayInfo(snapshot.DisplayInfo, displayInfo),
        }))
        {
            return;
        }

        TryCaptureEncoderObservation(sessionId);
    }

    private void UpdateNativeServerDeviceInfo(string sessionId, string eventName, string serverDeviceName)
    {
        UpdateSessionSnapshot(sessionId, snapshot => snapshot with
        {
            LastSeenAt = DateTimeOffset.Now,
            LastEventName = eventName,
            ServerDeviceName = serverDeviceName,
        });
    }

    private void UpdateNativeNegotiatedCodecInfo(string sessionId, string eventName, string streamKind, string codecName)
    {
        UpdateSessionSnapshot(sessionId, snapshot => snapshot with
        {
            LastSeenAt = DateTimeOffset.Now,
            LastEventName = eventName,
            NegotiatedVideoCodec = string.Equals(streamKind, "video", StringComparison.OrdinalIgnoreCase)
                ? codecName
                : snapshot.NegotiatedVideoCodec,
            NegotiatedAudioCodec = string.Equals(streamKind, "audio", StringComparison.OrdinalIgnoreCase)
                ? codecName
                : snapshot.NegotiatedAudioCodec,
        });
    }

    private void UpdateNativeEncoderInfo(string sessionId, string eventName, string streamKind, string encoderName)
    {
        if (!UpdateSessionSnapshot(sessionId, snapshot => snapshot with
        {
            LastSeenAt = DateTimeOffset.Now,
            LastEventName = eventName,
            VideoEncoderName = string.Equals(streamKind, "video", StringComparison.OrdinalIgnoreCase)
                ? encoderName
                : snapshot.VideoEncoderName,
            AudioEncoderName = string.Equals(streamKind, "audio", StringComparison.OrdinalIgnoreCase)
                ? encoderName
                : snapshot.AudioEncoderName,
        }))
        {
            return;
        }

        TryCaptureEncoderObservation(sessionId);
    }

    private void UpdateNativeAppliedCodecOptionInfo(string sessionId, string eventName, string streamKind, string optionDetail)
    {
        if (!UpdateSessionSnapshot(sessionId, snapshot => snapshot with
        {
            LastSeenAt = DateTimeOffset.Now,
            LastEventName = eventName,
            AppliedVideoCodecOptions = string.Equals(streamKind, "video", StringComparison.OrdinalIgnoreCase)
                ? AppendUniqueDetail(snapshot.AppliedVideoCodecOptions, optionDetail)
                : snapshot.AppliedVideoCodecOptions,
            AppliedAudioCodecOptions = string.Equals(streamKind, "audio", StringComparison.OrdinalIgnoreCase)
                ? AppendUniqueDetail(snapshot.AppliedAudioCodecOptions, optionDetail)
                : snapshot.AppliedAudioCodecOptions,
        }))
        {
            return;
        }

        TryCaptureEncoderObservation(sessionId);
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

    private void TryCaptureEncoderObservation(string sessionId)
    {
        NativeSessionSnapshot? snapshot;
        lock (_sync)
        {
            snapshot = GetActiveSnapshotByIdLocked(sessionId);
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

            UpdateActiveSnapshotById(
                snapshot.SessionId,
                static current => current with { EncoderObservationCaptured = true });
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
            MirrlyNativeResult downResult;
            try
            {
                downResult = session.Lease.SendKey(androidKeycode, MirrlyNativeKeyAction.Down, metaState);
            }
            catch (ObjectDisposedException)
            {
                downResult = MirrlyNativeResult.NotReady;
            }

            if (downResult != MirrlyNativeResult.Ok)
            {
                _errorLog.LogError(
                    "Mirrly.Native control",
                    $"Native key injection failed: down={downResult}, up=skipped.",
                    details: $"keycode={androidKeycode}; serial={session.Serial}");
                return await fallback(serial, cancellationToken);
            }

            MirrlyNativeResult upResult;
            try
            {
                upResult = session.Lease.SendKey(androidKeycode, MirrlyNativeKeyAction.Up, metaState);
                if (upResult != MirrlyNativeResult.Ok)
                {
                    upResult = session.Lease.SendKey(androidKeycode, MirrlyNativeKeyAction.Up, metaState);
                }
            }
            catch (ObjectDisposedException)
            {
                upResult = MirrlyNativeResult.NotReady;
            }

            if (upResult == MirrlyNativeResult.Ok)
            {
                UpdateNativeState(session.SessionId, "control-key-sent");
                return new OperationOutcome(true, successMessage);
            }

            _errorLog.LogError(
                "Mirrly.Native control",
                $"Native key release failed after KeyDown succeeded: down={downResult}, up={upResult}.",
                details: $"keycode={androidKeycode}; serial={session.Serial}");

            return new OperationOutcome(
                false,
                $"Mirrly.Native отправил нажатие клавиши {androidKeycode}, но не смог завершить отпускание ({upResult}); повтор через ADB отменён во избежание дублирования ввода.");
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

    private NativeSessionSnapshot? GetNativeSnapshot(bool isDiagnostic = false)
    {
        lock (_sync)
        {
            return isDiagnostic ? _activeDiagnosticSession : _activeNativeSession;
        }
    }

    private bool HasRunningNativeSession()
    {
        lock (_sync)
        {
            return _activeNativeSession is { State: MirrlySessionState.Running or MirrlySessionState.Starting };
        }
    }

    private bool HasUserSessionOnSerial(string serial, out NativeSessionSnapshot? conflictingSession)
    {
        lock (_sync)
        {
            return HasUserSessionOnSerialLocked(serial, out conflictingSession);
        }
    }

    private bool HasUserSessionOnSerialLocked(string serial, out NativeSessionSnapshot? conflictingSession)
    {
        if (_activeNativeSession is { State: MirrlySessionState.Running or MirrlySessionState.Starting } active &&
            AreSerialsEquivalent(active.Serial, serial))
        {
            conflictingSession = active;
            return true;
        }

        if (_pendingNativeSession is { State: MirrlySessionState.Running or MirrlySessionState.Starting } pending &&
            AreSerialsEquivalent(pending.Serial, serial))
        {
            conflictingSession = pending;
            return true;
        }

        conflictingSession = null;
        return false;
    }

    private static bool AreSerialsEquivalent(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string BuildDiagnosticConflictMessage(string serial, NativeSessionSnapshot conflictingUserSession) =>
        $"На устройстве {serial} уже идёт пользовательская трансляция («{conflictingUserSession.ProfileLabel}»). Остановите её или подтвердите временную паузу с автовосстановлением.";

    private NativeSessionSnapshot? GetActiveSnapshotByIdLocked(string sessionId)
    {
        if (_activeNativeSession is not null
            && string.Equals(_activeNativeSession.SessionId, sessionId, StringComparison.Ordinal))
        {
            return _activeNativeSession;
        }

        if (_activeDiagnosticSession is not null
            && string.Equals(_activeDiagnosticSession.SessionId, sessionId, StringComparison.Ordinal))
        {
            return _activeDiagnosticSession;
        }

        return null;
    }

    private bool UpdateActiveSnapshotById(
        string sessionId,
        Func<NativeSessionSnapshot, NativeSessionSnapshot> updater)
    {
        lock (_sync)
        {
            if (_activeNativeSession is not null
                && string.Equals(_activeNativeSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                _activeNativeSession = updater(_activeNativeSession);
                return true;
            }

            if (_activeDiagnosticSession is not null
                && string.Equals(_activeDiagnosticSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                _activeDiagnosticSession = updater(_activeDiagnosticSession);
                return true;
            }

            return false;
        }
    }

    private NativeSessionSnapshot? GetSessionSnapshotById(string sessionId)
    {
        lock (_sync)
        {
            if (_activeNativeSession is not null
                && string.Equals(_activeNativeSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                return _activeNativeSession;
            }

            if (_pendingNativeSession is not null
                && string.Equals(_pendingNativeSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                return _pendingNativeSession;
            }

            if (_activeDiagnosticSession is not null
                && string.Equals(_activeDiagnosticSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                return _activeDiagnosticSession;
            }

            if (_pendingDiagnosticSession is not null
                && string.Equals(_pendingDiagnosticSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                return _pendingDiagnosticSession;
            }

            return null;
        }
    }

    private void SetPendingNativeSnapshot(NativeSessionSnapshot snapshot, bool isDiagnostic)
    {
        lock (_sync)
        {
            if (isDiagnostic)
            {
                _pendingDiagnosticSession = snapshot;
            }
            else
            {
                _pendingNativeSession = snapshot;
            }
        }
    }

    private NativeSessionSnapshot? ClearPendingNativeSnapshot(string sessionId, bool isDiagnostic)
    {
        lock (_sync)
        {
            var pending = isDiagnostic ? _pendingDiagnosticSession : _pendingNativeSession;
            if (pending is null
                || !string.Equals(pending.SessionId, sessionId, StringComparison.Ordinal))
            {
                return null;
            }

            if (isDiagnostic)
            {
                _pendingDiagnosticSession = null;
            }
            else
            {
                _pendingNativeSession = null;
            }

            return pending;
        }
    }

    private void DisposePendingNativeSession(bool isDiagnostic)
    {
        NativeSessionSnapshot? pending;
        lock (_sync)
        {
            if (isDiagnostic)
            {
                pending = _pendingDiagnosticSession;
                _pendingDiagnosticSession = null;
            }
            else
            {
                pending = _pendingNativeSession;
                _pendingNativeSession = null;
            }
        }

        pending?.Lease.Dispose();
    }

    private bool TryPromotePendingNativeSession(
        NativeSessionSnapshot fallbackSnapshot,
        bool isDiagnostic,
        out NativeSessionSnapshot promotedSnapshot,
        out NativeSessionSnapshot? previousSession,
        out NativeSessionSnapshot? conflictingUserSession)
    {
        lock (_sync)
        {
            if (isDiagnostic && HasUserSessionOnSerialLocked(fallbackSnapshot.Serial, out conflictingUserSession))
            {
                _pendingDiagnosticSession = null;
                previousSession = null;
                promotedSnapshot = fallbackSnapshot;
                return false;
            }

            conflictingUserSession = null;
            previousSession = isDiagnostic ? _activeDiagnosticSession : _activeNativeSession;
            var currentSlotPending = isDiagnostic ? _pendingDiagnosticSession : _pendingNativeSession;
            var currentPending = currentSlotPending is not null
                && string.Equals(currentSlotPending.SessionId, fallbackSnapshot.SessionId, StringComparison.Ordinal)
                ? currentSlotPending
                : fallbackSnapshot;

            promotedSnapshot = currentPending with
            {
                State = MirrlySessionState.Running,
                LastEventName = "session-started",
                LastSeenAt = DateTimeOffset.Now,
            };

            if (isDiagnostic)
            {
                _activeDiagnosticSession = promotedSnapshot;
                _pendingDiagnosticSession = null;
            }
            else
            {
                _activeNativeSession = promotedSnapshot;
                _pendingNativeSession = null;
            }

            return true;
        }
    }

    private void TryCloseDeadNativeSession(bool isDiagnostic)
    {
        NativeSessionSnapshot? deadSnapshot = null;
        lock (_sync)
        {
            var active = isDiagnostic ? _activeDiagnosticSession : _activeNativeSession;
            if (active is { State: MirrlySessionState.Faulted or MirrlySessionState.Closed })
            {
                deadSnapshot = active;
                if (isDiagnostic)
                {
                    _activeDiagnosticSession = null;
                }
                else
                {
                    _activeNativeSession = null;
                }
            }
        }

        deadSnapshot?.Lease.Dispose();
    }

    private void TryCloseDiagnosticSessionForSerial(string serial)
    {
        NativeSessionSnapshot? diagnosticSnapshot = null;
        lock (_sync)
        {
            if (_activeDiagnosticSession is not null &&
                AreSerialsEquivalent(_activeDiagnosticSession.Serial, serial))
            {
                diagnosticSnapshot = _activeDiagnosticSession;
                _activeDiagnosticSession = null;
            }
        }

        diagnosticSnapshot?.Lease.Dispose();
    }

    private bool UpdateSessionSnapshot(
        string sessionId,
        Func<NativeSessionSnapshot, NativeSessionSnapshot> updater)
    {
        lock (_sync)
        {
            if (_activeNativeSession is not null
                && string.Equals(_activeNativeSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                _activeNativeSession = updater(_activeNativeSession);
                return true;
            }

            if (_pendingNativeSession is not null
                && string.Equals(_pendingNativeSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                _pendingNativeSession = updater(_pendingNativeSession);
                return true;
            }

            if (_activeDiagnosticSession is not null
                && string.Equals(_activeDiagnosticSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                _activeDiagnosticSession = updater(_activeDiagnosticSession);
                return true;
            }

            if (_pendingDiagnosticSession is not null
                && string.Equals(_pendingDiagnosticSession.SessionId, sessionId, StringComparison.Ordinal))
            {
                _pendingDiagnosticSession = updater(_pendingDiagnosticSession);
                return true;
            }

            return false;
        }
    }

    private bool UpdateNativeState(string sessionId, string eventName, MirrlySessionState? state = null)
    {
        return UpdateSessionSnapshot(sessionId, snapshot => snapshot with
        {
            LastSeenAt = DateTimeOffset.Now,
            LastEventName = eventName,
            State = state ?? snapshot.State,
        });
    }

    private NativeSessionSnapshot? RefreshNativeSnapshotWithStats(bool isDiagnostic = false)
    {
        var snapshot = GetNativeSnapshot(isDiagnostic);
        return RefreshSnapshotStatsCore(snapshot);
    }

    private NativeSessionSnapshot? RefreshSnapshotByIdWithStats(string sessionId)
    {
        NativeSessionSnapshot? snapshot;
        lock (_sync)
        {
            snapshot = GetActiveSnapshotByIdLocked(sessionId);
        }

        return RefreshSnapshotStatsCore(snapshot);
    }

    private NativeSessionSnapshot? RefreshSnapshotStatsCore(NativeSessionSnapshot? snapshot)
    {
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
            if (_activeNativeSession is not null
                && string.Equals(_activeNativeSession.SessionId, snapshot.SessionId, StringComparison.Ordinal))
            {
                _activeNativeSession = _activeNativeSession with
                {
                    LastSeenAt = DateTimeOffset.Now,
                    Stats = stats,
                };
                return _activeNativeSession;
            }

            if (_activeDiagnosticSession is not null
                && string.Equals(_activeDiagnosticSession.SessionId, snapshot.SessionId, StringComparison.Ordinal))
            {
                _activeDiagnosticSession = _activeDiagnosticSession with
                {
                    LastSeenAt = DateTimeOffset.Now,
                    Stats = stats,
                };
                return _activeDiagnosticSession;
            }

            return null;
        }
    }

    private static string BuildNativeStartFailureDetails(
        IMirrlyNativeSessionLease lease,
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

    private void LogNativeFaultDiagnostics(string sessionId, string eventName)
    {
        var snapshot = RefreshSnapshotByIdWithStats(sessionId);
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

    private bool TryCloseNativeSession(bool isDiagnostic = false)
    {
        NativeSessionSnapshot? snapshot;
        lock (_sync)
        {
            if (isDiagnostic)
            {
                snapshot = _activeDiagnosticSession;
                _activeDiagnosticSession = null;
            }
            else
            {
                snapshot = _activeNativeSession;
                _activeNativeSession = null;
            }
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
        return $"native-{Convert.ToHexString(bytes[..6]).ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..8]}";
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

    internal readonly record struct NativeLaunchAttempt(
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
        IMirrlyNativeSessionLease Lease,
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

internal sealed record MirrlySuspendedUserSession(
    string SessionId,
    string Serial,
    string ProfileId,
    string ProfileLabel);

internal sealed record MirrlyDiagnosticRestoreResult(
    bool Attempted,
    bool Restored,
    string Message,
    LaunchOutcome? LaunchOutcome = null);
