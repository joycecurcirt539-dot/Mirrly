using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mirrly.Models;
using Mirrly.Services;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace Mirrly.Pages;

public sealed class DetachedNativePreviewWindow : Window
{
    private const int AndroidKeycodeBack = 4;
    private const int AndroidKeycodeHome = 3;
    private const int AndroidKeycodeAppSwitch = 187;
    private const long NativeMousePointerId = -1;
    private const uint NativePointerButtonsNone = 0;
    private const uint NativePointerButtonsPrimary = 1;
    private const double DefaultPhoneAspectRatio = 1080d / 2400d;
    private const int ChromeHeightDip = 38;

    private readonly MirrlySessionInfo _session;
    private readonly DetachedPreviewWindowOptions _options;
    private readonly Action? _onEmbedRequested;
    private readonly SwapChainPanel _surfacePanel;
    private readonly Grid _root;
    private readonly Grid _topChromeBar;
    private readonly Border _titleDragStrip;
    private readonly StackPanel _topRightActionsPanel;
    private readonly Border _bottomDockBar;
    private readonly Grid _viewportHost;
    private readonly Border _connectingOverlay;
    private readonly TextBlock _statusText;
    private readonly Border _resolutionBadgeBorder;
    private readonly TextBlock _resolutionBadgeText;
    private readonly Ellipse _liveStatusDot;
    private readonly Button _alwaysOnTopButton;
    private readonly FontIcon _alwaysOnTopIcon;
    private readonly Button _stretchToggleButton;
    private readonly FontIcon _stretchToggleIcon;
    private readonly Button _dockBlankButton;
    private readonly FontIcon _dockBlankIcon;
    private readonly Button _dockScreenshotButton;
    private readonly FontIcon _dockScreenshotIcon;
    private readonly Button _embedBackButton;
    private readonly Button _fullscreenButton;
    private readonly FontIcon _fullscreenIcon;
    private readonly DispatcherTimer _sessionRefreshTimer;
    private IDisposable? _windowMinSizeGuard;

    private DeviceDisplayInfo _displayInfo;
    private IntPtr _surfaceHandle;
    private WinRT.IObjectReference? _surfaceObjectReference;
    private NativeSurfaceBounds? _lastSurfaceBounds;
    private bool _isUpdatingSurface;
    private bool _pendingSurfaceUpdate;
    private bool _forcePendingSurfaceUpdate;
    private bool _closed;
    private uint _activePointerId;
    private bool _pointerActive;
    private bool _isFullscreen;
    private bool _stretchToWindow;
    private bool _isAlwaysOnTop;
    private bool _isDisplayBlanked;

    public DetachedNativePreviewWindow(MirrlySessionInfo session, bool stretchToWindow)
        : this(
            session,
            DetachedPreviewWindowOptions.Default with { StretchToWindow = stretchToWindow },
            onEmbedRequested: null)
    {
    }

    internal DetachedNativePreviewWindow(
        MirrlySessionInfo session,
        DetachedPreviewWindowOptions options,
        Action? onEmbedRequested = null)
    {
        _session = session;
        _options = options;
        _onEmbedRequested = onEmbedRequested;
        _displayInfo = session.DisplayInfo;
        _stretchToWindow = options.StretchToWindow;
        _isAlwaysOnTop = options.AlwaysOnTop;

        var windowTitle = string.IsNullOrWhiteSpace(options.WindowTitle)
            ? $"Mirrly · {_session.ProfileLabel}"
            : $"{options.WindowTitle} · {_session.ProfileLabel}";

        _surfacePanel = new SwapChainPanel
        {
            IsTabStop = true,
        };
        _surfacePanel.PointerPressed += SurfacePanel_PointerPressed;
        _surfacePanel.PointerMoved += SurfacePanel_PointerMoved;
        _surfacePanel.PointerReleased += SurfacePanel_PointerReleased;
        _surfacePanel.PointerCanceled += SurfacePanel_PointerCanceled;
        _surfacePanel.PointerCaptureLost += SurfacePanel_PointerCaptureLost;
        _surfacePanel.PointerWheelChanged += SurfacePanel_PointerWheelChanged;
        _surfacePanel.KeyDown += SurfacePanel_KeyDown;
        _surfacePanel.CharacterReceived += SurfacePanel_CharacterReceived;
        _surfacePanel.SizeChanged += (_, _) => QueueSurfaceUpdate();

        _liveStatusDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = new SolidColorBrush(Color.FromArgb(255, 245, 183, 59)),
            VerticalAlignment = VerticalAlignment.Center,
        };

        _resolutionBadgeText = new TextBlock
        {
            Text = FormatResolution(_displayInfo),
            FontSize = 11,
            FontFamily = new FontFamily("Cascadia Mono"),
            Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 160, 179)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _resolutionBadgeBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 20, 26, 36)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 36, 46, 62)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _resolutionBadgeText,
        };

        _statusText = new TextBlock
        {
            Text = "Подключение экрана...",
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 226, 232, 242)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 240,
        };

        _connectingOverlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 16, 21, 29)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 39, 49, 66)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18, 14, 18, 14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = new StackPanel
            {
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new ProgressRing { IsActive = true, Width = 24, Height = 24 },
                    _statusText,
                },
            },
        };

        _titleDragStrip = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            IsHitTestVisible = true,
        };

        _alwaysOnTopIcon = new FontIcon { Glyph = "\uE840", FontSize = 12.5 };
        _alwaysOnTopButton = BuildChromeIconButton(_alwaysOnTopIcon, "Поверх всех окон", ToggleAlwaysOnTop);
        _stretchToggleIcon = new FontIcon { Glyph = "\uE9A6", FontSize = 12.5 };
        _stretchToggleButton = BuildChromeIconButton(_stretchToggleIcon, "Заполнять окно / сохранять пропорции", ToggleStretchMode);
        _embedBackButton = BuildChromeIconButton("\uE8EA", "Вернуть в Хаб", RequestEmbedBack);
        _embedBackButton.Visibility = _onEmbedRequested is not null ? Visibility.Visible : Visibility.Collapsed;
        _fullscreenIcon = new FontIcon { Glyph = "\uE740", FontSize = 12.5 };
        _fullscreenButton = BuildChromeIconButton(_fullscreenIcon, "Полный экран (F11)", ToggleFullscreen);

        _topRightActionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Margin = new Thickness(4, 0, 140, 0),
            Children =
            {
                _alwaysOnTopButton,
                _stretchToggleButton,
                _embedBackButton,
                _fullscreenButton,
            },
        };

        _topChromeBar = BuildTopChromeBar(windowTitle);

        _dockBlankIcon = new FontIcon { Glyph = "\uE7E8", FontSize = 14 };
        _dockBlankButton = BuildDockButton(_dockBlankIcon, "Экран телефона", () => _ = TogglePhoneDisplayAsync());
        _dockScreenshotIcon = new FontIcon { Glyph = "\uE722", FontSize = 14 };
        _dockScreenshotButton = BuildDockButton(_dockScreenshotIcon, "Снимок экрана", () => _ = CaptureScreenshotAsync());
        _bottomDockBar = BuildBottomDockBar();

        _viewportHost = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 6, 8, 11)),
            Children =
            {
                _surfacePanel,
                _connectingOverlay,
            },
        };

        _root = BuildContent();
        Content = _root;

        MirrlyWindowChromeHelper.ApplyDarkTitleBar(this, windowTitle, _titleDragStrip);
        _windowMinSizeGuard = MirrlyWindowChromeHelper.AttachMinimumSizeConstraint(this, 280, 320);
        ConfigureKeyboardAccelerators(MainWindow.Instance?.CurrentHotKeyConfig ?? MirrlyHotKeyConfig.Default);
        MirrlyHotKeyService.ConfigChanged += HotKeyService_ConfigChanged;
        ConfigureInitialWindow();
        UpdateChromeToggleStyles();
        UpdateTitleBarRightInset();

        _sessionRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _sessionRefreshTimer.Tick += SessionRefreshTimer_Tick;
        _sessionRefreshTimer.Start();
        Closed += DetachedNativePreviewWindow_Closed;
    }

    public bool ClearSurfaceOnClose { get; set; } = true;

    private Grid BuildTopChromeBar(string windowTitle)
    {
        var bar = new Grid
        {
            Height = ChromeHeightDip,
            Background = new SolidColorBrush(Color.FromArgb(255, 14, 18, 25)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 38, 52)),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftInfo = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Spacing = 7,
            Margin = new Thickness(12, 0, 8, 0),
            Children =
            {
                _liveStatusDot,
                new TextBlock
                {
                    Text = windowTitle,
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 238, 246)),
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 170,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                _resolutionBadgeBorder,
            },
        };

        Grid.SetColumn(_titleDragStrip, 0);
        Grid.SetColumnSpan(_titleDragStrip, 2);
        Grid.SetColumn(leftInfo, 0);
        Grid.SetColumn(_topRightActionsPanel, 2);

        bar.Children.Add(_titleDragStrip);
        bar.Children.Add(leftInfo);
        bar.Children.Add(_topRightActionsPanel);
        return bar;
    }

    private Border BuildBottomDockBar()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 6,
            Children =
            {
                BuildDockButton("\uE72B", "Назад", () => _ = SendAndroidNavigationKeyAsync(AndroidKeycodeBack)),
                BuildDockButton("\uE80F", "Домой", () => _ = SendAndroidNavigationKeyAsync(AndroidKeycodeHome)),
                BuildDockButton("\uE73A", "Недавние приложения", () => _ = SendAndroidNavigationKeyAsync(AndroidKeycodeAppSwitch)),
                new Border
                {
                    Width = 1,
                    Height = 16,
                    Margin = new Thickness(4, 0, 4, 0),
                    Background = new SolidColorBrush(Color.FromArgb(255, 36, 46, 62)),
                },
                _dockBlankButton,
                _dockScreenshotButton,
            },
        };

        return new Border
        {
            Height = ChromeHeightDip,
            Background = new SolidColorBrush(Color.FromArgb(255, 14, 18, 25)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 30, 38, 52)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = row,
        };
    }

    private static Button BuildChromeIconButton(string glyph, string tooltip, Action onClick) =>
        BuildChromeIconButton(new FontIcon { Glyph = glyph, FontSize = 12.5 }, tooltip, onClick);

    private static Button BuildChromeIconButton(FontIcon icon, string tooltip, Action onClick)
    {
        icon.Foreground = new SolidColorBrush(Color.FromArgb(255, 176, 188, 206));
        var btn = new Button
        {
            Width = 28,
            Height = 26,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(1),
            Content = icon,
        };
        ToolTipService.SetToolTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        btn.Click += (_, _) => onClick();
        MirrlyMotion.AttachPressFeedback(btn, pressedScale: 0.93f);
        return btn;
    }

    private static Button BuildDockButton(string glyph, string tooltip, Action onClick) =>
        BuildDockButton(new FontIcon { Glyph = glyph, FontSize = 14 }, tooltip, onClick);

    private static Button BuildDockButton(FontIcon icon, string tooltip, Action onClick)
    {
        icon.Foreground = new SolidColorBrush(Color.FromArgb(255, 202, 212, 226));
        var btn = new Button
        {
            Width = 44,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(255, 21, 27, 37)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 36, 46, 62)),
            BorderThickness = new Thickness(1),
            Content = icon,
        };
        ToolTipService.SetToolTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        btn.Click += (_, _) => onClick();
        MirrlyMotion.AttachPressFeedback(btn, pressedScale: 0.94f);
        return btn;
    }

    private Grid BuildContent()
    {
        var root = new Grid
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 6, 8, 11)),
            RequestedTheme = ElementTheme.Dark,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(_topChromeBar, 0);
        Grid.SetRow(_viewportHost, 1);
        Grid.SetRow(_bottomDockBar, 2);

        root.Children.Add(_topChromeBar);
        root.Children.Add(_viewportHost);
        root.Children.Add(_bottomDockBar);

        root.Loaded += async (_, _) =>
        {
            UpdateTitleBarRightInset();
            UpdateViewportLayout();
            await UpdateSurfaceAsync(force: true);
        };
        root.SizeChanged += (_, _) =>
        {
            UpdateTitleBarRightInset();
            if (UpdateViewportLayout())
            {
                QueueSurfaceUpdate(force: true);
            }
        };
        root.KeyDown += Root_KeyDown;

        return root;
    }

    private void UpdateTitleBarRightInset()
    {
        try
        {
            var barWidth = _topChromeBar.ActualWidth;
            _resolutionBadgeBorder.Visibility = (barWidth <= 0 || barWidth >= 460)
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (_options.Borderless)
            {
                _topRightActionsPanel.Margin = new Thickness(4, 0, 8, 0);
                return;
            }

            var scale = _root.XamlRoot?.RasterizationScale is > 0 ? _root.XamlRoot.RasterizationScale : 1.0;
            var rightInsetDip = Math.Max(136.0, (AppWindow.TitleBar.RightInset / scale) + 8.0);
            _topRightActionsPanel.Margin = new Thickness(4, 0, rightInsetDip, 0);
        }
        catch
        {
            _topRightActionsPanel.Margin = new Thickness(4, 0, _options.Borderless ? 8 : 140, 0);
        }
    }

    private void UpdateChromeToggleStyles()
    {
        ApplyToggleButtonStyle(_alwaysOnTopButton, _isAlwaysOnTop);
        ApplyToggleButtonStyle(_stretchToggleButton, _stretchToWindow);
        ApplyToggleButtonStyle(_dockBlankButton, _isDisplayBlanked);

        _dockBlankIcon.Glyph = _isDisplayBlanked ? "\uE706" : "\uE7E8";
        _fullscreenIcon.Glyph = _isFullscreen ? "\uE73F" : "\uE740";
    }

    private static void ApplyToggleButtonStyle(Button button, bool active)
    {
        if (active)
        {
            button.Background = new SolidColorBrush(Color.FromArgb(255, 26, 56, 94));
            button.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 77, 163, 255));
        }
        else if (button.Height >= 28)
        {
            button.Background = new SolidColorBrush(Color.FromArgb(255, 21, 27, 37));
            button.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 36, 46, 62));
        }
        else
        {
            button.Background = new SolidColorBrush(Colors.Transparent);
            button.BorderBrush = new SolidColorBrush(Colors.Transparent);
        }
    }

    private bool UpdateViewportLayout()
    {
        if (_viewportHost.ActualWidth <= 0 || _viewportHost.ActualHeight <= 0)
        {
            return false;
        }

        if (_stretchToWindow)
        {
            var changed =
                !double.IsNaN(_surfacePanel.Width) ||
                !double.IsNaN(_surfacePanel.Height) ||
                _surfacePanel.HorizontalAlignment != HorizontalAlignment.Stretch ||
                _surfacePanel.VerticalAlignment != VerticalAlignment.Stretch;

            _surfacePanel.Width = double.NaN;
            _surfacePanel.Height = double.NaN;
            _surfacePanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            _surfacePanel.VerticalAlignment = VerticalAlignment.Stretch;
            return changed;
        }

        var aspectRatio = _displayInfo.IsValid && _displayInfo.AspectRatio > 0
            ? _displayInfo.AspectRatio
            : DefaultPhoneAspectRatio;
        var viewportWidth = _viewportHost.ActualWidth;
        var viewportHeight = viewportWidth / aspectRatio;

        if (viewportHeight > _viewportHost.ActualHeight)
        {
            viewportHeight = _viewportHost.ActualHeight;
            viewportWidth = viewportHeight * aspectRatio;
        }

        viewportWidth = Math.Max(1, Math.Round(viewportWidth));
        viewportHeight = Math.Max(1, Math.Round(viewportHeight));
        if (Math.Abs(_surfacePanel.Width - viewportWidth) < 0.5 &&
            Math.Abs(_surfacePanel.Height - viewportHeight) < 0.5 &&
            _surfacePanel.HorizontalAlignment == HorizontalAlignment.Center &&
            _surfacePanel.VerticalAlignment == VerticalAlignment.Center)
        {
            return false;
        }

        _surfacePanel.Width = viewportWidth;
        _surfacePanel.Height = viewportHeight;
        _surfacePanel.HorizontalAlignment = HorizontalAlignment.Center;
        _surfacePanel.VerticalAlignment = VerticalAlignment.Center;
        return true;
    }

    private void HotKeyService_ConfigChanged(object? sender, MirrlyHotKeyConfig config)
    {
        if (_closed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed)
            {
                ConfigureKeyboardAccelerators(config);
            }
        });
    }

    private void ConfigureKeyboardAccelerators(MirrlyHotKeyConfig config)
    {
        _root.KeyboardAccelerators.Clear();

        var fullscreenBinding = string.IsNullOrWhiteSpace(config.DetachedFullscreen)
            ? null
            : config.DetachedFullscreen;
        if (fullscreenBinding is not null &&
            MirrlyHotKeyService.TryParseShortcut(fullscreenBinding, requireModifierForStandardKeys: false, out _, out _, out var fsMods, out var fsKey))
        {
            var fullscreenAccelerator = new KeyboardAccelerator
            {
                Key = fsKey,
                Modifiers = fsMods,
            };
            fullscreenAccelerator.Invoked += (_, args) =>
            {
                ToggleFullscreen();
                args.Handled = true;
            };
            _root.KeyboardAccelerators.Add(fullscreenAccelerator);
            ToolTipService.SetToolTip(_fullscreenButton, $"Полный экран ({fullscreenBinding})");
        }
        else
        {
            ToolTipService.SetToolTip(_fullscreenButton, "Полный экран");
        }

        var alwaysOnTopBinding = string.IsNullOrWhiteSpace(config.DetachedAlwaysOnTop)
            ? null
            : config.DetachedAlwaysOnTop;
        if (alwaysOnTopBinding is not null &&
            MirrlyHotKeyService.TryParseShortcut(alwaysOnTopBinding, requireModifierForStandardKeys: false, out _, out _, out var topMods, out var topKey))
        {
            var topAccelerator = new KeyboardAccelerator
            {
                Key = topKey,
                Modifiers = topMods,
            };
            topAccelerator.Invoked += (_, args) =>
            {
                ToggleAlwaysOnTop();
                args.Handled = true;
            };
            _root.KeyboardAccelerators.Add(topAccelerator);
            ToolTipService.SetToolTip(_alwaysOnTopButton, $"Поверх всех окон ({alwaysOnTopBinding})");
        }
        else
        {
            ToolTipService.SetToolTip(_alwaysOnTopButton, "Поверх всех окон");
        }

        var altEnterAccelerator = new KeyboardAccelerator
        {
            Key = VirtualKey.Enter,
            Modifiers = VirtualKeyModifiers.Menu,
        };
        altEnterAccelerator.Invoked += (_, args) =>
        {
            ToggleFullscreen();
            args.Handled = true;
        };

        var escapeAccelerator = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escapeAccelerator.Invoked += (_, args) =>
        {
            if (_isFullscreen)
            {
                ToggleFullscreen();
                args.Handled = true;
            }
        };

        _root.KeyboardAccelerators.Add(altEnterAccelerator);
        _root.KeyboardAccelerators.Add(escapeAccelerator);
    }

    private void ConfigureInitialWindow()
    {
        var size = (_options.WindowWidth > 0 && _options.WindowHeight > 0)
            ? new SizeInt32(_options.WindowWidth, _options.WindowHeight)
            : GetInitialWindowSize(_session.DisplayInfo);
        AppWindow.Resize(size);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
            presenter.IsAlwaysOnTop = _isAlwaysOnTop;
            if (_options.Borderless)
            {
                presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            }
        }

        if (_options.FullscreenOnStart)
        {
            ToggleFullscreen();
        }
    }

    private static SizeInt32 GetInitialWindowSize(DeviceDisplayInfo displayInfo)
    {
        const int chromeVerticalBudget = ChromeHeightDip * 2;
        if (!displayInfo.IsValid || displayInfo.AspectRatio <= 0)
        {
            return new SizeInt32(430, 900 + chromeVerticalBudget);
        }

        const int targetLongEdge = 860;
        const int minimumShortEdge = 320;
        var ratio = displayInfo.AspectRatio;

        if (ratio <= 1)
        {
            var height = targetLongEdge + chromeVerticalBudget;
            var width = Math.Max(minimumShortEdge, (int)Math.Round(targetLongEdge * ratio));
            return new SizeInt32(width, height);
        }

        var widthLandscape = targetLongEdge;
        var heightLandscape = Math.Max(minimumShortEdge, (int)Math.Round(widthLandscape / ratio)) + chromeVerticalBudget;
        return new SizeInt32(widthLandscape, heightLandscape);
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var config = MainWindow.Instance?.CurrentHotKeyConfig ?? MirrlyHotKeyConfig.Default;
        if (!string.IsNullOrWhiteSpace(config.DetachedFullscreen) &&
            MirrlyHotKeyService.TryParseShortcut(config.DetachedFullscreen, requireModifierForStandardKeys: false, out _, out _, out var mods, out var key) &&
            mods == VirtualKeyModifiers.None &&
            e.Key == key)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
    }

    private void ToggleAlwaysOnTop()
    {
        _isAlwaysOnTop = !_isAlwaysOnTop;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = _isAlwaysOnTop;
        }

        UpdateChromeToggleStyles();
        MirrlyMotion.AnimateReveal(_alwaysOnTopIcon, fromY: 0f, fromScale: 0.88f, durationMs: 140);
    }

    private void ToggleStretchMode()
    {
        _stretchToWindow = !_stretchToWindow;
        UpdateChromeToggleStyles();
        MirrlyMotion.AnimateReveal(_stretchToggleIcon, fromY: 0f, fromScale: 0.88f, durationMs: 140);
        if (UpdateViewportLayout())
        {
            QueueSurfaceUpdate(force: true);
        }
    }

    private async Task TogglePhoneDisplayAsync()
    {
        try
        {
            var nextBlank = !_isDisplayBlanked;
            var outcome = await App.Platform.Sessions.SetDisplayBlankAsync(nextBlank);
            if (outcome.Succeeded)
            {
                _isDisplayBlanked = nextBlank;
                UpdateChromeToggleStyles();
                MirrlyMotion.AnimateReveal(_dockBlankIcon, fromY: 0f, fromScale: 0.88f, durationMs: 140);
            }
            else
            {
                App.ErrorLog.LogError("Detached preview display", outcome.Message, exitCode: outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Detached preview display", $"Не удалось переключить экран: {ex.Message}", ex);
        }
    }

    private async Task CaptureScreenshotAsync()
    {
        try
        {
            var outcome = await App.Platform.Sessions.CaptureScreenshotAsync(_session.Serial);
            if (outcome.Succeeded)
            {
                _ = MirrlyMotion.FlashIconConfirmAsync(_dockScreenshotIcon);
            }
            else
            {
                App.ErrorLog.LogError("Detached preview screenshot", outcome.Message, exitCode: outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Detached preview screenshot", $"Ошибка снимка: {ex.Message}", ex);
        }
    }

    private async Task SendAndroidNavigationKeyAsync(int keycode)
    {
        try
        {
            var outcome = await App.Platform.Sessions.SendAndroidKeyAsync(_session.Serial, keycode);
            if (!outcome.Succeeded)
            {
                App.ErrorLog.LogError("Detached preview nav", outcome.Message, exitCode: outcome.ExitCode);
            }
        }
        catch (Exception ex)
        {
            App.ErrorLog.LogError("Detached preview nav", $"Ошибка команды навигации: {ex.Message}", ex);
        }
    }

    private void RequestEmbedBack()
    {
        _onEmbedRequested?.Invoke();
    }

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = true;
                presenter.IsMaximizable = true;
                presenter.IsMinimizable = true;
                presenter.IsAlwaysOnTop = _isAlwaysOnTop;
                if (_options.Borderless)
                {
                    presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
                }
            }

            _isFullscreen = false;
            _topChromeBar.Visibility = Visibility.Visible;
            _bottomDockBar.Visibility = Visibility.Visible;
            UpdateChromeToggleStyles();
            return;
        }

        _topChromeBar.Visibility = Visibility.Collapsed;
        _bottomDockBar.Visibility = Visibility.Collapsed;
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        _isFullscreen = true;
        UpdateChromeToggleStyles();
    }

    private async Task UpdateSurfaceAsync(bool force = false)
    {
        if (_closed ||
            _surfacePanel.ActualWidth < 40 ||
            _surfacePanel.ActualHeight < 40)
        {
            return;
        }

        if (_isUpdatingSurface)
        {
            _pendingSurfaceUpdate = true;
            _forcePendingSurfaceUpdate |= force;
            return;
        }

        _isUpdatingSurface = true;
        try
        {
            var handle = EnsureSurfaceHandle();
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var bounds = GetSurfaceBounds();
            var boundsChanged = !_lastSurfaceBounds.HasValue || !_lastSurfaceBounds.Value.Equals(bounds);
            OperationOutcome outcome;
            if (force || !_lastSurfaceBounds.HasValue)
            {
                outcome = await App.Platform.Sessions.SetVideoSurfaceAsync(new MirrlyVideoSurfaceInfo
                {
                    Kind = MirrlyVideoSurfaceKind.SwapChainPanel,
                    NativeTarget = handle,
                    PixelWidth = bounds.Width,
                    PixelHeight = bounds.Height,
                    RasterizationScale = bounds.RasterizationScale,
                });
            }
            else if (boundsChanged)
            {
                outcome = await App.Platform.Sessions.ResizeVideoSurfaceAsync(
                    bounds.Width,
                    bounds.Height,
                    bounds.RasterizationScale);
            }
            else
            {
                return;
            }

            if (outcome.Succeeded)
            {
                _lastSurfaceBounds = bounds;
                _connectingOverlay.Visibility = Visibility.Collapsed;
                _liveStatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153));
                MirrlyMotion.StartStatusPulse(_liveStatusDot);
            }
            else
            {
                MirrlyMotion.StopStatusPulse(_liveStatusDot);
                _connectingOverlay.Visibility = Visibility.Visible;
                _statusText.Text = outcome.Message;
                _liveStatusDot.Fill = new SolidColorBrush(Color.FromArgb(255, 245, 183, 59));
            }
        }
        finally
        {
            _isUpdatingSurface = false;
            if (_pendingSurfaceUpdate && !_closed)
            {
                var shouldForce = _forcePendingSurfaceUpdate;
                _pendingSurfaceUpdate = false;
                _forcePendingSurfaceUpdate = false;
                QueueSurfaceUpdate(shouldForce);
            }
        }
    }

    private void QueueSurfaceUpdate(bool force = false)
    {
        _ = DispatcherQueue.TryEnqueue(async () =>
        {
            if (!_closed)
            {
                await UpdateSurfaceAsync(force);
            }
        });
    }

    private NativeSurfaceBounds GetSurfaceBounds()
    {
        var scale = _surfacePanel.XamlRoot?.RasterizationScale ?? 1.0;
        return new NativeSurfaceBounds(
            (int)Math.Round(_surfacePanel.ActualWidth * scale),
            (int)Math.Round(_surfacePanel.ActualHeight * scale),
            (float)scale);
    }

    private IntPtr EnsureSurfaceHandle()
    {
        if (_surfaceHandle != IntPtr.Zero)
        {
            return _surfaceHandle;
        }

        if (_surfacePanel is not WinRT.IWinRTObject winrtObject)
        {
            _statusText.Text = "Не удалось получить native surface окна.";
            return IntPtr.Zero;
        }

        _surfaceObjectReference = winrtObject.NativeObject;
        _surfaceHandle = _surfaceObjectReference.ThisPtr;
        return _surfaceHandle;
    }

    private async void DetachedNativePreviewWindow_Closed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _windowMinSizeGuard?.Dispose();
        _windowMinSizeGuard = null;
        MirrlyHotKeyService.ConfigChanged -= HotKeyService_ConfigChanged;
        _sessionRefreshTimer.Stop();
        MirrlyMotion.StopStatusPulse(_liveStatusDot);
        _surfaceHandle = IntPtr.Zero;
        _surfaceObjectReference = null;
        _lastSurfaceBounds = null;

        if (ClearSurfaceOnClose)
        {
            await App.Platform.Sessions.SetVideoSurfaceAsync(MirrlyVideoSurfaceInfo.None);
        }
    }

    private async void SessionRefreshTimer_Tick(object? sender, object e)
    {
        if (_closed)
        {
            return;
        }

        var session = await App.Platform.Sessions.GetActiveSessionAsync();
        if (session is null)
        {
            // Close cleanly when the stream stops externally (e.g., from tray or USB unplug).
            ClearSurfaceOnClose = false;
            Close();
            return;
        }

        _resolutionBadgeText.Text = FormatSessionBadge(session.DisplayInfo.IsValid ? session.DisplayInfo : _displayInfo, session);

        if (!session.DisplayInfo.IsValid)
        {
            return;
        }

        if (_displayInfo.IsValid &&
            _displayInfo.Width == session.DisplayInfo.Width &&
            _displayInfo.Height == session.DisplayInfo.Height)
        {
            return;
        }

        _displayInfo = session.DisplayInfo;
        _resolutionBadgeText.Text = FormatSessionBadge(_displayInfo, session);
        if (!_stretchToWindow && UpdateViewportLayout())
        {
            QueueSurfaceUpdate(force: true);
        }
    }

    private static string FormatSessionBadge(DeviceDisplayInfo displayInfo, MirrlySessionInfo? session)
    {
        var baseLabel = FormatResolution(displayInfo);
        if (session is { AverageVideoLatencyMs: > 0 })
        {
            return string.Create(CultureInfo.InvariantCulture, $"{baseLabel} · {session.AverageVideoLatencyMs} мс");
        }

        return baseLabel;
    }

    private static string FormatResolution(DeviceDisplayInfo displayInfo) =>
        displayInfo.IsValid
            ? string.Create(CultureInfo.InvariantCulture, $"{displayInfo.Width}×{displayInfo.Height}")
            : "LIVE";

    private async void SurfacePanel_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _surfacePanel.Focus(FocusState.Pointer);
        _surfacePanel.CapturePointer(e.Pointer);
        _pointerActive = true;
        _activePointerId = e.Pointer.PointerId;
        e.Handled = true;
        await SendPointerAsync(e, MirrlyPointerAction.Down, showFailure: true);
    }

    private async void SurfacePanel_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerActive || e.Pointer.PointerId != _activePointerId)
        {
            return;
        }

        e.Handled = true;
        await SendPointerAsync(e, MirrlyPointerAction.Move);
    }

    private async void SurfacePanel_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerActive || e.Pointer.PointerId != _activePointerId)
        {
            return;
        }

        e.Handled = true;
        await SendPointerAsync(e, MirrlyPointerAction.Up, showFailure: true);
        _surfacePanel.ReleasePointerCapture(e.Pointer);
        _pointerActive = false;
    }

    private async void SurfacePanel_PointerCanceled(object sender, PointerRoutedEventArgs e) =>
        await CancelPointerAsync(e);

    private async void SurfacePanel_PointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        await CancelPointerAsync(e);

    private async void SurfacePanel_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!TryGetNormalizedPointerPosition(e, out var normalizedX, out var normalizedY))
        {
            return;
        }

        var wheelDelta = e.GetCurrentPoint(_surfacePanel).Properties.MouseWheelDelta;
        if (wheelDelta == 0)
        {
            return;
        }

        e.Handled = true;
        var outcome = await App.Platform.Sessions.SendScrollAsync(
            normalizedX,
            normalizedY,
            0,
            wheelDelta / 120f);
        if (!outcome.Succeeded)
        {
            App.ErrorLog.LogError("Detached preview scroll", outcome.Message, exitCode: outcome.ExitCode);
        }
    }

    private async void SurfacePanel_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!TryMapVirtualKeyToAndroidKey(e.Key, out var androidKeycode))
        {
            return;
        }

        e.Handled = true;
        var outcome = await App.Platform.Sessions.SendAndroidKeyAsync(_session.Serial, androidKeycode);
        if (!outcome.Succeeded)
        {
            App.ErrorLog.LogError("Detached preview key", outcome.Message, exitCode: outcome.ExitCode);
        }
    }

    private async void SurfacePanel_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
    {
        if (args.Character < 0x20)
        {
            return;
        }

        args.Handled = true;
        var outcome = await App.Platform.Sessions.SendTextAsync(char.ConvertFromUtf32((int)args.Character));
        if (!outcome.Succeeded)
        {
            App.ErrorLog.LogError("Detached preview text", outcome.Message, exitCode: outcome.ExitCode);
        }
    }

    private async Task SendPointerAsync(
        PointerRoutedEventArgs args,
        MirrlyPointerAction action,
        bool showFailure = false)
    {
        if (!TryGetNormalizedPointerPosition(args, out var normalizedX, out var normalizedY))
        {
            return;
        }

        var outcome = await App.Platform.Sessions.SendPointerAsync(
            NativeMousePointerId,
            action,
            normalizedX,
            normalizedY,
            GetPointerButtons(action));
        if (!outcome.Succeeded && showFailure)
        {
            App.ErrorLog.LogError("Detached preview pointer", outcome.Message, exitCode: outcome.ExitCode);
        }
    }

    private async Task CancelPointerAsync(PointerRoutedEventArgs args)
    {
        if (!_pointerActive || args.Pointer.PointerId != _activePointerId)
        {
            return;
        }

        args.Handled = true;
        await SendPointerAsync(args, MirrlyPointerAction.Cancel);
        _pointerActive = false;
    }

    private bool TryGetNormalizedPointerPosition(
        PointerRoutedEventArgs args,
        out float normalizedX,
        out float normalizedY)
    {
        normalizedX = 0;
        normalizedY = 0;

        if (_surfacePanel.ActualWidth <= 0 || _surfacePanel.ActualHeight <= 0)
        {
            return false;
        }

        var position = args.GetCurrentPoint(_surfacePanel).Position;
        normalizedX = Math.Clamp((float)(position.X / _surfacePanel.ActualWidth), 0f, 1f);
        normalizedY = Math.Clamp((float)(position.Y / _surfacePanel.ActualHeight), 0f, 1f);
        return true;
    }

    private static bool TryMapVirtualKeyToAndroidKey(VirtualKey key, out int androidKeycode)
    {
        androidKeycode = key switch
        {
            VirtualKey.Escape => AndroidKeycodeBack,
            VirtualKey.GoBack => AndroidKeycodeBack,
            VirtualKey.Back => 67,
            VirtualKey.Delete => 112,
            VirtualKey.Enter => 66,
            VirtualKey.Tab => 61,
            VirtualKey.Space => 62,
            VirtualKey.Up => 19,
            VirtualKey.Down => 20,
            VirtualKey.Left => 21,
            VirtualKey.Right => 22,
            VirtualKey.PageUp => 92,
            VirtualKey.PageDown => 93,
            VirtualKey.Home => 122,
            VirtualKey.End => 123,
            _ => 0,
        };

        return androidKeycode != 0;
    }

    private static uint GetPointerButtons(MirrlyPointerAction action) =>
        action is MirrlyPointerAction.Up or MirrlyPointerAction.Cancel
            ? NativePointerButtonsNone
            : NativePointerButtonsPrimary;

    private readonly record struct NativeSurfaceBounds(
        int Width,
        int Height,
        float RasterizationScale);
}
