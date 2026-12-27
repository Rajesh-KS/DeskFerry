using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Core.Tests;

public class PasswordGuardTests
{
    private readonly ManualTime _time = new();
    private readonly PasswordGuard _guard;

    public PasswordGuardTests() => _guard = new PasswordGuard(_time);

    private void Wrong(int times)
    {
        for (var i = 0; i < times; i++)
            _guard.Wrong();
    }

    [Fact]
    public void Four_wrong_tries_leave_one_and_keep_the_password()
    {
        var password = _guard.Password;
        Assert.Equal(5, _guard.TriesLeft);
        Wrong(4);
        Assert.Equal(1, _guard.TriesLeft);
        Assert.False(_guard.IsBlocked);
        Assert.Equal(password, _guard.Password);
    }

    [Fact]
    public void The_fifth_wrong_try_blocks_for_five_minutes_and_changes_the_password()
    {
        var password = _guard.Password;
        Wrong(5);
        Assert.True(_guard.IsBlocked);
        Assert.Equal(0, _guard.TriesLeft);
        Assert.NotEqual(password, _guard.Password);

        _time.Advance(299);
        Assert.True(_guard.IsBlocked);
        _time.Advance(2);
        Assert.False(_guard.IsBlocked);
        Assert.Equal(5, _guard.TriesLeft);
    }

    [Fact]
    public void A_password_works_once()
    {
        var password = _guard.Password;
        Wrong(3);
        _guard.Right();
        Assert.NotEqual(password, _guard.Password);
        Assert.Equal(5, _guard.TriesLeft);
    }

    [Fact]
    public void The_owner_can_make_a_new_password_and_lift_the_block()
    {
        Wrong(5);
        var password = _guard.Password;
        _guard.Renew();
        Assert.False(_guard.IsBlocked);
        Assert.Equal(5, _guard.TriesLeft);
        Assert.NotEqual(password, _guard.Password);
    }

    [Fact]
    public void Says_when_the_password_changes()
    {
        var changes = 0;
        _guard.Changed += () => changes++;
        _guard.Renew();
        _guard.Right();
        Assert.Equal(2, changes);
    }
}
