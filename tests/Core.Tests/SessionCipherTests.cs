using System.Security.Cryptography;
using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Core.Tests;

public class SessionCipherTests
{
    private static readonly byte[] KeyA = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
    private static readonly byte[] KeyB = Enumerable.Range(100, 32).Select(i => (byte)i).ToArray();
    private readonly SessionCipher _a = new(sendKey: KeyA, receiveKey: KeyB);
    private readonly SessionCipher _b = new(sendKey: KeyB, receiveKey: KeyA);

    // Computed with another library (Python cryptography). An Android app must get the same bytes.
    [Fact]
    public void Produces_the_documented_bytes()
    {
        Assert.Equal("66D9D9B2DA0E0C4679F3A82524F5E0499271E16F30", Convert.ToHexString(_a.Encrypt("hello"u8)));
        Assert.Equal("367EF8288831557408E102950A16E26A", Convert.ToHexString(_a.Encrypt([])));
        Assert.Equal("BD19470FD061587A8F09DDD4B3CA90510372512EFA", Convert.ToHexString(_a.Encrypt("third"u8)));
    }

    [Fact]
    public void Both_directions_work_at_the_same_time()
    {
        var toB = _a.Encrypt("to b"u8);
        var toA = _b.Encrypt("to a"u8);
        Assert.Equal("to a"u8.ToArray(), _a.Decrypt(toA));
        Assert.Equal("to b"u8.ToArray(), _b.Decrypt(toB));
        Assert.Equal("again"u8.ToArray(), _b.Decrypt(_a.Encrypt("again"u8)));
    }

    [Fact]
    public void Every_changed_byte_is_noticed()
    {
        var good = _a.Encrypt("secret"u8);
        for (var i = 0; i < good.Length; i++)
        {
            var bad = (byte[])good.Clone();
            bad[i] ^= 1;
            Assert.Throws<TamperedException>(() => new SessionCipher(KeyB, KeyA).Decrypt(bad));
        }
    }

    [Fact]
    public void A_message_cannot_be_repeated()
    {
        var message = _a.Encrypt("click"u8);
        _b.Decrypt(message);
        Assert.Throws<TamperedException>(() => _b.Decrypt(message));
    }

    [Fact]
    public void A_missing_message_is_noticed()
    {
        _a.Encrypt("dropped on the way"u8);
        var second = _a.Encrypt("second"u8);
        Assert.Throws<TamperedException>(() => _b.Decrypt(second));
    }

    [Fact]
    public void A_message_cannot_be_sent_back_to_its_sender()
    {
        var message = _a.Encrypt("hello"u8);
        Assert.Throws<TamperedException>(() => _a.Decrypt(message));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public void Too_short_is_not_a_crash(int length)
    {
        Assert.Throws<TamperedException>(() => _b.Decrypt(RandomNumberGenerator.GetBytes(length)));
    }

    [Fact]
    public void After_one_bad_message_nothing_more_is_accepted()
    {
        var first = _a.Encrypt("first"u8);
        Assert.Throws<TamperedException>(() => _b.Decrypt(new byte[20]));
        Assert.Throws<TamperedException>(() => _b.Decrypt(first));
    }
}
