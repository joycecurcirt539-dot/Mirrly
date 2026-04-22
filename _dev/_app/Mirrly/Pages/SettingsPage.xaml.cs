using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Mirrly.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mirrly.Models;

namespace Mirrly.Pages;

public sealed partial class SettingsPage : Page
{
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

    private const string TestProfilesSummary = """
Баланс
- h264
- 10 Мбит/с
- 60 FPS
- opus 128 Кбит/с
- аудио буферы 45 / 45 мс

Максимальное качество
- h265
- 24 Мбит/с
- 120 FPS
- flac
- выходной аудио-буфер 50 мс

Низкая задержка
- h265
- 6 Мбит/с
- 120 FPS
- flac
- аудио буферы 30 / 20 мс
- USB по умолчанию + adb forward
""";

    private const string TestResultsSummary = """
Аудио hardening baseline
- До hardening: за 60s Wi-Fi было 175788 dropped audio frames и 560 underruns.
- После smooth buffering fix: 60s Wi-Fi при 45 мс дало 384 dropped audio frames, 1 underrun, 8 sync corrections, avg 74 ms, max 81 ms.

Long-run soak
- Wi-Fi 180s: audioFramesDropped=0, audioUnderruns=5, audioSyncCorrections=0, avgAudioLatencyMs=73, maxAudioLatencyMs=80.
- USB 180s: audioFramesDropped=0, audioUnderruns=39, audioSyncCorrections=0, avgAudioLatencyMs=73, maxAudioLatencyMs=80.

Wi-Fi codec sweep 2026-04-21
- Баланс + h264 + opus: videoFrames=7081, audioFramesDropped=0, audioUnderruns=11, audioSyncCorrections=0, avgAudioLatencyMs=73, maxAudioLatencyMs=80.
- Баланс + h265 + opus: videoFrames=7275, audioFramesDropped=432, audioUnderruns=2, audioSyncCorrections=9, avgAudioLatencyMs=73, maxAudioLatencyMs=80.
- Баланс + h264 + aac: videoFrames=7237, audioFramesDropped=576, audioUnderruns=0, audioSyncCorrections=12, avgAudioLatencyMs=80, maxAudioLatencyMs=87.
- Баланс + h264 + flac: videoFrames=7232, audioFramesDropped=528, audioUnderruns=0, audioSyncCorrections=11, avgAudioLatencyMs=71, maxAudioLatencyMs=80.
- Баланс + h264 + raw: videoFrames=7227, audioFramesDropped=480, audioUnderruns=0, audioSyncCorrections=10, avgAudioLatencyMs=72, maxAudioLatencyMs=80.
- Максимальное качество + h264 + opus: videoFrames=6956, audioFramesDropped=528, audioUnderruns=0, audioSyncCorrections=11, avgAudioLatencyMs=81, maxAudioLatencyMs=88.
- Максимальное качество + h265 + opus: videoFrames=7207, audioFramesDropped=432, audioUnderruns=1, audioSyncCorrections=9, avgAudioLatencyMs=83, maxAudioLatencyMs=90.
- Максимальное качество + h264 + flac: videoFrames=7224, audioFramesDropped=528, audioUnderruns=0, audioSyncCorrections=11, avgAudioLatencyMs=81, maxAudioLatencyMs=88.
- Максимальное качество + h264 + raw: videoFrames=7206, audioFramesDropped=528, audioUnderruns=1, audioSyncCorrections=11, avgAudioLatencyMs=83, maxAudioLatencyMs=90.
- Максимальное качество + h265 + flac: videoFrames=7204, audioFramesDropped=432, audioUnderruns=1, audioSyncCorrections=9, avgAudioLatencyMs=83, maxAudioLatencyMs=90.
- Максимальное качество + h265 + raw: videoFrames=7212, audioFramesDropped=480, audioUnderruns=2, audioSyncCorrections=10, avgAudioLatencyMs=82, maxAudioLatencyMs=89.
- Низкая задержка + h264 + opus: videoFrames=6270, audioFramesDropped=480, audioUnderruns=0, audioSyncCorrections=10, avgAudioLatencyMs=52, maxAudioLatencyMs=60.
- Низкая задержка + h265 + opus: videoFrames=7204, audioFramesDropped=432, audioUnderruns=0, audioSyncCorrections=9, avgAudioLatencyMs=43, maxAudioLatencyMs=60.
- Низкая задержка + h264 + aac: videoFrames=7247, audioFramesDropped=528, audioUnderruns=0, audioSyncCorrections=11, avgAudioLatencyMs=51, maxAudioLatencyMs=60.
- Низкая задержка + h264 + flac: videoFrames=7247, audioFramesDropped=432, audioUnderruns=0, audioSyncCorrections=9, avgAudioLatencyMs=43, maxAudioLatencyMs=60.
- Низкая задержка + h264 + raw: videoFrames=7196, audioFramesDropped=384, audioUnderruns=6, audioSyncCorrections=8, avgAudioLatencyMs=53, maxAudioLatencyMs=60.
- Низкая задержка + h265 + aac: videoFrames=7176, audioFramesDropped=480, audioUnderruns=2, audioSyncCorrections=10, avgAudioLatencyMs=53, maxAudioLatencyMs=60.
- Низкая задержка + h265 + flac: videoFrames=7150, audioFramesDropped=384, audioUnderruns=0, audioSyncCorrections=8, avgAudioLatencyMs=44, maxAudioLatencyMs=60.
- Низкая задержка + h265 + raw: videoFrames=7195, audioFramesDropped=336, audioUnderruns=1, audioSyncCorrections=7, avgAudioLatencyMs=53, maxAudioLatencyMs=60.

Промежуточный вывод
- На текущем Wi-Fi baseline лучший общий результат пока у h264 + opus.
- Баланс как продуктовый default теперь фиксируем как h264 + opus при 10 Мбит/с и 60 FPS, чтобы он был спокойнее и шире по совместимости.
- h265 дает больше videoFrames, но приносит audioFramesDropped и sync corrections.
- aac/flac/raw на этом устройстве хуже opus по dropped frames и sync corrections, даже когда underruns = 0.
- Максимальное качество на текущем Wi-Fi уже заметно тяжелее Баланса независимо от h264/h265.
- Для product default h264 + opus пока выглядит самым надежным сочетанием.
- Во всех проверенных сочетаниях Максимального качества flac/raw не дали преимущества над opus по цифрам.
- Если смотреть только на Wi-Fi counters, лучший компромисс для Максимального качества сейчас скорее h264 + opus, а не более экзотические сочетания.
- Для Низкой задержки лучший общий Wi-Fi результат по цифрам сейчас у h265 + raw, но это уже не универсальный default, а более рискованный low-latency preset.
- Если нужен более консервативный low-latency baseline, то h265 + flac выглядит чище по underruns при почти тех же dropped/sync.
- Низкая задержка на h264 + opus показала странный warmup с медленным набором videoFrames в начале прогона, это стоит отдельно проверить глазами потом.
- Текущий рабочий кандидат для product default в профиле Низкая задержка: h265 + flac.
- h265 + raw пока оставляем как быстрый агрессивный вариант для ручного выбора и живой проверки ушами.
- Максимальное качество теперь настраиваем не под минимальные counters, а под максимально плотную картинку и лучший звук с допустимой ценой по задержке.
- Текущий рабочий кандидат для product default в профиле Максимальное качество: h265 + flac, 24 Мбит/с, 120 FPS.
- Безлимитный видео-битрейт пока оставляем как ручной advanced-вариант, а не дефолт профиля.

Незакрытые физические сценарии
- cable pull / reconnect
- phone sleep / wake
- detached window
- default audio device change
""";

    private const string TestCodecPlanSummary = """
Текущий план
- AV1 не делаем частью стандартных профилей.
- AV1 оставляем только как экспериментальный ручной выбор.
- Основной практический проход: h264 и h265.
- Аудио-проход: opus, aac, flac.
- Первый hardening-проход: UI и launch должны зажимать несовместимые bitrate/FPS/buffer значения до безопасных.

Текущий этап
1. Утвердить кандидата для Низкой задержки.
2. Зафиксировать Баланс как спокойный everyday-default.
3. Дожать Максимальное качество как тяжелый quality-first профиль и потом добрать субъективную оценку ушами.

Что сравниваем
- визуальная плавность
- субъективная четкость картинки
- стабильность аудио
- underruns / sync corrections
- поведение на Wi-Fi и USB

Как использовать вкладку
- после каждого прогона обновляем здесь текущие выводы
- когда этап настройки профилей и кодеков закончится, вкладку удаляем
- текущий дефолт-кандидат для Низкой задержки: h265 + flac
- текущий агрессивный ручной кандидат для Низкой задержки: h265 + raw
- текущий дефолт-кандидат для Баланса: h264 + opus, 10 Мбит/с, 60 FPS
- текущий дефолт-кандидат для Максимального качества: h265 + flac, 24 Мбит/с, 120 FPS

Шаблон записи результата
- транспорт: Wi-Fi
- профиль:
- видео-кодек:
- аудио-кодек:
- bitrate / fps / buffers:
- субъективно:
- counters:

Что уже видно как общие настройки вне профиля
- audio.output_device
- audio.volume_percent
- input.keyboard_mode / input.mouse_mode / input.display_ime_policy
- clipboard.disable_autosync
- preview.fullscreen_on_start / preview.detached.stretch
- window.title / window.shortcut_mod / window.width / window.height
- device.screen_off_timeout
- recording.path / recording.format
- transport.port_range / reconnect policy
""";

    private Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AudioRenderDeviceInfo> _audioRenderDevices = [];
    // Suppress SelectionChanged handlers until the page has fully loaded.
    private bool _isLoading = true;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (SectionComboBox.SelectedIndex < 0)
        {
            SectionComboBox.SelectedIndex = 0;
        }

        SettingsNav.SelectedItem = SettingsNav.MenuItems[0];
        await ReloadAsync();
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
        try
        {
            _sections = await App.Service.ReadProductIniAsync();
            _audioRenderDevices = App.Service.GetAudioRenderDevices();
            PopulateAudioOutputDeviceOptions();
            PopulateTestSection();
            LoadSection(CurrentSectionName);
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка чтения: {ex.Message}", InfoBarSeverity.Error, ex, "Settings reload");
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadSection(string sectionName)
    {
        var effective = App.Service.GetEffectiveProductSectionSettings(sectionName, _sections);
        var sectionLabel = MirrlyProfileCatalog.GetUserLabel(sectionName);
        SectionHintInfoBar.Title = sectionName.Equals(MirrlyProfileCatalog.GlobalId, StringComparison.OrdinalIgnoreCase)
            ? sectionLabel
            : $"Профиль: {sectionLabel}";
        SectionHintInfoBar.Message = App.Service.GetSectionMergeDescription(sectionName);
        ScreenshotCapturesPathTextBox.Text = App.Service.Context.ScreenshotCapturesPath;

        SetComboSelection(PauseOnExitComboBox, GetValue(effective, "legacy.pause_on_exit"));

        SetComboSelection(KeyboardModeComboBox, GetValue(effective, "input.keyboard_mode"));
        SetComboSelection(MouseModeComboBox, GetValue(effective, "input.mouse_mode"));
        SetComboSelection(DisplayImePolicyComboBox, GetValue(effective, "input.display_ime_policy"));
        SetToggleState(ShowImeToggle, GetValue(effective, "input.show_ime_with_hard_keyboard"));
        SetToggleState(PreferTextToggle, GetValue(effective, "input.prefer_text"));
        SetToggleState(NoClipboardAutosyncToggle, GetValue(effective, "clipboard.disable_autosync"));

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

        SetToggleState(AlwaysOnTopToggle, GetValue(effective, "window.always_on_top"));
        SetToggleState(FullscreenToggle, GetValue(effective, "preview.fullscreen_on_start"));
        SetToggleState(BorderlessToggle, GetValue(effective, "window.borderless"));
        SetToggleState(StayAwakeToggle, GetValue(effective, "device.stay_awake"));
        SetToggleState(TurnScreenOffToggle, GetValue(effective, "device.turn_screen_off_on_start"));
        SetToggleState(DisableScreensaverToggle, GetValue(effective, "system.disable_screensaver"));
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
            };

            var videoCodecForPersistence = GetSelectedVideoCodecForPersistence();
            values[BuildVideoCodecStateKey(videoCodecForPersistence, "bit_rate")] = GetComboValue(VideoBitRateComboBox);
            values[BuildVideoCodecStateKey(videoCodecForPersistence, "max_fps")] = GetComboValue(MaxFpsComboBox);
            values[BuildVideoCodecStateKey(videoCodecForPersistence, "codec_options")] = VideoCodecOptionsTextBox.Text.Trim();

            var audioCodecForPersistence = GetSelectedAudioCodecForPersistence();
            values[BuildAudioCodecStateKey(audioCodecForPersistence, "bit_rate")] = GetComboValue(AudioBitRateComboBox);
            values[BuildAudioCodecStateKey(audioCodecForPersistence, "codec_options")] = AudioCodecOptionsTextBox.Text.Trim();
            values[BuildAudioCodecStateKey(audioCodecForPersistence, "record_format")] = GetComboValue(RecordFormatComboBox);

            await SaveMirroredSettingsAsync(CurrentSectionName, values);
            _sections = await App.Service.ReadProductIniAsync();
            LoadSection(CurrentSectionName);
            var sectionLabel = MirrlyProfileCatalog.GetUserLabel(CurrentSectionName);
            var successMessage = CurrentSectionName.Equals(MirrlyProfileCatalog.GlobalId, StringComparison.OrdinalIgnoreCase)
                ? $"{sectionLabel} сохранены."
                : $"Профиль «{sectionLabel}» сохранён.";
            ShowMessage(successMessage, InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка сохранения: {ex.Message}", InfoBarSeverity.Error, ex, "Settings save");
        }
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

    private void PopulateTestSection()
    {
        TestProfilesTextBox.Text = TestProfilesSummary;
        TestResultsTextBox.Text = TestResultsSummary;
        TestCodecPlanTextBox.Text = TestCodecPlanSummary;
    }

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

        parsed = parsed switch
        {
            < 0 => 0,
            > 200 => 200,
            _ => parsed,
        };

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

    private static string FormatBitRateValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return value.Trim().TrimEnd('M', 'm', 'K', 'k');
    }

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
            if (string.IsNullOrEmpty(tag))
            {
                return string.Empty;
            }

            return tag;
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

    private void SettingsNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem navItem)
        {
            UpdateSectionVisibility(navItem.Tag?.ToString());
        }
    }

    private void UpdateSectionVisibility(string? activeTag)
    {
        var tags = new[] { "profiles", "video", "audio", "input", "window", "test", "advanced" };
        foreach (var tag in tags)
        {
            var element = FindName($"Section_{tag}") as UIElement;
            if (element != null)
            {
                element.Visibility = tag == activeTag ? Visibility.Visible : Visibility.Collapsed;
            }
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

    private async void ReloadButton_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

    private async void SaveButton_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        App.Service.OpenProjectFolder();
    }

    private void OpenSettingsFileButton_Click(object sender, RoutedEventArgs e)
    {
        App.Service.OpenSettingsEditor();
    }

    private void OpenScreenshotsFolderButton_Click(object sender, RoutedEventArgs e)
    {
        App.Service.OpenScreenshotCapturesFolder();
    }

    private void SectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        LoadSection(CurrentSectionName);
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
}
