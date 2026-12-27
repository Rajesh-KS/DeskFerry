using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Lan;
using Xunit;

namespace DeskFerry.Core.Tests;

public class LanTests
{
    private const string Fingerprint = "00112233445566778899AABBCCDDEEFF00112233445566778899AABBCCDDEEFF";
    private static readonly DeviceId Mine = new(123_456_789), Other = new(987_654_321);
    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(400);

    [Fact]
    public void Questions_and_answers_have_the_documented_bytes()
    {
        var nonce = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        var question = LanMessages.Ask(nonce, Mine);
        Assert.Equal("444666696E644944" + "000102030405060708090A0B0C0D0E0F" + "075BCD15" + new string('0', 72), Convert.ToHexString(question));
        var answer = LanMessages.Answer(question, Mine, 7443, Fingerprint)!;
        Assert.Equal("4446686572656D65" + "000102030405060708090A0B0C0D0E0F" + "1D13" + Fingerprint, Convert.ToHexString(answer));
        Assert.True(answer.Length <= question.Length);
        Assert.Equal((7443, Fingerprint), LanMessages.Read(answer, nonce));

        Assert.Null(LanMessages.Answer(question, Other, 7443, Fingerprint)); // someone else is wanted
        Assert.Null(LanMessages.Answer(question.AsSpan(1), Mine, 7443, Fingerprint));
        Assert.Null(LanMessages.Answer(answer, Mine, 7443, Fingerprint)); // two PCs never talk in circles
        Assert.Null(LanMessages.Read(answer, new byte[16]));
        Assert.Null(LanMessages.Read(answer.AsSpan(1), nonce));
        Assert.Null(LanMessages.Read(question, nonce));
    }

    [Fact]
    public async Task A_pc_is_found_by_its_id()
    {
        var (portA, portB) = (FreePort(), FreePort());
        var finder = new LocalNetwork(portA, [new(IPAddress.Loopback, portA), new(IPAddress.Loopback, portB)]);
        using var a = finder.Announce(Mine, 7001, Fingerprint);
        using var b = new LocalNetwork(portB, []).Announce(Other, 7002, Fingerprint);

        Assert.Equal(new ServerAddress("127.0.0.1", 7001, Fingerprint), await finder.FindAsync(Mine, Soon));
        Assert.Equal(new ServerAddress("127.0.0.1", 7002, Fingerprint), await finder.FindAsync(Other, Soon));
        Assert.Null(await finder.FindAsync(new DeviceId(111_111_111), Soon));
        a.Dispose();
        Assert.Null(await finder.FindAsync(Mine, Soon));
    }

    [Fact]
    public async Task An_answer_with_another_number_is_ignored()
    {
        using var liar = new UdpDatagrams();
        var finder = new LocalNetwork(liar.Port, [new(IPAddress.Loopback, liar.Port)]);
        var finding = finder.FindAsync(Mine, Soon);
        var (question, from) = (await liar.ReceiveAsync())!.Value;
        var wrong = LanMessages.Answer(LanMessages.Ask(RandomNumberGenerator.GetBytes(16), Mine), Mine, 1, Fingerprint)!;
        await liar.SendAsync(wrong, from);
        await liar.SendAsync([1, 2, 3], from);
        Assert.Null(await finding);
    }

    [Fact]
    public async Task Two_programs_on_one_pc_can_both_be_found()
    {
        // The app and the service for the locked PC. A broadcast reaches both, if the system has a network.
        var port = FreePort();
        var network = new LocalNetwork(port);
        using var app = network.Announce(Mine, 7001, Fingerprint);
        using var service = network.Announce(Other, 7002, Fingerprint);
        if (!LocalNetwork.HasBroadcast)
            return;
        Assert.Equal(7001, (await network.FindAsync(Mine, TimeSpan.FromSeconds(2)))?.Port);
        Assert.Equal(7002, (await network.FindAsync(Other, TimeSpan.FromSeconds(2)))?.Port);
    }

    private static int FreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }
}
