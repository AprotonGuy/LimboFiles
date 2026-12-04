using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace LimboFiles.App.Services;

/// <summary>A key plus modifiers, stored in settings as text like "Q" or "Ctrl+Shift+Space".</summary>
public readonly record struct HotkeySpec(ModifierKeys Modifiers, Key Key)
{
    private static readonly KeyConverter Keys = new();

    /// <summary>Keys LIMBOFILES itself needs inside the window, so they can't be the quick-menu key.</summary>
    private static readonly HashSet<Key> Reserved =
    [
        Key.Enter, Key.Space, Key.Escape, Key.Delete, Key.Back, Key.Tab, Key.Left, Key.Right, Key.Up, Key.Down,
        Key.PageUp, Key.PageDown, Key.Home, Key.End, Key.F11, Key.LWin, Key.RWin, Key.Apps,
    ];

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)(Key - Key.D0)).ToString(),
            _ => Keys.ConvertToInvariantString(Key) ?? Key.ToString(),
        });
        return string.Join("+", parts);
    }

    public static HotkeySpec? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var modifiers = ModifierKeys.None;
        Key? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "win" or "windows": modifiers |= ModifierKeys.Windows; break;
                default:
                    try
                    {
                        key = raw.Length == 1 && char.IsAsciiDigit(raw[0])
                            ? Key.D0 + (raw[0] - '0')
                            : (Key?)Keys.ConvertFromInvariantString(raw);
                    }
                    catch
                    {
                        return null;
                    }
                    break;
            }
        }
        return key is { } k && k != Key.None ? new HotkeySpec(modifiers, k) : null;
    }

    public bool Matches(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        return key == Key && Keyboard.Modifiers == Modifiers;
    }

    /// <summary>Null when fine; otherwise why this can't be the in-app quick-menu key.</summary>
    public string? InAppProblem()
    {
        if (IsModifierKey(Key)) return "Choose a normal key (a letter, digit or F-key), optionally with Ctrl/Alt/Shift.";
        if (Reserved.Contains(Key)) return $"{Key} is already used by LIMBOFILES.";
        if (Modifiers == ModifierKeys.Control && Key is Key.F or Key.O or Key.P or Key.S or (>= Key.D1 and <= Key.D9) or (>= Key.NumPad1 and <= Key.NumPad9)) return $"{this} is already used by LIMBOFILES.";
        return null;
    }

    /// <summary>Null when fine; otherwise why this can't be a system-wide shortcut.</summary>
    public string? GlobalProblem()
    {
        if (IsModifierKey(Key)) return "Choose a key together with Ctrl, Alt or Win.";
        if ((Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0)
            return "A system-wide shortcut needs Ctrl, Alt or Win — otherwise it would block normal typing in every app.";
        return null;
    }

    public static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System or Key.None;
}

/// <summary>Registers one system-wide shortcut for a window (Windows RegisterHotKey). Works while LIMBOFILES runs.</summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x4C46; // "LF"
    private const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly Action _pressed;
    private bool _registered;

    public GlobalHotkey(Window window, Action pressed)
    {
        _pressed = pressed;
        _source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())!;
        _source.AddHook(Hook);
    }

    public HotkeySpec? Current { get; private set; }

    /// <summary>Replaces the registered shortcut. Returns null on success, or a message (e.g. already used by another app).</summary>
    public string? Register(HotkeySpec? spec)
    {
        Unregister();
        if (spec is not { } s) return null;
        if (s.GlobalProblem() is { } problem) return problem;

        uint modifiers = ModNoRepeat;
        if (s.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= ModAlt;
        if (s.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= ModControl;
        if (s.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= ModShift;
        if (s.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= ModWin;

        if (!RegisterHotKey(_source.Handle, HotkeyId, modifiers, (uint)KeyInterop.VirtualKeyFromKey(s.Key)))
            return $"{s} is already used by Windows or another app. Pick a different combination.";
        _registered = true;
        Current = s;
        return null;
    }

    private void Unregister()
    {
        if (_registered) UnregisterHotKey(_source.Handle, HotkeyId);
        _registered = false;
        Current = null;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            _pressed();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(Hook);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
