using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Mirrly.Services;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace Mirrly.Pages;

internal readonly record struct TrayPopupState(
    bool IsMainWindowVisible,
    bool HasActiveSession,
    bool HasReadyDevice,
    string DeviceTitle,
    string DeviceSubtitle,
    string SessionSubtitle,
    string SelectedProfileId,
    string VersionTag,
    string? AvailableUpdateVersion = null);

internal sealed class TrayPopupWindow : Window
{
    private const int WidgetDipWidth = 296;
    private const int ContextMenuDipWidth = 228;
    private const int MonitorDefaultToNearest = 2;

    private enum TrayDisplayMode
    {
        QuickWidget,
        ContextMenu,
    }

    private readonly Border _cardBorder;
    private readonly Grid _contentHost;
    private readonly StackPanel _quickWidgetPanel;
    private readonly StackPanel _contextMenuPanel;

    // Quick Widget controls
    private readonly Ellipse _widgetStatusDot;
    private readonly TextBlock _widgetVersionText;
    private readonly Button _updateBannerButton;
    private readonly TextBlock _updateBannerText;
    private readonly Button _deviceTileButton;
    private readonly TextBlock _deviceTitleText;
    private readonly TextBlock _deviceSubText;
    private readonly Button _streamTileButton;
    private readonly TextBlock _streamStateText;
    private readonly TextBlock _streamSubText;
    private readonly Button _profilePickerButton;
    private readonly TextBlock _profileValueText;
    private readonly Button _primaryActionButton;
    private readonly FontIcon _primaryActionIcon;
    private readonly TextBlock _primaryActionText;
    private readonly Button _quickScreenshotButton;
    private readonly FontIcon _quickScreenshotIcon;
    private readonly Button _footerToggleWindowButton;
    private readonly FontIcon _footerToggleWindowIcon;
    private readonly TextBlock _footerToggleWindowText;
    private readonly Button _footerExitButton;

    // Context Menu controls
    private readonly Button _menuToggleWindowButton;
    private readonly FontIcon _menuToggleWindowIcon;
    private readonly TextBlock _menuToggleWindowText;
    private readonly Button _menuShowStreamButton;
    private readonly Button _menuLaunchButton;
    private readonly TextBlock _menuLaunchText;
    private readonly Button _menuStopStreamButton;
    private readonly Button _menuScreenshotButton;
    private readonly Button _menuWifiButton;
    private readonly Button _menuSettingsButton;
    private readonly Button _menuDiagnosticsButton;
    private readonly Button _menuUpdateButton;
    private readonly TextBlock _menuUpdateText;
    private readonly Button _menuExitButton;
    private readonly TextBlock _menuVersionFooterText;

    private TrayDisplayMode _mode = TrayDisplayMode.QuickWidget;
    private TrayPopupState _state = new(
        IsMainWindowVisible: true,
        HasActiveSession: false,
        HasReadyDevice: false,
        DeviceTitle: "Не подключено",
        DeviceSubtitle: "USB или Wi‑Fi",
        SessionSubtitle: "Ожидание",
        SelectedProfileId: MirrlyProfileCatalog.BalanceId,
        VersionTag: $"v{AppUpdateService.CurrentAppVersion}");

    private bool _allowClose;
    private bool _isFlyoutOpen;
    private DateTime _lastShownUtc;
    private (int X, int Y)? _lastCursorAnchor;

    public TrayPopupWindow()
    {
        Title = "Mirrly Tray";

        // ─── Quick Widget Panel (Left-Click) ─────────────────────────
        _widgetStatusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = GetBrush("DeviceMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        _widgetVersionText = new TextBlock
        {
            Text = $"v{AppUpdateService.CurrentAppVersion}",
            FontSize = 10.5,
            FontFamily = new FontFamily("Cascadia Mono"),
            Foreground = GetBrush("MirrlyTextMutedBrush"),
        };

        var headerRow = new Grid { ColumnSpacing = 8 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brandStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _widgetStatusDot,
                new Image
                {
                    Width = 18,
                    Height = 18,
                    Source = new BitmapImage(new Uri("ms-appx:///Assets/SidebarLogoNav.png")),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = "Mirrly",
                    FontSize = 13.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GetBrush("MirrlyTextPrimaryBrush"),
                },
            },
        };

        var versionBadge = new Border
        {
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(255, 20, 26, 36)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 34, 44, 60)),
            BorderThickness = new Thickness(1),
            Child = _widgetVersionText,
        };

        Grid.SetColumn(brandStack, 0);
        Grid.SetColumn(versionBadge, 1);
        headerRow.Children.Add(brandStack);
        headerRow.Children.Add(versionBadge);

        _updateBannerText = new TextBlock
        {
            Text = "Доступно обновление",
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GetBrush("SystemFillColorCautionBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _updateBannerButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(8, 5, 8, 5),
            CornerRadius = new CornerRadius(7),
            Background = GetBrush("SystemFillColorCautionBackgroundBrush"),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 110, 84, 30)),
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE896",
                        FontSize = 11.5,
                        Foreground = GetBrush("SystemFillColorCautionBrush"),
                    },
                    _updateBannerText,
                },
            },
        };
        _updateBannerButton.Click += (_, _) => InvokeAndHide(OpenUpdateRequested);
        MirrlyMotion.AttachPressFeedback(_updateBannerButton, pressedScale: 0.98f);

        // Two-column Status Tiles
        _deviceTitleText = new TextBlock
        {
            Text = "Не подключено",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GetBrush("MirrlyTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _deviceSubText = new TextBlock
        {
            Text = "USB или Wi‑Fi",
            FontSize = 11,
            Foreground = GetBrush("MirrlyTextSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _deviceTileButton = BuildStatusTile(
            "\uE8EA",
            "Устройство",
            _deviceTitleText,
            _deviceSubText,
            GetBrush("MirrlyAccentBrush"),
            () => NavigateAndHide("dashboard"));

        _streamStateText = new TextBlock
        {
            Text = "Ожидание",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GetBrush("MirrlyTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _streamSubText = new TextBlock
        {
            Text = "Готов",
            FontSize = 11,
            Foreground = GetBrush("MirrlyTextSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _streamTileButton = BuildStatusTile(
            "\uE7F4",
            "Экран",
            _streamStateText,
            _streamSubText,
            GetBrush("DeviceActiveBrush"),
            () =>
            {
                if (_state.HasActiveSession)
                {
                    InvokeAndHide(OpenStreamWindowRequested);
                }
                else
                {
                    NavigateAndHide("dashboard");
                }
            });

        var tilesGrid = new Grid { ColumnSpacing = 8 };
        tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_deviceTileButton, 0);
        Grid.SetColumn(_streamTileButton, 1);
        tilesGrid.Children.Add(_deviceTileButton);
        tilesGrid.Children.Add(_streamTileButton);

        // Interactive Profile Picker
        _profileValueText = new TextBlock
        {
            Text = GetProfileDisplayName(_state.SelectedProfileId),
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GetBrush("MirrlyTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var profileRowGrid = new Grid { ColumnSpacing = 8 };
        profileRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        profileRowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var profileTextStack = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock
                {
                    Text = "ПРОФИЛЬ ЗАПУСКА",
                    FontSize = 10,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    CharacterSpacing = 60,
                    Foreground = GetBrush("MirrlyTextMutedBrush"),
                },
                _profileValueText,
            },
        };
        var profileChevron = new FontIcon
        {
            Glyph = "\uE70D",
            FontSize = 11,
            Foreground = GetBrush("MirrlyTextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(profileTextStack, 0);
        Grid.SetColumn(profileChevron, 1);
        profileRowGrid.Children.Add(profileTextStack);
        profileRowGrid.Children.Add(profileChevron);

        _profilePickerButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
            Background = new SolidColorBrush(Color.FromArgb(255, 19, 25, 35)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 34, 44, 60)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Content = profileRowGrid,
        };
        _profilePickerButton.Click += (_, _) => OpenProfileFlyout();
        MirrlyMotion.AttachPressFeedback(_profilePickerButton, pressedScale: 0.985f);

        // Combined Primary CTA + Quick Screenshot Button
        _primaryActionIcon = new FontIcon { Glyph = "\uE768", FontSize = 13 };
        _primaryActionText = new TextBlock
        {
            Text = "Запустить",
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        _primaryActionButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(255, 27, 60, 102)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 77, 163, 255)),
            BorderThickness = new Thickness(1),
            Foreground = new SolidColorBrush(Color.FromArgb(255, 244, 248, 255)),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { _primaryActionIcon, _primaryActionText },
            },
        };
        _primaryActionButton.Click += (_, _) =>
        {
            if (_state.HasActiveSession)
            {
                InvokeAndHide(CloseStreamRequested);
            }
            else
            {
                InvokeProfile(_state.SelectedProfileId);
            }
        };
        MirrlyMotion.AttachPressFeedback(_primaryActionButton, pressedScale: 0.97f);

        _quickScreenshotIcon = new FontIcon { Glyph = "\uE722", FontSize = 13 };
        _quickScreenshotButton = new Button
        {
            Width = 36,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(255, 20, 26, 36)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 36, 46, 62)),
            BorderThickness = new Thickness(1),
            Content = _quickScreenshotIcon,
        };
        ToolTipService.SetToolTip(_quickScreenshotButton, "Быстрый снимок экрана");
        _quickScreenshotButton.Click += (_, _) =>
        {
            ScreenshotRequested?.Invoke(this, EventArgs.Empty);
            _ = MirrlyMotion.FlashIconConfirmAsync(_quickScreenshotIcon, holdMs: 900);
        };
        MirrlyMotion.AttachPressFeedback(_quickScreenshotButton, pressedScale: 0.94f);

        var actionRow = new Grid { ColumnSpacing = 7 };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_primaryActionButton, 0);
        Grid.SetColumn(_quickScreenshotButton, 1);
        actionRow.Children.Add(_primaryActionButton);
        actionRow.Children.Add(_quickScreenshotButton);

        // 2-Column Footer
        _footerToggleWindowIcon = new FontIcon
        {
            Glyph = "\uE8A7",
            FontSize = 12,
            Foreground = GetBrush("MirrlyTextSecondaryBrush"),
        };
        _footerToggleWindowText = new TextBlock
        {
            Text = "Открыть окно",
            FontSize = 12,
            Foreground = GetBrush("MirrlyTextPrimaryBrush"),
        };
        _footerToggleWindowButton = BuildFooterButton(_footerToggleWindowIcon, _footerToggleWindowText, () => InvokeAndHide(ToggleMainWindowRequested));

        var exitFooterIcon = new FontIcon
        {
            Glyph = "\uE7E8",
            FontSize = 12,
            Foreground = GetBrush("SystemFillColorCriticalBrush"),
        };
        var exitFooterText = new TextBlock
        {
            Text = "Выход",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 198, 204)),
        };
        _footerExitButton = BuildFooterButton(exitFooterIcon, exitFooterText, () => InvokeAndHide(ExitRequested));

        var footerGrid = new Grid { ColumnSpacing = 6 };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_footerToggleWindowButton, 0);
        Grid.SetColumn(_footerExitButton, 1);
        footerGrid.Children.Add(_footerToggleWindowButton);
        footerGrid.Children.Add(_footerExitButton);

        _quickWidgetPanel = new StackPanel
        {
            Spacing = 9,
            Children =
            {
                headerRow,
                _updateBannerButton,
                tilesGrid,
                _profilePickerButton,
                actionRow,
                CreateHairline(marginVertical: 1),
                footerGrid,
            },
        };

        // ─── Context Menu Panel (Right-Click) ────────────────────────
        _menuToggleWindowIcon = new FontIcon
        {
            Glyph = "\uE90E",
            FontSize = 12.5,
            Foreground = GetBrush("MirrlyTextSecondaryBrush"),
        };
        _menuToggleWindowText = new TextBlock
        {
            Text = "Открыть окно",
            FontSize = 12.5,
            Foreground = GetBrush("MirrlyTextPrimaryBrush"),
        };
        _menuToggleWindowButton = BuildMenuRow(_menuToggleWindowIcon, _menuToggleWindowText, () => InvokeAndHide(ToggleMainWindowRequested));
        _menuShowStreamButton = BuildMenuRow("\uE7F4", "Показать экран", () => InvokeAndHide(OpenStreamWindowRequested));

        _menuLaunchText = new TextBlock
        {
            Text = $"Запустить: {GetProfileDisplayName(_state.SelectedProfileId)}",
            FontSize = 12.5,
            Foreground = GetBrush("MirrlyTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _menuLaunchButton = BuildMenuRow("\uE768", _menuLaunchText, () => InvokeProfile(_state.SelectedProfileId));
        _menuStopStreamButton = BuildMenuRow("\uE711", "Остановить трансляцию", () => InvokeAndHide(CloseStreamRequested), isDanger: true);
        _menuScreenshotButton = BuildMenuRow("\uE722", "Снимок экрана", () => InvokeAndHide(ScreenshotRequested));

        _menuWifiButton = BuildMenuRow("\uE701", "Wi‑Fi Хаб", () => NavigateAndHide("wifi"));
        _menuSettingsButton = BuildMenuRow("\uE713", "Настройки", () => NavigateAndHide("settings"));
        _menuDiagnosticsButton = BuildMenuRow("\uE9D2", "Диагностика", () => NavigateAndHide("diagnostics"));
        _menuUpdateText = new TextBlock
        {
            Text = "Обновить",
            FontSize = 12.5,
            Foreground = GetBrush("SystemFillColorCautionBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _menuUpdateButton = BuildMenuRow(
            new FontIcon
            {
                Glyph = "\uE896",
                FontSize = 12.5,
                Foreground = GetBrush("SystemFillColorCautionBrush"),
            },
            _menuUpdateText,
            () => InvokeAndHide(OpenUpdateRequested));
        _menuUpdateButton.Visibility = Visibility.Collapsed;
        _menuExitButton = BuildMenuRow("\uE7E8", "Выйти из Mirrly", () => InvokeAndHide(ExitRequested), isDanger: true);

        _menuVersionFooterText = new TextBlock
        {
            Text = $"Mirrly v{AppUpdateService.CurrentAppVersion}",
            FontSize = 10.5,
            FontFamily = new FontFamily("Cascadia Mono"),
            Foreground = GetBrush("MirrlyTextMutedBrush"),
            Margin = new Thickness(8, 3, 8, 4),
        };

        _contextMenuPanel = new StackPanel
        {
            Spacing = 2,
            Visibility = Visibility.Collapsed,
            Children =
            {
                _menuToggleWindowButton,
                _menuShowStreamButton,
                _menuLaunchButton,
                _menuStopStreamButton,
                _menuScreenshotButton,
                CreateHairline(marginVertical: 3),
                _menuWifiButton,
                _menuSettingsButton,
                _menuDiagnosticsButton,
                CreateHairline(marginVertical: 3),
                _menuUpdateButton,
                _menuExitButton,
                _menuVersionFooterText,
            },
        };

        _contentHost = new Grid
        {
            Children = { _quickWidgetPanel, _contextMenuPanel },
        };

        _cardBorder = new Border
        {
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(12),
            Child = _contentHost,
        };

        var root = new Grid
        {
            Background = new SolidColorBrush(Colors.Transparent),
            RequestedTheme = ElementTheme.Dark,
            Children = { _cardBorder },
        };
        root.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                HideMenu();
                e.Handled = true;
            }
        };

        Content = root;

        var acrylicOk = MirrlyWindowChromeHelper.ConfigureAcrylicTrayPopupChrome(this);
        _cardBorder.Background = acrylicOk
            ? new SolidColorBrush(Color.FromArgb(224, 15, 20, 28))
            : new SolidColorBrush(Color.FromArgb(255, 16, 21, 29));

        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated &&
                !_isFlyoutOpen &&
                (DateTime.UtcNow - _lastShownUtc) > TimeSpan.FromMilliseconds(350))
            {
                HideMenu();
            }
        };

        AppWindow.Closing += (_, args) =>
        {
            if (!_allowClose)
            {
                args.Cancel = true;
                HideMenu();
            }
        };

        ApplyStateToUi();
    }

    public event EventHandler? ToggleMainWindowRequested;
    public event EventHandler<string>? LaunchProfileRequested;
    public event EventHandler? OpenStreamWindowRequested;
    public event EventHandler? ScreenshotRequested;
    public event EventHandler? CloseStreamRequested;
    public event EventHandler<string>? NavigateRequested;
    public event EventHandler? OpenUpdateRequested;
    public event EventHandler? ExitRequested;

    public string SelectedProfileId => _state.SelectedProfileId;

    public void UpdateState(TrayPopupState state)
    {
        _state = state;
        ApplyStateToUi();

        if (AppWindow.IsVisible)
        {
            ResizeAndPosition(preserveCurrentAnchor: true);
        }
    }

    public void ShowQuickWidget()
    {
        _mode = TrayDisplayMode.QuickWidget;
        _quickWidgetPanel.Visibility = Visibility.Visible;
        _contextMenuPanel.Visibility = Visibility.Collapsed;
        _cardBorder.Padding = new Thickness(12);

        _lastShownUtc = DateTime.UtcNow;
        ResizeAndPosition(preserveCurrentAnchor: false);
        AppWindow.Show();
        _cardBorder.UpdateLayout();
        ResizeAndPosition(preserveCurrentAnchor: false);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (AppWindow.IsVisible && _mode == TrayDisplayMode.QuickWidget)
            {
                ResizeAndPosition(preserveCurrentAnchor: false);
            }
        });
        var hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd != IntPtr.Zero)
        {
            _ = SetForegroundWindow(hwnd);
        }

        MirrlyMotion.AnimateReveal(_cardBorder, fromY: 8f, fromScale: 0.985f, durationMs: 155);
    }

    public void ShowContextMenuAt(int screenX, int screenY)
    {
        _mode = TrayDisplayMode.ContextMenu;
        _quickWidgetPanel.Visibility = Visibility.Collapsed;
        _contextMenuPanel.Visibility = Visibility.Visible;
        _cardBorder.Padding = new Thickness(7);

        _lastShownUtc = DateTime.UtcNow;
        _lastCursorAnchor = (screenX, screenY);
        ResizeAndPosition(preserveCurrentAnchor: false, cursorAnchor: _lastCursorAnchor);
        AppWindow.Show();
        _cardBorder.UpdateLayout();
        ResizeAndPosition(preserveCurrentAnchor: false, cursorAnchor: _lastCursorAnchor);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (AppWindow.IsVisible && _mode == TrayDisplayMode.ContextMenu)
            {
                ResizeAndPosition(preserveCurrentAnchor: false, cursorAnchor: _lastCursorAnchor);
            }
        });
        var hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd != IntPtr.Zero)
        {
            _ = SetForegroundWindow(hwnd);
        }

        MirrlyMotion.AnimateReveal(_cardBorder, fromY: 6f, fromScale: 0.985f, durationMs: 140);
    }

    public void HideMenu()
    {
        try
        {
            MirrlyMotion.StopStatusPulse(_widgetStatusDot);
            AppWindow.Hide();
        }
        catch
        {
            // Safe ignore during shutdown.
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        MirrlyMotion.StopStatusPulse(_widgetStatusDot);
        Close();
    }

    private void ApplyStateToUi()
    {
        _widgetVersionText.Text = _state.VersionTag;
        _menuVersionFooterText.Text = $"Mirrly {_state.VersionTag}";

        if (!string.IsNullOrWhiteSpace(_state.AvailableUpdateVersion))
        {
            _updateBannerText.Text = $"Доступно обновление {_state.AvailableUpdateVersion}";
            _updateBannerButton.Visibility = Visibility.Visible;
            _menuUpdateText.Text = $"Обновить до {_state.AvailableUpdateVersion}";
            _menuUpdateButton.Visibility = Visibility.Visible;
        }
        else
        {
            _updateBannerButton.Visibility = Visibility.Collapsed;
            _menuUpdateButton.Visibility = Visibility.Collapsed;
        }

        if (_state.HasActiveSession)
        {
            _widgetStatusDot.Fill = GetBrush("DeviceActiveBrush");
            MirrlyMotion.StartStatusPulse(_widgetStatusDot);
        }
        else
        {
            MirrlyMotion.StopStatusPulse(_widgetStatusDot);
            _widgetStatusDot.Fill = _state.HasReadyDevice
                ? GetBrush("DeviceConnectBrush")
                : GetBrush("DeviceMutedBrush");
        }

        _deviceTitleText.Text = _state.DeviceTitle;
        _deviceSubText.Text = _state.DeviceSubtitle;

        _streamStateText.Text = _state.HasActiveSession ? "Активен" : "Не активен";
        _streamStateText.Foreground = _state.HasActiveSession
            ? GetBrush("DeviceActiveBrush")
            : GetBrush("MirrlyTextPrimaryBrush");
        _streamSubText.Text = _state.HasActiveSession
            ? _state.SessionSubtitle
            : _state.HasReadyDevice
                ? "Готов к запуску"
                : "Нет устройства";

        var profileName = GetProfileDisplayName(_state.SelectedProfileId);
        _profileValueText.Text = profileName;
        _profilePickerButton.IsEnabled = !_state.HasActiveSession;

        if (_state.HasActiveSession)
        {
            _primaryActionIcon.Glyph = "\uE711";
            _primaryActionText.Text = "Остановить";
            _primaryActionButton.Background = new SolidColorBrush(Color.FromArgb(255, 42, 20, 25));
            _primaryActionButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 122, 45, 54));
            _primaryActionButton.Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 213, 217));
            _primaryActionButton.IsEnabled = true;
        }
        else
        {
            _primaryActionIcon.Glyph = "\uE768";
            _primaryActionText.Text = "Запустить";
            _primaryActionButton.Background = new SolidColorBrush(Color.FromArgb(255, 27, 60, 102));
            _primaryActionButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 77, 163, 255));
            _primaryActionButton.Foreground = new SolidColorBrush(Color.FromArgb(255, 244, 248, 255));
            _primaryActionButton.IsEnabled = _state.HasReadyDevice;
        }

        _quickScreenshotButton.IsEnabled = _state.HasActiveSession || _state.HasReadyDevice;

        _footerToggleWindowIcon.Glyph = _state.IsMainWindowVisible ? "\uE90E" : "\uE8A7";
        _footerToggleWindowText.Text = _state.IsMainWindowVisible ? "Свернуть" : "Открыть окно";
        _menuToggleWindowIcon.Glyph = _state.IsMainWindowVisible ? "\uE90E" : "\uE8A7";
        _menuToggleWindowText.Text = _state.IsMainWindowVisible ? "Свернуть в трей" : "Открыть окно";

        _menuShowStreamButton.Visibility = _state.HasActiveSession ? Visibility.Visible : Visibility.Collapsed;
        _menuStopStreamButton.Visibility = _state.HasActiveSession ? Visibility.Visible : Visibility.Collapsed;
        _menuLaunchButton.Visibility = _state.HasActiveSession ? Visibility.Collapsed : Visibility.Visible;
        _menuLaunchText.Text = $"Запустить: {profileName}";
        _menuLaunchButton.IsEnabled = _state.HasReadyDevice;
        _menuScreenshotButton.IsEnabled = _state.HasActiveSession || _state.HasReadyDevice;
    }

    private void OpenProfileFlyout()
    {
        var flyout = new MenuFlyout();
        AddProfileFlyoutItem(flyout, MirrlyProfileCatalog.BalanceId, "Баланс");
        AddProfileFlyoutItem(flyout, MirrlyProfileCatalog.MaxQualityId, "Максимальное качество");
        AddProfileFlyoutItem(flyout, MirrlyProfileCatalog.LowLatencyId, "Низкая задержка");

        flyout.Opening += (_, _) => _isFlyoutOpen = true;
        flyout.Closed += (_, _) => _isFlyoutOpen = false;
        flyout.ShowAt(_profilePickerButton);
    }

    private void AddProfileFlyoutItem(MenuFlyout flyout, string profileId, string title)
    {
        var isCurrent = string.Equals(_state.SelectedProfileId, profileId, StringComparison.OrdinalIgnoreCase);
        var item = new MenuFlyoutItem
        {
            Text = title,
            Icon = isCurrent ? new FontIcon { Glyph = "\uE73E" } : null,
        };
        item.Click += (_, _) =>
        {
            _state = _state with { SelectedProfileId = profileId };
            ApplyStateToUi();
        };
        flyout.Items.Add(item);
    }

    private void ResizeAndPosition(bool preserveCurrentAnchor, (int X, int Y)? cursorAnchor = null)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 0u;
        var scale = dpi > 0
            ? dpi / 96.0
            : _cardBorder.XamlRoot?.RasterizationScale is > 0
                ? _cardBorder.XamlRoot.RasterizationScale
                : 1.0;

        var dipWidth = _mode == TrayDisplayMode.QuickWidget ? WidgetDipWidth : ContextMenuDipWidth;
        var activePanel = _mode == TrayDisplayMode.QuickWidget ? _quickWidgetPanel : _contextMenuPanel;

        activePanel.InvalidateMeasure();
        _cardBorder.InvalidateMeasure();
        _cardBorder.Measure(new Windows.Foundation.Size(dipWidth, 2000));
        var desiredDipHeight = Math.Max(140, Math.Ceiling(_cardBorder.DesiredSize.Height) + 6);

        var pixelWidth = (int)Math.Round(dipWidth * scale);
        var pixelHeight = (int)Math.Round(desiredDipHeight * scale);

        PointInt32 position;
        if (_mode == TrayDisplayMode.QuickWidget)
        {
            position = ComputeBottomRightWorkAreaPosition(pixelWidth, pixelHeight, (int)Math.Round(10 * scale));
        }
        else
        {
            var anchor = cursorAnchor ?? _lastCursorAnchor;
            position = preserveCurrentAnchor && AppWindow.IsVisible
                ? new PointInt32(AppWindow.Position.X, AppWindow.Position.Y)
                : anchor is var (cx, cy)
                    ? ComputeClampedCursorPosition(cx, cy, pixelWidth, pixelHeight)
                    : ComputeBottomRightWorkAreaPosition(pixelWidth, pixelHeight, (int)Math.Round(10 * scale));
        }

        AppWindow.MoveAndResize(new RectInt32(position.X, position.Y, pixelWidth, pixelHeight));
    }

    private static Button BuildStatusTile(
        string glyph,
        string caption,
        TextBlock valueBlock,
        TextBlock subBlock,
        Brush iconBrush,
        Action onClick)
    {
        var captionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 11, Foreground = iconBrush },
                new TextBlock
                {
                    Text = caption,
                    FontSize = 10.5,
                    Foreground = GetBrush("MirrlyTextMutedBrush"),
                },
            },
        };

        var stack = new StackPanel
        {
            Spacing = 2,
            Children = { captionRow, valueBlock, subBlock },
        };

        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(9, 7, 9, 7),
            Background = new SolidColorBrush(Color.FromArgb(255, 19, 25, 35)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 34, 44, 60)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Content = stack,
        };
        button.Click += (_, _) => onClick();
        MirrlyMotion.AttachPressFeedback(button, pressedScale: 0.975f);
        return button;
    }

    private static Button BuildFooterButton(FontIcon icon, TextBlock label, Action onClick)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { icon, label },
            },
        };
        button.Click += (_, _) => onClick();
        MirrlyMotion.AttachPressFeedback(button, pressedScale: 0.97f);
        return button;
    }

    private static Border CreateHairline(double marginVertical = 3) =>
        new()
        {
            Height = 1,
            Margin = new Thickness(2, marginVertical, 2, marginVertical),
            Background = new SolidColorBrush(Color.FromArgb(255, 34, 43, 57)),
        };

    private static Button BuildMenuRow(string glyph, string label, Action onClick, bool isDanger = false) =>
        BuildMenuRow(
            glyph,
            new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = isDanger ? new SolidColorBrush(Color.FromArgb(255, 255, 198, 204)) : GetBrush("MirrlyTextPrimaryBrush"),
            },
            onClick,
            isDanger);

    private static Button BuildMenuRow(string glyph, TextBlock labelBlock, Action onClick, bool isDanger = false) =>
        BuildMenuRow(
            new FontIcon
            {
                Glyph = glyph,
                FontSize = 12.5,
                Foreground = isDanger ? GetBrush("SystemFillColorCriticalBrush") : GetBrush("MirrlyTextSecondaryBrush"),
            },
            labelBlock,
            onClick);

    private static Button BuildMenuRow(FontIcon icon, TextBlock labelBlock, Action onClick)
    {
        var row = new Grid { ColumnSpacing = 9 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(labelBlock, 1);
        row.Children.Add(icon);
        row.Children.Add(labelBlock);

        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Content = row,
        };
        button.Click += (_, _) => onClick();
        MirrlyMotion.AttachPressFeedback(button, pressedScale: 0.98f);
        return button;
    }

    private void InvokeProfile(string profileId)
    {
        HideMenu();
        LaunchProfileRequested?.Invoke(this, profileId);
    }

    private void InvokeAndHide(EventHandler? handler)
    {
        HideMenu();
        handler?.Invoke(this, EventArgs.Empty);
    }

    private void NavigateAndHide(string tag)
    {
        HideMenu();
        NavigateRequested?.Invoke(this, tag);
    }

    private static string GetProfileDisplayName(string profileId) =>
        MirrlyProfileCatalog.Normalize(profileId) switch
        {
            MirrlyProfileCatalog.MaxQualityId => "Максимальное качество",
            MirrlyProfileCatalog.LowLatencyId => "Низкая задержка",
            _ => "Баланс",
        };

    private static PointInt32 ComputeBottomRightWorkAreaPosition(int width, int height, int marginPx)
    {
        _ = GetCursorPos(out var cursorPt);
        var monitor = MonitorFromPoint(cursorPt, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info))
        {
            var work = info.rcWork;
            var x = Math.Max(work.Left + marginPx, work.Right - width - marginPx);
            var y = Math.Max(work.Top + marginPx, work.Bottom - height - marginPx);
            return new PointInt32(x, y);
        }

        return new PointInt32(100, 100);
    }

    private static PointInt32 ComputeClampedCursorPosition(int cursorX, int cursorY, int width, int height)
    {
        var pt = new POINT { X = cursorX, Y = cursorY };
        var monitor = MonitorFromPoint(pt, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info))
        {
            var work = info.rcWork;
            var x = cursorX - (width / 2);
            var y = cursorY - height - 10;

            if (y < work.Top + 8)
            {
                y = cursorY + 10;
            }

            x = Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - width - 8));
            y = Math.Clamp(y, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - height - 8));
            return new PointInt32(x, y);
        }

        return new PointInt32(Math.Max(8, cursorX - width), Math.Max(8, cursorY - height));
    }

    private static Brush GetBrush(string key) => (Brush)Application.Current.Resources[key];

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
