using System.Diagnostics;
using DeskFerry.Core.Screen;

namespace DeskFerry.Core.Session;

/// <summary>
/// Captures the screen on its own thread and sends what changed. It never has more than two frames
/// on the way, so on a slow network the picture gets fewer updates instead of falling behind.
/// </summary>
internal sealed class ScreenSender : IAsyncDisposable
{
    private const int MaxOnTheWay = 2;
    private static readonly TimeSpan LookForMonitors = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryHidden = TimeSpan.FromMilliseconds(500);

    private readonly Func<IScreenSource> _open;
    private readonly IPictureCodec _codec;
    private readonly Func<SessionMessage, ValueTask<bool>> _send;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile View? _wanted;
    private volatile uint _shown;
    private volatile bool _drawCursor;

    public ScreenSender(Func<IScreenSource> open, IPictureCodec codec, bool drawCursor, Func<SessionMessage, ValueTask<bool>> send)
    {
        _open = open;
        _codec = codec;
        _drawCursor = drawCursor;
        _send = send;
        new Thread(Run) { IsBackground = true, Name = "Screen" }.Start();
    }

    public volatile MonitorInfo[] Monitors = [];

    public bool DrawCursor { set => _drawCursor = value; }

    public void Want(View view)
    {
        _wanted = view;
        _signal.Set();
    }

    public void Shown(uint frame)
    {
        _shown = frame;
        _signal.Set();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        // The thread can be stuck in a dead network for a while. It cleans up after itself.
        await Task.WhenAny(_ended.Task, Task.Delay(TimeSpan.FromSeconds(2)));
    }

    private static (int Quality, int FramesPerSecond) Settings(ViewQuality quality) => quality switch
    {
        ViewQuality.Fast => (45, 20),
        ViewQuality.Sharp => (92, 10),
        _ => (75, 15),
    };

    private void Run()
    {
        try
        {
            using var screen = _open();
            Loop(screen);
        }
        catch (Exception e) when (e is LinkGone or OperationCanceledException)
        {
            // the session is over
        }
        finally
        {
            _ended.SetResult();
        }
    }

    private void Loop(IScreenSource screen)
    {
        uint frame = 0;
        View? sentView = null;
        MonitorInfo? sentMonitor = null;
        Picture? before = null, now = null;
        var cursor = CursorShape.Arrow;
        var visible = true;
        var lookedAt = 0L;

        while (true)
        {
            var started = Stopwatch.GetTimestamp();
            if (Monitors.Length == 0 || Stopwatch.GetElapsedTime(lookedAt) >= LookForMonitors)
            {
                lookedAt = started;
                var monitors = screen.Monitors();
                if (monitors.Length > 0 && !monitors.SequenceEqual(Monitors))
                {
                    Monitors = monitors;
                    Send(new Monitors(monitors));
                }
            }

            if (_wanted is not { } view || Monitors.Length == 0)
            {
                Pause(LookForMonitors);
                continue;
            }

            if (frame - _shown >= MaxOnTheWay)
            {
                Pause(LookForMonitors);
                continue;
            }

            var (quality, framesPerSecond) = Settings(view.Quality);
            var number = view.Monitor < Monitors.Length ? view.Monitor : (byte)0;
            var monitor = Monitors[number];
            if (now is null || now.Width != monitor.Width || now.Height != monitor.Height)
                now = new Picture(monitor.Width, monitor.Height);

            if (!screen.Capture(monitor, now, _drawCursor))
            {
                if (visible)
                    Send(new ScreenState(false));
                visible = false;
                before = null;
                Pause(RetryHidden);
                continue;
            }

            if (!visible)
                Send(new ScreenState(true));
            visible = true;

            if (screen.Cursor() is var shape && shape != cursor)
            {
                cursor = shape;
                Send(new CursorChanged(shape));
            }

            var everything = before is null || view != sentView || monitor != sentMonitor;
            var changes = everything ? [new ScreenRect(0, 0, now.Width, now.Height)] : ChangeFinder.Find(before!, now);
            if (changes.Count > 0)
            {
                var picture = now;
                SendFrame(++frame, new EncodedFrame(number, picture.Width, picture.Height,
                    [.. changes.Select(rect => (rect, _codec.Encode(picture, rect, quality)))]));
                (sentView, sentMonitor) = (view, monitor);
                (before, now) = (now, before is not null && before.Width == now.Width && before.Height == now.Height ? before : null);
            }

            var rest = TimeSpan.FromSeconds(1.0 / framesPerSecond) - Stopwatch.GetElapsedTime(started);
            if (rest > TimeSpan.Zero && _stop.Token.WaitHandle.WaitOne(rest))
                return;
        }
    }

    private void SendFrame(uint number, EncodedFrame frame)
    {
        var bytes = frame.Write();
        for (var start = 0; start < bytes.Length; start += FramePart.MaxBytes)
        {
            var end = Math.Min(start + FramePart.MaxBytes, bytes.Length);
            Send(new FramePart(number, end == bytes.Length, bytes[start..end]));
        }
    }

    private void Send(SessionMessage message)
    {
        _stop.Token.ThrowIfCancellationRequested();
        if (!_send(message).AsTask().GetAwaiter().GetResult())
            throw new LinkGone();
    }

    private void Pause(TimeSpan time)
    {
        WaitHandle.WaitAny([_signal, _stop.Token.WaitHandle], time);
        _stop.Token.ThrowIfCancellationRequested();
    }

    private sealed class LinkGone : Exception;
}
