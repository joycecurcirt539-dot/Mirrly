using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mirrly.Models;
using Mirrly.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace Mirrly.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly string[] CategoryTags = ["profiles", "video", "audio", "input", "window", "advanced", "updates"];

    private static readonly IReadOnlySet<string> SharedSettingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "audio.output_device",
        "audio.volume_percent",
        "input.keyboard_mode",
        "input.mouse_mode",
        "input.display_ime_policy",
        "clipboard.disable_autosync",
        "preview.fullscreen_on_start",
        "preview.detached.stretch",
        "window.title",
        "window.shortcut_mod",
        MirrlyHotKeyConfig.KeyEnabled,
        MirrlyHotKeyConfig.KeyToggleWindow,
        MirrlyHotKeyConfig.KeyToggleStream,
        MirrlyHotKeyConfig.KeyScreenshot,
        MirrlyHotKeyConfig.KeyTogglePhoneScreen,
        MirrlyHotKeyConfig.KeyDetachedFullscreen,
        MirrlyHotKeyConfig.KeyDetachedAlwaysOnTop,
        MirrlyTrayIconConfig.KeyIconStyle,
        MirrlyUpdateConfig.KeyAutoCheck,
        MirrlyUpdateConfig.KeySkippedVersion,
        MirrlyUpdateConfig.KeySkippedVersionUtc,
        "window.width",
        "window.height",
        "device.screen_off_timeout",
        "recording.path",
        "recording.format",
        "transport.port_range",
        "transport.ignore_device_filters",
        "transport.reconnect_last_device",
        "transport.prefer_connected_device",
    };

    private Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AudioRenderDeviceInfo> _audioRenderDevices = [];
    private MirrlyHotKeyConfig _editingHotKeyConfig = MirrlyHotKeyConfig.Default;
    private MirrlyHotKeyAction? _recordingHotKeyAction;
    private string _activeCategoryTag = "profiles";
    private bool _isLoading = true;
    private bool _isDirty;
    private int _loadGeneration;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
        WireDirtyTracking();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        App.ErrorLog.EntryWritten -= ErrorLog_EntryWritten;
        App.ErrorLog.EntryWritten += ErrorLog_EntryWritten;
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        App.SensitiveDataVisibilityChanged += App_SensitiveDataVisibilityChanged;
        AppUpdateService.UpdateStatusChanged -= AppUpdateService_UpdateStatusChanged;
        AppUpdateService.UpdateStatusChanged += AppUpdateService_UpdateStatusChanged;
        UpdateErrorLogSummary();
        RefreshUpdateStatusCard(AppUpdateService.LastCheckResult);
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        CancelHotKeyRecording();
        App.ErrorLog.EntryWritten -= ErrorLog_EntryWritten;
        App.SensitiveDataVisibilityChanged -= App_SensitiveDataVisibilityChanged;
        AppUpdateService.UpdateStatusChanged -= AppUpdateService_UpdateStatusChanged;
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (SectionComboBox.SelectedIndex < 0)
        {
            SectionComboBox.SelectedIndex = 0;
        }

        UpdateCategoryVisuals(_activeCategoryTag, animate: false);
        await ReloadAsync();
    }

    private void WireDirtyTracking()
    {
        foreach (var toggle in new[]
        {
            EnableVideoToggle, ShowTouchesToggle, EnableAudioToggle, AudioDupToggle, RequireAudioToggle, AudioMutedToggle,
            ShowImeToggle, PreferTextToggle, NoClipboardAutosyncToggle, AlwaysOnTopToggle, BorderlessToggle,
            FullscreenToggle, DetachedPreviewStretchToggle, StayAwakeToggle, TurnScreenOffToggle, DisableScreensaverToggle,
            ForceAdbForwardToggle, UseUsbByDefaultToggle, ReconnectLastDeviceToggle, PreferConnectedDeviceToggle,
            IgnoreDeviceFiltersToggle, PrintFpsToggle, HotKeysEnabledToggle, AutoCheckUpdatesToggle
        })
        {
            toggle.Toggled += (_, _) => MarkDirty();
        }

        HotKeysEnabledToggle.Toggled += (_, _) =>
        {
            if (_isLoading)
            {
                return;
            }

            _editingHotKeyConfig = _editingHotKeyConfig with { Enabled = HotKeysEnabledToggle.IsOn };
            RefreshHotKeyUi();
        };

        foreach (var combo in new[]
        {
            VideoCodecComboBox, MaxFpsComboBox, VideoBitRateComboBox, AudioCodecComboBox, AudioSourceComboBox,
            AudioOutputDeviceComboBox, AudioBitRateComboBox, AudioBufferComboBox, AudioOutputBufferComboBox,
            RecordFormatComboBox, KeyboardModeComboBox, MouseModeComboBox, DisplayImePolicyComboBox,
            PauseOnExitComboBox, TrayIconStyleComboBox, BitrateModeExperimentComboBox, FlacCompressionExperimentComboBox
        })
        {
            combo.SelectionChanged += (_, _) => MarkDirty();
        }

        foreach (var box in new[]
        {
            MaxSizeTextBox, VideoBufferTextBox, RecordPathTextBox, ScreenOffTimeoutTextBox, PortRangeTextBox,
            VideoCodecOptionsTextBox, AudioCodecOptionsTextBox, WindowTitleTextBox, ShortcutModTextBox,
            WindowWidthTextBox, WindowHeightTextBox
        })
        {
            box.TextChanged += (_, _) => MarkDirty();
        }

        AudioVolumeSlider.ValueChanged += (_, _) => MarkDirty();
    }

    private void MarkDirty()
    {
        if (_isLoading || _isDirty)
        {
            return;
        }

        _isDirty = true;
        UpdateDirtyIndicator();
    }

    private void UpdateDirtyIndicator()
    {
        SaveSettingsButtonText.Text = _isDirty ? "Сохранить *" : "Сохранить";
    }

    private string CurrentSectionName
    {
        get
        {
            var item = SectionComboBox.SelectedItem as ComboBoxItem;
            var tag = item?.Tag?.ToString();
            if (!string.IsNullOrWhiteSpace(tag))
            {
                return MirrlyProfileCatalog.Normalize(tag);
            }

            return item?.Content?.ToString() switch
            {
                "Общие настройки" => MirrlyProfileCatalog.GlobalId,
                "Баланс" => MirrlyProfileCatalog.BalanceId,
                "Максимальное качество" => MirrlyProfileCatalog.MaxQualityId,
                "Низкая задержка" => MirrlyProfileCatalog.LowLatencyId,
                _ => MirrlyProfileCatalog.GlobalId,
            };
        }
    }

    private async Task ReloadAsync()
    {
        _isLoading = true;
        var generation = ++_loadGeneration;
        try
        {
            _sections = await App.Service.ReadProductIniAsync();
            _audioRenderDevices = App.Service.GetAudioRenderDevices();
            PopulateAudioOutputDeviceOptions();
            LoadSection(CurrentSectionName);
            _isDirty = false;
            UpdateDirtyIndicator();
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка чтения настроек: {ex.Message}", InfoBarSeverity.Error, ex, "Settings reload");
        }
        finally
        {
            _isLoading = false;
            ScheduleCleanLoadReset(generation);
        }
    }

    private void ScheduleCleanLoadReset(int generation)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (generation == _loadGeneration)
            {
                _isDirty = false;
                UpdateDirtyIndicator();
            }
        });
    }

    private void LoadSection(string sectionName)
    {
        var effective = App.Service.GetEffectiveProductSectionSettings(sectionName, _sections);
        SectionHintTextBlock.Text = App.Service.GetSectionMergeDescription(sectionName);
        UpdateCapturesPathText();
        UpdateErrorLogSummary();

        SetComboSelection(PauseOnExitComboBox, GetValue(effective, "legacy.pause_on_exit"));
        LegacyPauseOnExitRow.Visibility = App.Platform.SessionBackend.HasCompatibilityFallback
            ? Visibility.Visible
            : Visibility.Collapsed;

        SetComboSelection(KeyboardModeComboBox, GetValue(effective, "input.keyboard_mode"));
        SetComboSelection(MouseModeComboBox, GetValue(effective, "input.mouse_mode"));
        SetComboSelection(DisplayImePolicyComboBox, GetValue(effective, "input.display_ime_policy"));
        SetToggleState(ShowImeToggle, GetValue(effective, "input.show_ime_with_hard_keyboard"));
        SetToggleState(PreferTextToggle, GetValue(effective, "input.prefer_text"));
        SetToggleState(NoClipboardAutosyncToggle, GetValue(effective, "clipboard.disable_autosync"));

        _editingHotKeyConfig = MirrlyHotKeyConfig.FromSettings(effective);
        HotKeysEnabledToggle.IsOn = _editingHotKeyConfig.Enabled;
        RefreshHotKeyUi();

        var effectiveVideoCodec = GetValue(effective, "video.codec");
        SetComboSelection(VideoCodecComboBox, effectiveVideoCodec);
        VideoCodecOptionsTextBox.Text = GetCodecStateValue(
            effective,
            BuildVideoCodecStateKey(effectiveVideoCodec, "codec_options"),
            GetValue(effective, "video.codec_options"));
        RefreshVideoCodecDependentControls(
            GetCodecStateValue(effective, BuildVideoCodecStateKey(effectiveVideoCodec, "bit_rate"), GetValue(effective, "video.bit_rate")),
            GetCodecStateValue(effective, BuildVideoCodecStateKey(effectiveVideoCodec, "max_fps"), GetValue(effective, "video.max_fps")));
        VideoBufferTextBox.Text = GetValue(effective, "video.buffer_ms");
        MaxSizeTextBox.Text = GetValue(effective, "video.max_size");
        SetToggleState(EnableVideoToggle, GetValue(effective, "video.enabled"));
        SetToggleState(ShowTouchesToggle, GetValue(effective, "device.show_touches"));
        UpdateVideoEnabledState();

        var effectiveAudioCodec = GetValue(effective, "audio.codec");
        SetComboSelection(AudioCodecComboBox, effectiveAudioCodec);
        SetComboSelection(AudioSourceComboBox, GetValue(effective, "audio.source"));
        AudioCodecOptionsTextBox.Text = GetCodecStateValue(
            effective,
            BuildAudioCodecStateKey(effectiveAudioCodec, "codec_options"),
            GetValue(effective, "audio.codec_options"));
        RefreshAudioCodecDependentControls(
            GetCodecStateValue(effective, BuildAudioCodecStateKey(effectiveAudioCodec, "bit_rate"), GetValue(effective, "audio.bit_rate")),
            GetCodecStateValue(effective, BuildAudioCodecStateKey(effectiveAudioCodec, "record_format"), GetValue(effective, "recording.format")));
        EnsureComboOption(AudioBufferComboBox, GetValue(effective, "audio.input_buffer_ms"));
        SetComboSelection(AudioBufferComboBox, GetValue(effective, "audio.input_buffer_ms"));
        EnsureComboOption(AudioOutputBufferComboBox, GetValue(effective, "audio.output_buffer_ms"));
        SetComboSelection(AudioOutputBufferComboBox, GetValue(effective, "audio.output_buffer_ms"));
        EnsureAudioOutputDeviceOption(GetValue(effective, "audio.output_device"));
        SetComboSelection(AudioOutputDeviceComboBox, GetValue(effective, "audio.output_device"));
        SetAudioVolumeValue(GetValue(effective, "audio.volume_percent"));
        SetToggleState(EnableAudioToggle, GetValue(effective, "audio.enabled"));
        SetToggleState(AudioDupToggle, GetValue(effective, "audio.duplicate_on_device"));
        SetToggleState(RequireAudioToggle, GetValue(effective, "audio.required"));
        SetToggleState(AudioMutedToggle, GetValue(effective, "audio.muted"));
        UpdateAudioEnabledState();

        SetToggleState(AlwaysOnTopToggle, GetValue(effective, "window.always_on_top"));
        SetToggleState(FullscreenToggle, GetValue(effective, "preview.fullscreen_on_start"));
        SetToggleState(BorderlessToggle, GetValue(effective, "window.borderless"));
        SetToggleState(StayAwakeToggle, GetValue(effective, "device.stay_awake"));
        SetToggleState(TurnScreenOffToggle, GetValue(effective, "device.turn_screen_off_on_start"));
        SetToggleState(DisableScreensaverToggle, GetValue(effective, "system.disable_screensaver"));
        SetComboSelection(
            TrayIconStyleComboBox,
            MirrlyTrayIconConfig.ToSettingValue(MirrlyTrayIconConfig.FromSettings(effective)));
        SetToggleState(PrintFpsToggle, GetValue(effective, "diagnostics.print_fps"));
        SetToggleState(DetachedPreviewStretchToggle, GetValue(effective, "preview.detached.stretch"));

        WindowTitleTextBox.Text = GetValue(effective, "window.title");
        ShortcutModTextBox.Text = GetValue(effective, "window.shortcut_mod");
        WindowWidthTextBox.Text = GetValue(effective, "window.width");
        WindowHeightTextBox.Text = GetValue(effective, "window.height");
        ScreenOffTimeoutTextBox.Text = GetValue(effective, "device.screen_off_timeout");

        RecordPathTextBox.Text = GetValue(effective, "recording.path");
        RefreshRecordFormatDependentControls(GetValue(effective, "recording.format"));

        SetToggleState(ForceAdbForwardToggle, GetValue(effective, "transport.force_adb_forward"));
        PortRangeTextBox.Text = GetValue(effective, "transport.port_range");
        SetToggleState(UseUsbByDefaultToggle, GetValue(effective, "transport.use_usb_by_default"));
        SetToggleState(ReconnectLastDeviceToggle, GetValue(effective, "transport.reconnect_last_device"));
        SetToggleState(PreferConnectedDeviceToggle, GetValue(effective, "transport.prefer_connected_device"));
        SetToggleState(IgnoreDeviceFiltersToggle, GetValue(effective, "transport.ignore_device_filters"));
        SetComboSelection(BitrateModeExperimentComboBox, GetValue(effective, "mirrly.video.bitrate_mode_experiment"));
        SetComboSelection(FlacCompressionExperimentComboBox, GetValue(effective, "mirrly.audio.flac_compression_experiment"));

        var updateConfig = MirrlyUpdateConfig.FromSettings(effective);
        AutoCheckUpdatesToggle.IsOn = updateConfig.AutoCheck;
        RefreshUpdateStatusCard(AppUpdateService.LastCheckResult);
    }

    private async Task SaveAsync()
    {
        try
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["legacy.pause_on_exit"] = GetComboValue(PauseOnExitComboBox),
                ["input.keyboard_mode"] = GetComboValue(KeyboardModeComboBox),
                ["input.mouse_mode"] = GetComboValue(MouseModeComboBox),
                ["input.display_ime_policy"] = GetComboValue(DisplayImePolicyComboBox),
                ["input.show_ime_with_hard_keyboard"] = GetToggleValue(ShowImeToggle),
                ["input.prefer_text"] = GetToggleValue(PreferTextToggle),
                ["clipboard.disable_autosync"] = GetToggleValue(NoClipboardAutosyncToggle),

                ["video.codec"] = GetComboValue(VideoCodecComboBox),
                ["video.bit_rate"] = GetComboValue(VideoBitRateComboBox),
                ["video.max_fps"] = GetComboValue(MaxFpsComboBox),
                ["video.buffer_ms"] = VideoBufferTextBox.Text.Trim(),
                ["video.codec_options"] = VideoCodecOptionsTextBox.Text.Trim(),
                ["video.enabled"] = GetToggleValue(EnableVideoToggle),
                ["video.max_size"] = MaxSizeTextBox.Text.Trim(),
                ["device.show_touches"] = GetToggleValue(ShowTouchesToggle),

                ["audio.codec"] = GetComboValue(AudioCodecComboBox),
                ["audio.source"] = GetComboValue(AudioSourceComboBox),
                ["audio.bit_rate"] = GetComboValue(AudioBitRateComboBox),
                ["audio.input_buffer_ms"] = GetComboValue(AudioBufferComboBox),
                ["audio.output_buffer_ms"] = GetComboValue(AudioOutputBufferComboBox),
                ["audio.output_device"] = GetComboValue(AudioOutputDeviceComboBox),
                ["audio.volume_percent"] = ((int)AudioVolumeSlider.Value).ToString(),
                ["audio.codec_options"] = AudioCodecOptionsTextBox.Text.Trim(),
                ["audio.enabled"] = GetToggleValue(EnableAudioToggle),
                ["audio.duplicate_on_device"] = GetToggleValue(AudioDupToggle),
                ["audio.required"] = GetToggleValue(RequireAudioToggle),
                ["audio.muted"] = GetToggleValue(AudioMutedToggle),

                ["window.always_on_top"] = GetToggleValue(AlwaysOnTopToggle),
                ["preview.fullscreen_on_start"] = GetToggleValue(FullscreenToggle),
                ["window.borderless"] = GetToggleValue(BorderlessToggle),
                ["device.stay_awake"] = GetToggleValue(StayAwakeToggle),
                ["device.turn_screen_off_on_start"] = GetToggleValue(TurnScreenOffToggle),
                ["system.disable_screensaver"] = GetToggleValue(DisableScreensaverToggle),
                [MirrlyTrayIconConfig.KeyIconStyle] = MirrlyTrayIconConfig.ToSettingValue(
                    MirrlyTrayIconConfig.ParseStyle(GetComboValue(TrayIconStyleComboBox))),
                ["diagnostics.print_fps"] = GetToggleValue(PrintFpsToggle),
                ["preview.detached.stretch"] = GetToggleValue(DetachedPreviewStretchToggle),

                ["window.title"] = WindowTitleTextBox.Text.Trim(),
                ["window.shortcut_mod"] = ShortcutModTextBox.Text.Trim(),
                ["window.width"] = WindowWidthTextBox.Text.Trim(),
                ["window.height"] = WindowHeightTextBox.Text.Trim(),
                ["device.screen_off_timeout"] = ScreenOffTimeoutTextBox.Text.Trim(),

                ["recording.path"] = RecordPathTextBox.Text.Trim(),
                ["recording.format"] = GetComboValue(RecordFormatComboBox),

                ["transport.force_adb_forward"] = GetToggleValue(ForceAdbForwardToggle),
                ["transport.port_range"] = PortRangeTextBox.Text.Trim(),
                ["transport.use_usb_by_default"] = GetToggleValue(UseUsbByDefaultToggle),
                ["transport.reconnect_last_device"] = GetToggleValue(ReconnectLastDeviceToggle),
                ["transport.prefer_connected_device"] = GetToggleValue(PreferConnectedDeviceToggle),
                ["transport.ignore_device_filters"] = GetToggleValue(IgnoreDeviceFiltersToggle),
                ["mirrly.video.bitrate_mode_experiment"] = GetComboValue(BitrateModeExperimentComboBox),
                ["mirrly.audio.flac_compression_experiment"] = GetComboValue(FlacCompressionExperimentComboBox),
                [MirrlyUpdateConfig.KeyAutoCheck] = GetToggleValue(AutoCheckUpdatesToggle),
            };

            var videoCodecForPersistence = GetSelectedVideoCodecForPersistence();
            values[BuildVideoCodecStateKey(videoCodecForPersistence, "bit_rate")] = GetComboValue(VideoBitRateComboBox);
            values[BuildVideoCodecStateKey(videoCodecForPersistence, "max_fps")] = GetComboValue(MaxFpsComboBox);
            values[BuildVideoCodecStateKey(videoCodecForPersistence, "codec_options")] = VideoCodecOptionsTextBox.Text.Trim();

            var audioCodecForPersistence = GetSelectedAudioCodecForPersistence();
            values[BuildAudioCodecStateKey(audioCodecForPersistence, "bit_rate")] = GetComboValue(AudioBitRateComboBox);
            values[BuildAudioCodecStateKey(audioCodecForPersistence, "codec_options")] = AudioCodecOptionsTextBox.Text.Trim();
            values[BuildAudioCodecStateKey(audioCodecForPersistence, "record_format")] = GetComboValue(RecordFormatComboBox);

            foreach (var hotKeyPair in (_editingHotKeyConfig with { Enabled = HotKeysEnabledToggle.IsOn }).ToSettingsDictionary())
            {
                values[hotKeyPair.Key] = hotKeyPair.Value;
            }

            await SaveMirroredSettingsAsync(CurrentSectionName, values);
            await MainWindow.Instance.ReloadHotKeysAsync();
            await MainWindow.Instance.ReloadTrayIconAsync();
            _isLoading = true;
            try
            {
                _sections = await App.Service.ReadProductIniAsync();
                LoadSection(CurrentSectionName);
                _isDirty = false;
                UpdateDirtyIndicator();
            }
            finally
            {
                _isLoading = false;
            }

            var sectionLabel = MirrlyProfileCatalog.GetUserLabel(CurrentSectionName);
            var successMessage = CurrentSectionName.Equals(MirrlyProfileCatalog.GlobalId, StringComparison.OrdinalIgnoreCase)
                ? $"{sectionLabel} сохранены."
                : $"Профиль «{sectionLabel}» сохранён.";
            ShowMessage(successMessage, InfoBarSeverity.Success);
            _ = MirrlyMotion.FlashButtonConfirmAsync(SaveSettingsIcon, SaveSettingsButtonText, "Сохранено", holdMs: 1300);
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка сохранения: {ex.Message}", InfoBarSeverity.Error, ex, "Settings save");
        }
    }

    private void ErrorLog_EntryWritten(object? sender, ErrorLogEntry e)
    {
        DispatcherQueue.TryEnqueue(UpdateErrorLogSummary);
    }

    private void App_SensitiveDataVisibilityChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateCapturesPathText();
            UpdateErrorLogSummary();
        });
    }

    private void UpdateCapturesPathText()
    {
        var path = App.Service.Context.ScreenshotCapturesPath;
        ScreenshotCapturesPathTextBox.Text = App.SensitiveDataVisible
            ? path
            : SensitiveDataMasker.Mask(path);
    }

    private void UpdateErrorLogSummary()
    {
        if (ErrorLogSummaryTextBlock is null || ErrorLogPathTextBlock is null)
        {
            return;
        }

        var entries = App.ErrorLog.ReadEntries();
        ErrorLogSummaryTextBlock.Text = entries.Count == 0
            ? "Ошибок не зафиксировано"
            : $"Записей: {entries.Count} (последняя: {entries[0].TimestampText})";

        ErrorLogPathTextBlock.Text = App.SensitiveDataVisible
            ? App.ErrorLog.LogPath
            : SensitiveDataMasker.Mask(App.ErrorLog.LogPath);
    }

    private static string GetValue(IReadOnlyDictionary<string, string> section, string key) =>
        section.TryGetValue(key, out var value) ? value : string.Empty;

    private static string BuildVideoCodecStateKey(string codec, string suffix) =>
        $"video.codec_state.{MirrlySettingsGuard.NormalizeVideoCodec(codec)}.{suffix}";

    private static string BuildAudioCodecStateKey(string codec, string suffix) =>
        $"audio.codec_state.{MirrlySettingsGuard.NormalizeAudioCodec(codec)}.{suffix}";

    private static string GetCodecStateValue(
        IReadOnlyDictionary<string, string> effective,
        string stateKey,
        string fallbackValue) =>
        effective.TryGetValue(stateKey, out var rememberedValue) && !string.IsNullOrWhiteSpace(rememberedValue)
            ? rememberedValue
            : fallbackValue;

    private void RefreshVideoCodecDependentControls(string desiredBitRate, string desiredFps)
    {
        var codec = GetComboValue(VideoCodecComboBox);
        ReplaceComboOptions(
            VideoBitRateComboBox,
            MirrlySettingsGuard.GetAllowedVideoBitratesMbps(codec).Select(static bitrate => (bitrate.ToString(), $"{bitrate}M")));
        ReplaceComboOptions(
            MaxFpsComboBox,
            MirrlySettingsGuard.GetAllowedVideoFps(codec).Select(static fps => (fps.ToString(), fps.ToString())));

        var normalizedBitRate = string.IsNullOrWhiteSpace(desiredBitRate)
            ? string.Empty
            : MirrlySettingsGuard.NormalizeVideoBitRate(desiredBitRate, codec, desiredBitRate);
        var normalizedFps = string.IsNullOrWhiteSpace(desiredFps)
            ? string.Empty
            : MirrlySettingsGuard.NormalizeVideoMaxFps(desiredFps, codec, desiredFps);

        SetComboSelection(VideoBitRateComboBox, normalizedBitRate);
        SetComboSelection(MaxFpsComboBox, normalizedFps);
    }

    private async Task SaveMirroredSettingsAsync(string sectionName, IReadOnlyDictionary<string, string?> values)
    {
        if (sectionName.Equals(MirrlyProfileCatalog.GlobalId, StringComparison.OrdinalIgnoreCase))
        {
            await App.Service.SaveMirroredProductSectionAsync(sectionName, values);
            return;
        }

        var sharedValues = values
            .Where(pair => SharedSettingKeys.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

        await App.Service.SaveMirroredProductSectionAsync(MirrlyProfileCatalog.GlobalId, sharedValues);
        await App.Service.SaveMirroredProductSectionAsync(sectionName, values);
    }

    private void RefreshAudioCodecDependentControls(string desiredBitRate, string desiredRecordFormat)
    {
        var codec = GetComboValue(AudioCodecComboBox);
        ReplaceComboOptions(
            AudioBitRateComboBox,
            MirrlySettingsGuard.GetAllowedAudioBitratesKbps(codec).Select(static bitrate => (bitrate.ToString(), $"{bitrate}K")));

        var supportsAudioBitRate = MirrlySettingsGuard.SupportsAudioBitrate(codec);
        var allowedBitrates = MirrlySettingsGuard.GetAllowedAudioBitratesKbps(codec);
        AudioBitRateRow.Visibility = supportsAudioBitRate ? Visibility.Visible : Visibility.Collapsed;
        AudioBitRateComboBox.IsEnabled = supportsAudioBitRate;
        var supportsAudioCodecOptions = MirrlySettingsGuard.SupportsAudioCodecOptions(codec);
        AudioCodecOptionsTextBox.Visibility = supportsAudioCodecOptions ? Visibility.Visible : Visibility.Collapsed;
        if (!supportsAudioCodecOptions)
        {
            AudioCodecOptionsTextBox.Text = string.Empty;
        }

        var normalizedBitRate = string.IsNullOrWhiteSpace(desiredBitRate) || allowedBitrates.Count == 0
            ? string.Empty
            : MirrlySettingsGuard.NormalizeAudioBitRate(desiredBitRate, codec, desiredBitRate);
        SetComboSelection(AudioBitRateComboBox, normalizedBitRate);
        RefreshRecordFormatDependentControls(desiredRecordFormat);
    }

    private void RefreshRecordFormatDependentControls(string desiredRecordFormat)
    {
        var hasRecordingPath = MirrlySettingsGuard.SupportsRecordingFormat(RecordPathTextBox.Text);
        RecordFormatRow.Visibility = hasRecordingPath ? Visibility.Visible : Visibility.Collapsed;

        ReplaceComboOptions(
            RecordFormatComboBox,
            MirrlySettingsGuard.GetAllowedRecordFormats(GetComboValue(AudioCodecComboBox))
                .Select(static format => (format, format)));

        var normalizedRecordFormat = hasRecordingPath
            ? MirrlySettingsGuard.NormalizeRecordFormat(desiredRecordFormat, GetComboValue(AudioCodecComboBox), RecordPathTextBox.Text)
            : string.Empty;
        SetComboSelection(RecordFormatComboBox, normalizedRecordFormat);
    }

    private void SetAudioVolumeValue(string value)
    {
        if (!double.TryParse(value, out var parsed))
        {
            parsed = 100;
        }

        parsed = Math.Clamp(parsed, 0, 200);
        AudioVolumeSlider.Value = parsed;
        AudioVolumeValueTextBlock.Text = $"{(int)parsed}%";
    }

    private void PopulateAudioOutputDeviceOptions()
    {
        AudioOutputDeviceComboBox.Items.Clear();
        AudioOutputDeviceComboBox.Items.Add(new ComboBoxItem
        {
            Content = "По умолчанию (системное)",
            Tag = string.Empty,
        });

        foreach (var device in _audioRenderDevices)
        {
            var label = device.IsDefault
                ? $"{device.DisplayName} (системное)"
                : device.DisplayName;

            AudioOutputDeviceComboBox.Items.Add(new ComboBoxItem
            {
                Content = label,
                Tag = device.Id,
            });
        }

        AudioOutputDeviceComboBox.SelectedIndex = 0;
    }

    private void EnsureAudioOutputDeviceOption(string configuredDeviceId)
    {
        if (string.IsNullOrWhiteSpace(configuredDeviceId))
        {
            return;
        }

        foreach (var item in AudioOutputDeviceComboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, configuredDeviceId, StringComparison.Ordinal))
            {
                return;
            }
        }

        AudioOutputDeviceComboBox.Items.Add(new ComboBoxItem
        {
            Content = $"Недоступно: {configuredDeviceId}",
            Tag = configuredDeviceId,
        });
    }

    private static string GetToggleValue(ToggleSwitch toggle) => toggle.IsOn ? "true" : "false";

    private static void SetToggleState(ToggleSwitch toggle, string value) =>
        toggle.IsOn = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static void EnsureComboOption(ComboBox comboBox, string value, Func<string, string>? formatter = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            var itemValue = item.Tag is string tag
                ? tag
                : item.Content?.ToString() ?? string.Empty;

            if (string.Equals(itemValue, value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        comboBox.Items.Add(new ComboBoxItem
        {
            Content = formatter is null ? value : formatter(value),
            Tag = value,
        });
    }

    private static void ReplaceComboOptions(ComboBox comboBox, IEnumerable<(string Content, string Tag)> options)
    {
        comboBox.Items.Clear();
        comboBox.Items.Add(new ComboBoxItem
        {
            Content = "По умолчанию",
            Tag = string.Empty,
        });

        foreach (var option in options)
        {
            comboBox.Items.Add(new ComboBoxItem
            {
                Content = option.Content,
                Tag = option.Tag,
            });
        }

        comboBox.SelectedIndex = 0;
    }

    private static string GetComboValue(ComboBox comboBox)
    {
        if (comboBox.SelectedItem is not ComboBoxItem item)
        {
            return string.Empty;
        }

        if (item.Tag is string tag)
        {
            return string.IsNullOrEmpty(tag) ? string.Empty : tag;
        }

        var content = item.Content?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content) ||
            content.StartsWith("По умолчанию", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return content.Split(' ')[0];
    }

    private static void SetComboSelection(ComboBox comboBox, string value)
    {
        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            var itemValue = item.Tag is string tag
                ? tag
                : item.Content?.ToString()?.Split(' ')[0] ?? string.Empty;

            if (string.Equals(itemValue, value ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }

        if (comboBox.Items.Count > 0)
        {
            comboBox.SelectedIndex = 0;
        }
    }

    private string GetSelectedVideoCodecForPersistence()
    {
        var selectedCodec = GetComboValue(VideoCodecComboBox);
        if (!string.IsNullOrWhiteSpace(selectedCodec))
        {
            return selectedCodec;
        }

        return GetValue(App.Service.GetEffectiveProductSectionSettings(CurrentSectionName, _sections), "video.codec");
    }

    private string GetSelectedAudioCodecForPersistence()
    {
        var selectedCodec = GetComboValue(AudioCodecComboBox);
        if (!string.IsNullOrWhiteSpace(selectedCodec))
        {
            return selectedCodec;
        }

        return GetValue(App.Service.GetEffectiveProductSectionSettings(CurrentSectionName, _sections), "audio.codec");
    }

    private void CategoryTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } ||
            string.Equals(tag, _activeCategoryTag, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeCategoryTag = tag;
        UpdateCategoryVisuals(tag, animate: true);
    }

    private void UpdateCategoryVisuals(string activeTag, bool animate)
    {
        var activeBg = new SolidColorBrush(Color.FromArgb(255, 27, 60, 102));
        var activeBorder = new SolidColorBrush(Color.FromArgb(255, 77, 163, 255));
        var activeFg = new SolidColorBrush(Color.FromArgb(255, 244, 248, 255));

        var idleBg = new SolidColorBrush(Color.FromArgb(255, 20, 26, 36));
        var idleBorder = new SolidColorBrush(Color.FromArgb(255, 35, 43, 57));
        var idleFg = new SolidColorBrush(Color.FromArgb(255, 164, 176, 196));

        foreach (var tag in CategoryTags)
        {
            if (FindName($"NavTab_{tag}") is Button tabButton)
            {
                var isSelected = string.Equals(tag, activeTag, StringComparison.OrdinalIgnoreCase);
                tabButton.Background = isSelected ? activeBg : idleBg;
                tabButton.BorderBrush = isSelected ? activeBorder : idleBorder;
                tabButton.BorderThickness = new Thickness(1);
                tabButton.Foreground = isSelected ? activeFg : idleFg;
            }

            if (FindName($"Section_{tag}") is UIElement sectionElement)
            {
                var isSelected = string.Equals(tag, activeTag, StringComparison.OrdinalIgnoreCase);
                sectionElement.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
                if (isSelected && animate)
                {
                    MirrlyMotion.AnimatePanelReveal(sectionElement, fromY: 6f, durationMs: 160);
                }
            }
        }
    }

    private void EnableVideoToggle_Toggled(object sender, RoutedEventArgs e)
    {
        UpdateVideoEnabledState();
    }

    private void UpdateVideoEnabledState()
    {
        if (VideoDependentPanel is null)
        {
            return;
        }

        VideoDependentPanel.Visibility = EnableVideoToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (EnableVideoToggle.IsOn && !_isLoading)
        {
            MirrlyMotion.AnimatePanelReveal(VideoDependentPanel, fromY: 4f, durationMs: 150);
        }
    }

    private void EnableAudioToggle_Toggled(object sender, RoutedEventArgs e)
    {
        UpdateAudioEnabledState();
    }

    private void UpdateAudioEnabledState()
    {
        if (AudioDependentPanel is null)
        {
            return;
        }

        AudioDependentPanel.Visibility = EnableAudioToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (EnableAudioToggle.IsOn && !_isLoading)
        {
            MirrlyMotion.AnimatePanelReveal(AudioDependentPanel, fromY: 4f, durationMs: 150);
        }
    }

    private void ShowMessage(
        string message,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        Exception? exception = null,
        string? source = null)
    {
        MainWindow.Instance.ShowNotification(message, severity, exception, source);
    }

    private async void ReloadButton_Click(object sender, RoutedEventArgs e)
    {
        MirrlyMotion.AnimateIconSpinOnce(ReloadSettingsIcon);
        await ReloadAsync();
        _ = MirrlyMotion.FlashIconConfirmAsync(ReloadSettingsIcon, holdMs: 850);
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e) =>
        App.Service.OpenProjectFolder();

    private void OpenSettingsFileButton_Click(object sender, RoutedEventArgs e) =>
        App.Service.OpenSettingsEditor();

    private void OpenScreenshotsFolderButton_Click(object sender, RoutedEventArgs e) =>
        App.Service.OpenScreenshotCapturesFolder();

    private void OpenErrorLogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            App.ErrorLog.OpenLogFile();
        }
        catch (Exception ex)
        {
            ShowMessage($"Не удалось открыть журнал ошибок: {ex.Message}", InfoBarSeverity.Error, ex, "Settings error log");
        }
    }

    private void ClearErrorLogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            App.ErrorLog.Clear();
            UpdateErrorLogSummary();
            ShowMessage("Журнал ошибок очищен.", InfoBarSeverity.Success);
            _ = MirrlyMotion.FlashIconConfirmAsync(ClearErrorLogIcon);
        }
        catch (Exception ex)
        {
            ShowMessage($"Не удалось очистить журнал ошибок: {ex.Message}", InfoBarSeverity.Error, ex, "Settings error log");
        }
    }

    private void SectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        var generation = ++_loadGeneration;
        try
        {
            LoadSection(CurrentSectionName);
            _isDirty = false;
            UpdateDirtyIndicator();
            if (FindName($"Section_{_activeCategoryTag}") is UIElement activeSection)
            {
                MirrlyMotion.AnimatePanelReveal(activeSection, fromY: 4f, durationMs: 140);
            }
        }
        finally
        {
            _isLoading = false;
            ScheduleCleanLoadReset(generation);
        }
    }

    private void AudioVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (AudioVolumeValueTextBlock is not null)
        {
            AudioVolumeValueTextBlock.Text = $"{(int)e.NewValue}%";
        }
    }

    private void VideoCodecComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        var effective = App.Service.GetEffectiveProductSectionSettings(CurrentSectionName, _sections);
        var selectedCodec = GetSelectedVideoCodecForPersistence();
        VideoCodecOptionsTextBox.Text = GetCodecStateValue(
            effective,
            BuildVideoCodecStateKey(selectedCodec, "codec_options"),
            VideoCodecOptionsTextBox.Text.Trim());
        RefreshVideoCodecDependentControls(
            GetCodecStateValue(effective, BuildVideoCodecStateKey(selectedCodec, "bit_rate"), GetComboValue(VideoBitRateComboBox)),
            GetCodecStateValue(effective, BuildVideoCodecStateKey(selectedCodec, "max_fps"), GetComboValue(MaxFpsComboBox)));
    }

    private void AudioCodecComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        var effective = App.Service.GetEffectiveProductSectionSettings(CurrentSectionName, _sections);
        var selectedCodec = GetSelectedAudioCodecForPersistence();
        AudioCodecOptionsTextBox.Text = GetCodecStateValue(
            effective,
            BuildAudioCodecStateKey(selectedCodec, "codec_options"),
            AudioCodecOptionsTextBox.Text.Trim());
        RefreshAudioCodecDependentControls(
            GetCodecStateValue(effective, BuildAudioCodecStateKey(selectedCodec, "bit_rate"), GetComboValue(AudioBitRateComboBox)),
            GetCodecStateValue(effective, BuildAudioCodecStateKey(selectedCodec, "record_format"), GetComboValue(RecordFormatComboBox)));
    }

    private void RecordPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        RefreshRecordFormatDependentControls(GetComboValue(RecordFormatComboBox));
    }

    private void HotKeyCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } ||
            !Enum.TryParse<MirrlyHotKeyAction>(tag, out var action))
        {
            return;
        }

        if (_recordingHotKeyAction == action)
        {
            CancelHotKeyRecording();
            return;
        }

        _recordingHotKeyAction = action;
        MainWindow.Instance.HotKeys?.Suspend();
        RefreshHotKeyUi();
        if (sender is Button captureButton)
        {
            captureButton.Focus(FocusState.Programmatic);
        }
    }

    private void HotKeyCaptureButton_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_recordingHotKeyAction is not { } action ||
            sender is not Button { Tag: string tag } ||
            !Enum.TryParse<MirrlyHotKeyAction>(tag, out var buttonAction) ||
            buttonAction != action)
        {
            return;
        }

        e.Handled = true;

        var key = e.Key;
        if (key == VirtualKey.Escape)
        {
            CancelHotKeyRecording();
            return;
        }

        if (MirrlyHotKeyService.IsModifierKey(key))
        {
            return;
        }

        var ctrl = IsKeyDown(VirtualKey.Control);
        var alt = IsKeyDown(VirtualKey.Menu);
        var shift = IsKeyDown(VirtualKey.Shift);
        var win = IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows);

        if (key is VirtualKey.Back or VirtualKey.Delete && !ctrl && !alt && !shift && !win)
        {
            _editingHotKeyConfig = _editingHotKeyConfig.WithBinding(action, string.Empty);
            FinishHotKeyRecording(changed: true);
            return;
        }

        var isGlobalAction = action is
            MirrlyHotKeyAction.ToggleWindow or
            MirrlyHotKeyAction.ToggleStream or
            MirrlyHotKeyAction.Screenshot or
            MirrlyHotKeyAction.TogglePhoneScreen;
        var isFunctionKey = key is >= VirtualKey.F1 and <= VirtualKey.F12;
        if (isGlobalAction && !ctrl && !alt && !shift && !win && !isFunctionKey)
        {
            ShowHotKeyHint("Для глобального сочетания используйте Ctrl, Alt, Shift, Win или F1-F12.", isError: true);
            return;
        }

        var combo = MirrlyHotKeyService.FormatKeyCombo(ctrl, alt, shift, win, key);
        if (string.IsNullOrWhiteSpace(combo))
        {
            ShowHotKeyHint("Эта клавиша не поддерживается как горячая клавиша.", isError: true);
            return;
        }

        _editingHotKeyConfig = _editingHotKeyConfig.WithBinding(action, combo);
        FinishHotKeyRecording(changed: true);
    }

    private void HotKeyCaptureButton_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_recordingHotKeyAction is not null)
        {
            CancelHotKeyRecording();
        }
    }

    private void HotKeyClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } ||
            !Enum.TryParse<MirrlyHotKeyAction>(tag, out var action))
        {
            return;
        }

        CancelHotKeyRecording();
        _editingHotKeyConfig = _editingHotKeyConfig.WithBinding(action, string.Empty);
        RefreshHotKeyUi();
        MarkDirty();
    }

    private void ResetHotKeysButton_Click(object sender, RoutedEventArgs e)
    {
        CancelHotKeyRecording();
        _editingHotKeyConfig = MirrlyHotKeyConfig.Default;
        _isLoading = true;
        try
        {
            HotKeysEnabledToggle.IsOn = _editingHotKeyConfig.Enabled;
        }
        finally
        {
            _isLoading = false;
        }

        RefreshHotKeyUi();
        MarkDirty();
    }

    private void FinishHotKeyRecording(bool changed)
    {
        _recordingHotKeyAction = null;
        MainWindow.Instance.HotKeys?.Resume();
        RefreshHotKeyUi();
        if (changed)
        {
            MarkDirty();
        }
    }

    private void CancelHotKeyRecording()
    {
        if (_recordingHotKeyAction is null)
        {
            return;
        }

        _recordingHotKeyAction = null;
        MainWindow.Instance.HotKeys?.Resume();
        RefreshHotKeyUi();
    }

    private void RefreshHotKeyUi()
    {
        if (HotKeyButton_ToggleWindow is null)
        {
            return;
        }

        var duplicates = MirrlyHotKeyService.FindDuplicateBindings(_editingHotKeyConfig);
        var osErrors = MainWindow.Instance.HotKeys?.RegistrationErrors;

        var defaultBg = new SolidColorBrush(Color.FromArgb(255, 20, 26, 36));
        var defaultBorder = new SolidColorBrush(Color.FromArgb(255, 42, 53, 72));
        var recordingBg = new SolidColorBrush(Color.FromArgb(255, 27, 60, 102));
        var recordingBorder = new SolidColorBrush(Color.FromArgb(255, 77, 163, 255));
        var conflictBorder = new SolidColorBrush(Color.FromArgb(255, 245, 183, 59));

        foreach (var (action, captureButton, clearButton) in new[]
        {
            (MirrlyHotKeyAction.ToggleWindow, HotKeyButton_ToggleWindow, HotKeyClear_ToggleWindow),
            (MirrlyHotKeyAction.ToggleStream, HotKeyButton_ToggleStream, HotKeyClear_ToggleStream),
            (MirrlyHotKeyAction.Screenshot, HotKeyButton_Screenshot, HotKeyClear_Screenshot),
            (MirrlyHotKeyAction.TogglePhoneScreen, HotKeyButton_TogglePhoneScreen, HotKeyClear_TogglePhoneScreen),
            (MirrlyHotKeyAction.DetachedFullscreen, HotKeyButton_DetachedFullscreen, HotKeyClear_DetachedFullscreen),
            (MirrlyHotKeyAction.DetachedAlwaysOnTop, HotKeyButton_DetachedAlwaysOnTop, HotKeyClear_DetachedAlwaysOnTop),
        })
        {
            var isRecording = _recordingHotKeyAction == action;
            var binding = _editingHotKeyConfig.GetBinding(action);
            var hasDuplicate = duplicates.ContainsKey(action);
            var hasOsError = osErrors is not null && osErrors.ContainsKey(action);

            captureButton.Content = isRecording
                ? "Нажмите клавиши..."
                : string.IsNullOrWhiteSpace(binding)
                    ? "Не назначено"
                    : binding;
            captureButton.Background = isRecording ? recordingBg : defaultBg;
            captureButton.BorderBrush = isRecording
                ? recordingBorder
                : (hasDuplicate || hasOsError)
                    ? conflictBorder
                    : defaultBorder;
            captureButton.Opacity = _editingHotKeyConfig.Enabled || action is MirrlyHotKeyAction.DetachedFullscreen or MirrlyHotKeyAction.DetachedAlwaysOnTop
                ? 1.0
                : 0.6;
            clearButton.IsEnabled = !string.IsNullOrWhiteSpace(binding);
        }

        if (_recordingHotKeyAction is not null)
        {
            ShowHotKeyHint("Нажмите сочетание клавиш (Esc - отмена, Backspace - очистить).", isError: false);
            return;
        }

        if (duplicates.Count > 0)
        {
            ShowHotKeyHint(duplicates.Values.First(), isError: true);
            return;
        }

        if (osErrors is not null && osErrors.Count > 0)
        {
            ShowHotKeyHint(osErrors.Values.First(), isError: true);
            return;
        }

        HotKeyStatusTextBlock.Visibility = Visibility.Collapsed;
    }

    private void ShowHotKeyHint(string text, bool isError)
    {
        HotKeyStatusTextBlock.Text = text;
        HotKeyStatusTextBlock.Foreground = isError
            ? new SolidColorBrush(Color.FromArgb(255, 245, 183, 59))
            : new SolidColorBrush(Color.FromArgb(255, 125, 188, 255));
        HotKeyStatusTextBlock.Visibility = Visibility.Visible;
    }

    private void AppUpdateService_UpdateStatusChanged(object? sender, AppUpdateResult result)
    {
        _ = DispatcherQueue.TryEnqueue(() => RefreshUpdateStatusCard(result));
    }

    private void RefreshUpdateStatusCard(AppUpdateResult? result)
    {
        if (AppUpdateStatusText is null || AppVersionBadge is null || AppVersionBadgeText is null)
        {
            return;
        }

        if (result is null)
        {
            AppUpdateStatusText.Text = $"Установлена: v{AppUpdateService.CurrentAppVersion}";
            SetUpdateBadge(
                "НЕ ПРОВЕРЕНО",
                Color.FromArgb(255, 20, 26, 36),
                Color.FromArgb(255, 34, 43, 59),
                Color.FromArgb(255, 154, 166, 184));
            return;
        }

        if (!result.CheckSucceeded)
        {
            AppUpdateStatusText.Text = result.StatusText;
            SetUpdateBadge(
                "ОШИБКА",
                Color.FromArgb(255, 42, 20, 25),
                Color.FromArgb(255, 122, 45, 54),
                Color.FromArgb(255, 242, 95, 107));
            return;
        }

        if (result.UpdateAvailable)
        {
            AppUpdateStatusText.Text = $"Текущая: v{AppUpdateService.CurrentAppVersion} · Доступна: {result.LatestVersion}";
            SetUpdateBadge(
                result.LatestVersion,
                Color.FromArgb(255, 36, 28, 14),
                Color.FromArgb(255, 110, 84, 30),
                Color.FromArgb(255, 245, 183, 59));
            return;
        }

        AppUpdateStatusText.Text = $"Установлена: v{AppUpdateService.CurrentAppVersion} · Актуально";
        SetUpdateBadge(
            "АКТУАЛЬНО",
            Color.FromArgb(255, 18, 39, 32),
            Color.FromArgb(255, 38, 90, 70),
            Color.FromArgb(255, 52, 211, 153));
    }

    private void SetUpdateBadge(string text, Color background, Color border, Color foreground)
    {
        AppVersionBadgeText.Text = text;
        AppVersionBadge.Background = new SolidColorBrush(background);
        AppVersionBadge.BorderBrush = new SolidColorBrush(border);
        AppVersionBadgeText.Foreground = new SolidColorBrush(foreground);
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        AppUpdateStatusText.Text = "Проверка GitHub...";
        SetUpdateBadge(
            "ПРОВЕРКА",
            Color.FromArgb(255, 21, 37, 61),
            Color.FromArgb(255, 44, 85, 138),
            Color.FromArgb(255, 77, 163, 255));

        try
        {
            var result = await AppUpdateService.CheckForUpdatesAsync();
            RefreshUpdateStatusCard(result);
            MainWindow.Instance.UpdateSidebarStatus(result);
            if (result.UpdateAvailable)
            {
                MainWindow.Instance.ShowUpdateModal(result);
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void OpenChangelogButton_Click(object sender, RoutedEventArgs e)
    {
        var last = AppUpdateService.LastCheckResult;
        if (last is not null && last.UpdateAvailable)
        {
            MainWindow.Instance.ShowUpdateModal(last);
            return;
        }

        MainWindow.Instance.ShowCurrentVersionModal();
    }

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
}
