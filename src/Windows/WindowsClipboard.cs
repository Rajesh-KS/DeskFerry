using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskFerry.Core.Session;

namespace DeskFerry.Windows;

/// <summary>The text on the clipboard of this PC. Create it on the UI thread.</summary>
public sealed class WindowsClipboard : IClipboard, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private static readonly nint MessageOnly = -3;

    /// <summary>Password managers put one of these next to a password: do not store or pass on.</summary>
    private static readonly string[] Private = ["ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore"];

    private readonly HwndSource _window;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    public WindowsClipboard()
    {
        _window = new HwndSource(new HwndSourceParameters("DeskFerry clipboard") { ParentWindow = MessageOnly, WindowStyle = 0 });
        _window.AddHook(OnMessage);
        AddClipboardFormatListener(_window.Handle);
    }

    public event Action<string>? Copied;

    public void Set(string text) => _dispatcher.InvokeAsync(() => TryOften(() =>
    {
        Clipboard.SetDataObject(text, copy: true);
        return true;
    }));

    public void Dispose()
    {
        RemoveClipboardFormatListener(_window.Handle);
        _window.Dispose();
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WM_CLIPBOARDUPDATE && Copied is not null)
            _dispatcher.InvokeAsync(ReadAsync);
        return 0;
    }

    private async Task ReadAsync()
    {
        string? text = null;
        await TryOften(() =>
        {
            text = !Private.Any(Clipboard.ContainsData) && Clipboard.ContainsText() ? Clipboard.GetText() : null;
            return true;
        });
        if (!string.IsNullOrEmpty(text))
            Copied?.Invoke(text);
    }

    /// <summary>Only one program can use the clipboard at a time, so it is often busy for a moment.</summary>
    private static async Task TryOften(Func<bool> work)
    {
        for (var tries = 0; tries < 10; tries++)
        {
            try
            {
                work();
                return;
            }
            catch (COMException)
            {
                await Task.Delay(50);
            }
        }
    }

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(nint window);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(nint window);
}
