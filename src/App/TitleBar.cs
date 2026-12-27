using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DeskFerry.App;

internal static class TitleBar
{
    public static void Darken(Window window)
    {
        const int useDarkMode = 20;
        const int captionColour = 35; // Windows 11; ignored by older versions
        var handle = new WindowInteropHelper(window).Handle;
        var on = 1;
        var colour = 0x0020110B; // 00BBGGRR
        _ = DwmSetWindowAttribute(handle, useDarkMode, ref on, sizeof(int));
        _ = DwmSetWindowAttribute(handle, captionColour, ref colour, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

/// <summary>For the signs that show who is connected.</summary>
internal static class NeverInFront
{
    private const int ExtendedStyle = -20;
    private const nint NoActivate = 0x08000000;

    /// <summary>
    /// The window can be clicked but never gets the keyboard. Otherwise all keys of the controller would
    /// be lost, because they never reach the windows of DeskFerry itself.
    /// </summary>
    public static void Make(Window window) => window.SourceInitialized += (_, _) =>
    {
        var handle = new WindowInteropHelper(window).Handle;
        SetWindowLongPtr(handle, ExtendedStyle, GetWindowLongPtr(handle, ExtendedStyle) | NoActivate);
    };

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
