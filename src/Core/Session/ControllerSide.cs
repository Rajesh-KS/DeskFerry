using System.Diagnostics;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Screen;

namespace DeskFerry.Core.Session;

/// <summary>Parts of the other PC's screen, ready to draw.</summary>
public sealed record FrameUpdate(byte Monitor, int Width, int Height, IReadOnlyList<(ScreenRect Rect, byte[] Pixels)> Parts);

/// <summary>The PC that connects, after the password was right.</summary>
public sealed class ControllerSide(IPictureCodec images, IVideoCodec video, Func<SessionMessage, ValueTask<bool>> send) : IDisposable
{
    /// <summary>Far more than a real frame needs, even a noisy one in the best quality.</summary>
    private const int MaxFrameBytes = 64 * 1024 * 1024;

    private readonly List<byte[]> _pieces = [];
    private uint _pieceFrame;
    private int _pieceBytes;
    private uint _echo;
    private long _echoAt;
    private int _frames;
    private long _countedAt = Stopwatch.GetTimestamp();
    private readonly Lock _videoLock = new();
    private IVideoDecoder? _decoder;
    private ScreenRect _decoded;
    private bool _isVideoBroken;
    private bool _over;
    private View? _view;

    /// <summary>Draws a frame. The next one is requested when the returned task ends.</summary>
    public Func<FrameUpdate, Task> ShowFrame { get; init; } = _ => Task.CompletedTask;

    /// <summary>One of the properties below changed. Can come from any thread.</summary>
    public event Action? Changed;

    public Permissions Allowed { get; private set; }
    public MonitorInfo[] Monitors { get; private set; } = [];
    public bool IsScreenVisible { get; private set; } = true;
    public CursorShape Cursor { get; private set; } = CursorShape.Arrow;
    public TimeSpan? Ping { get; private set; }
    public double FramesPerSecond { get; private set; }

    /// <summary>A part of the screen comes as video at the moment.</summary>
    public bool IsVideo { get; private set; }

    public ValueTask<bool> ViewAsync(byte monitor, ViewQuality quality) => send(_view = new View(monitor, quality, video.IsAvailable && !_isVideoBroken));

    public void Dispose()
    {
        lock (_videoLock)
        {
            _over = true;
            _decoder?.Dispose();
            _decoder = null;
        }
    }

    /// <summary>Call this about once a second. Measures the ping and the frame rate.</summary>
    public async Task TickAsync()
    {
        FramesPerSecond = Interlocked.Exchange(ref _frames, 0) / Stopwatch.GetElapsedTime(_countedAt).TotalSeconds;
        _countedAt = Stopwatch.GetTimestamp();
        Changed?.Invoke();
        _echoAt = Stopwatch.GetTimestamp();
        await send(new Echo(++_echo));
    }

    /// <summary>Handles everything except chat, which the window shows itself.</summary>
    /// <exception cref="ProtocolException">The other PC sent something broken. End the session.</exception>
    public async Task HandleAsync(SessionMessage message)
    {
        switch (message)
        {
            case Echo echo:
                await send(new EchoReply(echo.Number));
                return;
            case FramePart part:
                await AddAsync(part);
                return;
            case EchoReply reply when reply.Number == _echo:
                Ping = Stopwatch.GetElapsedTime(_echoAt);
                break;
            case Allowed allowed:
                Allowed = allowed.Permissions;
                break;
            case Monitors monitors:
                Monitors = monitors.List;
                break;
            case ScreenState state:
                IsScreenVisible = state.IsVisible;
                break;
            case CursorChanged cursor:
                Cursor = cursor.Shape;
                break;
            default:
                return;
        }

        Changed?.Invoke();
    }

    private async Task AddAsync(FramePart part)
    {
        if (_pieces.Count > 0 && part.Frame != _pieceFrame)
            throw new ProtocolException("A frame ended too early.");
        if ((_pieceBytes += part.Bytes.Length) > MaxFrameBytes)
            throw new ProtocolException("A frame is too big.");
        _pieceFrame = part.Frame;
        _pieces.Add(part.Bytes);
        if (!part.IsLast)
            return;

        var bytes = new byte[_pieceBytes];
        var at = 0;
        foreach (var piece in _pieces)
        {
            piece.CopyTo(bytes, at);
            at += piece.Length;
        }

        _pieces.Clear();
        _pieceBytes = 0;
        var frame = EncodedFrame.Read(bytes);
        IsVideo = frame.Parts.Any(p => p.Kind != PartKind.Image);
        try
        {
            await ShowFrame(new FrameUpdate(frame.Monitor, frame.Width, frame.Height, [.. frame.Parts.Select(p => (p.Rect, Decode(p)))]));
        }
        catch (NotSupportedException) when (_view is not null)
        {
            _isVideoBroken = true;
            await ViewAsync(_view.Monitor, _view.Quality); // the host starts again with images
        }

        Interlocked.Increment(ref _frames);
        await send(new FrameShown(part.Frame));
    }

    private byte[] Decode(FrameRegion part)
    {
        var (rect, kind, data) = part;
        if (kind == PartKind.Image)
            return images.Decode(data, rect.Width, rect.Height);
        lock (_videoLock)
        {
            if (_over)
                return new byte[rect.Pixels * 4];
            if (kind == PartKind.VideoStart)
            {
                _decoder?.Dispose();
                _decoder = null;
                (_decoder, _decoded) = (video.OpenDecoder(rect.Width, rect.Height), rect);
            }

            if (_decoder is null || _decoded != rect)
                throw _isVideoBroken ? new NotSupportedException() : new ProtocolException("A video without a start.");
            return Nv12.ToPixels(_decoder.Decode(data), rect.Width, rect.Height);
        }
    }
}
