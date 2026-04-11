using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PhoneDeck.Pages;

public sealed partial class SettingsPage : Page
{
    private Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);
    private bool _isLoading;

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
            var content = (SectionComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "global";
            return content.Split(' ')[0].ToLowerInvariant();
        }
    }

    private async Task ReloadAsync()
    {
        _isLoading = true;
        try
        {
            _sections = await App.Service.ReadIniAsync();
            LoadSection(CurrentSectionName);
            ShowMessage("Настройки перечитаны.", InfoBarSeverity.Success);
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
        var effective = App.Service.GetEffectiveSectionSettings(sectionName, _sections);
        SectionHintInfoBar.Message = App.Service.GetSectionMergeDescription(sectionName);

        SetComboSelection(PauseOnExitComboBox, GetValue(effective, "pause_on_exit"));

        SetComboSelection(KeyboardModeComboBox, GetValue(effective, "keyboard_mode"));
        SetComboSelection(MouseModeComboBox, GetValue(effective, "mouse_mode"));
        SetComboSelection(DisplayImePolicyComboBox, GetValue(effective, "display_ime_policy"));
        SetToggleState(ShowImeToggle, GetValue(effective, "show_ime_with_hard_keyboard"));
        SetToggleState(PreferTextToggle, GetValue(effective, "prefer_text"));
        SetToggleState(NoClipboardAutosyncToggle, GetValue(effective, "no_clipboard_autosync"));

        SetComboSelection(VideoCodecComboBox, GetValue(effective, "video_codec"));
        VideoBitRateTextBox.Text = GetValue(effective, "video_bit_rate");
        MaxFpsTextBox.Text = GetValue(effective, "max_fps");
        VideoBufferTextBox.Text = GetValue(effective, "video_buffer");
        VideoCodecOptionsTextBox.Text = GetValue(effective, "video_codec_options");
        MaxSizeTextBox.Text = GetValue(effective, "max_size");
        SetToggleState(EnableVideoToggle, GetValue(effective, "enable_video"));
        SetToggleState(ShowTouchesToggle, GetValue(effective, "show_touches"));

        SetComboSelection(AudioCodecComboBox, GetValue(effective, "audio_codec"));
        SetComboSelection(AudioSourceComboBox, GetValue(effective, "audio_source"));
        AudioBitRateTextBox.Text = GetValue(effective, "audio_bit_rate");
        AudioBufferTextBox.Text = GetValue(effective, "audio_buffer");
        AudioOutputBufferTextBox.Text = GetValue(effective, "audio_output_buffer");
        AudioCodecOptionsTextBox.Text = GetValue(effective, "audio_codec_options");
        SetToggleState(EnableAudioToggle, GetValue(effective, "enable_audio"));
        SetToggleState(AudioDupToggle, GetValue(effective, "audio_dup"));
        SetToggleState(RequireAudioToggle, GetValue(effective, "require_audio"));

        SetToggleState(AlwaysOnTopToggle, GetValue(effective, "always_on_top"));
        SetToggleState(FullscreenToggle, GetValue(effective, "fullscreen_on_start"));
        SetToggleState(BorderlessToggle, GetValue(effective, "window_borderless"));
        SetToggleState(StayAwakeToggle, GetValue(effective, "stay_awake"));
        SetToggleState(TurnScreenOffToggle, GetValue(effective, "turn_screen_off_start"));
        SetToggleState(DisableScreensaverToggle, GetValue(effective, "disable_screensaver"));
        SetToggleState(PrintFpsToggle, GetValue(effective, "print_fps"));

        WindowTitleTextBox.Text = GetValue(effective, "window_title");
        ShortcutModTextBox.Text = GetValue(effective, "shortcut_mod");
        WindowWidthTextBox.Text = GetValue(effective, "window_width");
        WindowHeightTextBox.Text = GetValue(effective, "window_height");
        ScreenOffTimeoutTextBox.Text = GetValue(effective, "screen_off_timeout");

        RecordPathTextBox.Text = GetValue(effective, "record_path");
        SetComboSelection(RecordFormatComboBox, GetValue(effective, "record_format"));

        SetToggleState(ForceAdbForwardToggle, GetValue(effective, "force_adb_forward"));
        PortRangeTextBox.Text = GetValue(effective, "port_range");
        SetToggleState(UseUsbByDefaultToggle, GetValue(effective, "use_usb_by_default"));
        SetToggleState(ReconnectLastDeviceToggle, GetValue(effective, "reconnect_last_device"));
        SetToggleState(PreferConnectedDeviceToggle, GetValue(effective, "prefer_connected_device"));
    }

    private async Task SaveAsync()
    {
        try
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["pause_on_exit"] = GetComboValue(PauseOnExitComboBox),
                ["keyboard_mode"] = GetComboValue(KeyboardModeComboBox),
                ["mouse_mode"] = GetComboValue(MouseModeComboBox),
                ["display_ime_policy"] = GetComboValue(DisplayImePolicyComboBox),
                ["show_ime_with_hard_keyboard"] = GetToggleValue(ShowImeToggle),
                ["prefer_text"] = GetToggleValue(PreferTextToggle),
                ["no_clipboard_autosync"] = GetToggleValue(NoClipboardAutosyncToggle),

                ["video_codec"] = GetComboValue(VideoCodecComboBox),
                ["video_bit_rate"] = VideoBitRateTextBox.Text.Trim(),
                ["max_fps"] = MaxFpsTextBox.Text.Trim(),
                ["video_buffer"] = VideoBufferTextBox.Text.Trim(),
                ["video_codec_options"] = VideoCodecOptionsTextBox.Text.Trim(),
                ["enable_video"] = GetToggleValue(EnableVideoToggle),
                ["max_size"] = MaxSizeTextBox.Text.Trim(),
                ["show_touches"] = GetToggleValue(ShowTouchesToggle),

                ["audio_codec"] = GetComboValue(AudioCodecComboBox),
                ["audio_source"] = GetComboValue(AudioSourceComboBox),
                ["audio_bit_rate"] = AudioBitRateTextBox.Text.Trim(),
                ["audio_buffer"] = AudioBufferTextBox.Text.Trim(),
                ["audio_output_buffer"] = AudioOutputBufferTextBox.Text.Trim(),
                ["audio_codec_options"] = AudioCodecOptionsTextBox.Text.Trim(),
                ["enable_audio"] = GetToggleValue(EnableAudioToggle),
                ["audio_dup"] = GetToggleValue(AudioDupToggle),
                ["require_audio"] = GetToggleValue(RequireAudioToggle),

                ["always_on_top"] = GetToggleValue(AlwaysOnTopToggle),
                ["fullscreen_on_start"] = GetToggleValue(FullscreenToggle),
                ["window_borderless"] = GetToggleValue(BorderlessToggle),
                ["stay_awake"] = GetToggleValue(StayAwakeToggle),
                ["turn_screen_off_start"] = GetToggleValue(TurnScreenOffToggle),
                ["disable_screensaver"] = GetToggleValue(DisableScreensaverToggle),
                ["print_fps"] = GetToggleValue(PrintFpsToggle),

                ["window_title"] = WindowTitleTextBox.Text.Trim(),
                ["shortcut_mod"] = ShortcutModTextBox.Text.Trim(),
                ["window_width"] = WindowWidthTextBox.Text.Trim(),
                ["window_height"] = WindowHeightTextBox.Text.Trim(),
                ["screen_off_timeout"] = ScreenOffTimeoutTextBox.Text.Trim(),

                ["record_path"] = RecordPathTextBox.Text.Trim(),
                ["record_format"] = GetComboValue(RecordFormatComboBox),

                ["force_adb_forward"] = GetToggleValue(ForceAdbForwardToggle),
                ["port_range"] = PortRangeTextBox.Text.Trim(),
                ["use_usb_by_default"] = GetToggleValue(UseUsbByDefaultToggle),
                ["reconnect_last_device"] = GetToggleValue(ReconnectLastDeviceToggle),
                ["prefer_connected_device"] = GetToggleValue(PreferConnectedDeviceToggle),
            };

            await App.Service.SaveEffectiveSectionAsync(CurrentSectionName, values);
            _sections = await App.Service.ReadIniAsync();
            LoadSection(CurrentSectionName);
            ShowMessage($"Секция [{CurrentSectionName}] сохранена без потери inherited-настроек.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowMessage($"Ошибка сохранения: {ex.Message}", InfoBarSeverity.Error, ex, "Settings save");
        }
    }

    private static string GetValue(IReadOnlyDictionary<string, string> section, string key) =>
        section.TryGetValue(key, out var value) ? value : string.Empty;

    private static string GetToggleValue(ToggleSwitch toggle) => toggle.IsOn ? "true" : "false";

    private static void SetToggleState(ToggleSwitch toggle, string value) =>
        toggle.IsOn = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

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

    private void SettingsNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem navItem)
        {
            UpdateSectionVisibility(navItem.Tag?.ToString());
        }
    }

    private void UpdateSectionVisibility(string? activeTag)
    {
        var tags = new[] { "profiles", "video", "audio", "input", "window", "advanced" };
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

    private void SectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        LoadSection(CurrentSectionName);
    }
}
