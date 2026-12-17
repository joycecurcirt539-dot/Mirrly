using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Mirrly.Models;
using System.ComponentModel;
using System.Runtime.InteropServices;
using WinRT.Interop;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace Mirrly.Services;

public sealed class MirrlyHotKeyService : IDisposable
{
    private const int WmHotKey = 0x0312;
    private const int WmDestroy = 0x0002;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private static readonly nuint SubclassId = 0x4D484B01;

    private static readonly MirrlyHotKeyAction[] GlobalActions =
    [
        MirrlyHotKeyAction.ToggleWindow,
        MirrlyHotKeyAction.ToggleStream,
        MirrlyHotKeyAction.Screenshot,
        MirrlyHotKeyAction.TogglePhoneScreen,
    ];

    private delegate nint SubclassProc(
        nint hWnd,
        uint uMsg,
        nint wParam,
        nint lParam,
        nuint uIdSubclass,
        nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    private readonly nint _hwnd;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly SubclassProc _subclassProc;
    private readonly Dictionary<int, MirrlyHotKeyAction> _registeredIds = [];
    private readonly Dictionary<MirrlyHotKeyAction, string> _registrationErrors = [];
    private MirrlyHotKeyConfig _currentConfig = MirrlyHotKeyConfig.Default;
    private bool _subclassAttached;
    private bool _suspended;
    private bool _disposed;

    public static event EventHandler<MirrlyHotKeyConfig>? ConfigChanged;

    public event EventHandler<MirrlyHotKeyAction>? HotKeyPressed;
    public event EventHandler? ActivateExistingInstanceRequested;

    public MirrlyHotKeyConfig CurrentConfig => _currentConfig;

    public IReadOnlyDictionary<MirrlyHotKeyAction, string> RegistrationErrors => _registrationErrors;

    public MirrlyHotKeyService(Window window, DispatcherQueue dispatcherQueue)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(dispatcherQueue);

        _dispatcherQueue = dispatcherQueue;
        _hwnd = WindowNative.GetWindowHandle(window);
        _subclassProc = WindowSubclassCallback;
        if (_hwnd != nint.Zero)
        {
            _subclassAttached = SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
        }
    }

    public void ApplyConfig(MirrlyHotKeyConfig config)
    {
        if (_disposed)
        {
            return;
        }

        _currentConfig = config;
        if (!_suspended)
        {
            RebindGlobalHotKeys();
        }

        ConfigChanged?.Invoke(this, config);
    }

    public void Suspend()
    {
        if (_disposed || _suspended)
        {
            return;
        }

        _suspended = true;
        UnregisterAllGlobalHotKeys();
    }

    public void Resume()
    {
        if (_disposed || !_suspended)
        {
            return;
        }

        _suspended = false;
        RebindGlobalHotKeys();
    }

    private void RebindGlobalHotKeys()
    {
        UnregisterAllGlobalHotKeys();
        _registrationErrors.Clear();

        if (!_currentConfig.Enabled || _hwnd == nint.Zero)
        {
            return;
        }

        var nextId = 1;
        foreach (var action in GlobalActions)
        {
            var binding = _currentConfig.GetBinding(action);
            if (string.IsNullOrWhiteSpace(binding))
            {
                continue;
            }

            if (!TryParseShortcut(binding, requireModifierForStandardKeys: true, out var win32Modifiers, out var vk, out _, out _))
            {
                _registrationErrors[action] = $"Некорректное сочетание: {binding}";
                continue;
            }

            var id = nextId++;
            if (RegisterHotKey(_hwnd, id, win32Modifiers | ModNoRepeat, vk))
            {
                _registeredIds[id] = action;
            }
            else
            {
                var errCode = Marshal.GetLastWin32Error();
                var errMessage = new Win32Exception(errCode).Message;
                _registrationErrors[action] = $"Занято другой программой ({binding}: {errMessage})";
            }
        }
    }

    private void UnregisterAllGlobalHotKeys()
    {
        if (_hwnd == nint.Zero)
        {
            _registeredIds.Clear();
            return;
        }

        foreach (var id in _registeredIds.Keys)
        {
            _ = UnregisterHotKey(_hwnd, id);
        }

        _registeredIds.Clear();
    }

    private nint WindowSubclassCallback(
        nint hWnd,
        uint uMsg,
        nint wParam,
        nint lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        if (uMsg == WmHotKey)
        {
            var id = (int)wParam;
            if (!_suspended && _registeredIds.TryGetValue(id, out var action))
            {
                _dispatcherQueue.TryEnqueue(() => HotKeyPressed?.Invoke(this, action));
                return nint.Zero;
            }
        }
        else if (Program.ActivateExistingInstanceMessage != 0 && uMsg == Program.ActivateExistingInstanceMessage)
        {
            _dispatcherQueue.TryEnqueue(() => ActivateExistingInstanceRequested?.Invoke(this, EventArgs.Empty));
            return nint.Zero;
        }
        else if (uMsg == WmDestroy)
        {
            CleanupNativeHook();
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void CleanupNativeHook()
    {
        UnregisterAllGlobalHotKeys();
        if (_subclassAttached && _hwnd != nint.Zero)
        {
            _ = RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            _subclassAttached = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CleanupNativeHook();
    }

    public static bool IsModifierKey(VirtualKey key) => key is
        VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl or
        VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu or
        VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift or
        VirtualKey.LeftWindows or VirtualKey.RightWindows;

    public static string FormatKeyCombo(bool ctrl, bool alt, bool shift, bool win, VirtualKey key)
    {
        if (IsModifierKey(key) || !TryFormatKeyToken(key, out var keyToken))
        {
            return string.Empty;
        }

        var parts = new List<string>(5);
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");
        parts.Add(keyToken);
        return string.Join('+', parts);
    }

    public static string NormalizeShortcut(string? raw, bool requireModifierForStandardKeys = false)
    {
        if (!TryParseShortcut(raw, requireModifierForStandardKeys, out var win32Mods, out _, out _, out var key))
        {
            return string.Empty;
        }

        return FormatKeyCombo(
            (win32Mods & ModControl) != 0,
            (win32Mods & ModAlt) != 0,
            (win32Mods & ModShift) != 0,
            (win32Mods & ModWin) != 0,
            key);
    }

    public static bool TryParseShortcut(
        string? raw,
        bool requireModifierForStandardKeys,
        out uint win32Modifiers,
        out uint virtualKey,
        out VirtualKeyModifiers xamlModifiers,
        out VirtualKey xamlKey)
    {
        win32Modifiers = 0;
        virtualKey = 0;
        xamlModifiers = VirtualKeyModifiers.None;
        xamlKey = VirtualKey.None;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var tokens = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        VirtualKey? parsedMainKey = null;
        foreach (var token in tokens)
        {
            var upper = token.ToUpperInvariant();
            switch (upper)
            {
                case "CTRL":
                case "CONTROL":
                    win32Modifiers |= ModControl;
                    xamlModifiers |= VirtualKeyModifiers.Control;
                    break;
                case "ALT":
                case "MENU":
                    win32Modifiers |= ModAlt;
                    xamlModifiers |= VirtualKeyModifiers.Menu;
                    break;
                case "SHIFT":
                    win32Modifiers |= ModShift;
                    xamlModifiers |= VirtualKeyModifiers.Shift;
                    break;
                case "WIN":
                case "WINDOWS":
                case "SUPER":
                    win32Modifiers |= ModWin;
                    xamlModifiers |= VirtualKeyModifiers.Windows;
                    break;
                default:
                    if (parsedMainKey is not null || !TryParseKeyToken(upper, out var key))
                    {
                        return false;
                    }

                    parsedMainKey = key;
                    break;
            }
        }

        if (parsedMainKey is null)
        {
            return false;
        }

        var mainKey = parsedMainKey.Value;
        var isFunctionKey = mainKey is >= VirtualKey.F1 and <= VirtualKey.F12;
        if (requireModifierForStandardKeys && win32Modifiers == 0 && !isFunctionKey)
        {
            return false;
        }

        xamlKey = mainKey;
        virtualKey = (uint)mainKey;
        return true;
    }

    public static IReadOnlyDictionary<MirrlyHotKeyAction, string> FindDuplicateBindings(MirrlyHotKeyConfig config)
    {
        var conflicts = new Dictionary<MirrlyHotKeyAction, string>();
        var actions = Enum.GetValues<MirrlyHotKeyAction>();
        var seen = new Dictionary<string, List<MirrlyHotKeyAction>>(StringComparer.OrdinalIgnoreCase);

        foreach (var action in actions)
        {
            var normalized = NormalizeShortcut(config.GetBinding(action));
            if (string.IsNullOrEmpty(normalized))
            {
                continue;
            }

            if (!seen.TryGetValue(normalized, out var list))
            {
                list = [];
                seen[normalized] = list;
            }

            list.Add(action);
        }

        foreach (var pair in seen)
        {
            if (pair.Value.Count < 2)
            {
                continue;
            }

            foreach (var action in pair.Value)
            {
                conflicts[action] = $"Совпадает с другим действием ({pair.Key})";
            }
        }

        return conflicts;
    }

    private static bool TryParseKeyToken(string upper, out VirtualKey key)
    {
        if (upper.Length == 1)
        {
            var c = upper[0];
            if (c is >= 'A' and <= 'Z')
            {
                key = (VirtualKey)c;
                return true;
            }

            if (c is >= '0' and <= '9')
            {
                key = (VirtualKey)c;
                return true;
            }
        }

        key = upper switch
        {
            "F1" => VirtualKey.F1,
            "F2" => VirtualKey.F2,
            "F3" => VirtualKey.F3,
            "F4" => VirtualKey.F4,
            "F5" => VirtualKey.F5,
            "F6" => VirtualKey.F6,
            "F7" => VirtualKey.F7,
            "F8" => VirtualKey.F8,
            "F9" => VirtualKey.F9,
            "F10" => VirtualKey.F10,
            "F11" => VirtualKey.F11,
            "F12" => VirtualKey.F12,
            "SPACE" => VirtualKey.Space,
            "ENTER" or "RETURN" => VirtualKey.Enter,
            "TAB" => VirtualKey.Tab,
            "INSERT" or "INS" => VirtualKey.Insert,
            "DELETE" or "DEL" => VirtualKey.Delete,
            "HOME" => VirtualKey.Home,
            "END" => VirtualKey.End,
            "PAGEUP" or "PGUP" => VirtualKey.PageUp,
            "PAGEDOWN" or "PGDN" => VirtualKey.PageDown,
            "UP" => VirtualKey.Up,
            "DOWN" => VirtualKey.Down,
            "LEFT" => VirtualKey.Left,
            "RIGHT" => VirtualKey.Right,
            "PAUSE" => VirtualKey.Pause,
            "BACK" or "BACKSPACE" => VirtualKey.Back,
            "~" or "TILDE" or "`" or "OEM3" => (VirtualKey)0xC0,
            "-" or "MINUS" => (VirtualKey)0xBD,
            "=" or "PLUS" or "EQUALS" => (VirtualKey)0xBB,
            "[" or "OPENBRACKETS" => (VirtualKey)0xDB,
            "]" or "CLOSEBRACKETS" => (VirtualKey)0xDD,
            "\\" or "PIPE" => (VirtualKey)0xDC,
            ";" or "SEMICOLON" => (VirtualKey)0xBA,
            "'" or "QUOTES" => (VirtualKey)0xDE,
            "," or "COMMA" => (VirtualKey)0xBC,
            "." or "PERIOD" => (VirtualKey)0xBE,
            "/" or "SLASH" => (VirtualKey)0xBF,
            _ => VirtualKey.None,
        };

        if (key != VirtualKey.None)
        {
            return true;
        }

        return Enum.TryParse(upper, ignoreCase: true, out key) && key != VirtualKey.None;
    }

    private static bool TryFormatKeyToken(VirtualKey key, out string token)
    {
        var code = (int)key;
        if (code is >= 'A' and <= 'Z')
        {
            token = ((char)code).ToString();
            return true;
        }

        if (code is >= '0' and <= '9')
        {
            token = ((char)code).ToString();
            return true;
        }

        token = key switch
        {
            VirtualKey.F1 => "F1",
            VirtualKey.F2 => "F2",
            VirtualKey.F3 => "F3",
            VirtualKey.F4 => "F4",
            VirtualKey.F5 => "F5",
            VirtualKey.F6 => "F6",
            VirtualKey.F7 => "F7",
            VirtualKey.F8 => "F8",
            VirtualKey.F9 => "F9",
            VirtualKey.F10 => "F10",
            VirtualKey.F11 => "F11",
            VirtualKey.F12 => "F12",
            VirtualKey.Space => "Space",
            VirtualKey.Enter => "Enter",
            VirtualKey.Tab => "Tab",
            VirtualKey.Insert => "Insert",
            VirtualKey.Delete => "Delete",
            VirtualKey.Home => "Home",
            VirtualKey.End => "End",
            VirtualKey.PageUp => "PageUp",
            VirtualKey.PageDown => "PageDown",
            VirtualKey.Up => "Up",
            VirtualKey.Down => "Down",
            VirtualKey.Left => "Left",
            VirtualKey.Right => "Right",
            VirtualKey.Pause => "Pause",
            _ => code switch
            {
                0xC0 => "~",
                0xBD => "-",
                0xBB => "=",
                0xDB => "[",
                0xDD => "]",
                0xDC => "\\",
                0xBA => ";",
                0xDE => "'",
                0xBC => ",",
                0xBE => ".",
                0xBF => "/",
                _ => string.Empty,
            },
        };

        return !string.IsNullOrEmpty(token);
    }
}
