using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Server.Tests;

/// <summary>
/// The real client against the server in the folder "cloud". It runs only if DESKFERRY_CLOUD has its address,
/// for example ws://127.0.0.1:8787/#test-server-password after "npx wrangler dev --var SERVER_KEY:test-server-password".
/// </summary>
public class CloudTests
{
    private static ServerAddress? Server => ServerAddress.TryParse(Environment.GetEnvironmentVariable("DESKFERRY_CLOUD"), out var address) ? address : null;

    private static Connect Call(DeviceId target, Access access = Access.Ask) => new(target, SessionMode.RemoteControl, "Test PC é", access);

    private static async Task<uint> Join(TestDevice controller, TestDevice host)
    {
        await controller.Client.SendAsync(Call(host.OwnId));
        var session = (await host.Next<Incoming>()).Session;
        Assert.Equal(new ConnectPending(session, host.OwnId), await controller.Next<ConnectPending>());
        await host.Client.SendAsync(new Answer(session, AnswerKind.Yes));
        Assert.Equal(new SessionStarted(session, controller.OwnId, SessionRole.Host), await host.Next<SessionStarted>());
        Assert.Equal(new SessionStarted(session, host.OwnId, SessionRole.Controller), await controller.Next<SessionStarted>());
        return session;
    }

    private static async Task<TestDevice> Online(DeviceKey? key = null)
    {
        var device = new TestDevice(Server!, key);
        Assert.Equal(DeviceId.For(device.Key.PublicKey, 0), await device.Online());
        return device;
    }

    [Fact]
    public async Task Two_pcs_connect_by_id_and_exchange_a_message_both_ways()
    {
        if (Server is null)
            return;
        await using var controller = await Online();
        await using var host = await Online();
        await controller.Client.SendAsync(Call(host.OwnId, Access.Password));
        var incoming = await host.Next<Incoming>();
        Assert.Equal(new Incoming(incoming.Session, controller.OwnId, SessionMode.RemoteControl, "Test PC é", Access.Password), incoming);
        await controller.Client.SendAsync(new Data(incoming.Session, [1])); // too early, never arrives
        await host.Client.SendAsync(new Answer(incoming.Session, AnswerKind.Yes));
        await host.Next<SessionStarted>();
        await controller.Next<SessionStarted>();

        await controller.Client.SendAsync(new Data(incoming.Session, Encoding.UTF8.GetBytes("नमस्ते")));
        await host.Client.SendAsync(new Data(incoming.Session, []));
        Assert.Equal("नमस्ते", Encoding.UTF8.GetString((await host.Next<Data>()).Bytes));
        Assert.Empty((await controller.Next<Data>()).Bytes);
        await controller.Client.SendAsync(new EndSession(incoming.Session));
        Assert.Equal(new SessionEnded(incoming.Session, EndReason.Ended), await host.Next<SessionEnded>());
        Assert.Equal(new SessionEnded(incoming.Session, EndReason.Ended), await controller.Next<SessionEnded>());

        await Join(host, controller); // both are free again, the other way round
    }

    [Fact]
    public async Task Everything_arrives_in_order_and_unchanged()
    {
        if (Server is null)
            return;
        await using var controller = await Online();
        await using var host = await Online();
        var session = await Join(controller, host);
        var pieces = Enumerable.Range(0, 200).Select(i => RandomNumberGenerator.GetBytes(i % 7 == 0 ? Data.MaxBytes : 1 + i * 37)).ToList();
        var back = Task.Run(async () =>
        {
            foreach (var piece in pieces)
                await host.Client.SendAsync(new Data(session, piece));
        });
        foreach (var piece in pieces)
            Assert.True(await controller.Client.SendAsync(new Data(session, piece)));
        foreach (var piece in pieces)
        {
            Assert.Equal(piece, (await host.Next<Data>()).Bytes);
            Assert.Equal(piece, (await controller.Next<Data>()).Bytes);
        }

        await back;
    }

    [Fact]
    public async Task It_knows_who_is_online_and_why_a_call_fails()
    {
        if (Server is null)
            return;
        await using var a = await Online();
        await using var b = await Online();
        await using var c = await Online();
        Assert.Equal(Availability.Online, await a.Client.CheckAsync(b.OwnId));
        Assert.Equal(Availability.Offline, await a.Client.CheckAsync(new DeviceId(100_000_001)));

        Assert.Equal(ConnectFailure.Offline, await Failure(a, new DeviceId(100_000_001)));
        Assert.Equal(ConnectFailure.OwnId, await Failure(a, a.OwnId));
        var session = await Join(b, c);
        Assert.Equal(ConnectFailure.Busy, await Failure(a, b.OwnId));
        await b.Client.SendAsync(new EndSession(session));
        await c.Next<SessionEnded>();

        foreach (var (answer, reason) in new[] { (AnswerKind.No, ConnectFailure.Declined), (AnswerKind.Busy, ConnectFailure.Busy) })
        {
            await a.Client.SendAsync(Call(b.OwnId));
            await b.Client.SendAsync(new Answer((await b.Next<Incoming>()).Session, answer));
            Assert.Equal(new ConnectFailed(b.OwnId, reason), await a.Next<ConnectFailed>());
        }

        await a.Client.SendAsync(Call(b.OwnId));
        await b.Next<Incoming>();
        await b.DisposeAsync(); // leaves while it is asked
        Assert.Equal(ConnectFailure.Offline, (await a.Next<ConnectFailed>()).Reason);
        Assert.Equal(Availability.Offline, await a.Client.CheckAsync(b.OwnId));

        session = await Join(a, c);
        await c.DisposeAsync();
        Assert.Equal(new SessionEnded(session, EndReason.ConnectionLost), await a.Next<SessionEnded>());

        static async Task<ConnectFailure> Failure(TestDevice from, DeviceId target)
        {
            await from.Client.SendAsync(Call(target));
            return (await from.Next<ConnectFailed>()).Reason;
        }
    }

    [Fact]
    public async Task Nobody_answers_for_thirty_seconds()
    {
        if (Server is null)
            return;
        await using var controller = await Online();
        await using var host = await Online();
        await controller.Client.SendAsync(Call(host.OwnId));
        var session = (await host.Next<Incoming>()).Session;
        await Task.Delay(TimeSpan.FromSeconds(25));
        Assert.Equal(new ConnectFailed(host.OwnId, ConnectFailure.TimedOut), await controller.Next<ConnectFailed>());
        Assert.Equal(new SessionEnded(session, EndReason.TimedOut), await host.Next<SessionEnded>());
    }

    [Fact]
    public async Task The_same_device_opened_twice_does_not_fight_with_itself()
    {
        if (Server is null)
            return;
        await using var old = await Online();
        await using var current = await Online(old.Key);
        Assert.Equal(LinkProblem.Replaced, (await old.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);
        Assert.Equal(Availability.Online, await current.Client.CheckAsync(old.OwnId));
    }

    [Fact]
    public async Task A_connection_stays_alive_with_pings_that_wake_nobody()
    {
        if (Server is null)
            return;
        await using var device = new TestDevice(Server, options: new ClientOptions { WebPingEvery = TimeSpan.FromSeconds(1), WebSilenceLimit = TimeSpan.FromSeconds(3) });
        await device.Online();
        await Task.Delay(TimeSpan.FromSeconds(16)); // long enough for the server to fall asleep
        await using var other = await Online();
        Assert.Equal(Availability.Online, await other.Client.CheckAsync(device.OwnId));
        await Join(other, device); // it still knows who is who
    }

    [Fact]
    public async Task Only_those_who_know_the_password_of_the_server_can_use_it()
    {
        if (Server is null)
            return;
        foreach (var key in new[] { null, "", "wrong-server-password", Server.Key + " " + Server.Key })
        {
            await using var stranger = new TestDevice(Server with { Key = key });
            Assert.Equal(LinkProblem.WrongServerKey, (await stranger.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);
        }

        await using var friend = await Online();
    }

    [Fact]
    public async Task Liars_and_nonsense_are_refused()
    {
        if (Server is null)
            return;
        await using var liar = new TestDevice(Server, id: DeviceId.For(DeviceKey.Create().PublicKey, 0));
        Assert.Equal(LinkProblem.LoginFailed, (await liar.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);

        var key = DeviceKey.Create();
        var id = DeviceId.For(key.PublicKey, 0);
        var host = SHA256.HashData(Encoding.ASCII.GetBytes("other.example"));
        Assert.Equal(new Error(ErrorCode.WrongVersion), await Talk(new Hello(4, id, key.PublicKey)));
        Assert.Equal(new Error(ErrorCode.LoginFailed), await Talk(new Hello(5, id, key.PublicKey), c => new Proof(LoginProof.Create(key, id, c, host))));
        Assert.Equal(new Error(ErrorCode.LoginFailed), await Talk(new Hello(5, id, new byte[91]), _ => new Proof(new byte[64])));
        Assert.Equal(new Error(ErrorCode.Malformed), await Talk(new Hello(5, id, new byte[90])));
        Assert.Equal(new Error(ErrorCode.Malformed), await Talk(new StatusQuery(id)));
        Assert.Equal(new Error(ErrorCode.Malformed), await Talk(new Data(1, new byte[2000])));

        // After a login, too
        foreach (var bytes in new byte[][] { [99], [], [4, 1, 2, 3, 4], [36, 0, 0, 0, 1], [36, 0, 0, 0, 1, 3], [32, 7, 91, 205, 21, 9, 1], new byte[65_538] })
        {
            using var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("Authorization", $"Bearer {Server!.KeyProof}");
            await socket.ConnectAsync(Server.Web!, default);
            var frames = new WebFrames(socket);
            using var timeout = new CancellationTokenSource(Wait.Long);
            var own = DeviceKey.Create();
            var ownId = DeviceId.For(own.PublicKey, 0);
            await frames.WriteAsync(new Hello(5, ownId, own.PublicKey).Encode(), timeout.Token);
            var challenge = (Challenge)Message.Decode((await frames.ReadAsync(1000, timeout.Token))!.Value);
            await frames.WriteAsync(new Proof(LoginProof.Create(own, ownId, challenge.Nonce, SHA256.HashData(Encoding.ASCII.GetBytes(Server.Host)))).Encode(), timeout.Token);
            Assert.Equal(new Welcome(ownId), Message.Decode((await frames.ReadAsync(1000, timeout.Token))!.Value));
            await socket.SendAsync(bytes, WebSocketMessageType.Binary, true, timeout.Token);
            Assert.Equal(new Error(ErrorCode.Malformed), Message.Decode((await frames.ReadAsync(1000, timeout.Token))!.Value));
        }

        static async Task<Message?> Talk(Message first, Func<byte[], Message>? second = null)
        {
            using var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("Authorization", $"Bearer {Server!.KeyProof}");
            await socket.ConnectAsync(Server!.Web!, default);
            var frames = new WebFrames(socket);
            using var timeout = new CancellationTokenSource(Wait.Long);
            await frames.WriteAsync(first.Encode(), timeout.Token);
            var answer = await Read();
            if (second is not null)
            {
                await frames.WriteAsync(second(((Challenge)answer!).Nonce).Encode(), timeout.Token);
                answer = await Read();
            }

            Assert.Null(await frames.ReadAsync(FrameStream.MaxPayload, timeout.Token)); // and then it is closed
            return answer;

            async Task<Message?> Read() => await frames.ReadAsync(FrameStream.MaxPayload, timeout.Token) is { } frame ? Message.Decode(frame) : null;
        }
    }
}
