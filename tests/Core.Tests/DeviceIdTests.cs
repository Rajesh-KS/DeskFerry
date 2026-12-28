using DeskFerry.Core;
using Xunit;

namespace DeskFerry.Core.Tests;

public class DeviceIdTests
{
    [Fact]
    public void Shows_the_id_in_groups_of_three()
    {
        Assert.Equal("482 915 067", new DeviceId(482915067).ToString());
    }

    [Theory]
    [InlineData("482915067")]
    [InlineData("482 915 067")]
    [InlineData(" 482-915-067\t")]
    [InlineData("482\u00A0915\u00A0067")]
    public void Reads_an_id_the_way_people_type_it(string text)
    {
        Assert.True(DeviceId.TryParse(text, out var id));
        Assert.Equal(482915067u, id.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("48291506")]
    [InlineData("4829150670")]
    [InlineData("082915067")]
    [InlineData("48291506a")]
    [InlineData("+482915067")]
    [InlineData("४८२९१५०६७")]
    public void Rejects_anything_that_is_not_a_nine_digit_id(string? text)
    {
        Assert.False(DeviceId.TryParse(text, out _));
    }

    [Theory]
    [InlineData(99_999_999, false)]
    [InlineData(100_000_000, true)]
    [InlineData(999_999_999, true)]
    [InlineData(1_000_000_000, false)]
    public void Knows_the_valid_range(int value, bool valid)
    {
        Assert.Equal(valid, new DeviceId((uint)value).IsValid);
    }

    [Fact]
    public void An_id_belongs_to_its_key()
    {
        // The app, the server for Linux and the one in the cloud must all calculate the same.
        var key = new byte[91];
        Assert.Equal([765973312u, 632380755u], new[] { DeviceId.For(key, 0).Value, DeviceId.For(key, 1).Value });
        Assert.True(DeviceId.For(key, 15).BelongsTo(key));
        Assert.False(DeviceId.For(key, 16).BelongsTo(key));
        Assert.False(DeviceId.For(key, 0).BelongsTo(new byte[90]));

        var random = new byte[91];
        for (var i = 0; i < 1000; i++)
        {
            Random.Shared.NextBytes(random);
            Assert.True(DeviceId.For(random, i % DeviceId.Choices).IsValid);
        }
    }
}
