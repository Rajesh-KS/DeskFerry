using DeskFerry.Core.Protocol;
using DeskFerry.Core.Screen;
using Xunit;

namespace DeskFerry.Core.Tests;

public class ScreenTests
{
    private static Picture Blank(int width = 300, int height = 200) => new(width, height);

    private static Picture With(Picture before, params (int X, int Y)[] changed)
    {
        var after = new Picture(before.Width, before.Height);
        before.Pixels.CopyTo(after.Pixels, 0);
        foreach (var (x, y) in changed)
            after.Pixels[(y * after.Width + x) * 4] ^= 0xFF;
        return after;
    }

    [Fact]
    public void Nothing_changed_means_nothing_to_send()
    {
        Assert.Empty(ChangeFinder.Find(Blank(), Blank()));
    }

    [Fact]
    public void One_pixel_gives_one_tile()
    {
        var before = Blank();
        Assert.Equal(new ScreenRect(64, 128, 64, 64), Assert.Single(ChangeFinder.Find(before, With(before, (70, 130)))));
    }

    [Fact]
    public void Tiles_at_the_edge_are_cut_to_the_picture()
    {
        var before = Blank();
        Assert.Equal(new ScreenRect(256, 192, 44, 8), Assert.Single(ChangeFinder.Find(before, With(before, (299, 199)))));
    }

    [Fact]
    public void Neighbours_are_joined()
    {
        var before = Blank();
        var after = With(before, (0, 0), (64, 0), (0, 64), (64, 64), (200, 0));
        var found = ChangeFinder.Find(before, after);
        Assert.Equal(2, found.Count);
        Assert.Equal(new ScreenRect(0, 0, 128, 128), found[0]);
        Assert.Equal(new ScreenRect(192, 0, 64, 64), found[1]);
    }

    [Fact]
    public void Every_changed_pixel_is_covered_and_no_tile_is_sent_twice()
    {
        var random = new Random(1);
        for (var round = 0; round < 50; round++)
        {
            var before = Blank(500, 400);
            var changed = Enumerable.Range(0, random.Next(1, 40)).Select(_ => (random.Next(500), random.Next(400))).Distinct().ToArray();
            var found = ChangeFinder.Find(before, With(before, changed));
            foreach (var (x, y) in changed)
                Assert.Equal(1, found.Count(r => x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height));
            Assert.True(found.Sum(r => r.Width * r.Height) <= changed.Length * 64 * 64);
        }
    }

    [Fact]
    public void A_frame_is_read_back_as_it_was_written()
    {
        var frame = new EncodedFrame(1, 300, 200, [(new ScreenRect(0, 0, 64, 64), [1, 2, 3]), (new ScreenRect(256, 192, 44, 8), [])]);
        var read = EncodedFrame.Read(frame.Write());
        Assert.Equal("1 300 200", $"{read.Monitor} {read.Width} {read.Height}");
        Assert.Equal(frame.Parts[1].Rect, read.Parts[1].Rect);
        Assert.Equal(new byte[] { 1, 2, 3 }, read.Parts[0].Image);
        Assert.Empty(read.Parts[1].Image);
    }

    [Theory]
    [InlineData("")]
    [InlineData("01012C00C80001")] // part missing
    [InlineData("01000000C80000")] // no width
    [InlineData("01FFFFFFFF0000")] // 65535 x 65535
    [InlineData("01012C00C80001" + "0100000000400040" + "00000000")] // sticks out on the right
    [InlineData("01012C00C80001" + "0000000000000040" + "00000000")] // empty part
    [InlineData("01012C00C80001" + "0000000000400040" + "FFFFFFFF")] // length beyond the end
    [InlineData("01000100010002" + "0000000000010001" + "00000000" + "0000000000010001" + "00000000")] // same place twice
    [InlineData("01012C00C80000" + "00")] // something after the end
    public void A_broken_frame_is_refused(string hex)
    {
        Assert.Throws<ProtocolException>(() => EncodedFrame.Read(Convert.FromHexString(hex)));
    }
}
