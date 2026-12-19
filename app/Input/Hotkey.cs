using System.Runtime.InteropServices;
using System.Windows.Input;

namespace SoundMixer.Input;

public readonly record struct Hotkey(ModifierKeys Modifiers, Key Key)
{
    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Key.ToString());
        return string.Join("+", parts);
    }

    public string Display
    {
        get
        {
            var parts = ToString().Split('+').ToList();
            parts[^1] = KeyName(Key);
            return string.Join(" + ", parts);
        }
    }

    private static string KeyName(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (int)(k - Key.NumPad0),
        Key.Multiply => "Num *",
        Key.Add => "Num +",
        Key.Subtract => "Num -",
        Key.Divide => "Num /",
        Key.Decimal => "Num .",
        Key.OemTilde => "`",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemOpenBrackets => "[",
        Key.Oem6 => "]",
        Key.Oem5 => "\\",
        Key.Oem1 => ";",
        Key.OemQuotes => "'",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.Return => "Enter",
        Key.Back => "Backspace",
        Key.Capital => "CapsLock",
        Key.Next => "PageDown",
        Key.Prior => "PageUp",
        Key.Snapshot => "PrintScreen",
        Key.Scroll => "ScrollLock",
        _ => k.ToString(),
    };

    public static Hotkey? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var mods = ModifierKeys.None;
        Key key = Key.None;
        foreach (var raw in s.Split('+'))
        {
            var part = raw.Trim();
            switch (part)
            {
                case "Ctrl": mods |= ModifierKeys.Control; break;
                case "Alt": mods |= ModifierKeys.Alt; break;
                case "Shift": mods |= ModifierKeys.Shift; break;
                case "Win": mods |= ModifierKeys.Windows; break;
                default:
                    if (!Enum.TryParse(part, out key)) return null;
                    break;
            }
        }
        return key == Key.None ? null : new Hotkey(mods, key);
    }
}

public sealed class KeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);

    private readonly HookProc _proc;
    private readonly IntPtr _hook;
    private readonly HashSet<int> _down = new();

    public event Func<Hotkey, bool>? Pressed;

    public KeyboardHook()
    {
        _proc = Callback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
    }

    private static bool IsModifier(int vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            int vk = Marshal.ReadInt32(lParam);
            if (Marshal.ReadIntPtr(lParam, 16) == PushToTalk.Marker) return CallNextHookEx(_hook, nCode, wParam, lParam);
            if (msg is WM_KEYUP or WM_SYSKEYUP)
            {
                _down.Remove(vk);
            }
            else if (msg is WM_KEYDOWN or WM_SYSKEYDOWN && !IsModifier(vk) && _down.Add(vk))
            {
                var mods = ModifierKeys.None;
                if (Down(0x11)) mods |= ModifierKeys.Control;
                if (Down(0x12)) mods |= ModifierKeys.Alt;
                if (Down(0x10)) mods |= ModifierKeys.Shift;
                if (Down(0x5B) || Down(0x5C)) mods |= ModifierKeys.Windows;
                var key = KeyInterop.KeyFromVirtualKey(vk);
                if (Pressed?.Invoke(new Hotkey(mods, key)) == true) return 1;
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
    }
}
