using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mirrly.Models;
using Mirrly.Services;
using System.Text;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;

namespace Mirrly.Pages;

public sealed partial class DiagnosticsPage : Page
{
    private const double DefaultPhoneAspectRatio = 1080d / 2400d;
    private const double MinimumPhoneViewportHeight = 420;
    private const double MaximumPhoneViewportHeight = 1020;
    private const double MinimumPhoneViewportWidth = 220;
    private const double MaximumPhoneViewportWidth = 480;
    private const double PhoneEdgeInset = 8;
    private const double PhoneShellChromeWidth = 10;
    private const double PhoneShellChromeHeight = 42;
    private const int StatsIntervalSeconds = 10;
    private const int GapSeconds = 3;

    private static readonly IReadOnlyList<MirrlyDiagnosticScenario> QuickScenarios =
    [
        new()
        {
            Id = "balance-h264-opus",
            Label = "01 Баланс - h264 + opus",
            ProfileId = "standard",
            VideoCodec = "h264",
            AudioCodec = "opus",
            VideoBitRate = 10_000_000,
            AudioBitRate = 128_000,
            MaxFps = "60",
            AudioOutputBufferMs = 45,
            WhatToCheck = "Обычный повседневный режим. Смотри, чтобы все было спокойно: без хрипов, без заметного отставания и без дерганий."
        },
        new()
        {
            Id = "low-h265-flac-flac0",
            Label = "02 Низкая задержка - h265 + flac FLAC0",
            ProfileId = "low-latency",
            VideoCodec = "h265",
            AudioCodec = "flac",
            VideoBitRate = 6_000_000,
            MaxFps = "120",
            VideoCodecOptions = "max-fps-to-encoder:float=120,i-frame-interval:float=1",
            AudioCodecOptions = "flac-compression-level:int=0",
            AudioOutputBufferMs = 20,
            ForceAdbForward = true,
            WhatToCheck = "Режим на минимальную задержку. Главное здесь ощущение скорости: нет ли хрипов на старте, не отстает ли звук и приятно ли все ощущается."
        },
        new()
        {
            Id = "quality-h265-flac-flac0",
            Label = "03 Максимальное качество - h265 + flac FLAC0",
            ProfileId = "max-quality",
            VideoCodec = "h265",
            AudioCodec = "flac",
            VideoBitRate = 24_000_000,
            MaxFps = "120",
            VideoCodecOptions = "max-fps-to-encoder:float=120",
            AudioCodecOptions = "flac-compression-level:int=0",
            AudioOutputBufferMs = 50,
            WhatToCheck = "Режим на качество. Смотри на чистоту картинки и звука. Более высокая задержка тут допустима."
        },
        new()
        {
            Id = "vbr-guarded-h265-flac",
            Label = "04 VBR guarded - h265 + flac FLAC0",
            ProfileId = "low-latency",
            VideoCodec = "h265",
            AudioCodec = "flac",
            VideoBitRate = 6_000_000,
            MaxFps = "120",
            VideoCodecOptions = "max-fps-to-encoder:float=120,i-frame-interval:float=1,bitrate-mode:int=1",
            AudioCodecOptions = "flac-compression-level:int=0",
            AudioOutputBufferMs = 35,
            ForceAdbForward = true,
            WhatToCheck = "Экспериментальный режим VBR. Сравни с обычным вариантом: стало ли чище по звуку и не стало ли хуже по плавности."
        },
        new()
        {
            Id = "cbr-guarded-h265-flac",
            Label = "05 CBR guarded - h265 + flac FLAC0",
            ProfileId = "low-latency",
            VideoCodec = "h265",
            AudioCodec = "flac",
            VideoBitRate = 6_000_000,
            MaxFps = "120",
            VideoCodecOptions = "max-fps-to-encoder:float=120,i-frame-interval:float=1,bitrate-mode:int=2",
            AudioCodecOptions = "flac-compression-level:int=0",
            AudioOutputBufferMs = 35,
            ForceAdbForward = true,
            WhatToCheck = "Экспериментальный режим CBR. Сравни с обычным вариантом: стало ли чище по звуку и не стало ли хуже по плавности."
        },
    ];

    private static readonly IReadOnlyList<MirrlyDiagnosticScenario> FullAdditions =
    [
        new()
        {
            Id = "low-h265-raw",
            Label = "06 Низкая задержка aggressive - h265 + raw",
            ProfileId = "low-latency",
            VideoCodec = "h265",
            AudioCodec = "raw",
            VideoBitRate = 6_000_000,
            MaxFps = "120",
            VideoCodecOptions = "max-fps-to-encoder:float=120,i-frame-interval:float=1",
            AudioOutputBufferMs = 20,
            ForceAdbForward = true,
            WhatToCheck = "Очень агрессивный режим. Смотри, стало ли быстрее по ощущению, и не развалилась ли стабильность."
        },
        new()
        {
            Id = "balance-h265-opus",
            Label = "07 Баланс stress - h265 + opus",
            ProfileId = "standard",
            VideoCodec = "h265",
            AudioCodec = "opus",
            VideoBitRate = 10_000_000,
            AudioBitRate = 128_000,
            MaxFps = "60",
            AudioOutputBufferMs = 45,
            WhatToCheck = "Проверка совместимости. Сравни с обычным Балансом: не стало ли хуже по плавности, звуку или стабильности."
        },
    ];

    private readonly StringBuilder _output = new();
    private CancellationTokenSource? _runCancellation;
    private MirrlySessionInfo? _activeSession;
    private string _registeredNativeSurfaceSessionId = string.Empty;
    private IntPtr _nativeVideoSurfaceHandle;
    private WinRT.IObjectReference? _nativeVideoSurfaceObjectReference;
    private NativeSurfaceBounds? _lastNativeSurfaceBounds;
    private bool _isUpdatingSurface;
    private bool _autoStartConsumed;
    private string? _currentRunLogPath;
    private StreamWriter? _runLogWriter;

    public DiagnosticsPage()
    {
        InitializeComponent();
        Loaded += DiagnosticsPage_Loaded;
        LayoutUpdated += DiagnosticsPage_LayoutUpdated;
        UpdatePhoneViewportLayout();
    }

    protected override async void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_runCancellation is not null || _activeSession is not null || _nativeVideoSurfaceHandle != IntPtr.Zero)
        {
            await StopMatrixAsync(closeSession: true);
        }

        ReleaseNativeVideoSurfaceHandle();
    }

    private MirrlyNativeSessionManager? TryGetNativeSessionManager() =>
        App.Platform.Sessions as MirrlyNativeSessionManager;

    private async void DiagnosticsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (OutputTextBox.Text.Length == 0)
        {
            AppendOutput("Готово к проверке. Выберите матрицу и нажмите «Запустить».");
        }

        UpdatePhoneViewportLayout();
        ApplyLaunchOptions();
        await TryAutoStartFromLaunchOptionsAsync();
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        await StartMatrixAsync(autoStarted: false, allowPauseActiveUserSession: false);
    }

    private async void ConfirmPauseAndStartButton_Click(object sender, RoutedEventArgs e)
    {
        await StartMatrixAsync(autoStarted: false, allowPauseActiveUserSession: true);
    }

    private void ActiveSessionConflictBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        sender.Visibility = Visibility.Collapsed;
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_runCancellation is not null)
        {
            _runCancellation.Cancel();
        }

        await StopMatrixAsync(closeSession: true, clearCancellation: false);
    }

    private async Task RunScenarioAsync(
        MirrlyNativeSessionManager nativeSessions,
        MirrlyDiagnosticScenario scenario,
        string serial,
        int holdSeconds,
        CancellationToken cancellationToken)
    {
        CurrentScenarioTextBlock.Text = scenario.Label;
        PhonePreviewPlaceholderText.Text = "Запускаю проверку...";
        PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;
        AppendOutput(string.Empty);
        AppendOutput($"Сценарий: {scenario.Label}");
        AppendOutput(scenario.WhatToCheck);

        var outcome = await nativeSessions.LaunchDiagnosticScenarioAsync(scenario, serial, cancellationToken);
        App.LaunchJournal.Record(outcome);
        AppendOutput(outcome.Succeeded
            ? "Сценарий запущен. Mirrly подключил экран и начал проверку."
            : outcome.Message);
        if (!string.IsNullOrWhiteSpace(outcome.ConsoleText))
        {
            AppendOutput(TrimTranscript(outcome.ConsoleText));
        }

        if (!outcome.Succeeded)
        {
            throw new InvalidOperationException(outcome.Message);
        }

        await AttachSurfaceWhenReadyAsync(nativeSessions, cancellationToken);
        await HoldAndSampleAsync(nativeSessions, scenario, holdSeconds, cancellationToken);

        await nativeSessions.SetDiagnosticVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None, cancellationToken);
        ReleaseNativeVideoSurfaceHandle();
        await nativeSessions.CloseDiagnosticSessionAsync(cancellationToken);
        _activeSession = null;

        if (GapSeconds > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(GapSeconds), cancellationToken);
        }
    }

    private async Task StartMatrixAsync(bool autoStarted, bool allowPauseActiveUserSession = false)
    {
        if (_runCancellation is not null)
        {
            return;
        }

        var nativeSessions = TryGetNativeSessionManager();
        if (nativeSessions is null)
        {
            var reason = string.IsNullOrWhiteSpace(App.Platform.SessionBackend.Details)
                ? "Встроенная visual/audio матрица работает только через Mirrly.Native."
                : App.Platform.SessionBackend.Details;
            ShowStatus(
                InfoBarSeverity.Error,
                "Native backend недоступен",
                reason);
            return;
        }

        HideActiveSessionConflictBar();

        var holdSeconds = GetSelectedHoldSeconds();
        var scenarios = GetSelectedScenarios();
        _runCancellation = new CancellationTokenSource();
        _output.Clear();
        OutputTextBox.Text = string.Empty;
        InitializeRunLog(autoStarted, holdSeconds, scenarios.Count);
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        MatrixComboBox.IsEnabled = false;
        HoldSecondsComboBox.IsEnabled = false;
        DiagnosticVideoSurfacePanel.Visibility = Visibility.Visible;
        PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;
        PhonePreviewPlaceholderText.Text = "Подключаю экран телефона...";

        MirrlySuspendedUserSession? suspendedUserSession = null;

        try
        {
            var serial = await ResolveSerialAsync(_runCancellation.Token);
            AppendOutput($"Телефон: {serial}");

            var conflictingSession = await nativeSessions.GetConflictingUserSessionAsync(serial, _runCancellation.Token);
            if (conflictingSession is not null && !autoStarted && !allowPauseActiveUserSession)
            {
                ShowActiveSessionConflictBar(conflictingSession.ProfileLabel);
                ShowStatus(
                    InfoBarSeverity.Warning,
                    "Трансляция не прервана",
                    $"Активна трансляция «{conflictingSession.ProfileLabel}». Подтвердите временную паузу выше, чтобы запустить диагностику.");
                CurrentScenarioTextBlock.Text = "Ожидание подтверждения";
                return;
            }

            if (conflictingSession is not null)
            {
                suspendedUserSession = await nativeSessions.SuspendUserSessionForDiagnosticsAsync(serial, _runCancellation.Token);
                if (suspendedUserSession is not null)
                {
                    AppendOutput($"Временная пауза пользовательской трансляции «{suspendedUserSession.ProfileLabel}». После диагностики она восстановится автоматически.");
                }
            }

            ShowStatus(
                InfoBarSeverity.Informational,
                "Матрица запущена",
                $"Сценариев: {scenarios.Count}, по {holdSeconds} сек. Слушай звук и смотри на картинку справа.");

            foreach (var scenario in scenarios)
            {
                _runCancellation.Token.ThrowIfCancellationRequested();
                await RunScenarioAsync(nativeSessions, scenario, serial, holdSeconds, _runCancellation.Token);
            }

            ShowStatus(
                InfoBarSeverity.Success,
                "Матрица завершена",
                "Готово. Можно сравнить сценарии по звуку, плавности, задержке и качеству картинки.");
            CurrentScenarioTextBlock.Text = "Готово";
        }
        catch (OperationCanceledException)
        {
            ShowStatus(InfoBarSeverity.Warning, "Остановлено", "Диагностика остановлена пользователем.");
            AppendOutput("Проверка остановлена пользователем.");
            CurrentScenarioTextBlock.Text = "Остановлено";
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Проверка сорвалась", ex.Message);
            AppendOutput($"Ошибка: {ex.Message}");
            MainWindow.Instance.ShowNotification(
                $"Диагностика не завершилась: {ex.Message}",
                InfoBarSeverity.Error,
                ex,
                "Diagnostics page");
        }
        finally
        {
            await StopMatrixAsync(closeSession: true, clearCancellation: false);

            if (suspendedUserSession is not null && !App.LaunchOptions.CloseOnDiagnosticsCompletion)
            {
                try
                {
                    using var restoreCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    var restoreResult = await nativeSessions.RestoreUserSessionAfterDiagnosticsAsync(
                        suspendedUserSession,
                        restoreCts.Token);
                    if (restoreResult.LaunchOutcome is not null)
                    {
                        App.LaunchJournal.Record(restoreResult.LaunchOutcome);
                    }

                    if (!string.IsNullOrWhiteSpace(restoreResult.Message))
                    {
                        AppendOutput(restoreResult.Message);
                    }

                    if (restoreResult.Attempted && !restoreResult.Restored)
                    {
                        HeaderStatusTextBlock.Text = restoreResult.Message;
                        MainWindow.Instance.ShowNotification(
                            restoreResult.Message,
                            InfoBarSeverity.Warning,
                            source: "Diagnostics restore");
                    }
                }
                catch (Exception restoreEx)
                {
                    AppendOutput($"Не удалось автоматически восстановить трансляцию: {restoreEx.Message}");
                }
            }

            _runCancellation?.Dispose();
            _runCancellation = null;
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            MatrixComboBox.IsEnabled = true;
            HoldSecondsComboBox.IsEnabled = true;
            FinalizeRunLog();
            await TryCloseFromLaunchOptionsAsync();
        }
    }

    private void ShowActiveSessionConflictBar(string profileLabel)
    {
        ActiveSessionConflictBar.Message =
            $"Сейчас запущена трансляция «{profileLabel}». Диагностика на этом же устройстве временно поставит её на паузу и автоматически восстановит после завершения.";
        ActiveSessionConflictBar.Visibility = Visibility.Visible;
        ActiveSessionConflictBar.IsOpen = true;
    }

    private void HideActiveSessionConflictBar()
    {
        ActiveSessionConflictBar.IsOpen = false;
        ActiveSessionConflictBar.Visibility = Visibility.Collapsed;
    }

    private async Task HoldAndSampleAsync(
        MirrlyNativeSessionManager nativeSessions,
        MirrlyDiagnosticScenario scenario,
        int holdSeconds,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var nextSampleAt = startedAt;
        while (DateTimeOffset.UtcNow - startedAt < TimeSpan.FromSeconds(holdSeconds))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _activeSession = await nativeSessions.GetActiveDiagnosticSessionAsync(cancellationToken);
            if (_activeSession is not null)
            {
                HeaderStatusTextBlock.Text = BuildSessionStatusText(_activeSession);
                await UpdateNativeVideoSurfaceAsync(force: false, cancellationToken);
            }

            if (DateTimeOffset.UtcNow >= nextSampleAt)
            {
                var elapsed = (int)Math.Round((DateTimeOffset.UtcNow - startedAt).TotalSeconds);
                AppendOutput(BuildSampleLine(scenario, elapsed, _activeSession));
                nextSampleAt = DateTimeOffset.UtcNow.AddSeconds(StatsIntervalSeconds);
            }

            await Task.Delay(500, cancellationToken);
        }
    }

    private async Task AttachSurfaceWhenReadyAsync(
        MirrlyNativeSessionManager nativeSessions,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _activeSession = await nativeSessions.GetActiveDiagnosticSessionAsync(cancellationToken);
            if (_activeSession?.SupportsEmbeddedVideoSurface == true)
            {
                UpdatePhoneViewportLayout();
                if (await UpdateNativeVideoSurfaceAsync(force: true, cancellationToken))
                {
                    PhonePreviewPlaceholderPanel.Visibility = Visibility.Collapsed;
                    return;
                }
            }

            await Task.Delay(250, cancellationToken);
        }

        PhonePreviewPlaceholderText.Text = "Проверка стартовала, но экран пока не успел подключиться.";
        AppendOutput("Внимание: экран телефона не успел подключиться сразу.");
    }

    private async Task<bool> UpdateNativeVideoSurfaceAsync(bool force, CancellationToken cancellationToken)
    {
        var nativeSessions = TryGetNativeSessionManager();
        if (nativeSessions is null || _activeSession is null || !_activeSession.SupportsEmbeddedVideoSurface)
        {
            return false;
        }

        if (!TryGetNativeSurfaceBounds(out var bounds) || _isUpdatingSurface)
        {
            return false;
        }

        _isUpdatingSurface = true;
        try
        {
            var target = EnsureNativeVideoSurfaceHandle();
            if (target == IntPtr.Zero)
            {
                return false;
            }

            var sessionChanged = !_registeredNativeSurfaceSessionId.Equals(
                _activeSession.SessionId,
                StringComparison.OrdinalIgnoreCase);
            var boundsChanged = !_lastNativeSurfaceBounds.HasValue ||
                !_lastNativeSurfaceBounds.Value.Equals(bounds);

            if (!force && !sessionChanged && !boundsChanged)
            {
                return true;
            }

            OperationOutcome outcome;
            if (sessionChanged)
            {
                outcome = await nativeSessions.SetDiagnosticVideoSurfaceAsync(new MirrlyVideoSurfaceInfo
                {
                    Kind = MirrlyVideoSurfaceKind.SwapChainPanel,
                    NativeTarget = target,
                    PixelWidth = bounds.Width,
                    PixelHeight = bounds.Height,
                    RasterizationScale = bounds.RasterizationScale,
                }, cancellationToken);
            }
            else
            {
                outcome = await nativeSessions.ResizeDiagnosticVideoSurfaceAsync(
                    bounds.Width,
                    bounds.Height,
                    bounds.RasterizationScale,
                    cancellationToken);
            }

            if (outcome.Succeeded)
            {
                _registeredNativeSurfaceSessionId = _activeSession.SessionId;
                _lastNativeSurfaceBounds = bounds;
            }
            else
            {
                AppendOutput($"Внимание: {outcome.Message}");
            }

            return outcome.Succeeded;
        }
        finally
        {
            _isUpdatingSurface = false;
        }
    }

    private async Task<string> ResolveSerialAsync(CancellationToken cancellationToken)
    {
        HeaderStatusTextBlock.Text = "Ищу подключенный телефон через ADB...";
        var snapshot = await App.Service.SynchronizeAdbAsync(
            cancellationToken,
            forceExternalSync: true,
            externalWaitSeconds: 6);
        var resolution = DeviceSelectionResolver.ResolveLaunchTarget(selectedDevice: null, snapshot.Devices);
        if (resolution.IsAmbiguous)
        {
            throw new InvalidOperationException(
                $"Подключено несколько готовых устройств ({resolution.OnlineDeviceCount}). Отключите лишние телефоны, чтобы диагностика не запустилась на неверном устройстве.");
        }

        if (resolution.Device is null)
        {
            throw new InvalidOperationException("ADB не видит готовый телефон. Подключи USB или Wi-Fi device и повтори.");
        }

        var device = resolution.Device;
        HeaderStatusTextBlock.Text = $"Проверяем телефон: {device.DisplayTitle}";
        return device.Serial;
    }

    private async Task StopMatrixAsync(bool closeSession, bool clearCancellation = true)
    {
        if (clearCancellation)
        {
            _runCancellation?.Cancel();
        }

        var nativeSessions = TryGetNativeSessionManager();
        if (nativeSessions is not null)
        {
            try
            {
                await nativeSessions.SetDiagnosticVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None);
                if (closeSession)
                {
                    await nativeSessions.CloseDiagnosticSessionAsync();
                }
            }
            catch
            {
                // Shutdown cleanup should never crash navigation.
            }
        }

        ReleaseNativeVideoSurfaceHandle();
        _activeSession = null;
        PhonePreviewPlaceholderPanel.Visibility = Visibility.Visible;
        DiagnosticVideoSurfacePanel.Visibility = Visibility.Collapsed;
    }

    private IReadOnlyList<MirrlyDiagnosticScenario> GetSelectedScenarios() =>
        string.Equals(GetSelectedMatrix(), "full", StringComparison.OrdinalIgnoreCase)
            ? QuickScenarios.Concat(FullAdditions).ToList()
            : QuickScenarios;

    private string GetSelectedMatrix() =>
        MatrixComboBox.SelectedItem is ComboBoxItem { Tag: string tag } && !string.IsNullOrWhiteSpace(tag)
            ? tag
            : "quick";

    private int GetSelectedHoldSeconds()
    {
        if (HoldSecondsComboBox.SelectedItem is ComboBoxItem { Tag: string tag }
            && int.TryParse(tag, out var seconds))
        {
            return Math.Clamp(seconds, 15, 180);
        }

        return 45;
    }

    private void UpdatePhoneViewportLayout()
    {
        var aspectRatio = _activeSession?.DisplayInfo is { IsValid: true } displayInfo && displayInfo.AspectRatio > 0
            ? displayInfo.AspectRatio
            : DefaultPhoneAspectRatio;
        var availableHeight = PhonePreviewCard.ActualHeight - PhoneEdgeInset - PhoneShellChromeHeight;
        if (availableHeight < 200)
        {
            availableHeight = ActualHeight - PhoneEdgeInset - PhoneShellChromeHeight;
        }

        if (availableHeight < 200)
        {
            availableHeight = 650;
        }

        var availableWidth = Math.Max(
            PhonePreviewCard.ActualWidth - PhoneEdgeInset - PhoneShellChromeWidth,
            (RootLayout.ActualWidth * 0.28) - PhoneEdgeInset - PhoneShellChromeWidth);
        if (availableWidth < MinimumPhoneViewportWidth)
        {
            availableWidth = MaximumPhoneViewportWidth;
        }

        var viewportHeight = Math.Clamp(availableHeight, MinimumPhoneViewportHeight, MaximumPhoneViewportHeight);
        var viewportWidth = Math.Clamp(viewportHeight * aspectRatio, MinimumPhoneViewportWidth, MaximumPhoneViewportWidth);
        if (viewportWidth > availableWidth)
        {
            viewportWidth = Math.Clamp(availableWidth, MinimumPhoneViewportWidth, MaximumPhoneViewportWidth);
            viewportHeight = Math.Clamp(viewportWidth / aspectRatio, MinimumPhoneViewportHeight, MaximumPhoneViewportHeight);
        }

        var roundedWidth = Math.Round(viewportWidth);
        var roundedHeight = Math.Round(viewportHeight);
        if (Math.Abs(PhonePreviewViewport.Width - roundedWidth) < 0.5 &&
            Math.Abs(PhonePreviewViewport.Height - roundedHeight) < 0.5)
        {
            return;
        }

        PhonePreviewViewport.Width = roundedWidth;
        PhonePreviewViewport.Height = roundedHeight;
        PhoneDeviceShell.Width = roundedWidth + 10;
        PhoneDeviceShell.Height = roundedHeight + 42;
    }

    private bool TryGetNativeSurfaceBounds(out NativeSurfaceBounds bounds)
    {
        bounds = default;
        if (DiagnosticVideoSurfacePanel.ActualWidth < 40 ||
            DiagnosticVideoSurfacePanel.ActualHeight < 40)
        {
            return false;
        }

        var scale = DiagnosticVideoSurfacePanel.XamlRoot?.RasterizationScale ?? 1.0;
        bounds = new NativeSurfaceBounds(
            (int)Math.Round(DiagnosticVideoSurfacePanel.ActualWidth * scale),
            (int)Math.Round(DiagnosticVideoSurfacePanel.ActualHeight * scale),
            (float)scale);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    private IntPtr EnsureNativeVideoSurfaceHandle()
    {
        if (_nativeVideoSurfaceHandle != IntPtr.Zero)
        {
            return _nativeVideoSurfaceHandle;
        }

        try
        {
            if (DiagnosticVideoSurfacePanel is not WinRT.IWinRTObject winrtObject)
            {
                AppendOutput("Внимание: не получилось получить поверхность для экрана телефона.");
                return IntPtr.Zero;
            }

            _nativeVideoSurfaceObjectReference = winrtObject.NativeObject;
            _nativeVideoSurfaceHandle = _nativeVideoSurfaceObjectReference.ThisPtr;
        }
        catch (Exception ex)
        {
            AppendOutput($"Внимание: не получилось подключить экран телефона: {ex.Message}");
            _nativeVideoSurfaceHandle = IntPtr.Zero;
        }

        return _nativeVideoSurfaceHandle;
    }

    private void ReleaseNativeVideoSurfaceHandle()
    {
        _nativeVideoSurfaceHandle = IntPtr.Zero;
        _nativeVideoSurfaceObjectReference = null;
        _registeredNativeSurfaceSessionId = string.Empty;
        _lastNativeSurfaceBounds = null;
    }

    private void AppendOutput(string line)
    {
        _output.AppendLine(line);
        OutputTextBox.Text = _output.ToString();
        OutputTextBox.SelectionStart = OutputTextBox.Text.Length;
        if (_runLogWriter is not null)
        {
            _runLogWriter.WriteLine(string.IsNullOrEmpty(line) ? string.Empty : SensitiveDataMasker.Mask(line));
            _runLogWriter.Flush();
        }
    }

    private void CopyLogsButton_Click(object sender, RoutedEventArgs e)
    {
        var logText = OutputTextBox.Text;
        if (string.IsNullOrWhiteSpace(logText))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(App.SensitiveDataVisible ? logText : SensitiveDataMasker.Mask(logText));
        Clipboard.SetContent(package);
        _ = MirrlyMotion.FlashButtonConfirmAsync(CopyLogsIcon, CopyLogsButtonText, "Скопировано");
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        HeaderStatusTextBlock.Text = $"{title}: {message}";
        if (severity != InfoBarSeverity.Informational)
        {
            AppendOutput($"{severity}: {title}. {message}");
        }
    }

    private void PhonePreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePhoneViewportLayout();
        if (_activeSession?.SupportsEmbeddedVideoSurface == true)
        {
            _ = UpdateNativeVideoSurfaceAsync(force: true, _runCancellation?.Token ?? CancellationToken.None);
        }
    }

    private void DiagnosticsPage_LayoutUpdated(object? sender, object e)
    {
        UpdatePhoneViewportLayout();
    }

    private static string BuildSessionStatusText(MirrlySessionInfo session) =>
        $"Видео {session.VideoFramesRendered}/{session.VideoFramesDecoded} кадров  •  " +
        $"Звук {session.AudioPacketsDecoded} пакетов  •  " +
        $"Пропусков звука {session.AudioFramesDropped}  •  " +
        $"Провалов {session.AudioRendererUnderruns}  •  " +
        $"Рассинхрон {session.AudioSyncCorrectionCount}  •  " +
        $"Задержка {session.AverageAudioLatencyMs}/{session.MaxAudioLatencyMs} мс";

    private static string BuildSampleLine(
        MirrlyDiagnosticScenario scenario,
        int elapsedSeconds,
        MirrlySessionInfo? session)
    {
        if (session is null)
        {
            return $"Проверка {elapsedSeconds} сек: данные по сценарию «{scenario.Label}» пока не пришли.";
        }

        return $"Проверка {elapsedSeconds} сек: видео {session.VideoFramesDecoded}, " +
            $"аудио {session.AudioPacketsDecoded}, пропусков звука {session.AudioFramesDropped}, " +
            $"провалов {session.AudioRendererUnderruns}, рассинхронов {session.AudioSyncCorrectionCount}, " +
            $"задержка {session.AverageAudioLatencyMs}/{session.MaxAudioLatencyMs} мс.";
    }

    private static string TrimTranscript(string transcript)
    {
        var lines = transcript
            .Split(["\r\n", "\n"], StringSplitOptions.None)
            .Where(static line =>
                line.StartsWith("Requested:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Server observed:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Audio renderer:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Launch safety:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("attempt=", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("strategy=", StringComparison.OrdinalIgnoreCase))
            .Select(static line => TranslateTranscriptLine(line))
            .Where(static line => !string.IsNullOrWhiteSpace(line))
            .Take(6)
            .ToList();

        return lines.Count == 0
            ? "Mirrly запустил сценарий с текущими настройками и без дополнительных замечаний по запуску."
            : string.Join(Environment.NewLine, lines);
    }

    private readonly record struct NativeSurfaceBounds(int Width, int Height, float RasterizationScale);

    private static string TranslateTranscriptLine(string line)
    {
        if (line.StartsWith("Requested:", StringComparison.OrdinalIgnoreCase))
        {
            return "Запрошено: " + line["Requested:".Length..].Trim();
        }

        if (line.StartsWith("Server observed:", StringComparison.OrdinalIgnoreCase))
        {
            return "Сервер подтвердил: " + line["Server observed:".Length..].Trim();
        }

        if (line.StartsWith("Audio renderer:", StringComparison.OrdinalIgnoreCase))
        {
            return "Аудио: " + line["Audio renderer:".Length..].Trim();
        }

        if (line.StartsWith("attempt=", StringComparison.OrdinalIgnoreCase))
        {
            var value = line["attempt=".Length..].Trim();
            return value.Equals("requested", StringComparison.OrdinalIgnoreCase)
                ? "Запуск: основной режим, без запасного варианта."
                : $"Запуск: {value}.";
        }

        if (line.StartsWith("strategy=", StringComparison.OrdinalIgnoreCase))
        {
            var value = line["strategy=".Length..].Trim();
            return "Как запущено: " + value;
        }

        return string.Empty;
    }

    private void ApplyLaunchOptions()
    {
        if (!App.LaunchOptions.ShouldOpenDiagnostics)
        {
            return;
        }

        SelectComboItemByTag(MatrixComboBox, App.LaunchOptions.DiagnosticsMatrix);
        SelectComboItemByTag(
            HoldSecondsComboBox,
            App.LaunchOptions.DiagnosticsHoldSeconds.ToString(CultureInfo.InvariantCulture));
    }

    private async Task TryAutoStartFromLaunchOptionsAsync()
    {
        if (_autoStartConsumed || !App.LaunchOptions.AutoRunDiagnostics)
        {
            return;
        }

        _autoStartConsumed = true;
        await Task.Delay(300);
        await StartMatrixAsync(autoStarted: true);
    }

    private static void SelectComboItemByTag(ComboBox comboBox, string tag)
    {
        var item = comboBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(candidate => string.Equals(candidate.Tag as string, tag, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            comboBox.SelectedItem = item;
        }
    }

    private void InitializeRunLog(bool autoStarted, int holdSeconds, int scenarioCount)
    {
        ResetRunLog();
        try
        {
            var logRoot = Path.Combine(App.Workspace.RootPath, "_tmp", "visual-audio-matrix");
            Directory.CreateDirectory(logRoot);
            _currentRunLogPath = Path.Combine(
                logRoot,
                $"visual-audio-matrix-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _runLogWriter = new StreamWriter(_currentRunLogPath, append: false, Encoding.UTF8);
            _runLogWriter.WriteLine("Mirrly visual/audio matrix");
            _runLogWriter.WriteLine($"Started: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            _runLogWriter.WriteLine($"Matrix: {GetSelectedMatrix()}");
            _runLogWriter.WriteLine($"HoldSeconds: {holdSeconds.ToString(CultureInfo.InvariantCulture)}");
            _runLogWriter.WriteLine($"ScenarioCount: {scenarioCount.ToString(CultureInfo.InvariantCulture)}");
            _runLogWriter.WriteLine($"AutoStarted: {(autoStarted ? "true" : "false")}");
            _runLogWriter.WriteLine();
            _runLogWriter.Flush();
            AppendOutput($"Лог сохраняется сюда: {_currentRunLogPath}");
        }
        catch (Exception ex)
        {
            _currentRunLogPath = null;
            _runLogWriter = null;
            AppendOutput($"Внимание: не получилось создать лог-файл: {ex.Message}");
        }
    }

    private void FinalizeRunLog()
    {
        if (!string.IsNullOrWhiteSpace(_currentRunLogPath))
        {
            AppendOutput($"Лог сохранен: {_currentRunLogPath}");
        }

        ResetRunLog();
    }

    private void ResetRunLog()
    {
        if (_runLogWriter is not null)
        {
            _runLogWriter.Dispose();
            _runLogWriter = null;
        }
    }

    private async Task TryCloseFromLaunchOptionsAsync()
    {
        if (!App.LaunchOptions.CloseOnDiagnosticsCompletion)
        {
            return;
        }

        await Task.Delay(500);
        MainWindow.Instance.Close();
    }
}
