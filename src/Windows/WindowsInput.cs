using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DeskFerry.Core.Session;
using static DeskFerry.Windows.Native;

namespace DeskFerry.Windows;

/// <summary>Moves the mouse and presses keys on this PC for the person who controls it.</summary>
/// <remarks>Windows does not let a normal program do this in windows of administrators.</remarks>
/// <param name="reachesOwnWindows">
/// Only for tests. Otherwise clicks and keys never reach the windows of DeskFerry itself: a question
/// like "Allow this file?" is for the person at this PC, not for the one who controls it.
/// </param>
/// <param name="followsDesktop">
/// Also on the lock screen and in security prompts. Only a program of the system may do that. Then all
/// input goes through one thread, because a thread has to change to the other desktop.
/// </param>
public sealed class WindowsInput(bool reachesOwnWindows = false, bool followsDesktop = false) : IInput
{
    /// <summary>Marks our own input, so that <see cref="KeyboardHook"/> never sends it on in a circle.</summary>
    internal const nint OwnInput = 0x44464552;

    private const int Move = 0x0001, Absolute = 0x8000, WholeDesktop = 0x4000, Wheel = 0x0800, WheelSideways = 0x1000;
    private const int KeyExtended = 1, KeyUp = 2, KeyScanCode = 8;

    private readonly BlockingCollection<Action>? _onDesktop = followsDesktop ? StartThread() : null;
    private readonly Lock _lock = new();
    private readonly HashSet<PointerButton> _buttons = [];
    private readonly HashSet<(int Scan, int Virtual, bool Extended)> _keys = [];

    public void Do(SessionMessage input, MonitorInfo? monitor)
    {
        if (_onDesktop is null)
            DoHere(input, monitor);
        else
            _onDesktop.Add(() => DoHere(input, monitor));
    }

    public void ReleaseAll()
    {
        if (_onDesktop is null)
            ReleaseHere();
        else
            _onDesktop.Add(ReleaseHere);
    }

    /// <summary>The service does it, because Windows allows it only to a service.</summary>
    public void CtrlAltDel()
    {
        if (EventWaitHandle.TryOpenExisting(LockedAccess.CtrlAltDelEvent, out var service))
            using (service)
                service.Set();
    }

    private static BlockingCollection<Action> StartThread()
    {
        var work = new BlockingCollection<Action>();
        new Thread(() =>
        {
            using var desktop = new InputDesktop();
            foreach (var action in work.GetConsumingEnumerable())
            {
                desktop.Follow();
                action();
            }
        }) { IsBackground = true, Name = "Input" }.Start();
        return work;
    }

    private void DoHere(SessionMessage input, MonitorInfo? monitor)
    {
        lock (_lock)
        {
            switch (input)
            {
                case MouseMove move when monitor is not null:
                    MoveTo(monitor.X + Math.Min(move.X, monitor.Width - 1), monitor.Y + Math.Min(move.Y, monitor.Height - 1));
                    break;
                case MouseButton button:
                    Press(button.Button, button.IsDown);
                    break;
                case MouseWheel wheel when !IsOwnWindowUnderMouse():
                    Mouse(wheel.IsHorizontal ? WheelSideways : Wheel, data: wheel.Delta);
                    break;
                case Key { ScanCode: <= 0xFF, VirtualKey: <= 0xFF } key:
                    Press((key.ScanCode, key.VirtualKey, key.IsExtended), key.IsDown);
                    break;
            }
        }
    }

    private void ReleaseHere()
    {
        lock (_lock)
        {
            foreach (var key in _keys.ToArray())
                Press(key, isDown: false);
            foreach (var button in _buttons.ToArray())
                Press(button, isDown: false);
        }
    }

    /// <summary>
    /// Windows wants 0 to 65535 for the whole desktop and calculates pixel = value * size / 65536.
    /// Rounding up here gives exactly the pixel that was meant.
    /// </summary>
    internal static int Normalize(int pixel, int origin, int size) => (int)(((long)(pixel - origin) * 65536 + size - 1) / size);

    private static void MoveTo(int x, int y)
    {
        var before = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        var (left, top) = (GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN));
        var (width, height) = (GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
        if (width > 0 && height > 0)
            Mouse(Move | Absolute | WholeDesktop, Normalize(x, left, width), Normalize(y, top, height));
        SetThreadDpiAwarenessContext(before);
    }

    private void Press(PointerButton button, bool isDown)
    {
        if (isDown && IsOwnWindowUnderMouse())
            return;
        if (isDown ? !_buttons.Add(button) : !_buttons.Remove(button))
            return;

        // SendInput means the physical button. For people who swapped them, left is the right one.
        var isSwapped = GetSystemMetrics(SM_SWAPBUTTON) != 0;
        var (flags, data) = button switch
        {
            PointerButton.Left when !isSwapped => (0x0002, 0),
            PointerButton.Right when isSwapped => (0x0002, 0),
            PointerButton.Left or PointerButton.Right => (0x0008, 0),
            PointerButton.Middle => (0x0020, 0),
            PointerButton.Back => (0x0080, 1),
            _ => (0x0080, 2),
        };
        Mouse(isDown ? flags : flags * 2, data: data); // each "up" flag is the double of its "down" flag
    }

    private void Press((int Scan, int Virtual, bool Extended) key, bool isDown)
    {
        if (isDown && IsOwn(GetForegroundWindow()))
            return;
        if (isDown)
            _keys.Add(key); // a held key repeats, that is fine
        else if (!_keys.Remove(key))
            return;

        var flags = (key.Scan != 0 ? KeyScanCode : 0) | (key.Extended ? KeyExtended : 0) | (isDown ? 0 : KeyUp);
        Send(new INPUT
        {
            type = 1,
            u = { ki = new KEYBDINPUT { wVk = (short)(key.Scan != 0 ? 0 : key.Virtual), wScan = (short)key.Scan, dwFlags = flags, dwExtraInfo = OwnInput } },
        });
    }

    private bool IsOwnWindowUnderMouse()
    {
        var before = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        var isOwn = GetCursorPos(out var at) && IsOwn(WindowFromPoint(at));
        SetThreadDpiAwarenessContext(before);
        return isOwn;
    }

    private bool IsOwn(nint window)
    {
        if (reachesOwnWindows || window == 0)
            return false;
        GetWindowThreadProcessId(window, out var process);
        return process == Environment.ProcessId;
    }

    private static void Mouse(int flags, int x = 0, int y = 0, int data = 0) => Send(new INPUT
    {
        type = 0,
        u = { mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags, dwExtraInfo = OwnInput } },
    });

    private static void Send(INPUT input) => SendInput(1, [input], Marshal.SizeOf<INPUT>());
}
