using System.Collections.Concurrent;
using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;

namespace DeskFerry.Core.Tests;

internal sealed class FakeScreen : IScreenSource
{
    public MonitorInfo[] List { get; set; } = [new(0, 0, 200, 100, true), new(200, 0, 130, 70, false)];
    public bool IsVisible { get; set; } = true;
    public byte Colour { get; set; } = 10;

    /// <summary>Another colour each time, as in a film.</summary>
    public bool Changes { get; set; }
    public int Captures;
    public bool? CursorWasDrawn;
    public CursorShape Shape { get; set; } = CursorShape.Arrow;

    public MonitorInfo[] Monitors() => List;
    public CursorShape Cursor() => Shape;

    public CaptureResult Capture(MonitorInfo monitor, Picture into, bool drawCursor, bool always)
    {
        Interlocked.Increment(ref Captures);
        CursorWasDrawn = drawCursor;
        if (Changes)
            Colour++;
        into.Pixels.AsSpan().Fill((byte)(Colour + monitor.X)); // each monitor has its own colour
        return IsVisible ? CaptureResult.New : CaptureResult.Hidden;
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

/// <summary>"Compresses" by keeping the first brightness. Broken data and wrong sizes are noticed like in a real codec.</summary>
internal sealed class FakeVideo : IVideoCodec
{
    public bool IsAvailable { get; set; } = true;
    public bool IsBroken { get; set; }
    public int Opened, Closed, Bits;

    public IVideoEncoder OpenEncoder(int width, int height, int bitsPerSecond)
    {
        Opened++;
        return IsBroken ? throw new NotSupportedException() : new Coder(this, width, height) { BitsPerSecond = bitsPerSecond };
    }

    public IVideoDecoder OpenDecoder(int width, int height)
    {
        Opened++;
        return IsBroken ? throw new NotSupportedException() : new Coder(this, width, height);
    }

    private sealed class Coder(FakeVideo owner, int width, int height) : IVideoEncoder, IVideoDecoder
    {
        private byte _number;
        public int BitsPerSecond { set => owner.Bits = value; }

        public byte[] Encode(byte[] nv12, TimeSpan time)
        {
            Xunit.Assert.Equal(Nv12.Size(width, height), nv12.Length);
            return [_number++, nv12[0]];
        }

        public byte[] Decode(byte[] frame)
        {
            if (frame.Length != 2 || frame[0] != _number++)
                throw new Protocol.ProtocolException("A picture is missing.");
            var nv12 = new byte[Nv12.Size(width, height)];
            nv12.AsSpan(0, width * height).Fill(frame[1]);
            nv12.AsSpan(width * height).Fill(128);
            return nv12;
        }

        public void Dispose() => owner.Closed++;
    }
}

/// <summary>Sound devices that a test plays by hand.</summary>
internal sealed class FakeSound : ISoundDevices
{
    public Action<short[]>? Microphone { get; private set; }
    public Action<short[]>? System { get; private set; }
    public Action<string>? MicrophoneProblem { get; private set; }
    public ConcurrentDictionary<int, SoundFiller> Speakers { get; } = [];

    public IDisposable OpenMicrophone(Action<short[]> heard, Action<string> problem)
    {
        (Microphone, MicrophoneProblem) = (heard, problem);
        return new Stream(() => Microphone = null);
    }

    public IDisposable OpenSystemSound(Action<short[]> heard, Action<string> problem)
    {
        System = heard;
        return new Stream(() => System = null);
    }

    public IDisposable OpenSpeaker(int channels, SoundFiller fill, Action<string> problem)
    {
        Speakers[channels] = fill;
        return new Stream(() => Speakers.TryRemove(channels, out _));
    }

    private sealed class Stream(Action close) : IDisposable
    {
        public void Dispose() => close();
    }
}

internal sealed class FakeInput : IInput
{
    public List<SessionMessage> Done { get; } = [];
    public int Released;
    public void Do(SessionMessage input, MonitorInfo? monitor) => Done.Add(input);
    public void ReleaseAll() => Released++;
    public void CtrlAltDel() => Done.Add(new CtrlAltDel());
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
