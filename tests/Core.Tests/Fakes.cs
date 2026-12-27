using System.Collections.Concurrent;
using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;

namespace DeskFerry.Core.Tests;

internal sealed class FakeScreen : IScreenSource
{
    public MonitorInfo[] List { get; set; } = [new(0, 0, 200, 100, true), new(200, 0, 130, 70, false)];
    public bool IsVisible { get; set; } = true;
    public byte Colour { get; set; } = 10;
    public int Captures;
    public bool? CursorWasDrawn;
    public CursorShape Shape { get; set; } = CursorShape.Arrow;

    public MonitorInfo[] Monitors() => List;
    public CursorShape Cursor() => Shape;

    public bool Capture(MonitorInfo monitor, Picture into, bool drawCursor)
    {
        Interlocked.Increment(ref Captures);
        CursorWasDrawn = drawCursor;
        into.Pixels.AsSpan().Fill((byte)(Colour + monitor.X)); // each monitor has its own colour
        return IsVisible;
    }

    public void Dispose() { }
}

/// <summary>"Compresses" by keeping the first pixel: good enough for one-coloured screens.</summary>
internal sealed class FakeCodec : IPictureCodec
{
    public ConcurrentQueue<int> Qualities { get; } = [];

    public byte[] Encode(Picture picture, ScreenRect rect, int quality)
    {
        Qualities.Enqueue(quality);
        return [picture.Pixels[rect.Y * picture.Stride + rect.X * 4]];
    }

    public byte[] Decode(byte[] image, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        pixels.AsSpan().Fill(image[0]);
        return pixels;
    }
}

internal sealed class FakeInput : IInput
{
    public List<SessionMessage> Done { get; } = [];
    public int Released;
    public void Do(SessionMessage input, MonitorInfo? monitor) => Done.Add(input);
    public void ReleaseAll() => Released++;
}

internal sealed class FakeClipboard : IClipboard
{
    public string? Text { get; private set; }
    public event Action<string>? Copied;

    /// <summary>The user copies something. Windows also reports what programs copy, so setting does the same.</summary>
    public void Copy(string text)
    {
        Text = text;
        Copied?.Invoke(text);
    }

    public void Set(string text) => Copy(text);
}
