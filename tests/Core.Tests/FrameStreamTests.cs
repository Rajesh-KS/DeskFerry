using DeskFerry.Core.Protocol;
using Xunit;

namespace DeskFerry.Core.Tests;

public class FrameStreamTests
{
    private static FrameStream Over(string hex, int chunk = int.MaxValue) =>
        new(new ChunkedStream(Convert.FromHexString(hex), chunk));

    [Fact]
    public async Task Writes_length_then_type_then_payload()
    {
        var bytes = new MemoryStream();
        await new FrameStream(bytes).WriteAsync(new Frame(40, [0xAA, 0xBB]), default);
        Assert.Equal("0000000328AABB", Convert.ToHexString(bytes.ToArray()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(100)]
    public async Task Reads_frames_no_matter_how_the_network_splits_them(int chunk)
    {
        var frames = Over("0000000328AABB" + "0000000105", chunk);
        var first = await frames.ReadAsync(100, default);
        var second = await frames.ReadAsync(100, default);
        Assert.Equal("28 AABB", $"{first!.Value.Type:X2} {Convert.ToHexString(first.Value.Payload)}");
        Assert.Equal("05 ", $"{second!.Value.Type:X2} {Convert.ToHexString(second.Value.Payload)}");
        Assert.True(await frames.ReadAsync(100, default) is null);
    }

    [Theory]
    [InlineData("00000000")] // no type
    [InlineData("0000000428AABBCC")] // payload over the limit of 2
    [InlineData("FFFFFFFF28")] // would be 4 GB
    public async Task Refuses_a_bad_length_before_reading_the_payload(string hex)
    {
        await Assert.ThrowsAsync<ProtocolException>(async () => await Over(hex).ReadAsync(2, default));
    }

    [Theory]
    [InlineData("0000")]
    [InlineData("0000000328")]
    [InlineData("0000000328AA")]
    public async Task A_connection_cut_inside_a_frame_is_an_error(string hex)
    {
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await Over(hex).ReadAsync(100, default));
    }

    private sealed class ChunkedStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], ct);
    }
}
