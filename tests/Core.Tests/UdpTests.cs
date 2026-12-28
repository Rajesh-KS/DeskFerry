using System.Net;
using System.Security.Cryptography;
using DeskFerry.Core.Direct;
using Xunit;

namespace DeskFerry.Core.Tests;

public class UdpTests
{
    [Fact]
    public void The_mirror_answers_only_questions_and_never_with_more_bytes()
    {
        var nonce = RandomNumberGenerator.GetBytes(16);
        var question = AddressMirror.Ask(nonce);
        var from = new IPEndPoint(IPAddress.Parse("203.0.113.9"), 40_000);
        var reply = AddressMirror.Answer(question, from)!;
        Assert.True(reply.Length < question.Length);
        Assert.Equal(from, AddressMirror.Read(reply, nonce));
        Assert.Null(AddressMirror.Read(reply, RandomNumberGenerator.GetBytes(16)));
        Assert.Null(AddressMirror.Read(question, nonce));
        Assert.Null(AddressMirror.Answer(question.AsSpan(1), from));
        Assert.Null(AddressMirror.Answer(new byte[48], from));
        Assert.Null(AddressMirror.Answer(reply, from)); // two mirrors never talk to each other
    }

    [Fact]
    public void A_public_server_can_tell_the_address_too()
    {
        // Values of RFC 5769, 2.2 and 2.3: the same transaction, answered over IPv4 and IPv6.
        var number = Convert.FromHexString("B7E7A701BC34D686FA87DFAE");
        var question = Stun.Ask(number);
        Assert.Equal("000100002112A442B7E7A701BC34D686FA87DFAE", Convert.ToHexString(question));
        const string attribute4 = "002000080001A147E112A643", attribute6 = "002000140002A1470113A9FAA5D3F179BC25F4B5BED2B9D9";
        const string unknownFirst = "8022000B7465737420766563746F7220";
        Assert.Equal(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 32853), Stun.Read(Reply(unknownFirst + attribute4), number));
        Assert.Equal(new IPEndPoint(IPAddress.Parse("2001:db8:1234:5678:11:2233:4455:6677"), 32853), Stun.Read(Reply(attribute6), number));

        Assert.Null(Stun.Read(Reply(attribute4), new byte[12])); // for another question
        Assert.Null(Stun.Read(Reply(attribute4)[..^1], number));
        Assert.Null(Stun.Read(Reply("0020FFFF0001"), number));
        Assert.Null(Stun.Read(Reply("00200002" + "0001"), number));
        Assert.Null(Stun.Read(Reply(unknownFirst), number));
        Assert.Null(Stun.Read(question, number));
        Assert.Null(Stun.Read([], number));

        static byte[] Reply(string attributes) => Convert.FromHexString($"0101{attributes.Length / 2:X4}2112A442B7E7A701BC34D686FA87DFAE{attributes}");
    }

    [Fact]
    public async Task A_link_works_over_real_sockets()
    {
        var (keyA, keyB) = (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        var (socketA, socketB) = (new UdpDatagrams(), new UdpDatagrams());
        await using var a = new DirectLink(socketA, keyA, keyB, [new(IPAddress.Loopback, 9), new(IPAddress.Loopback, socketB.Port)], 70_000);
        await using var b = new DirectLink(socketB, keyB, keyA, [new(IPAddress.Loopback, socketA.Port)], 70_000);
        Assert.True(await a.Ready.WaitAsync(TimeSpan.FromSeconds(10)) & await b.Ready.WaitAsync(TimeSpan.FromSeconds(10)));
        var data = RandomNumberGenerator.GetBytes(60_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var sending = Task.Run(async () =>
        {
            for (var i = 0; i < 1000; i++)
                Assert.True(await a.SendAsync(data));
        });
        for (var i = 0; i < 1000; i++)
            Assert.True((await b.ReceiveAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20)))!.AsSpan().SequenceEqual(data));
        await sending;
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{60 / watch.Elapsed.TotalSeconds:0} MB/s");
    }
}
