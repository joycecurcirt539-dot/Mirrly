using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mirrly.Models;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace Mirrly.Pages;

public sealed class DetachedNativePreviewWindow : Window
{
    private const int AndroidKeycodeBack = 4;
    private const long NativeMousePointerId = -1;
    private const uint NativePointerButtonsNone = 0;
    private const uint NativePointerButtonsPrimary = 1;
    private const double DefaultPhoneAspectRatio = 1080d / 2400d;

    private readonly MirrlySessionInfo _session;
    private readonly SwapChainPanel _surfacePanel;
    private readonly TextBlock _statusText;
    private readonly Grid _root;
    private readonly DispatcherTimer _sessionRefreshTimer;
    private readonly bool _stretchToWindow;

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

    public DetachedNativePreviewWindow(MirrlySessionInfo session, bool stretchToWindow)
    {
        _session = session;
        _displayInfo = session.DisplayInfo;
        _stretchToWindow = stretchToWindow;
        Title = $"Mirrly - {_session.ProfileLabel}";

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

        _statusText = new TextBlock
        {
            Text = "Native preview window: D3D11 surface подключается...",
            Margin = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            IsHitTestVisible = false,
            TextWrapping = TextWrapping.Wrap,
        };

        _root = BuildContent();
        Content = _root;
        ConfigureKeyboardAccelerators();
        ConfigureInitialWindow();
        _sessionRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _sessionRefreshTimer.Tick += SessionRefreshTimer_Tick;
        _sessionRefreshTimer.Start();
        Closed += DetachedNativePreviewWindow_Closed;
    }

    public bool ClearSurfaceOnClose { get; set; } = true;

    private Grid BuildContent()
    {
        var root = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
        };
        root.Loaded += async (_, _) =>
        {
            UpdateViewportLayout();
            await UpdateSurfaceAsync(force: true);
        };
        root.SizeChanged += (_, _) =>
        {
            if (UpdateViewportLayout())
            {
                QueueSurfaceUpdate(force: true);
            }
        };
        root.KeyDown += Root_KeyDown;

        root.Children.Add(new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
            Child = _surfacePanel,
        });

        root.Children.Add(_statusText);
        return root;
    }

    private bool UpdateViewportLayout()
    {
        if (_root.ActualWidth <= 0 || _root.ActualHeight <= 0)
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
        var viewportWidth = _root.ActualWidth;
        var viewportHeight = viewportWidth / aspectRatio;

        if (viewportHeight > _root.ActualHeight)
        {
            viewportHeight = _root.ActualHeight;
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

    private void ConfigureKeyboardAccelerators()
    {
        var fullscreenAccelerator = new KeyboardAccelerator
        {
            Key = VirtualKey.F11,
        };
        fullscreenAccelerator.Invoked += (_, args) =>
        {
            ToggleFullscreen();
            args.Handled = true;
        };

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

        _root.KeyboardAccelerators.Add(fullscreenAccelerator);
        _root.KeyboardAccelerators.Add(altEnterAccelerator);
    }

    private void ConfigureInitialWindow()
    {
        AppWindow.Title = Title;
        AppWindow.Resize(GetInitialWindowSize(_session.DisplayInfo));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
        }
    }

    private static SizeInt32 GetInitialWindowSize(DeviceDisplayInfo displayInfo)
    {
        if (!displayInfo.IsValid || displayInfo.AspectRatio <= 0)
        {
            return new SizeInt32(420, 900);
        }

        const int targetLongEdge = 900;
        const int minimumShortEdge = 280;
        var ratio = displayInfo.AspectRatio;

        if (ratio <= 1)
        {
            var height = targetLongEdge;
            var width = Math.Max(minimumShortEdge, (int)Math.Round(height * ratio));
            return new SizeInt32(width, height);
        }

        var widthLandscape = targetLongEdge;
        var heightLandscape = Math.Max(minimumShortEdge, (int)Math.Round(widthLandscape / ratio));
        return new SizeInt32(widthLandscape, heightLandscape);
    }

    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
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
            }

            _isFullscreen = false;
            return;
        }

        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        _isFullscreen = true;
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
                _statusText.Visibility = Visibility.Collapsed;
            }
            else
            {
                _statusText.Visibility = Visibility.Visible;
                _statusText.Text = outcome.Message;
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
            _statusText.Text = "WinUI surface не отдал native object reference.";
            return IntPtr.Zero;
        }

        _surfaceObjectReference = winrtObject.NativeObject;
        _surfaceHandle = _surfaceObjectReference.ThisPtr;
        return _surfaceHandle;
    }

    private async void DetachedNativePreviewWindow_Closed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _sessionRefreshTimer.Stop();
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
        if (_closed || _stretchToWindow)
        {
            return;
        }

        var session = await App.Platform.Sessions.GetActiveSessionAsync();
        if (session?.DisplayInfo.IsValid != true)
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
        if (UpdateViewportLayout())
        {
            QueueSurfaceUpdate(force: true);
        }
    }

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

    private async void SurfacePanel_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        await CancelPointerAsync(e);
    }

    private async void SurfacePanel_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        await CancelPointerAsync(e);
    }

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
            _statusText.Visibility = Visibility.Visible;
            _statusText.Text = outcome.Message;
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
            _statusText.Visibility = Visibility.Visible;
            _statusText.Text = outcome.Message;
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
            _statusText.Visibility = Visibility.Visible;
            _statusText.Text = outcome.Message;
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
            _statusText.Visibility = Visibility.Visible;
            _statusText.Text = outcome.Message;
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
