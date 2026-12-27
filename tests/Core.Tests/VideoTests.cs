using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;
using Xunit;

namespace DeskFerry.Core.Tests;

public class Nv12Tests
{
    [Theory]
    [InlineData(255, 255, 255, 235, 128, 128)]
    [InlineData(0, 0, 0, 16, 128, 128)]
    [InlineData(255, 0, 0, 63, 102, 240)]
    [InlineData(0, 255, 0, 173, 42, 26)]
    [InlineData(0, 0, 255, 32, 240, 118)]
    public void Colours_have_the_values_of_the_standard(int red, int green, int blue, int y, int u, int v)
    {
        var picture = new Picture(4, 2);
        for (var i = 0; i < 8; i++)
            (picture.Pixels[i * 4], picture.Pixels[i * 4 + 1], picture.Pixels[i * 4 + 2]) = ((byte)blue, (byte)green, (byte)red);
        var nv12 = Nv12.FromPicture(picture, new ScreenRect(2, 0, 2, 2));
        Assert.Equal(new[] { y, y, y, y, u, v }, nv12.Select(b => (int)b).ToArray());
        var back = Nv12.ToPixels(nv12, 2, 2);
        Assert.InRange(Math.Abs(back[0] - blue) + Math.Abs(back[1] - green) + Math.Abs(back[2] - red), 0, 6);
    }

    [Fact]
    public void Every_pixel_keeps_its_place()
    {
        var picture = new Picture(64, 32);
        for (var i = 0; i < picture.Pixels.Length; i++)
            picture.Pixels[i] = (byte)(i / 4 % 64 * 3 + i / 256 * 2); // grey, brighter to the right and down
        var back = Nv12.ToPixels(Nv12.FromPicture(picture, new ScreenRect(8, 4, 40, 20)), 40, 20);
        for (var y = 0; y < 20; y++)
            for (var x = 0; x < 40; x++)
                Assert.InRange(back[(y * 40 + x) * 4 + 1] - picture.Pixels[((y + 4) * 64 + x + 8) * 4 + 1], -2, 2);
    }
}

public class VideoAreaTests
{
    private static readonly ScreenRect Film = new(256, 128, 640, 384);
    private static TileSet Tiles(ScreenRect? where) => Tiles(where, 1920, 1080);

    private static TileSet Tiles(ScreenRect? where, int width, int height)
    {
        var all = new TileSet(width, height, _ => true);
        return all.Where(i => where?.Contains(all.RectOf(i)) == true);
    }

    private static TimeSpan At(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    private static VideoArea Playing()
    {
        var area = new VideoArea(1920, 1080);
        for (var i = 0; i < 4; i++)
            area.Update(Tiles(Film), At(i * 50));
        return area;
    }

    [Fact]
    public void A_film_becomes_video_after_a_few_pictures()
    {
        var area = new VideoArea(1920, 1080);
        for (var i = 0; i < 3; i++)
            Assert.Null(area.Update(Tiles(Film), At(i * 50)));
        Assert.Equal(Film, area.Update(Tiles(Film), At(150)));
    }

    [Fact]
    public void Small_or_rare_changes_stay_images()
    {
        var area = new VideoArea(1920, 1080);
        for (var i = 0; i < 100; i++)
            Assert.Null(area.Update(Tiles(new ScreenRect(0, 0, 256, 256)), At(i * 50)));
        for (var i = 0; i < 10; i++)
            Assert.Null(area.Update(Tiles(Film), At(10_000 + i * 600))); // for example switching between windows
    }

    [Fact]
    public void Video_ends_when_the_film_stops_even_if_something_blinks_there()
    {
        var area = Playing();
        Assert.Equal(Film, area.Update(Tiles(null), At(500)));
        Assert.Equal(Film, area.Update(Tiles(new ScreenRect(256, 128, 64, 64)), At(600)));
        Assert.Null(area.Update(Tiles(new ScreenRect(256, 128, 64, 64)), At(700)));
    }

    [Fact]
    public void The_area_grows_when_more_starts_to_move()
    {
        var area = Playing();
        var other = new ScreenRect(1024, 512, 512, 512);
        for (var i = 4; i < 7; i++)
            Assert.Equal(Film, area.Update(Tiles(other), At(i * 50)));
        Assert.Equal(Film.Around(other), area.Update(Tiles(other), At(350)));
    }

    [Theory]
    [InlineData(5120, 1440)] // too wide
    [InlineData(1921, 1081)] // odd
    public void Impossible_sizes_stay_images(int width, int height)
    {
        var area = new VideoArea(width, height);
        for (var i = 0; i < 20; i++)
            Assert.Null(area.Update(Tiles(new ScreenRect(0, 0, width, height), width, height), At(i * 50)));
    }
}

public class AutoQualityTests
{
    /// <summary>A connection with this speed and delay, and a screen that changes all the time.</summary>
    private static (AutoQuality Quality, double WorstDelay) Simulate(double bytesPerSecond, double delay, int seconds, AutoQuality? quality = null)
    {
        quality ??= new AutoQuality();
        var (now, free, worst, ping) = (0.0, 0.0, 0.0, 0.0);
        while (now < seconds)
        {
            if (now >= ping)
            {
                quality.Ping(TimeSpan.FromSeconds(Math.Max(free - now, 0) + delay), TimeSpan.FromSeconds(now));
                ping = now + 1;
            }

            var settings = quality.Settings;
            var bytes = settings.VideoBits / 8 / settings.FramesPerSecond;
            free = Math.Max(free, now) + bytes / bytesPerSecond; // one frame after the other
            var took = free - now + delay;
            quality.Shown(TimeSpan.FromSeconds(took), bytes, TimeSpan.FromSeconds(free + delay));
            if (now > seconds / 2.0)
                worst = Math.Max(worst, took - delay);
            now = Math.Max(now + 1.0 / settings.FramesPerSecond, free + delay - 2.0 / settings.FramesPerSecond);
        }

        return (quality, worst);
    }

    [Fact]
    public void A_fast_connection_gets_the_best_quality() => Assert.Equal(88, Simulate(50_000_000, 0.02, 30).Quality.Settings.Image);

    [Fact]
    public void A_far_but_fast_pc_gets_it_too() => Assert.Equal(88, Simulate(50_000_000, 0.3, 30).Quality.Settings.Image);

    [Fact]
    public void A_slow_connection_gets_less_and_does_not_fall_behind()
    {
        var (quality, worst) = Simulate(100_000, 0.05, 60);
        Assert.True(quality.Settings.Image < 75, $"{quality.Settings}");
        Assert.True(worst < 1, $"{worst} s behind");
    }

    [Fact]
    public void It_recovers_when_the_connection_gets_better()
    {
        var (quality, _) = Simulate(100_000, 0.05, 30);
        Assert.True(quality.Settings.Image < 62);
        Assert.Equal(88, Simulate(50_000_000, 0.05, 150, quality).Quality.Settings.Image);
    }

    [Fact]
    public void Small_frames_prove_nothing()
    {
        var quality = new AutoQuality();
        quality.Ping(TimeSpan.FromMilliseconds(20), TimeSpan.Zero);
        for (var i = 0; i < 1000; i++)
            quality.Shown(TimeSpan.FromMilliseconds(30), 500, TimeSpan.FromSeconds(i));
        Assert.Equal(75, quality.Settings.Image);
    }
}

public class FrameMakerTests
{
    private static readonly FrameSettings Settings = new(60, 92, 20, 4_000_000);
    private readonly FakeCodec _images = new();
    private readonly FakeVideo _video = new();
    private int _milliseconds;

    private static Picture Paint(byte background, params (ScreenRect Rect, byte Colour)[] parts)
    {
        var picture = new Picture(640, 384);
        picture.Pixels.AsSpan().Fill(background);
        foreach (var (rect, colour) in parts)
            for (var y = rect.Y; y < rect.Y + rect.Height; y++)
                picture.Pixels.AsSpan(y * picture.Stride + rect.X * 4, rect.Width * 4).Fill(colour);
        return picture;
    }

    private EncodedFrame? Make(FrameMaker maker, Picture now, Picture? before, int after = 50, int stillPixels = 0, FrameSettings? settings = null)
    {
        _milliseconds += after;
        return maker.Make(0, now, before, settings ?? Settings, TimeSpan.FromMilliseconds(_milliseconds), stillPixels);
    }

    /// <summary>A film in the middle until it is sent as video.</summary>
    private Picture Play(FrameMaker maker, ScreenRect film)
    {
        var before = Paint(50);
        Make(maker, before, null);
        for (byte i = 1; i <= 4; i++)
        {
            var now = Paint(50, (film, (byte)(100 + i)));
            var frame = Make(maker, now, before)!;
            Assert.Equal(i == 4 ? PartKind.VideoStart : PartKind.Image, Assert.Single(frame.Parts).Kind);
            before = now;
        }

        return before;
    }

    private static readonly ScreenRect Film = new(128, 64, 256, 192);

    [Fact]
    public void Still_places_are_sent_once_more_in_better_quality()
    {
        using var maker = new FrameMaker(640, 384, _images, _video);
        var picture = Paint(50);
        Make(maker, picture, null);
        Assert.Null(Make(maker, picture, picture, after: 300, stillPixels: 1_000_000)); // not still for long enough
        var better = Make(maker, picture, picture, after: 200, stillPixels: 1_000_000)!;
        Assert.Equal(new ScreenRect(0, 0, 640, 384), Assert.Single(better.Parts).Rect);
        Assert.Equal(new[] { 60, 92 }, _images.Qualities.ToArray());
        Assert.Null(Make(maker, picture, picture, after: 5000, stillPixels: 1_000_000)); // and then never again
    }

    [Fact]
    public void Better_images_come_in_small_steps_on_a_slow_connection()
    {
        using var maker = new FrameMaker(640, 384, _images, _video);
        var picture = Paint(50);
        Make(maker, picture, null);
        var (steps, pixels) = (0, 0L);
        while (Make(maker, picture, picture, after: 500, stillPixels: 20_000) is { } frame)
        {
            steps++;
            Assert.InRange(frame.Parts.Sum(p => p.Rect.Pixels), 1, 25_000);
            pixels += frame.Parts.Sum(p => p.Rect.Pixels);
        }

        Assert.Equal(640 * 384, pixels);
        Assert.True(steps > 8);
    }

    [Fact]
    public void A_film_is_video_and_the_rest_stays_images()
    {
        using var maker = new FrameMaker(640, 384, _images, _video);
        var before = Play(maker, Film);
        Assert.True(maker.IsVideo);
        var clock = new ScreenRect(576, 0, 64, 64);
        var now = Paint(50, (Film, 120), (clock, 200));
        var frame = Make(maker, now, before)!;
        Assert.Equal(new[] { (Film, PartKind.Video), (clock, PartKind.Image) }, frame.Parts.Select(p => (p.Rect, p.Kind)).ToArray());
        Assert.Equal(1, _video.Opened);

        // Only the clock changes: no new picture for the video.
        before = now;
        frame = Make(maker, Paint(50, (Film, 120), (clock, 201)), before)!;
        Assert.Equal(PartKind.Image, Assert.Single(frame.Parts).Kind);
    }

    [Fact]
    public void After_the_film_its_last_picture_is_sent_sharp()
    {
        using var maker = new FrameMaker(640, 384, _images, _video);
        var last = Play(maker, Film);
        Assert.Null(Make(maker, last, last, after: 450)); // could still go on
        EncodedFrame? sharp = null;
        for (var i = 0; i < 5; i++)
            sharp = Make(maker, last, last, after: 100, stillPixels: 1_000_000) ?? sharp;
        Assert.False(maker.IsVideo);
        Assert.Equal(1, _video.Closed);
        Assert.True(sharp!.Parts.Any(p => p.Kind == PartKind.Image && p.Rect.Contains(Film)) && _images.Qualities.Last() == 92);
    }

    [Fact]
    public void Fewer_pictures_a_second_may_be_bigger()
    {
        using var maker = new FrameMaker(640, 384, _images, _video);
        Play(maker, Film);
        Assert.Equal((int)(4_000_000 * 0.2 * 30 / 20), _video.Bits);
    }

    [Fact]
    public void Without_working_video_everything_is_images()
    {
        _video.IsBroken = true;
        using var maker = new FrameMaker(640, 384, _images, _video);
        var before = Paint(50);
        Make(maker, before, null);
        for (byte i = 1; i <= 10; i++)
        {
            var now = Paint(50, (Film, (byte)(100 + i)));
            Assert.Equal(PartKind.Image, Assert.Single(Make(maker, now, before)!.Parts).Kind);
            before = now;
        }

        Assert.Equal(1, _video.Opened); // it does not try again and again
    }

    [Fact]
    public void Sharp_never_uses_video()
    {
        using var maker = new FrameMaker(640, 384, _images, _video);
        var before = Paint(50);
        Make(maker, before, null, settings: FrameSettings.Sharp);
        for (byte i = 1; i <= 10; i++)
        {
            var now = Paint(50, (Film, (byte)(100 + i)));
            Assert.Equal(PartKind.Image, Assert.Single(Make(maker, now, before, settings: FrameSettings.Sharp)!.Parts).Kind);
            before = now;
        }
    }
}
