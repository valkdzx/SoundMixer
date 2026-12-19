using System.Runtime.InteropServices;
using System.Windows.Input;

namespace SoundMixer.Input;

public static class PushToTalk
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_SCANCODE = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    public static readonly IntPtr Marker = new(0x534D5054);

    private static int _heldVk;

    public static bool IsHeld => _heldVk != 0;

    public static void Press(Hotkey key)
    {
        int vk = KeyInterop.VirtualKeyFromKey(key.Key);
        if (vk == 0 || _heldVk == vk) return;
        Release();
        _heldVk = vk;
        Send(vk, false);
    }

    public static void Release()
    {
        int vk = _heldVk;
        if (vk == 0) return;
        _heldVk = 0;
        Send(vk, true);
    }

    private static bool IsExtended(int vk) =>
        vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E
            or 0xA3 or 0xA5 or 0x6F or 0x90 or 0x5B or 0x5C or 0x5D;

    private static void Send(int vk, bool up)
    {
        uint scan = MapVirtualKey((uint)vk, 0);
        uint flags = KEYEVENTF_SCANCODE | (up ? KEYEVENTF_KEYUP : 0) | (IsExtended(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)scan, dwFlags = flags, dwExtraInfo = Marker },
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }
}
