using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Core.Tests;

public class OneTimePasswordTests
{
    [Fact]
    public void Has_eight_characters_that_cannot_be_confused()
    {
        var seen = new HashSet<char>();
        for (var i = 0; i < 1000; i++)
        {
            var password = OneTimePassword.Create();
            Assert.Equal(8, password.Length);
            seen.UnionWith(password);
        }

        Assert.Equal("23456789ABCDEFGHJKLMNPQRSTUVWXYZ", string.Concat(seen.Order()));
    }

    [Fact]
    public void Is_different_every_time()
    {
        Assert.Equal(1000, Enumerable.Range(0, 1000).Select(_ => OneTimePassword.Create()).ToHashSet().Count);
    }

    [Fact]
    public void Is_shown_in_two_groups()
    {
        Assert.Equal("K7M4 X2QD", OneTimePassword.Format("K7M4X2QD"));
    }

    [Theory]
    [InlineData("K7M4X2QD")]
    [InlineData("k7m4 x2qd")]
    [InlineData("  K7M4-X2QD ")]
    public void Is_read_the_way_people_type_it(string text)
    {
        Assert.True(OneTimePassword.TryRead(text, out var password));
        Assert.Equal("K7M4X2QD", password);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("K7M4X2Q")]
    [InlineData("K7M4X2QDD")]
    [InlineData("K7M4X2Q0")] // 0, 1, I and O are never used
    [InlineData("K7M4X2QO")]
    [InlineData("K7M4X2Qé")]
    public void A_typing_mistake_is_found_without_using_up_a_try(string? text)
    {
        Assert.False(OneTimePassword.TryRead(text, out _));
    }
}
