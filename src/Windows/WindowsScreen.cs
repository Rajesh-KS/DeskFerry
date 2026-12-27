using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;
using static DeskFerry.Windows.Native;

namespace DeskFerry.Windows;

/// <summary>
/// Copies the screen. The graphics card tells whether something changed and gives the picture.
/// Where that does not work, GDI does it, which works on every PC.
/// </summary>
/// <remarks>Create and use it on one thread. That thread then sees real pixels on every monitor.</remarks>
public sealed class WindowsScreen : IScreenSource
{
    // IDC_ numbers of the standard cursors.
    private static readonly (int Name, CursorShape Shape)[] Standard =
    [
        (32512, CursorShape.Arrow), (32513, CursorShape.Text), (32514, CursorShape.Wait), (32515, CursorShape.Cross),
        (32642, CursorShape.SizeNwse), (32643, CursorShape.SizeNesw), (32644, CursorShape.SizeWe), (32645, CursorShape.SizeNs),
        (32646, CursorShape.SizeAll), (32648, CursorShape.No), (32649, CursorShape.Hand), (32650, CursorShape.AppStarting),
    ];

    private readonly Dictionary<nint, CursorShape> _shapes = [];
    private readonly nint _dc;
    private nint _bitmap;
    private nint _bits;
    private nint _original;
    private (int Width, int Height) _size;
    private readonly bool _useGraphicsCard;
    private readonly InputDesktop? _desktop;
    private DuplicatedMonitor? _card;
    private MonitorInfo? _cardMonitor;
    private long _cardFailedAt;
    private int _cardFailures; // in a row

    /// <param name="useGraphicsCard">Off only for tests.</param>
    /// <param name="followsDesktop">Also shows the lock screen and security prompts. Only a program of the system may do that.</param>
    public WindowsScreen(bool useGraphicsCard = true, bool followsDesktop = false)
    {
        _desktop = followsDesktop ? new InputDesktop() : null;
        _desktop?.Follow();
        _useGraphicsCard = useGraphicsCard;
        SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        _dc = CreateCompatibleDC(0);
        foreach (var (name, shape) in Standard)
            _shapes[LoadCursor(0, name)] = shape;
    }

    public MonitorInfo[] Monitors()
    {
        var found = new List<MonitorInfo>();
        EnumDisplayMonitors(0, 0, (nint monitor, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var r = info.rcMonitor;
                found.Add(new MonitorInfo(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (info.dwFlags & 1) != 0));
            }

            return true;
        }, 0);
        return [.. found.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.X).ThenBy(m => m.Y)];
    }

    /// <summary>True if the last picture came from the graphics card.</summary>
    internal bool CameFromCard { get; private set; }

    public CaptureResult Capture(MonitorInfo monitor, Picture into, bool drawCursor, bool always)
    {
        if (_desktop?.Follow() == true)
            CloseCard(); // it belongs to the other desktop
        if (_desktop is { IsThere: false })
            return CaptureResult.Hidden;

        // On the lock screen and for security prompts Windows switches to a desktop that we may not open.
        var desktop = OpenInputDesktop(0, false, access: 1);
        if (desktop == 0)
            return CaptureResult.Hidden;
        CloseDesktop(desktop);

        CameFromCard = false;
        if (CardFor(monitor) is { } card)
        {
            try
            {
                var news = card.Look(into);
                if (news == CardNews.Picture && !drawCursor)
                {
                    CameFromCard = true;
                    return CaptureResult.New;
                }

                // The card says nothing about what was there before, and it does not draw the cursor. GDI does the rest.
                if (news == CardNews.Nothing && !always || news == CardNews.MouseOnly && !drawCursor && !always)
                    return CaptureResult.Same;
            }
            catch (Exception e) when (IsCardProblem(e))
            {
                CloseCard(); // for example another resolution
            }
        }

        return CaptureWithGdi(monitor, into, drawCursor) ? CaptureResult.New : CaptureResult.Hidden;
    }

    private bool CaptureWithGdi(MonitorInfo monitor, Picture into, bool drawCursor)
    {
        if (!Prepare(monitor.Width, monitor.Height))
            return false;
        var screen = GetDC(0);
        if (screen == 0)
            return false;
        var copied = BitBlt(_dc, 0, 0, monitor.Width, monitor.Height, screen, monitor.X, monitor.Y, SRCCOPY);
        ReleaseDC(0, screen);
        if (!copied)
            return false;

        if (drawCursor)
            DrawCursor(monitor);
        GdiFlush();
        Marshal.Copy(_bits, into.Pixels, 0, into.Pixels.Length);
        return true;
    }

    public CursorShape Cursor()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info))
            return CursorShape.Arrow;
        if (info.flags == 0)
            return CursorShape.Hidden;
        return _shapes.GetValueOrDefault(info.hCursor, CursorShape.Arrow);
    }

    public void Dispose()
    {
        CloseCard();
        FreeBitmap();
        _desktop?.Dispose();
        DeleteDC(_dc);
    }

    private DuplicatedMonitor? CardFor(MonitorInfo monitor)
    {
        if (_card is not null && _cardMonitor == monitor)
            return _card;
        if (!_useGraphicsCard || _cardFailures >= 5 || _cardFailedAt != 0 && Stopwatch.GetElapsedTime(_cardFailedAt) < TimeSpan.FromSeconds(10))
            return null;
        CloseCard();
        try
        {
            (_card, _cardMonitor, _cardFailedAt, _cardFailures) = (new DuplicatedMonitor(monitor), monitor, 0, 0);
        }
        catch (Exception e) when (IsCardProblem(e))
        {
            _cardFailedAt = Stopwatch.GetTimestamp(); // try again later, GDI does it until then
            _cardFailures++;
        }

        return _card;
    }

    private static bool IsCardProblem(Exception e) =>
        e is COMException or UnauthorizedAccessException or ArgumentException or InvalidCastException or NotImplementedException;

    private void CloseCard()
    {
        _card?.Dispose();
        _card = null;
    }

    private bool Prepare(int width, int height)
    {
        if (_size == (width, height) && _bitmap != 0)
            return true;
        FreeBitmap();
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // rows from top to bottom
            biPlanes = 1,
            biBitCount = 32,
        };
        _bitmap = CreateDIBSection(0, ref header, 0, out _bits, 0, 0);
        if (_bitmap == 0)
            return false;
        _original = SelectObject(_dc, _bitmap);
        _size = (width, height);
        return true;
    }

    private void FreeBitmap()
    {
        if (_bitmap == 0)
            return;
        SelectObject(_dc, _original);
        DeleteObject(_bitmap);
        _bitmap = 0;
    }

    private void DrawCursor(MonitorInfo monitor)
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || info.flags != CURSOR_SHOWING || !GetIconInfo(info.hCursor, out var icon))
            return;
        DrawIconEx(_dc, info.ptScreenPos.X - icon.xHotspot - monitor.X, info.ptScreenPos.Y - icon.yHotspot - monitor.Y,
            info.hCursor, 0, 0, 0, 0, DI_NORMAL);
        DeleteObject(icon.hbmMask);
        if (icon.hbmColor != 0)
            DeleteObject(icon.hbmColor);
    }
}
