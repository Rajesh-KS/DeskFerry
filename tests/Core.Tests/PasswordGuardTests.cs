using DeskFerry.Core.Protocol;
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

    [Fact]
    public void The_access_password_stays_and_blocks_get_longer()
    {
        var guard = new PasswordGuard(_time, "stretched");
        foreach (var minutes in new[] { 5, 15, 45, 135, 240, 240 })
        {
            for (var i = 0; i < 5; i++)
                guard.Wrong();
            Assert.True(guard.IsBlocked);
            _time.Advance((minutes - 1) * 60);
            Assert.True(guard.IsBlocked);
            _time.Advance(61);
            Assert.False(guard.IsBlocked);
        }

        Assert.Equal("stretched", guard.Password);
        guard.Right();
        for (var i = 0; i < 5; i++)
            guard.Wrong();
        _time.Advance(301);
        Assert.False(guard.IsBlocked); // short again after the right password
    }
}

public class AccessPasswordTests
{
    [Theory]
    [InlineData("short", false)]
    [InlineData("987654321012", false)] // for example a phone number
    [InlineData("aaaaaaaaaaaaab", false)]
    [InlineData("मेरा घर नीला है 7", true)]
    [InlineData("correct horse battery", true)]
    public void Passwords_that_are_easy_to_guess_are_refused(string password, bool isGood)
    {
        Assert.Equal(isGood, AccessPassword.Problem(password) is null);
    }

    [Fact]
    public void A_suggested_password_is_good_and_never_the_same()
    {
        var passwords = Enumerable.Range(0, 50).Select(_ => AccessPassword.Create()).ToArray();
        Assert.Equal(50, passwords.Distinct().Count());
        Assert.True(passwords.All(p => AccessPassword.Problem(p) is null && p.Length == 19));
    }

    [Fact]
    public void The_saved_value_depends_on_password_and_pc_only()
    {
        var (pc, other) = (new DeviceId(111_111_111), new DeviceId(222_222_222));
        var saved = AccessPassword.Stretch("p\u00E9ter und paul", pc);
        Assert.Equal(64, saved.Length);
        Assert.Equal(saved, AccessPassword.Stretch("pe\u0301ter und paul", pc)); // the same letter, typed on another keyboard
        Assert.NotEqual(saved, AccessPassword.Stretch("p\u00E9ter und paul", other));
        Assert.NotEqual(saved, AccessPassword.Stretch("p\u00E9ter und paul ", pc));
    }
}
