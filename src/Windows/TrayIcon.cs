using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DeskFerry.Windows;

/// <summary>The small icon next to the clock. Create it on the UI thread.</summary>
public sealed class TrayIcon : IDisposable
{
    private const int Message = 0x8001; // of our own
    private const int LeftUp = 0x0202, RightUp = 0x0205;
    private const int Add = 0, Change = 1, Delete = 2;
    private const int HasMessage = 1, HasIcon = 2, HasTip = 4;

    private readonly HwndSource _window;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly nint _icon;
    private string _text;

    /// <param name="text">Shown when the mouse rests on the icon.</param>
    public TrayIcon(string text)
    {
        _text = text;
        _window = new HwndSource(new HwndSourceParameters("DeskFerry tray") { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 });
        _window.AddHook(OnMessage);
        if (Environment.ProcessPath is not { } program || ExtractIconEx(program, 0, 0, out _icon, 1) == 0 || _icon == 0)
            _icon = LoadIcon(0, 32512); // the standard icon of programs
        Tell(Add);
    }

    public event Action? Clicked;
    public event Action? MenuWanted;

    public string Text
    {
        set
        {
            _text = value;
            Tell(Change);
        }
    }

    /// <summary>A menu closes by itself only if its program is in front.</summary>
    public void ComeToFront() => SetForegroundWindow(_window.Handle);

    public void Dispose()
    {
        Tell(Delete);
        _window.Dispose();
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == _taskbarCreated)
            Tell(Add); // Explorer was restarted and forgot all icons
        else if (message == Message && (int)lParam == LeftUp)
            Clicked?.Invoke();
        else if (message == Message && (int)lParam == RightUp)
            MenuWanted?.Invoke();
        return 0;
    }

    private void Tell(int what)
    {
        var data = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _window.Handle, uID = 1, uFlags = HasMessage | HasIcon | HasTip,
            uCallbackMessage = Message, hIcon = _icon, szTip = _text.Length > 127 ? _text[..127] : _text, szInfo = "", szInfoTitle = "",
        };
        Shell_NotifyIcon(what, ref data);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public nint hWnd;
        public int uID, uFlags, uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)] private static extern int ExtractIconEx(string file, int index, nint large, out nint small, int count);
    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern nint LoadIcon(nint instance, nint name);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
}
