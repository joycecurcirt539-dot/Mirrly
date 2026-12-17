using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Mirrly.Setup;

public partial class MainWindow : Window
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private enum ScreenMode { Welcome, Unsupported, Progress, Done, Uninstall }

    private readonly bool _isPreview;
    private ScreenMode _mode;
    private bool _ru;
    private bool _installSucceeded;
    private bool _uninstalledDone;
    private SystemChecks.PreflightReport _report;
    private CancellationTokenSource? _cts;

    public MainWindow(bool startInUninstall, string? overrideDir = null, string? previewView = null)
    {
        InitializeComponent();

        _ru = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);
        _isPreview = !string.IsNullOrWhiteSpace(previewView);

        string defaultDir = !string.IsNullOrWhiteSpace(overrideDir)
            ? overrideDir!
            : InstallEngine.TryGetExistingInstallDirectory() ?? InstallEngine.GetDefaultInstallDirectory();
        _report = SystemChecks.InspectSystem(defaultDir);

        LoadEmbeddedLogo();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int pref = DWMWCP_ROUND;
            try { DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int)); } catch { }
        };

        InstallPathBox.Text = defaultDir;

        if (!string.IsNullOrWhiteSpace(previewView))
        {
            switch (previewView!.Trim().ToLowerInvariant())
            {
                case "progress":
                    SwitchMode(ScreenMode.Progress);
                    InstallProgressBar.Value = 64;
                    ProgressPercentText.Text = "64%";
                    ProgressStatusText.Text = _ru ? "Распаковка файлов приложения..." : "Extracting application files...";
                    break;
                case "done":
                    _installSucceeded = true;
                    DoneBodyText.Text = _ru
                        ? "Mirrly установлен в C:\\Program Files\\Mirrly."
                        : "Mirrly installed to C:\\Program Files\\Mirrly.";
                    SwitchMode(ScreenMode.Done);
                    break;
                case "uninstall":
                    UninstallPathText.Text = defaultDir;
                    SwitchMode(ScreenMode.Uninstall);
                    break;
                case "unsupported":
                    SwitchMode(ScreenMode.Unsupported);
                    break;
                default:
                    SwitchMode(ScreenMode.Welcome);
                    break;
            }
        }
        else if (startInUninstall)
        {
            UninstallPathText.Text = defaultDir;
            SwitchMode(ScreenMode.Uninstall);
        }
        else if (!_report.IsOsSupported)
        {
            SwitchMode(ScreenMode.Unsupported);
        }
        else
        {
            SwitchMode(ScreenMode.Welcome);
        }

        ApplyLocalization();
    }

    private void LoadEmbeddedLogo()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mirrly.Setup.Logo.png");
            if (stream == null)
            {
                return;
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            LogoImage.Source = bmp;
        }
        catch { }
    }

    private void SwitchMode(ScreenMode mode)
    {
        _mode = mode;
        WelcomeView.Visibility = mode == ScreenMode.Welcome ? Visibility.Visible : Visibility.Collapsed;
        UnsupportedView.Visibility = mode == ScreenMode.Unsupported ? Visibility.Visible : Visibility.Collapsed;
        ProgressView.Visibility = mode == ScreenMode.Progress ? Visibility.Visible : Visibility.Collapsed;
        DoneView.Visibility = mode == ScreenMode.Done ? Visibility.Visible : Visibility.Collapsed;
        UninstallView.Visibility = mode == ScreenMode.Uninstall ? Visibility.Visible : Visibility.Collapsed;
        RefreshButtonsAndStatus();
    }

    private void ApplyLocalization()
    {
        LangSwitchText.Text = _ru ? "RU" : "EN";
        BrandSubtitleText.Text = _ru
            ? "Установщик и проверка среды Windows"
            : "Installer & Windows environment preflight";

        PreflightHeader.Text = _ru ? "ПРОВЕРКА СИСТЕМЫ" : "SYSTEM PREFLIGHT";
        OsCheckLabel.Text = _ru
            ? "Операционная система (требуется Win10 1809+ x64)"
            : "Operating system (requires Win10 1809+ x64)";
        VcCheckLabel.Text = "Microsoft Visual C++ 2015-2022 Redistributable (x64)";
        DiskCheckLabel.Text = _ru
            ? "Свободное место на диске (требуется 350 МБ)"
            : "Available disk space (350 MB required)";

        InstallPathHeader.Text = _ru ? "ПАПКА УСТАНОВКИ" : "INSTALL FOLDER";
        BrowseButtonText.Text = _ru ? "Обзор..." : "Browse...";
        OptionsHeader.Text = _ru ? "ПАРАМЕТРЫ" : "OPTIONS";
        InstallVcCheck.Content = _ru ? "Установить VC++ x64 при отсутствии" : "Install VC++ x64 if missing";
        DesktopShortcutCheck.Content = _ru ? "Создать ярлык на Рабочем столе" : "Create Desktop shortcut";
        StartMenuShortcutCheck.Content = _ru ? "Добавить ярлыки в меню Пуск" : "Create Start Menu shortcuts";
        RunAtStartupCheck.Content = _ru ? "Запускать вместе с Windows" : "Run at Windows startup";

        UnsupportedTitle.Text = _ru ? "Операционная система не поддерживается" : "Unsupported Operating System";
        UnsupportedDetectedText.Text = _ru
            ? $"Обнаружено: Windows {_report.OsMajor}.{_report.OsMinor} (сборка {_report.OsBuild}), x64: {(_report.Is64BitOs ? "Да" : "Нет")}"
            : $"Detected: Windows {_report.OsMajor}.{_report.OsMinor} (build {_report.OsBuild}), x64: {(_report.Is64BitOs ? "Yes" : "No")}";
        UnsupportedReasonText.Text = _ru
            ? "Mirrly v5.1.0 требует 64-разрядную Windows 10 версии 1809 (сборка 17763) или выше, либо Windows 11 x64."
            : "Mirrly v5.1.0 requires 64-bit Windows 10 1809 (build 17763) or later, or Windows 11 x64.";

        UninstallTitleText.Text = _ru ? "Удаление Mirrly" : "Uninstall Mirrly";
        UninstallDescText.Text = _ru
            ? "Установщик остановит процессы Mirrly и ADB, удалит ярлыки, записи реестра и файлы приложения."
            : "Setup will stop Mirrly and ADB processes, and remove shortcuts, registry keys, and application files.";
        RemoveUserDataCheck.Content = _ru
            ? "Также удалить настройки, снимки и кэш (%LocalAppData%\\Mirrly)"
            : "Also remove user settings, screenshots, and runtime cache (%LocalAppData%\\Mirrly)";

        LaunchAfterFinishCheck.Content = _ru
            ? "Запустить Mirrly сразу после закрытия установщика"
            : "Launch Mirrly after closing Setup";

        ProgressTitleText.Text = _ru ? "Установка Mirrly..." : "Installing Mirrly...";
        if (_isPreview && _mode == ScreenMode.Done)
        {
            DoneTitleText.Text = _ru ? "Установка завершена" : "Installation completed";
            DoneTitleText.Foreground = (Brush)Application.Current.Resources["SuccessBrush"];
            DoneBodyText.Text = _ru
                ? "Mirrly установлен в C:\\Program Files\\Mirrly."
                : "Mirrly installed to C:\\Program Files\\Mirrly.";
        }

        RefreshPreflightBadges();
        ValidateCurrentPath();
        RefreshButtonsAndStatus();
    }

    private void RefreshPreflightBadges()
    {
        if (_report.IsOsSupported)
        {
            SetBadge(OsBadge, OsBadgeText, $"Win10+ ({_report.OsBuild}) x64", isOk: true);
        }
        else
        {
            SetBadge(OsBadge, OsBadgeText, $"Win {_report.OsMajor}.{_report.OsMinor} ({_report.OsBuild})", isError: true);
        }

        if (_report.HasVcRedistX64)
        {
            SetBadge(VcBadge, VcBadgeText, _ru ? "Установлен" : "Installed", isOk: true);
        }
        else
        {
            SetBadge(VcBadge, VcBadgeText, _ru ? "Будет установлен" : "Will install", isWarn: true);
        }

        long freeBytes = SystemChecks.GetAvailableFreeSpaceBytes(InstallPathBox?.Text);
        if (freeBytes < 0)
        {
            SetBadge(DiskBadge, DiskBadgeText, _ru ? "Не проверено" : "Unknown", isWarn: true);
        }
        else
        {
            double freeGb = freeBytes / (1024.0 * 1024.0 * 1024.0);
            string label = freeGb >= 1.0
                ? $"{freeGb:0.1} " + (_ru ? "ГБ свободно" : "GB free")
                : $"{freeBytes / (1024.0 * 1024.0):0} " + (_ru ? "МБ свободно" : "MB free");
            SetBadge(DiskBadge, DiskBadgeText, label, isOk: freeBytes >= SystemChecks.MinRequiredFreeBytes, isError: freeBytes < SystemChecks.MinRequiredFreeBytes);
        }
    }

    private static void SetBadge(Border border, TextBlock label, string text, bool isOk = false, bool isWarn = false, bool isError = false)
    {
        label.Text = text;
        if (isOk)
        {
            border.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x34, 0xD3, 0x99));
            border.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x34, 0xD3, 0x99));
            label.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
        }
        else if (isWarn)
        {
            border.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xF5, 0xB7, 0x3B));
            border.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xF5, 0xB7, 0x3B));
            label.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xB7, 0x3B));
        }
        else if (isError)
        {
            border.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xF2, 0x5F, 0x6B));
            border.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xF2, 0x5F, 0x6B));
            label.Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0x5F, 0x6B));
        }
    }

    private bool ValidateCurrentPath()
    {
        var (ok, err, warn) = SystemChecks.ValidateInstallPath(InstallPathBox.Text, _ru);
        if (!ok && err != null)
        {
            PathValidationText.Text = err;
            PathValidationText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
            PathValidationText.Visibility = Visibility.Visible;
            return false;
        }

        if (!string.IsNullOrEmpty(warn))
        {
            PathValidationText.Text = warn;
            PathValidationText.Foreground = (Brush)Application.Current.Resources["WarningBrush"];
            PathValidationText.Visibility = Visibility.Visible;
            return true;
        }

        PathValidationText.Visibility = Visibility.Collapsed;
        return true;
    }

    private void RefreshButtonsAndStatus()
    {
        switch (_mode)
        {
            case ScreenMode.Welcome:
                SecondaryFooterButton.Visibility = Visibility.Visible;
                SecondaryFooterButtonText.Text = _ru ? "Отмена" : "Cancel";
                PrimaryFooterButton.Visibility = Visibility.Visible;
                PrimaryFooterButtonText.Text = _ru ? "Установить" : "Install";
                PrimaryFooterButton.Style = (Style)Application.Current.Resources["CobaltPrimaryButtonStyle"];
                PrimaryFooterButton.IsEnabled = ValidateCurrentPath();
                break;

            case ScreenMode.Unsupported:
                SecondaryFooterButton.Visibility = Visibility.Collapsed;
                PrimaryFooterButton.Visibility = Visibility.Visible;
                PrimaryFooterButtonText.Text = _ru ? "Закрыть" : "Close";
                PrimaryFooterButton.Style = (Style)Application.Current.Resources["SecondaryButtonStyle"];
                PrimaryFooterButton.IsEnabled = true;
                break;

            case ScreenMode.Progress:
                SecondaryFooterButton.Visibility = Visibility.Visible;
                SecondaryFooterButtonText.Text = _ru ? "Отмена" : "Cancel";
                PrimaryFooterButton.Visibility = Visibility.Collapsed;
                break;

            case ScreenMode.Done:
                SecondaryFooterButton.Visibility = Visibility.Collapsed;
                PrimaryFooterButton.Visibility = Visibility.Visible;
                PrimaryFooterButtonText.Text = _ru ? "Готово" : "Finish";
                PrimaryFooterButton.Style = (Style)Application.Current.Resources["CobaltPrimaryButtonStyle"];
                PrimaryFooterButton.IsEnabled = true;
                LaunchAfterFinishCheck.Visibility = _installSucceeded && !_uninstalledDone ? Visibility.Visible : Visibility.Collapsed;
                break;

            case ScreenMode.Uninstall:
                SecondaryFooterButton.Visibility = Visibility.Visible;
                SecondaryFooterButtonText.Text = _ru ? "Отмена" : "Cancel";
                PrimaryFooterButton.Visibility = Visibility.Visible;
                PrimaryFooterButtonText.Text = _ru ? "Удалить" : "Uninstall";
                PrimaryFooterButton.Style = (Style)Application.Current.Resources["DangerButtonStyle"];
                PrimaryFooterButton.IsEnabled = true;
                break;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void LangSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        _ru = !_ru;
        ApplyLocalization();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Close();
    }

    private void InstallPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_mode == ScreenMode.Welcome)
        {
            RefreshPreflightBadges();
            RefreshButtonsAndStatus();
        }
    }

    private void BrowsePathButton_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = _ru ? "Выберите папку установки Mirrly" : "Select Mirrly installation folder",
            SelectedPath = Directory.Exists(InstallPathBox.Text) ? InstallPathBox.Text : InstallEngine.GetDefaultInstallDirectory()
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            string chosen = dlg.SelectedPath.TrimEnd('\\', '/');
            if (!chosen.EndsWith("Mirrly", StringComparison.OrdinalIgnoreCase))
            {
                chosen = Path.Combine(chosen, "Mirrly");
            }

            InstallPathBox.Text = chosen;
        }
    }

    private void SecondaryFooterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mode == ScreenMode.Progress)
        {
            _cts?.Cancel();
            return;
        }

        Close();
    }

    private async void PrimaryFooterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isPreview || _mode == ScreenMode.Unsupported)
        {
            Close();
            return;
        }

        if (_mode == ScreenMode.Done)
        {
            if (_installSucceeded && !_uninstalledDone && LaunchAfterFinishCheck.IsChecked == true)
            {
                string targetExe = Path.Combine(InstallPathBox.Text.Trim(), InstallEngine.AppExeName);
                InstallEngine.LaunchInstalledAppNonElevated(targetExe);
            }

            Close();
            return;
        }

        if (_mode == ScreenMode.Welcome)
        {
            if (!ValidateCurrentPath())
            {
                return;
            }

            SwitchMode(ScreenMode.Progress);
            ProgressTitleText.Text = _ru ? "Установка Mirrly..." : "Installing Mirrly...";
            _cts = new CancellationTokenSource();

            var progress = new Progress<(string Status, double Progress)>(p =>
            {
                ProgressStatusText.Text = p.Status;
                InstallProgressBar.Value = p.Progress;
                ProgressPercentText.Text = $"{p.Progress:0}%";
            });

            var (ok, msg) = await InstallEngine.InstallAsync(
                InstallPathBox.Text,
                installVcRedistIfMissing: InstallVcCheck.IsChecked == true,
                createDesktopShortcut: DesktopShortcutCheck.IsChecked == true,
                createStartMenuShortcut: StartMenuShortcutCheck.IsChecked == true,
                runAtStartup: RunAtStartupCheck.IsChecked == true,
                ru: _ru,
                progress,
                _cts.Token);

            _installSucceeded = ok;
            _uninstalledDone = false;
            DoneTitleText.Text = ok
                ? (_ru ? "Установка завершена" : "Installation completed")
                : (_ru ? "Ошибка установки" : "Installation failed");
            DoneTitleText.Foreground = (Brush)Application.Current.Resources[ok ? "SuccessBrush" : "DangerBrush"];
            DoneBodyText.Text = ok
                ? (msg + "\n" + InstallPathBox.Text.Trim())
                : msg;
            SwitchMode(ScreenMode.Done);
            return;
        }

        if (_mode == ScreenMode.Uninstall)
        {
            SwitchMode(ScreenMode.Progress);
            ProgressTitleText.Text = _ru ? "Удаление Mirrly..." : "Uninstalling Mirrly...";
            SecondaryFooterButton.IsEnabled = false;

            var progress = new Progress<(string Status, double Progress)>(p =>
            {
                ProgressStatusText.Text = p.Status;
                InstallProgressBar.Value = p.Progress;
                ProgressPercentText.Text = $"{p.Progress:0}%";
            });

            var (ok, msg) = await InstallEngine.UninstallAsync(
                UninstallPathText.Text,
                removeUserData: RemoveUserDataCheck.IsChecked == true,
                ru: _ru,
                progress);

            _installSucceeded = ok;
            _uninstalledDone = true;
            DoneTitleText.Text = ok
                ? (_ru ? "Удаление завершено" : "Uninstallation completed")
                : (_ru ? "Ошибка удаления" : "Uninstallation failed");
            DoneTitleText.Foreground = (Brush)Application.Current.Resources[ok ? "SuccessBrush" : "DangerBrush"];
            DoneBodyText.Text = msg;
            SwitchMode(ScreenMode.Done);
        }
    }
}
