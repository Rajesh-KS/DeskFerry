using DeskFerry.Core.Protocol;
using DeskFerry.Core.Screen;
using DeskFerry.Windows;
using Xunit;
using Xunit.Abstractions;

namespace DeskFerry.App.Tests;

public class VideoDeviceTests(ITestOutputHelper output)
{
    /// <summary>A moving picture with soft colours, as in a film.</summary>
    private static Picture Film(int width, int height, int step)
    {
        var picture = new Picture(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = y * picture.Stride + x * 4;
                picture.Pixels[at] = (byte)(128 + 100 * Math.Sin((x + step * 5) / 40.0));
                picture.Pixels[at + 1] = (byte)(128 + 100 * Math.Sin((y + step * 3) / 50.0));
                picture.Pixels[at + 2] = (byte)(x * 255 / width);
            }

        return picture;
    }

    [Theory]
    [InlineData(640, 360)]
    [InlineData(1366, 768)]
    [InlineData(1920, 1080)]
    [InlineData(1088, 576)]
    public void Video_comes_back_almost_the_same(int width, int height)
    {
        var codec = new H264Codec();
        Assert.True(codec.IsAvailable, "no Media Foundation");
        using var encoder = codec.OpenEncoder(width, height, 6_000_000);
        using var decoder = codec.OpenDecoder(width, height);
        var all = new ScreenRect(0, 0, width, height);
        var watch = new System.Diagnostics.Stopwatch();
        var bytes = 0;
        for (var i = 0; i < 30; i++)
        {
            var picture = Film(width, height, i);
            watch.Start();
            var frame = encoder.Encode(Nv12.FromPicture(picture, all), TimeSpan.FromMilliseconds(i * 33));
            var pixels = Nv12.ToPixels(decoder.Decode(frame), width, height);
            watch.Stop();
            Assert.True(frame.Length > 0, $"picture {i} did not come out");
            bytes += frame.Length;
            var difference = 0L;
            for (var at = 0; at < pixels.Length; at += 4)
                difference += Math.Abs(pixels[at] - picture.Pixels[at]) + Math.Abs(pixels[at + 1] - picture.Pixels[at + 1]) + Math.Abs(pixels[at + 2] - picture.Pixels[at + 2]);
            Assert.True(difference / (pixels.Length / 4 * 3.0) < 12, $"picture {i} is off by {difference / (pixels.Length / 4 * 3.0):0.0}");
        }

        output.WriteLine($"{width}x{height}: {watch.ElapsedMilliseconds / 30.0:0.0} ms and {bytes / 30} bytes for one picture");
    }

    [Fact]
    public void Broken_video_is_refused()
    {
        var codec = new H264Codec();
        using var decoder = codec.OpenDecoder(640, 360);
        Assert.Throws<ProtocolException>(() => decoder.Decode([]));
        Assert.Throws<ProtocolException>(() => decoder.Decode(new byte[5000]));
        using var other = codec.OpenDecoder(640, 360);
        using var encoder = codec.OpenEncoder(1280, 720, 1_000_000);
        Assert.Throws<ProtocolException>(() => other.Decode(encoder.Encode(new byte[Nv12.Size(1280, 720)], TimeSpan.Zero)));
    }

    [Fact]
    public void The_graphics_card_gives_the_screen()
    {
        using var gdi = new GdiScreen();
        var monitor = gdi.Monitors()[0];
        using var duplicated = new DuplicatedMonitor(monitor);
        var picture = new Picture(monitor.Width, monitor.Height);
        Assert.True(duplicated.Capture(picture, alsoForMouse: false));
        output.WriteLine($"{monitor}: {picture.Pixels.Count(b => b != 0)} bytes are not zero");
    }
}
