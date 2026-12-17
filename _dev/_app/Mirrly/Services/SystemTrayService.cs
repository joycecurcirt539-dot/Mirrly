using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Mirrly.Services;

internal sealed class SystemTrayService : IDisposable
{
    private const uint TrayIconId = 1;
    private const uint WmApp = 0x8000;
    private const uint WmTrayCallback = WmApp + 0x101;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultSize = 0x00000040;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly WndProcDelegate _wndProcDelegate;
    private readonly string _className;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private string? _currentIconPath;
    private bool _iconAdded;
    private bool _disposed;

    public SystemTrayService(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue ?? throw new ArgumentNullException(nameof(dispatcherQueue));
        _wndProcDelegate = WindowProc;
        _className = $"MirrlyTrayMsgWindow_{Guid.NewGuid():N}";
    }

    public event EventHandler? LeftClick;
    public event EventHandler? DoubleClick;
    public event EventHandler<(int ScreenX, int ScreenY)>? RightClick;

    public bool Initialize(string tooltip, string iconPath)
    {
        if (_disposed || _hwnd != IntPtr.Zero)
        {
            return _iconAdded;
        }

        var moduleHandle = GetModuleHandleW(null);
        var wndClass = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = moduleHandle,
            lpszClassName = _className,
        };

        if (RegisterClassExW(ref wndClass) == 0)
        {
            return false;
        }

        _hwnd = CreateWindowExW(
            0,
            _className,
            "MirrlyTrayMessageSink",
            0,
            0,
            0,
            0,
            0,
            HwndMessage,
            IntPtr.Zero,
            moduleHandle,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            _ = UnregisterClassW(_className, moduleHandle);
            return false;
        }

        _hIcon = LoadTrayIconHandle(iconPath);
        _currentIconPath = _hIcon != IntPtr.Zero ? iconPath : null;

        var data = CreateNotifyIconData(tooltip);
        data.uFlags = NifMessage | NifTip | (_hIcon != IntPtr.Zero ? NifIcon : 0u);
        _iconAdded = Shell_NotifyIconW(NimAdd, ref data);
        return _iconAdded;
    }

    public bool UpdateIcon(string iconPath)
    {
        if (_disposed || !_iconAdded || _hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(iconPath))
        {
            return false;
        }

        if (_hIcon != IntPtr.Zero && string.Equals(_currentIconPath, iconPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var newIcon = LoadTrayIconHandle(iconPath);
        if (newIcon == IntPtr.Zero)
        {
            return false;
        }

        var oldIcon = _hIcon;
        _hIcon = newIcon;
        var data = CreateNotifyIconData("Mirrly");
        data.uFlags = NifIcon;
        var updated = Shell_NotifyIconW(NimModify, ref data);
        if (updated)
        {
            _currentIconPath = iconPath;
            if (oldIcon != IntPtr.Zero)
            {
                _ = DestroyIcon(oldIcon);
            }

            return true;
        }

        _hIcon = oldIcon;
        _ = DestroyIcon(newIcon);
        return false;
    }

    private static IntPtr LoadTrayIconHandle(string iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath) || !File.Exists(iconPath))
        {
            return IntPtr.Zero;
        }

        var cx = GetSystemMetrics(SmCxSmIcon);
        var cy = GetSystemMetrics(SmCySmIcon);
        cx = cx is >= 16 and <= 64 ? cx : 32;
        cy = cy is >= 16 and <= 64 ? cy : 32;

        var handle = LoadImageW(IntPtr.Zero, iconPath, ImageIcon, cx, cy, LrLoadFromFile);
        if (handle == IntPtr.Zero && (cx != 32 || cy != 32))
        {
            handle = LoadImageW(IntPtr.Zero, iconPath, ImageIcon, 32, 32, LrLoadFromFile);
        }

        if (handle == IntPtr.Zero)
        {
            handle = LoadImageW(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
        }

        return handle;
    }

    public void UpdateTooltip(string tooltip)
    {
        if (_disposed || !_iconAdded || _hwnd == IntPtr.Zero)
        {
            return;
        }

        var data = CreateNotifyIconData(tooltip);
        data.uFlags = NifTip;
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    private NOTIFYICONDATAW CreateNotifyIconData(string tooltip)
    {
        var safeTip = string.IsNullOrWhiteSpace(tooltip) ? "Mirrly" : tooltip.Trim();
        if (safeTip.Length > 127)
        {
            safeTip = safeTip[..127];
        }

        return new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uCallbackMessage = WmTrayCallback,
            hIcon = _hIcon,
            szTip = safeTip,
        };
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTrayCallback)
        {
            var eventCode = (uint)(lParam.ToInt64() & 0xFFFF);
            if (eventCode == WmLButtonUp)
            {
                _ = _dispatcherQueue.TryEnqueue(() => LeftClick?.Invoke(this, EventArgs.Empty));
                return IntPtr.Zero;
            }

            if (eventCode == WmLButtonDblClk)
            {
                _ = _dispatcherQueue.TryEnqueue(() => DoubleClick?.Invoke(this, EventArgs.Empty));
                return IntPtr.Zero;
            }

            if (eventCode is WmRButtonUp or WmContextMenu)
            {
                _ = GetCursorPos(out var pt);
                _ = _dispatcherQueue.TryEnqueue(() => RightClick?.Invoke(this, (pt.X, pt.Y)));
                return IntPtr.Zero;
            }
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_iconAdded && _hwnd != IntPtr.Zero)
        {
            var data = CreateNotifyIconData("Mirrly");
            _ = Shell_NotifyIconW(NimDelete, ref data);
            _iconAdded = false;
        }

        if (_hwnd != IntPtr.Zero)
        {
            _ = DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
            _ = UnregisterClassW(_className, GetModuleHandleW(null));
        }

        if (_hIcon != IntPtr.Zero)
        {
            _ = DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
            _currentIconPath = null;
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(
        IntPtr hInst,
        string name,
        uint type,
        int cx,
        int cy,
        uint fuLoad);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
}
