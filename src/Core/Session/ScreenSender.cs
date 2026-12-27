using System.Collections.Concurrent;
using System.Diagnostics;
using DeskFerry.Core.Screen;

namespace DeskFerry.Core.Session;

/// <summary>
/// Captures the screen on its own thread and sends what changed. Only a few frames may be on the way,
/// so on a slow network the picture gets fewer updates instead of falling behind.
/// </summary>
internal sealed class ScreenSender : IAsyncDisposable
{
    private const int MaxOnTheWay = 2, MaxVideoOnTheWay = 4; // pictures of a video are small
    private static readonly TimeSpan LookForMonitors = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryHidden = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan UntilIdle = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan IdleStep = TimeSpan.FromMilliseconds(100);

    private readonly Func<IScreenSource> _open;
    private readonly IPictureCodec _images;
    private readonly IVideoCodec _video;
    private readonly Func<SessionMessage, ValueTask<bool>> _send;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<(uint Frame, long At)> _confirmed = [];
    private readonly ConcurrentQueue<TimeSpan> _pings = [];
    private readonly Queue<(uint Frame, long At, int Bytes)> _onTheWay = [];
    private readonly AutoQuality _auto = new();
    private readonly long _start = Stopwatch.GetTimestamp();
    private volatile View? _wanted;
    private volatile bool _drawCursor;
    private long _activeAt;
    private uint _echo;
    private long _echoAt;

    public ScreenSender(Func<IScreenSource> open, IPictureCodec images, IVideoCodec video, bool drawCursor, Func<SessionMessage, ValueTask<bool>> send)
    {
        _open = open;
        _images = images;
        _video = video;
        _drawCursor = drawCursor;
        _send = send;
        new Thread(Run) { IsBackground = true, Name = "Screen" }.Start();
    }

    public volatile MonitorInfo[] Monitors = [];

    public bool DrawCursor { set => _drawCursor = value; }

    public void Want(View view)
    {
        _wanted = view;
        Wake();
    }

    public void Shown(uint frame)
    {
        _confirmed.Enqueue((frame, Stopwatch.GetTimestamp()));
        _signal.Set();
    }

    public void Answered(EchoReply reply)
    {
        if (reply.Number == Volatile.Read(ref _echo))
            _pings.Enqueue(Stopwatch.GetElapsedTime(Interlocked.Read(ref _echoAt)));
    }

    /// <summary>The controller does something, so the screen will probably change now.</summary>
    public void Wake()
    {
        Interlocked.Exchange(ref _activeAt, Stopwatch.GetTimestamp());
        _signal.Set();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        // The thread can be stuck in a dead network for a while. It cleans up after itself.
        await Task.WhenAny(_ended.Task, Task.Delay(TimeSpan.FromSeconds(2)));
    }

    private void Run()
    {
        FrameMaker? maker = null;
        try
        {
            using var screen = _open();
            Loop(screen, ref maker);
        }
        catch (Exception e) when (e is LinkGone or OperationCanceledException)
        {
            // the session is over
        }
        finally
        {
            maker?.Dispose();
            _ended.SetResult();
        }
    }

    private void Loop(IScreenSource screen, ref FrameMaker? maker)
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

                Interlocked.Exchange(ref _echoAt, Stopwatch.GetTimestamp());
                Send(new Echo(++_echo)); // the reply tells how long the way is
            }

            CountConfirmed();
            if (_wanted is not { } view || Monitors.Length == 0 || _onTheWay.Count >= (maker?.IsVideo == true ? MaxVideoOnTheWay : MaxOnTheWay))
            {
                Pause(LookForMonitors);
                continue;
            }

            var settings = view.Quality switch
            {
                ViewQuality.Fast => FrameSettings.Fast,
                ViewQuality.Sharp => FrameSettings.Sharp,
                _ => _auto.Settings,
            };
            var number = view.Monitor < Monitors.Length ? view.Monitor : (byte)0;
            var monitor = Monitors[number];
            if (view != sentView || monitor != sentMonitor || maker is null)
            {
                maker?.Dispose();
                maker = new FrameMaker(monitor.Width, monitor.Height, _images, view.CanShowVideo && _video.IsAvailable ? _video : null);
                (sentView, sentMonitor, before) = (view, monitor, null);
            }

            if (now is null || now.Width != monitor.Width || now.Height != monitor.Height)
                now = new Picture(monitor.Width, monitor.Height);
            var captured = screen.Capture(monitor, now, _drawCursor, always: before is null);
            if (captured == CaptureResult.Hidden)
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

            // A better image of what is still must not delay the next change: not more than about 0.15 seconds.
            var stillPixels = _onTheWay.Count == 0 ? (int)Math.Clamp(_auto.BytesPerSecond * 0.15, 20_000, 600_000) : 0;
            var picture = captured == CaptureResult.New ? now : before!;
            if (maker.Make(number, picture, before, settings, Stopwatch.GetElapsedTime(_start), stillPixels) is { } made)
            {
                SendFrame(++frame, made);
                Interlocked.Exchange(ref _activeAt, Stopwatch.GetTimestamp());
            }

            if (captured == CaptureResult.New)
                (before, now) = (now, before);

            // On a still screen look less often. That saves the processor and the battery of the host.
            var isIdle = Stopwatch.GetElapsedTime(Interlocked.Read(ref _activeAt)) >= UntilIdle;
            var rest = (isIdle ? IdleStep : TimeSpan.FromSeconds(1.0 / settings.FramesPerSecond)) - Stopwatch.GetElapsedTime(started);
            if (rest > TimeSpan.Zero)
                Rest(rest, canWake: isIdle);
        }
    }

    private void CountConfirmed()
    {
        while (_pings.TryDequeue(out var ping))
            _auto.Ping(ping, Stopwatch.GetElapsedTime(_start));
        while (_confirmed.TryDequeue(out var confirmed))
            while (_onTheWay.TryPeek(out var sent) && sent.Frame <= confirmed.Frame)
            {
                _onTheWay.Dequeue();
                if (sent.Frame == confirmed.Frame)
                    _auto.Shown(Stopwatch.GetElapsedTime(sent.At, confirmed.At), sent.Bytes, Stopwatch.GetElapsedTime(_start));
            }
    }

    private void SendFrame(uint number, EncodedFrame frame)
    {
        var bytes = frame.Write();
        _onTheWay.Enqueue((number, Stopwatch.GetTimestamp(), bytes.Length));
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

    private void Pause(TimeSpan time) => Rest(time, canWake: true);

    private void Rest(TimeSpan time, bool canWake)
    {
        if (canWake)
            WaitHandle.WaitAny([_signal, _stop.Token.WaitHandle], time);
        else
            _stop.Token.WaitHandle.WaitOne(time);
        _stop.Token.ThrowIfCancellationRequested();
    }

    private sealed class LinkGone : Exception;
}
