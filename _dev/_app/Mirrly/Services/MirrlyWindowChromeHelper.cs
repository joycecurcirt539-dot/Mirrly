using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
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
}
