using System.Runtime.InteropServices;
using DeskFerry.Core.Session;
using static DeskFerry.Windows.Native;

namespace DeskFerry.Windows;

/// <summary>
/// While it exists, every key goes to <paramref name="onKey"/> instead of this PC, also Alt+Tab and
/// the Windows key. Only Ctrl+Alt+Del always stays here. Create it on a thread with a message loop.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    /// <summary>Windows adds this key in front of AltGr. The other PC does the same by itself.</summary>
    private const int ExtraControlOfAltGr = 0x21D;

    private readonly Action<Key> _onKey;
    private readonly HookProc _proc; // the field keeps it alive as long as Windows can call it
    private nint _hook;

    public KeyboardHook(Action<Key> onKey)
    {
        _onKey = onKey;
        _proc = OnKey;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
    }

    public void Dispose()
    {
        if (_hook != 0)
            UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    private nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code < 0)
            return CallNextHookEx(_hook, code, wParam, lParam);
        var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
        if (key.dwExtraInfo == WindowsInput.OwnInput)
            return CallNextHookEx(_hook, code, wParam, lParam);
        if (key.scanCode != ExtraControlOfAltGr)
            _onKey(new Key(key.scanCode & 0xFF, key.vkCode & 0xFF, (key.flags & LLKHF_EXTENDED) != 0, (key.flags & LLKHF_UP) == 0));
        return 1; // handled: this PC does not see the key
    }
}
