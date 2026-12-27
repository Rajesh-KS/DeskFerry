using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;
using DeskFerry.Windows;
using Xunit;

namespace DeskFerry.App.Tests;

/// <summary>The parts that talk to Windows, on the real screen with the real mouse and keyboard.</summary>
[Collection("Screen")]
public class WindowsDeviceTests
{
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private static Picture Take(WindowsScreen screen, MonitorInfo monitor)
    {
        var picture = new Picture(monitor.Width, monitor.Height);
        Assert.Equal(CaptureResult.New, screen.Capture(monitor, picture, drawCursor: false, always: true));
        return picture;
    }

    private static Window Show(Color colour, object? content = null)
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, Left = 100, Top = 120, Width = 300, Height = 200,
            Background = new SolidColorBrush(colour), Content = content,
        };
        window.Show();
        window.Activate();
        return window;
    }

    private static async Task Settle(int milliseconds = 300)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(milliseconds);
    }

    [Fact]
    public void The_screen_shows_what_is_on_it() => UiThread.Run(async () =>
    {
        using var screen = new WindowsScreen();
        var monitors = screen.Monitors();
        Assert.True(monitors.Length > 0 && monitors[0].IsPrimary);
        Assert.True(monitors[0] is { Width: >= 640, Height: >= 480, X: 0, Y: 0 });

        var window = Show(Color.FromRgb(20, 160, 90));
        await Settle(600);
        var corner = window.PointToScreen(new Point(150, 100));
        var picture = Take(screen, monitors[0]);
        var at = ((int)corner.Y * picture.Width + (int)corner.X) * 4;
        Assert.Equal((90, 160, 20), (picture.Pixels[at], picture.Pixels[at + 1], picture.Pixels[at + 2]));
        window.Close();
    });

    [Fact]
    public void The_graphics_card_notices_changes_and_gives_the_same_picture_as_gdi() => UiThread.Run(async () =>
    {
        using var screen = new WindowsScreen();
        var monitor = screen.Monitors()[0];
        var window = Show(Colors.Gray);
        await Settle(600);
        var picture = Take(screen, monitor);
        var middle = window.PointToScreen(new Point(150, 100));
        var at = ((int)middle.Y * picture.Width + (int)middle.X) * 4;

        Assert.True(await Sees(CaptureResult.Same), "a still screen looks like it changes all the time");
        window.Background = new SolidColorBrush(Color.FromRgb(200, 40, 10));
        await Settle(200);
        Assert.True(await Sees(CaptureResult.New), "the change was not noticed");
        Assert.True(screen.CameFromCard, "GDI had to do it");
        using var gdi = new WindowsScreen(useGraphicsCard: false);
        var same = Take(gdi, monitor);
        Assert.False(gdi.CameFromCard);
        Assert.Equal((10, 40, 200), (same.Pixels[at], same.Pixels[at + 1], same.Pixels[at + 2]));
        Assert.Equal((10, 40, 200), (picture.Pixels[at], picture.Pixels[at + 1], picture.Pixels[at + 2]));
        window.Close();

        async Task<bool> Sees(CaptureResult result)
        {
            for (var i = 0; i < 100; i++, await Task.Delay(20))
                if (screen.Capture(monitor, picture, drawCursor: false, always: false) == result)
                    return true;
            return false;
        }
    });

    [Fact]
    public void A_picture_survives_compression()
    {
        using var codec = new JpegCodec();
        var picture = new Picture(200, 150);
        for (var i = 0; i < picture.Pixels.Length; i += 4)
            (picture.Pixels[i], picture.Pixels[i + 1], picture.Pixels[i + 2]) = (200, 100, (byte)(i / 4 % 200));
        var rect = new ScreenRect(64, 64, 100, 50);
        var image = codec.Encode(picture, rect, 90);
        Assert.InRange(image.Length, 100, 100 * 50 * 4 / 2);

        var pixels = codec.Decode(image, 100, 50);
        Assert.Equal(100 * 50 * 4, pixels.Length);
        var middle = (25 * 100 + 50) * 4; // is (114, 89) in the big picture
        Assert.InRange(pixels[middle], 190, 210);
        Assert.InRange(pixels[middle + 1], 90, 110);
        Assert.InRange(pixels[middle + 2], 104, 124);
    }

    [Fact]
    public void A_broken_image_is_refused_and_does_not_stop_the_next_one()
    {
        using var codec = new JpegCodec();
        var image = codec.Encode(new Picture(64, 64), new ScreenRect(0, 0, 64, 64), 80);
        Assert.Throws<ProtocolException>(() => codec.Decode([], 64, 64));
        Assert.Throws<ProtocolException>(() => codec.Decode([1, 2, 3, 4], 64, 64));
        Assert.Throws<ProtocolException>(() => codec.Decode(image, 65, 64));
        Assert.Equal(64 * 64 * 4, codec.Decode(image, 64, 64).Length);
    }

    [Fact]
    public void The_mouse_position_is_exact_for_every_pixel()
    {
        foreach (var size in new[] { 800, 1366, 1920, 2560, 3286, 3840, 7680 })
            for (var pixel = 0; pixel < size; pixel++)
                Assert.Equal(pixel, (int)((long)WindowsInput.Normalize(pixel - 1000, -1000, size) * size / 65536));
    }

    [Fact]
    public void The_mouse_goes_where_it_is_sent()
    {
        using var screen = new WindowsScreen();
        var monitor = screen.Monitors()[0];
        var input = new WindowsInput();
        foreach (var (x, y) in new[] { (0, 0), (101, 203), (640, 479), (monitor.Width - 1, monitor.Height - 1) })
        {
            input.Do(new Core.Session.MouseMove(0, x, y), monitor);
            Thread.Sleep(50);
            Assert.True(Native.GetCursorPos(out var at));
            Assert.Equal((x, y), (at.X, at.Y));
        }
    }

    [Fact]
    public void Clicks_and_keys_reach_a_window() => UiThread.Run(async () =>
    {
        using var screen = new WindowsScreen();
        var monitor = screen.Monitors()[0];
        var input = new WindowsInput(reachesOwnWindows: true);
        var box = new TextBox { FontSize = 30 };
        var window = Show(Colors.White, box);
        var wheel = 0;
        window.PreviewMouseWheel += (_, e) => wheel += e.Delta;
        await Settle(600);

        var middle = box.PointToScreen(new Point(100, 60));
        input.Do(new Core.Session.MouseMove(0, (int)middle.X, (int)middle.Y), monitor);
        input.Do(new Core.Session.MouseButton(PointerButton.Left, true), null);
        input.Do(new Core.Session.MouseButton(PointerButton.Left, false), null);
        await Settle();
        Assert.True(box.IsKeyboardFocused, "the click did not arrive");

        foreach (var scan in new[] { 0x23, 0x17 }) // the places of H and I
        {
            input.Do(new Core.Session.Key(scan, 0, false, true), null);
            input.Do(new Core.Session.Key(scan, 0, false, false), null);
        }

        input.Do(new Core.Session.MouseWheel(-120, false), null);
        await Settle();
        Assert.Equal("hi", box.Text);
        Assert.Equal(-120, wheel);

        const int shift = 0x2A;
        input.Do(new Core.Session.Key(shift, 0x10, false, true), null);
        await Settle();
        Assert.True(GetAsyncKeyState(0x10) < 0, "shift is not down");
        input.ReleaseAll();
        await Settle();
        Assert.False(GetAsyncKeyState(0x10) < 0, "shift is still down");
        window.Close();
    });

    /// <summary>Or the controller could allow files and disconnecting for the person at this PC.</summary>
    [Fact]
    public void The_controller_cannot_use_the_windows_of_this_program() => UiThread.Run(async () =>
    {
        using var screen = new WindowsScreen();
        var monitor = screen.Monitors()[0];
        var input = new WindowsInput();
        var allow = new Button { Content = "Allow" };
        var clicks = 0;
        allow.Click += (_, _) => clicks++;
        var window = Show(Colors.White, allow);
        allow.Focus();
        await Settle(600);

        const int space = 0x39, leftButton = 1;
        var middle = allow.PointToScreen(new Point(100, 60));
        Click((int)middle.X, (int)middle.Y);
        input.Do(new Core.Session.Key(space, 0x20, false, true), null);
        input.Do(new Core.Session.Key(space, 0x20, false, false), null);
        await Settle();
        Assert.Equal(0, clicks);

        // Everywhere else it works.
        input.Do(new Core.Session.MouseMove(0, monitor.Width - 1, 0), monitor);
        input.Do(new Core.Session.MouseButton(PointerButton.Left, true), null);
        await Settle();
        var isDown = GetAsyncKeyState(leftButton) < 0;
        input.ReleaseAll();
        window.Close();
        Assert.True(isDown, "a click outside of the window was lost");

        void Click(int x, int y)
        {
            input.Do(new Core.Session.MouseMove(0, x, y), monitor);
            input.Do(new Core.Session.MouseButton(PointerButton.Left, true), null);
            input.Do(new Core.Session.MouseButton(PointerButton.Left, false), null);
        }
    });

    [Fact]
    public void While_controlling_the_keys_do_not_reach_this_pc() => UiThread.Run(async () =>
    {
        var box = new TextBox();
        var window = Show(Colors.White, box);
        box.Focus();
        await Settle(600);
        var keys = new List<Core.Session.Key>();
        using (new KeyboardHook(keys.Add))
        {
            Press(0x23);
            await Settle();
            Assert.Equal(new[] { new Core.Session.Key(0x23, 0x48, false, true), new Core.Session.Key(0x23, 0x48, false, false) }, keys.ToArray());
            Assert.Equal("", box.Text);
        }

        Press(0x23);
        await Settle();
        Assert.Equal(2, keys.Count);
        Assert.Equal("h", box.Text);
        window.Close();

        // As if from a real keyboard: without the mark of our own input.
        static void Press(short scan)
        {
            foreach (var up in new[] { 0, 2 })
                Native.SendInput(1, [new Native.INPUT { type = 1, u = { ki = new Native.KEYBDINPUT { wScan = scan, dwFlags = 8 | up } } }], Marshal.SizeOf<Native.INPUT>());
        }
    });

    [Fact]
    public void Copied_text_is_noticed_and_can_be_set() => UiThread.Run(async () =>
    {
        using var clipboard = new WindowsClipboard();
        var copied = new List<string>();
        clipboard.Copied += copied.Add;
        await Copy(() => Clipboard.SetText("नमस्ते from a program"));
        Assert.Equal("नमस्ते from a program", Assert.Single(copied));

        clipboard.Set("from the other PC");
        await Settle(500);
        Assert.Equal("from the other PC", Clipboard.GetText());

        // What a password manager copies stays here.
        foreach (var mark in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanUploadToCloudClipboard" })
        {
            copied.Clear();
            var secret = new DataObject();
            secret.SetText("password");
            secret.SetData(mark, new MemoryStream(new byte[4]));
            await Copy(() => Clipboard.SetDataObject(secret, copy: true));
            Assert.Equal("password", Clipboard.GetText());
            Assert.Empty(copied);
        }

        static async Task Copy(Action copy)
        {
            for (var tries = 0; ; tries++)
            {
                try
                {
                    copy();
                    break;
                }
                catch (COMException) when (tries < 20)
                {
                    await Task.Delay(50); // busy
                }
            }

            await Settle(500);
        }
    });
}
