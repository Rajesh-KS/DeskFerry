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
