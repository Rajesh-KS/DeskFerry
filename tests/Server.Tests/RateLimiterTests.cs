using System.Net;
using Xunit;

namespace DeskFerry.Server.Tests;

public class RateLimiterTests
{
    private readonly ManualTime _time = new();

    [Fact]
    public void Allows_a_burst_then_refills_with_time()
    {
        var limiter = new RateLimiter(perSecond: 0.5, burst: 2, _time);
        Assert.True(limiter.TryTake("a"));
        Assert.True(limiter.TryTake("a"));
        Assert.False(limiter.TryTake("a"));

        _time.Advance(1.9);
        Assert.False(limiter.TryTake("a"));
        _time.Advance(0.2);
        Assert.True(limiter.TryTake("a"));
        Assert.False(limiter.TryTake("a"));
    }

    [Fact]
    public void A_long_pause_never_saves_up_more_than_the_burst()
    {
        var limiter = new RateLimiter(perSecond: 1, burst: 2, _time);
        _time.Advance(1000);
        Assert.True(limiter.TryTake("a"));
        Assert.True(limiter.TryTake("a"));
        Assert.False(limiter.TryTake("a"));
    }

    [Fact]
    public void One_address_does_not_use_up_the_limit_of_another()
    {
        var limiter = new RateLimiter(perSecond: 1, burst: 1, _time);
        Assert.True(limiter.TryTake("a"));
        Assert.True(limiter.TryTake("b"));
    }

    [Fact]
    public void Reserve_says_how_long_to_wait_for_the_average_rate()
    {
        var limiter = new RateLimiter(perSecond: 100, burst: 100, _time);
        Assert.Equal(TimeSpan.Zero, limiter.Reserve("a", 100));
        Assert.Equal(TimeSpan.FromSeconds(0.5), limiter.Reserve("a", 50));
        Assert.Equal(TimeSpan.FromSeconds(1), limiter.Reserve("a", 50));
        _time.Advance(3);
        Assert.Equal(TimeSpan.Zero, limiter.Reserve("a", 50));
    }

    [Fact]
    public void Forgets_addresses_that_have_been_quiet()
    {
        var limiter = new RateLimiter(perSecond: 1, burst: 10, _time);
        for (var i = 0; i < 1000; i++)
            limiter.TryTake($"old{i}");
        _time.Advance(120);
        limiter.TryTake("new");
        Assert.Equal(1, limiter.Count);
    }

    [Theory]
    [InlineData("203.0.113.5", "203.0.113.5")]
    [InlineData("::ffff:203.0.113.5", "203.0.113.5")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::")] // one home owns a whole /64
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::")]
    public void Groups_addresses_that_belong_to_one_customer(string address, string group)
    {
        Assert.Equal(group, RateLimiter.GroupOf(IPAddress.Parse(address)));
    }
}
