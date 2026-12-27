using System.Runtime.InteropServices;
using System.Text;

namespace DeskFerry.Windows;

/// <summary>
/// Windows shows the lock screen and security prompts on another desktop. A program of the system can
/// follow there. Each thread has its own desktop, so this belongs to one thread.
/// </summary>
internal sealed class InputDesktop : IDisposable
{
    private const int EverythingAllowed = 0x10000000;
    private nint _desktop;
    private string _name = "";

    /// <summary>This thread is on the desktop that is shown now.</summary>
    public bool IsThere { get; private set; }

    /// <summary>Attaches this thread to the desktop that is shown now. True if that is another one than before.</summary>
    public bool Follow()
    {
        var desktop = OpenInputDesktop(0, false, EverythingAllowed);
        IsThere = false;
        if (desktop == 0)
            return false;
        var name = NameOf(desktop);
        IsThere = name == _name;
        if (IsThere || !SetThreadDesktop(desktop))
        {
            CloseDesktop(desktop);
            return false;
        }

        var old = _desktop;
        (_desktop, _name, IsThere) = (desktop, name, true);
        if (old != 0)
            CloseDesktop(old);
        return true;
    }

    public void Dispose()
    {
        if (_desktop != 0)
            CloseDesktop(_desktop);
        _desktop = 0;
    }

    private static string NameOf(nint desktop)
    {
        var name = new StringBuilder(256);
        return GetUserObjectInformation(desktop, 2, name, name.Capacity * 2, out _) ? name.ToString() : "";
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint OpenInputDesktop(int flags, bool inherit, int access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder text, int bytes, out int needed);
}

public static class DesktopOfThisThread
{
    /// <summary>Attaches this thread to the desktop with this name. Call it before the thread makes a window. False if that is not allowed.</summary>
    public static bool Enter(string name)
    {
        var desktop = OpenDesktop(name, 0, false, 0x10000000);
        return desktop != 0 && SetThreadDesktop(desktop); // stays open as long as the thread
    }

    [DllImport("user32.dll", EntryPoint = "OpenDesktopW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenDesktop(string name, int flags, bool inherit, int access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(nint desktop);
}
