using System.Collections.Concurrent;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;
using Xunit;

namespace DeskFerry.Core.Tests;

/// <summary>Host and controller side connected directly, with a pretended screen, mouse and keyboard.</summary>
public class SidesTests
{
    private sealed class Pair : IAsyncDisposable
    {
        public FakeScreen Screen { get; } = new();
        public FakeCodec Codec { get; } = new();
        public FakeVideo HostVideo { get; } = new();
        public FakeVideo ControllerVideo { get; } = new();
        public FakeInput Input { get; } = new();
        public HostSide Host { get; }
        public ControllerSide Controller { get; }
        public ConcurrentQueue<FrameUpdate> Frames { get; } = [];

        /// <summary>While this is false, the controller is too slow to say that a frame was shown.</summary>
        public bool Confirms { get; set; } = true;
        private int _framesSent;
        public int FramesSent => _framesSent;

        public Pair(SessionMode mode = SessionMode.RemoteControl, Permissions allowed = Permissions.All)
        {
            Controller = new ControllerSide(new FakeCodec(), ControllerVideo, async m =>
            {
                if (m is not FrameShown || Confirms)
                    await Host!.HandleAsync(SessionMessage.Decode(m.Encode())!);
                return true;
            })
            { ShowFrame = f => { Frames.Enqueue(f); return Task.CompletedTask; } };
            Host = new HostSide(mode, allowed, () => Screen, Codec, HostVideo, Input, async m =>
            {
                if (m is FramePart { IsLast: true })
                    Interlocked.Increment(ref _framesSent);
                await Controller.HandleAsync(SessionMessage.Decode(m.Encode())!);
                return true;
            });
        }

        public async Task<Pair> Start()
        {
            await Host.StartAsync();
            await Until(() => Controller.Monitors.Length > 0 || !Controller.Allowed.HasFlag(Permissions.Screen));
            return this;
        }

        public async Task<FrameUpdate> NextFrame(Func<FrameUpdate, bool>? where = null)
        {
            for (var end = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < end; await Task.Delay(10))
                while (Frames.TryDequeue(out var frame))
                    if (where?.Invoke(frame) != false)
                        return frame;
            throw new TimeoutException("No frame came.");
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var end = DateTime.UtcNow.AddSeconds(10); !condition(); await Task.Delay(10))
            if (DateTime.UtcNow > end)
                throw new TimeoutException();
    }

    [Fact]
    public async Task The_controller_sees_the_first_monitor_and_can_switch()
    {
        await using var pair = await new Pair().Start();
        await Until(() => pair.Controller.Monitors.Length == 2);
        Assert.Equal(Permissions.All, pair.Controller.Allowed);

        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        var first = await pair.NextFrame();
        Assert.Equal((0, 200, 100), (first.Monitor, first.Width, first.Height));
        Assert.Equal(new ScreenRect(0, 0, 200, 100), Assert.Single(first.Parts).Rect);
        Assert.Equal(10, first.Parts[0].Pixels[0]);

        await pair.Controller.ViewAsync(1, ViewQuality.Auto);
        var second = await pair.NextFrame(f => f.Monitor == 1);
        Assert.Equal((130, 70), (second.Width, second.Height));
        Assert.Equal((byte)(10 + 200), second.Parts[0].Pixels[0]);
    }

    [Fact]
    public async Task Nothing_is_captured_before_the_controller_asks()
    {
        await using var pair = await new Pair().Start();
        await Task.Delay(300);
        Assert.Equal(0, pair.Screen.Captures);
    }

    [Fact]
    public async Task A_still_screen_costs_nothing_and_a_change_is_sent()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        await pair.NextFrame();
        await Until(() => pair.FramesSent == 2); // once more, sharper
        await Task.Delay(600);
        Assert.Equal(2, pair.FramesSent);
        pair.Screen.Colour = 99;
        Assert.Equal(99, (await pair.NextFrame(f => f.Parts[0].Pixels[0] != 10)).Parts[0].Pixels[0]);
    }

    [Fact]
    public async Task A_slow_controller_gets_fewer_frames_but_the_newest_picture()
    {
        await using var pair = await new Pair { Confirms = false }.Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        for (byte colour = 20; colour < 40; colour++)
        {
            pair.Screen.Colour = colour;
            await Task.Delay(50);
        }

        Assert.Equal(2, pair.FramesSent); // no more than two on the way
        pair.Confirms = true;
        await pair.Host.HandleAsync(new FrameShown(2));
        Assert.Equal(39, (await pair.NextFrame(f => f.Parts[0].Pixels[0] >= 39)).Parts[0].Pixels[0]);
    }

    [Theory]
    [InlineData(SessionMode.ChatOnly, Permissions.All)]
    [InlineData(SessionMode.FilesOnly, Permissions.All)]
    [InlineData(SessionMode.RemoteControl, Permissions.All & ~Permissions.Screen)]
    public async Task Without_permission_the_screen_is_never_touched(SessionMode mode, Permissions allowed)
    {
        await using var pair = await new Pair(mode, allowed).Start();
        Assert.Equal(Permissions.None, pair.Controller.Allowed & Permissions.Screen);
        await pair.Host.HandleAsync(new View(0, ViewQuality.Auto, true)); // a changed app could ask anyway
        await Task.Delay(300);
        Assert.Equal(0, pair.Screen.Captures);
    }

    [Theory]
    [InlineData(SessionMode.ViewOnly, Permissions.All)]
    [InlineData(SessionMode.RemoteControl, Permissions.All & ~Permissions.Control)]
    public async Task Without_permission_no_click_or_key_gets_through(SessionMode mode, Permissions allowed)
    {
        await using var pair = await new Pair(mode, allowed).Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        await pair.NextFrame();
        foreach (var input in new SessionMessage[] { new MouseMove(0, 1, 1), new MouseButton(PointerButton.Left, true), new MouseWheel(120, false), new Key(30, 65, false, true) })
            await pair.Host.HandleAsync(input);
        Assert.Empty(pair.Input.Done);
        Assert.True(pair.Screen.CursorWasDrawn); // the controller cannot see where the mouse is otherwise
    }

    [Fact]
    public async Task With_permission_input_arrives_in_order()
    {
        await using var pair = await new Pair().Start();
        await pair.Host.HandleAsync(new MouseMove(0, 5, 6));
        await pair.Host.HandleAsync(new MouseButton(PointerButton.Left, true));
        await pair.Host.HandleAsync(new MouseButton(PointerButton.Left, false));
        Assert.Equal(new SessionMessage[] { new MouseMove(0, 5, 6), new MouseButton(PointerButton.Left, true), new MouseButton(PointerButton.Left, false) }, pair.Input.Done.ToArray());
    }

    [Fact]
    public async Task Keys_never_stay_pressed_after_the_session()
    {
        var pair = await new Pair().Start();
        await pair.Host.HandleAsync(new Key(30, 65, false, true));
        await pair.Host.HandleAsync(new ReleaseAll());
        Assert.Equal(1, pair.Input.Released);
        await pair.DisposeAsync();
        Assert.Equal(2, pair.Input.Released);
        await pair.Host.HandleAsync(new Key(30, 65, false, true));
        Assert.Single(pair.Input.Done);
    }

    [Fact]
    public async Task The_host_can_take_a_permission_back()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        await pair.NextFrame();
        await pair.Host.AllowAsync(Permissions.Screen | Permissions.Chat);
        Assert.Equal(Permissions.Screen | Permissions.Chat, pair.Controller.Allowed);
        Assert.Equal(1, pair.Input.Released);
        await pair.Host.HandleAsync(new MouseButton(PointerButton.Left, true));
        Assert.Empty(pair.Input.Done);

        await pair.Host.AllowAsync(Permissions.Chat);
        await Task.Delay(200);
        var captures = pair.Screen.Captures;
        await Task.Delay(300);
        Assert.Equal(captures, pair.Screen.Captures);
    }

    [Fact]
    public async Task A_locked_screen_is_reported_and_the_picture_returns()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        await pair.NextFrame();
        pair.Screen.IsVisible = false;
        await Until(() => !pair.Controller.IsScreenVisible);
        pair.Screen.IsVisible = true;
        await Until(() => pair.Controller.IsScreenVisible);
        await pair.NextFrame();
    }

    [Fact]
    public async Task A_monitor_can_disappear_or_change_size()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.ViewAsync(1, ViewQuality.Auto);
        await pair.NextFrame(f => f.Monitor == 1);
        pair.Screen.List = [new(0, 0, 320, 240, true)];
        var frame = await pair.NextFrame(f => f.Width == 320);
        Assert.Equal(0, frame.Monitor);
        Assert.Single(pair.Controller.Monitors);
    }

    [Fact]
    public async Task Quality_changes_the_compression()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Fast);
        await pair.NextFrame();
        await pair.Controller.ViewAsync(0, ViewQuality.Sharp);
        await pair.NextFrame();
        var used = pair.Codec.Qualities.Distinct().ToArray();
        Assert.Equal(2, used.Length);
        Assert.True(used[0] < used[1]);
    }

    [Fact]
    public async Task The_cursor_shape_follows()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        await pair.NextFrame();
        Assert.False(pair.Screen.CursorWasDrawn); // the controller moves its own cursor
        pair.Screen.Shape = CursorShape.Text;
        await Until(() => pair.Controller.Cursor == CursorShape.Text);
    }

    [Fact]
    public async Task Ping_is_measured()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.TickAsync();
        Assert.NotNull(pair.Controller.Ping);
        Assert.InRange(pair.Controller.Ping!.Value.TotalMilliseconds, 0, 1000);
    }

    [Fact]
    public async Task A_broken_or_endless_frame_ends_the_session()
    {
        var side = new ControllerSide(new FakeCodec(), new FakeVideo(), _ => ValueTask.FromResult(true));
        await Assert.ThrowsAsync<ProtocolException>(() => side.HandleAsync(new FramePart(1, true, [1, 2, 3])));

        side = new ControllerSide(new FakeCodec(), new FakeVideo(), _ => ValueTask.FromResult(true));
        await side.HandleAsync(new FramePart(1, false, [1]));
        await Assert.ThrowsAsync<ProtocolException>(() => side.HandleAsync(new FramePart(2, false, [1])));

        side = new ControllerSide(new FakeCodec(), new FakeVideo(), _ => ValueTask.FromResult(true));
        var piece = new byte[FramePart.MaxBytes];
        await Assert.ThrowsAsync<ProtocolException>(async () =>
        {
            for (var i = 0; i < 2000; i++) // 128 MB
                await side.HandleAsync(new FramePart(1, false, piece));
        });
    }

    /// <summary>Every capture has another colour, as in a film.</summary>
    private static async Task<Pair> Film(Action<Pair>? prepare = null)
    {
        var pair = new Pair();
        prepare?.Invoke(pair);
        pair.Screen.Changes = true;
        await pair.Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        return pair;
    }

    [Fact]
    public async Task A_film_arrives_as_video()
    {
        await using var pair = await Film();
        await Until(() => pair.Controller.IsVideo);
        var frames = pair.Frames.Count;
        await Until(() => pair.Frames.Count > frames + 10); // no picture is lost, or the decoder would complain
        Assert.Equal((1, 1), (pair.HostVideo.Opened, pair.ControllerVideo.Opened));

        pair.Screen.Changes = false;
        await Until(() => pair.HostVideo.Closed == 1);
        await Until(() => pair.Codec.Qualities.Last() == 92);
    }

    [Fact]
    public async Task A_controller_without_video_gets_images()
    {
        await using var pair = await Film(p => p.ControllerVideo.IsAvailable = false);
        await Until(() => pair.Frames.Count > 15);
        Assert.False(pair.Controller.IsVideo);
        Assert.Equal(0, pair.HostVideo.Opened);
    }

    [Fact]
    public async Task If_the_video_cannot_be_opened_images_come()
    {
        await using var pair = await Film(p => p.ControllerVideo.IsBroken = true);
        await Until(() => pair.ControllerVideo.Opened == 1);
        await Until(() => pair.HostVideo.Closed == 1);
        var frames = pair.Frames.Count;
        await Until(() => pair.Frames.Count > frames + 10);
        Assert.False(pair.Controller.IsVideo);
        Assert.Equal(1, pair.ControllerVideo.Opened);
    }

    [Fact]
    public async Task A_video_without_a_start_ends_the_session()
    {
        var side = new ControllerSide(new FakeCodec(), new FakeVideo(), _ => ValueTask.FromResult(true));
        var frame = new EncodedFrame(0, 200, 100, [new(new ScreenRect(0, 0, 64, 64), PartKind.Video, [0, 5])]);
        await Assert.ThrowsAsync<ProtocolException>(() => side.HandleAsync(new FramePart(1, true, frame.Write())));
    }

    [Fact]
    public async Task On_a_still_screen_it_looks_less_often_until_the_controller_does_something()
    {
        await using var pair = await new Pair().Start();
        await pair.Controller.ViewAsync(0, ViewQuality.Auto);
        await Task.Delay(3200);
        var captures = pair.Screen.Captures;
        await Task.Delay(1000);
        Assert.InRange(pair.Screen.Captures - captures, 5, 12);
        captures = pair.Screen.Captures;
        await pair.Host.HandleAsync(new Key(30, 65, false, true));
        await Task.Delay(1000);
        Assert.InRange(pair.Screen.Captures - captures, 13, 25);
    }

    [Fact]
    public async Task Ctrl_alt_del_needs_its_own_permission()
    {
        await using var normal = await new Pair().Start();
        Assert.False(normal.Controller.Allowed.HasFlag(Permissions.CtrlAltDel));
        await normal.Host.HandleAsync(new CtrlAltDel());
        Assert.Empty(normal.Input.Done);

        await using var service = await new Pair(allowed: Permissions.Screen | Permissions.Control | Permissions.CtrlAltDel).Start();
        Assert.True(service.Controller.Allowed.HasFlag(Permissions.CtrlAltDel));
        await service.Host.HandleAsync(new CtrlAltDel());
        Assert.Single(service.Input.Done);
        await service.Host.AllowAsync(Permissions.Screen | Permissions.CtrlAltDel); // not without control
        await service.Host.HandleAsync(new CtrlAltDel());
        Assert.Single(service.Input.Done);
    }
}
