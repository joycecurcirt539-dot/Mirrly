using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Mirrly.Services;

internal static class MirrlyWindowChromeHelper
{
    private const int DwmwaTransitionsForcedisabled = 3;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwcpRound = 2;
    private const int DwmwcpRoundSmall = 3;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;
    private const uint WmDestroy = 0x0002;
    private const uint WmGetMinMaxInfo = 0x0024;
    private const uint WmDpiChanged = 0x02E0;
    private const nuint MinSizeSubclassId = 0x4D4D4901;

    private delegate nint SubclassProc(
        nint hWnd,
        uint uMsg,
        nint wParam,
        nint lParam,
        nuint uIdSubclass,
        nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr newLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hwnd, int index, int newLong);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam);

    public static SizeInt32 ComputeScaledSize(int widthDip, int heightDip, uint dpi)
    {
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        return new SizeInt32(
            (int)Math.Round(widthDip * scale),
            (int)Math.Round(heightDip * scale));
    }

    public static SizeInt32 ClampToMinimumSize(SizeInt32 currentSize, int minWidthDip, int minHeightDip, uint dpi)
    {
        var minSize = ComputeScaledSize(minWidthDip, minHeightDip, dpi);
        return new SizeInt32(
            Math.Max(currentSize.Width, minSize.Width),
            Math.Max(currentSize.Height, minSize.Height));
    }

    public static void ApplyInitialWindowSize(Window window, int widthDip, int heightDip)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        var dpi = hwnd != nint.Zero ? GetDpiForWindow(hwnd) : 96u;
        window.AppWindow.Resize(ComputeScaledSize(widthDip, heightDip, dpi));
    }

    public static IDisposable? AttachMinimumSizeConstraint(Window window, int minWidthDip, int minHeightDip)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == nint.Zero || minWidthDip <= 0 || minHeightDip <= 0)
        {
            return null;
        }

        return new WindowMinSizeConstraint(window, hwnd, minWidthDip, minHeightDip);
    }

    public static void ApplyDarkTitleBar(Window window, string title, UIElement? dragTitleBarElement = null)
    {
        window.Title = title;
        window.ExtendsContentIntoTitleBar = true;

        var appWindow = window.AppWindow;
        appWindow.Title = title;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        if (window.Content is FrameworkElement rootElement)
        {
            rootElement.RequestedTheme = ElementTheme.Dark;
        }

        var hwnd = WindowNative.GetWindowHandle(window);
        EnableImmersiveDarkFrame(hwnd);

        if (dragTitleBarElement is not null)
        {
            window.SetTitleBar(dragTitleBarElement);
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var titleBar = appWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
            titleBar.BackgroundColor = Colors.Transparent;
            titleBar.InactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 224, 232, 245);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 118, 130, 149);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(255, 31, 40, 56);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(255, 41, 53, 73);
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(255, 214, 230, 255);
        }
    }

    public static void ConfigureFloatingPopupChrome(Window window)
    {
        if (window.Content is FrameworkElement rootElement)
        {
            rootElement.RequestedTheme = ElementTheme.Dark;
        }

        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd != IntPtr.Zero)
        {
            var margins = new MARGINS
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1,
            };
            _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);

            var exStyle = GetWindowExStyle(hwnd);
            var updatedExStyle = (exStyle | WsExToolWindow) & ~WsExAppWindow;
            SetWindowExStyle(hwnd, updatedExStyle);

            var disableTransitions = 1;
            _ = DwmSetWindowAttribute(hwnd, DwmwaTransitionsForcedisabled, ref disableTransitions, sizeof(int));
        }

        var appWindow = window.AppWindow;
        try
        {
            appWindow.IsShownInSwitchers = false;
        }
        catch
        {
            // Unpackaged WinUI 3 throws NotImplementedException for AppWindow.IsShownInSwitchers;
            // fall back to Win32 WS_EX_TOOLWINDOW above.
        }

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var titleBar = appWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.BackgroundColor = Colors.Transparent;
            titleBar.InactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }

        EnableImmersiveDarkFrame(hwnd, DwmwcpRoundSmall, borderColor: 0x003D2E25);
    }

    public static bool ConfigureAcrylicTrayPopupChrome(Window window)
    {
        window.ExtendsContentIntoTitleBar = true;
        var acrylicApplied = false;
        try
        {
            window.SystemBackdrop = new DesktopAcrylicBackdrop();
            acrylicApplied = true;
        }
        catch
        {
            acrylicApplied = false;
        }

        ConfigureFloatingPopupChrome(window);
        return acrylicApplied;
    }

    private static long GetWindowExStyle(IntPtr hwnd) =>
        IntPtr.Size == 8
            ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64()
            : GetWindowLong32(hwnd, GwlExStyle);

    private static void SetWindowExStyle(IntPtr hwnd, long exStyle)
    {
        if (IntPtr.Size == 8)
        {
            _ = SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(exStyle));
            return;
        }

        _ = SetWindowLong32(hwnd, GwlExStyle, unchecked((int)exStyle));
    }

    private static void EnableImmersiveDarkFrame(IntPtr hwnd, int cornerPreference = DwmwcpRound, int borderColor = 0x0035271F)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref dark, sizeof(int));
        var corner = cornerPreference;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        var captionColor = 0x0019120E; // COLORREF BGR for #0E1219
        var textColor = 0x00F8F2EE;    // COLORREF BGR for #EEF2F8
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textColor, sizeof(int));
    }

    private sealed class WindowMinSizeConstraint : IDisposable
    {
        private readonly Window _window;
        private readonly int _minWidthDip;
        private readonly int _minHeightDip;
        private readonly SubclassProc _proc;
        private nint _hwnd;
        private bool _attached;
        private bool _isClampingSize;

        public WindowMinSizeConstraint(Window window, nint hwnd, int minWidthDip, int minHeightDip)
        {
            _window = window;
            _hwnd = hwnd;
            _minWidthDip = minWidthDip;
            _minHeightDip = minHeightDip;
            _proc = WindowSubclassCallback;
            _attached = SetWindowSubclass(_hwnd, _proc, MinSizeSubclassId, 0);

            var initialDpi = GetDpiForWindow(_hwnd);
            ApplyPresenterMinimumSize(initialDpi);
            ClampCurrentSizeIfNeeded(initialDpi);
            _window.AppWindow.Changed += AppWindow_Changed;
        }

        private void ApplyPresenterMinimumSize(uint dpi)
        {
            try
            {
                if (_window.AppWindow.Presenter is OverlappedPresenter presenter)
                {
                    var minSize = ComputeScaledSize(_minWidthDip, _minHeightDip, dpi);
                    presenter.PreferredMinimumWidth = minSize.Width;
                    presenter.PreferredMinimumHeight = minSize.Height;
                }
            }
            catch
            {
                // Keep WM_GETMINMAXINFO and AppWindow.Changed fallback active.
            }
        }

        private void ClampCurrentSizeIfNeeded(uint dpi)
        {
            if (_isClampingSize || _hwnd == nint.Zero)
            {
                return;
            }

            if (_window.AppWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State != OverlappedPresenterState.Restored)
            {
                return;
            }

            var current = _window.AppWindow.Size;
            var clamped = ClampToMinimumSize(current, _minWidthDip, _minHeightDip, dpi);
            if (clamped.Width == current.Width && clamped.Height == current.Height)
            {
                return;
            }

            _isClampingSize = true;
            try
            {
                _window.AppWindow.Resize(clamped);
            }
            catch
            {
                // Ignore resize errors during teardown.
            }
            finally
            {
                _isClampingSize = false;
            }
        }

        private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (!args.DidSizeChange || _isClampingSize || _hwnd == nint.Zero)
            {
                return;
            }

            if (_window.AppWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State != OverlappedPresenterState.Restored)
            {
                return;
            }

            var dpi = GetDpiForWindow(_hwnd);
            var current = sender.Size;
            var clamped = ClampToMinimumSize(current, _minWidthDip, _minHeightDip, dpi);
            if (clamped.Width == current.Width && clamped.Height == current.Height)
            {
                return;
            }

            _isClampingSize = true;
            try
            {
                sender.Resize(clamped);
            }
            catch
            {
                // Ignore resize errors during teardown.
            }
            finally
            {
                _isClampingSize = false;
            }
        }

        private nint WindowSubclassCallback(
            nint hWnd,
            uint uMsg,
            nint wParam,
            nint lParam,
            nuint uIdSubclass,
            nuint dwRefData)
        {
            if (uMsg == WmGetMinMaxInfo && lParam != nint.Zero)
            {
                _ = DefSubclassProc(hWnd, uMsg, wParam, lParam);
                var dpi = GetDpiForWindow(hWnd);
                var minSize = ComputeScaledSize(_minWidthDip, _minHeightDip, dpi);
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                mmi.ptMinTrackSize.X = Math.Max(mmi.ptMinTrackSize.X, minSize.Width);
                mmi.ptMinTrackSize.Y = Math.Max(mmi.ptMinTrackSize.Y, minSize.Height);
                Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
                return nint.Zero;
            }

            if (uMsg == WmDpiChanged)
            {
                var newDpi = (uint)(wParam.ToInt64() & 0xFFFF);
                if (newDpi == 0)
                {
                    newDpi = GetDpiForWindow(hWnd);
                }

                ApplyPresenterMinimumSize(newDpi);
            }

            if (uMsg == WmDestroy)
            {
                Dispose();
            }

            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }

        public void Dispose()
        {
            try
            {
                _window.AppWindow.Changed -= AppWindow_Changed;
            }
            catch
            {
                // Ignore if AppWindow is already destroyed.
            }

            if (_attached && _hwnd != nint.Zero)
            {
                _ = RemoveWindowSubclass(_hwnd, _proc, MinSizeSubclassId);
                _attached = false;
                _hwnd = nint.Zero;
            }
        }
    }
}
