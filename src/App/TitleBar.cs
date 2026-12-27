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
