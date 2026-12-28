using System.Diagnostics;
using System.Net;
using System.Text;
using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Server.Tests;

/// <summary>Real server, real clients, real TLS over the loopback network.</summary>
public class EndToEndTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private ServerOptions Options => new()
    {
        DataFolder = _folder.Path,
        Port = 0,
        ConnectionsPerMinute = 1000,
        NewDevicesPerHour = 1000,
    };

    private static ServerAddress AddressOf(RelayServer server, int? port = null) =>
        new("127.0.0.1", port ?? server.Port, server.Fingerprint);

    private static Connect Call(DeviceId target) => new(target, SessionMode.RemoteControl, "Test PC");

    private static async Task<uint> Join(TestDevice controller, TestDevice host, DeviceId hostId)
    {
        Assert.True(await controller.Client.SendAsync(Call(hostId)));
        var session = (await host.Next<Incoming>()).Session;
        await host.Client.SendAsync(new Answer(session, AnswerKind.Yes));
        await host.Next<SessionStarted>();
        await controller.Next<SessionStarted>();
        return session;
    }

    [Fact]
    public async Task Two_pcs_connect_by_id_and_exchange_a_message_both_ways()
    {
        await using var server = RelayServer.Start(Options);
        await using var controller = new TestDevice(AddressOf(server));
        await using var host = new TestDevice(AddressOf(server));
        var controllerId = await controller.Online();
        var hostId = await host.Online();

        await controller.Client.SendAsync(Call(hostId));
        var incoming = await host.Next<Incoming>();
        Assert.Equal(new Incoming(incoming.Session, controllerId, SessionMode.RemoteControl, "Test PC"), incoming);
        await host.Client.SendAsync(new Answer(incoming.Session, AnswerKind.Yes));

        Assert.Equal(new SessionStarted(incoming.Session, controllerId, SessionRole.Host), await host.Next<SessionStarted>());
        Assert.Equal(new SessionStarted(incoming.Session, hostId, SessionRole.Controller), await controller.Next<SessionStarted>());

        await controller.Client.SendAsync(new Data(incoming.Session, Encoding.UTF8.GetBytes("नमस्ते from the controller")));
        await host.Client.SendAsync(new Data(incoming.Session, Encoding.UTF8.GetBytes("Hello from the host")));
        Assert.Equal("नमस्ते from the controller", Encoding.UTF8.GetString((await host.Next<Data>()).Bytes));
        Assert.Equal("Hello from the host", Encoding.UTF8.GetString((await controller.Next<Data>()).Bytes));

        await controller.Client.SendAsync(new EndSession(incoming.Session));
        Assert.Equal(EndReason.Ended, (await host.Next<SessionEnded>()).Reason);
    }

    [Fact]
    public async Task Data_sent_before_the_host_accepts_never_arrives()
    {
        await using var server = RelayServer.Start(Options);
        await using var controller = new TestDevice(AddressOf(server));
        await using var host = new TestDevice(AddressOf(server));
        await controller.Online();
        await controller.Client.SendAsync(Call(await host.Online()));
        var session = (await host.Next<Incoming>()).Session;

        await controller.Client.SendAsync(new Data(session, [1]));
        Assert.Equal(Availability.Online, await controller.Client.CheckAsync(controller.OwnId)); // the server has handled it
        await host.Client.SendAsync(new Answer(session, AnswerKind.Yes));
        await controller.Next<SessionStarted>();
        await controller.Client.SendAsync(new Data(session, [2]));
        Assert.Equal(new byte[] { 2 }, (await host.Next<Data>()).Bytes);
    }

    [Fact]
    public async Task Status_shows_online_offline_and_unknown_ids()
    {
        await using var server = RelayServer.Start(Options);
        await using var me = new TestDevice(AddressOf(server));
        var other = new TestDevice(AddressOf(server));
        await me.Online();
        var otherId = await other.Online();

        Assert.Equal(Availability.Online, await me.Client.CheckAsync(otherId));
        await other.DisposeAsync();
        await Wait.Until(async () => await me.Client.CheckAsync(otherId) == Availability.Offline, "offline status");
        Assert.Equal(Availability.Offline, await me.Client.CheckAsync(new DeviceId(otherId.Value == 100_000_000 ? 100_000_001u : 100_000_000u)));
    }

    [Fact]
    public async Task Status_questions_are_limited_so_that_ids_cannot_be_scanned()
    {
        await using var server = RelayServer.Start(Options with { QueriesPerMinute = 3 });
        await using var me = new TestDevice(AddressOf(server));
        var id = await me.Online();
        for (var i = 0; i < 3; i++)
            Assert.Equal(Availability.Online, await me.Client.CheckAsync(id));
        Assert.Equal(Availability.TryLater, await me.Client.CheckAsync(id));
    }

    [Fact]
    public async Task Connection_requests_are_limited()
    {
        await using var server = RelayServer.Start(Options with { ConnectsPerMinute = 1 });
        await using var me = new TestDevice(AddressOf(server));
        var id = await me.Online();
        await me.Client.SendAsync(Call(id));
        Assert.Equal(ConnectFailure.OwnId, (await me.Next<ConnectFailed>()).Reason);
        await me.Client.SendAsync(Call(id));
        Assert.Equal(ConnectFailure.TooMany, (await me.Next<ConnectFailed>()).Reason);
    }

    [Fact]
    public async Task New_ids_are_limited_but_known_devices_still_get_in()
    {
        await using var server = RelayServer.Start(Options with { NewDevicesPerHour = 1 });
        var known = new TestDevice(AddressOf(server));
        var id = await known.Online();
        await known.DisposeAsync();

        await using var stranger = new TestDevice(AddressOf(server));
        Assert.Equal(LinkProblem.TooMany, (await stranger.Next<LinkChanged>(l => l.State == LinkState.Waiting)).Problem);

        await using var again = new TestDevice(AddressOf(server), known.Key);
        Assert.Equal(id, await again.Online());
    }

    [Fact]
    public async Task One_address_cannot_open_endless_connections()
    {
        await using var server = RelayServer.Start(Options with { MaxConnectionsPerAddress = 2 });
        await using var first = new TestDevice(AddressOf(server));
        await using var second = new TestDevice(AddressOf(server));
        await first.Online();
        await second.Online();
        await using var third = new TestDevice(AddressOf(server));
        await third.Next<LinkChanged>(l => l.State == LinkState.Waiting);

        await first.DisposeAsync(); // a place becomes free
        await third.Online();
    }

    [Fact]
    public async Task A_server_with_another_certificate_is_not_trusted()
    {
        await using var server = RelayServer.Start(Options);
        await using var device = new TestDevice(AddressOf(server) with { Fingerprint = new string('0', 64) });
        Assert.Equal(new LinkChanged(LinkState.Stopped, null, LinkProblem.NotTrusted),
            await device.Next<LinkChanged>(l => l.State != LinkState.Connecting));
    }

    [Fact]
    public async Task Without_a_pin_a_self_made_certificate_is_not_trusted()
    {
        await using var server = RelayServer.Start(Options);
        await using var device = new TestDevice(AddressOf(server) with { Fingerprint = null });
        Assert.Equal(LinkProblem.NotTrusted, (await device.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);
    }

    [Fact]
    public async Task The_same_device_opened_twice_does_not_fight_with_itself()
    {
        await using var server = RelayServer.Start(Options);
        await using var old = new TestDevice(AddressOf(server));
        var id = await old.Online();
        await using var current = new TestDevice(AddressOf(server), old.Key);
        Assert.Equal(id, await current.Online());

        Assert.Equal(LinkProblem.Replaced, (await old.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);
        Assert.Equal(Availability.Online, await current.Client.CheckAsync(id));
    }

    [Fact]
    public async Task After_a_server_restart_the_app_comes_back_with_the_same_id()
    {
        var server = RelayServer.Start(Options);
        await using var device = new TestDevice(AddressOf(server));
        var id = await device.Online();
        var port = server.Port;
        await server.DisposeAsync();
        await device.Next<LinkChanged>(l => l.State == LinkState.Waiting);

        await using var restarted = RelayServer.Start(Options with { Port = port });
        Assert.Equal(id, await device.Online());
    }

    [Fact]
    public async Task A_cut_cable_is_noticed_by_the_server_the_partner_and_the_app()
    {
        await using var server = RelayServer.Start(Options with { IdleTime = TimeSpan.FromSeconds(1.5) });
        using var cable = new Cable(server.Port);
        var quick = new ClientOptions
        {
            PingEvery = TimeSpan.FromSeconds(0.4),
            SilenceLimit = TimeSpan.FromSeconds(1.5),
            FirstRetry = TimeSpan.FromSeconds(4), // long enough to see the offline status in between
        };
        await using var watcher = new TestDevice(AddressOf(server), options: quick);
        await using var device = new TestDevice(AddressOf(server, cable.Port), options: quick);
        await watcher.Online();
        var id = await device.Online();
        await Join(watcher, device, id);

        await Task.Delay(2500); // pings keep a quiet connection alive
        Assert.Equal(Availability.Online, await watcher.Client.CheckAsync(id));

        cable.Cut();
        Assert.Equal(EndReason.ConnectionLost, (await watcher.Next<SessionEnded>()).Reason);
        Assert.Equal(Availability.Offline, await watcher.Client.CheckAsync(id));
        Assert.Equal(LinkProblem.Lost, (await device.Next<LinkChanged>(l => l.State == LinkState.Waiting)).Problem);
        Assert.Equal(id, await device.Online());
    }

    [Fact]
    public async Task A_slow_receiver_slows_the_sender_down_and_nothing_is_lost()
    {
        const int count = 400; // 25 MB
        await using var server = RelayServer.Start(Options with { BytesPerSecond = 1e9 });
        await using var controller = new TestDevice(AddressOf(server));
        await using var host = new TestDevice(AddressOf(server));
        await controller.Online();
        var session = await Join(controller, host, await host.Online());

        var hold = new TaskCompletionSource();
        host.HoldData = hold.Task;
        var sent = 0;
        var sending = Task.Run(async () =>
        {
            for (var i = 0; i < count; i++)
            {
                var bytes = new byte[Data.MaxBytes];
                BitConverter.TryWriteBytes(bytes, i);
                Assert.True(await controller.Client.SendAsync(new Data(session, bytes)));
                Interlocked.Increment(ref sent);
            }
        });

        await Task.Delay(2000);
        Assert.InRange(Volatile.Read(ref sent), 1, count / 2);

        hold.SetResult();
        for (var i = 0; i < count; i++)
            Assert.Equal(i, BitConverter.ToInt32((await host.Next<Data>()).Bytes));
        await sending;
    }

    [Fact]
    public async Task Relay_speed_is_limited_per_address()
    {
        await using var server = RelayServer.Start(Options with { BytesPerSecond = 500_000 });
        await using var controller = new TestDevice(AddressOf(server));
        await using var host = new TestDevice(AddressOf(server));
        await controller.Online();
        var session = await Join(controller, host, await host.Online());

        // The bucket holds one second of data. The rest must come at the limited speed.
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
            await controller.Client.SendAsync(new Data(session, new byte[50_000]));
        for (var i = 0; i < 20; i++)
            await host.Next<Data>();
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.8, 4);
    }

    [Fact]
    public async Task Nothing_works_before_login()
    {
        await using var server = RelayServer.Start(Options);
        await using var raw = await RawClient.Open(server.Port);
        await raw.Send(new StatusQuery(new DeviceId(123456789)));
        Assert.Equal(new Error(ErrorCode.Malformed), await raw.Read());
        Assert.Null(await raw.Read());
    }

    [Fact]
    public async Task A_wrong_signature_is_refused()
    {
        await using var server = RelayServer.Start(Options);
        await using var raw = await RawClient.Open(server.Port);
        var key = DeviceKey.Create().PublicKey;
        await raw.Send(new Hello(ProductInfo.ProtocolVersion, DeviceId.For(key, 0), key));
        Assert.IsType<Challenge>(await raw.Read());
        await raw.Send(new Proof(new byte[Proof.Size]));
        Assert.Equal(new Error(ErrorCode.LoginFailed), await raw.Read());
        Assert.Null(await raw.Read());
    }

    [Fact]
    public async Task An_id_of_another_key_is_refused()
    {
        await using var server = RelayServer.Start(Options);
        await using var liar = new TestDevice(AddressOf(server), id: DeviceId.For(DeviceKey.Create().PublicKey, 0));
        Assert.Equal(LinkProblem.LoginFailed, (await liar.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);
    }

    [Fact]
    public async Task If_two_keys_have_the_same_id_the_second_one_must_take_its_next()
    {
        // Real keys with the same ID are too rare to find in a test, so the server is told that it is taken.
        await using var server = RelayServer.Start(Options);
        var key = DeviceKey.Create();
        server.Registry.Register(DeviceId.For(key.PublicKey, 0), DeviceKey.Create().PublicKey);
        await using var first = new TestDevice(AddressOf(server), key);
        Assert.Equal(LinkProblem.IdTaken, (await first.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);
        await using var next = new TestDevice(AddressOf(server), key, id: DeviceId.For(key.PublicKey, 1));
        Assert.Equal(DeviceId.For(key.PublicKey, 1), await next.Online());
    }

    [Fact]
    public async Task The_server_of_one_pc_leads_only_to_that_pc()
    {
        var owner = DeviceKey.Create();
        var id = DeviceId.For(owner.PublicKey, 0);
        await using var server = RelayServer.Start(Options with { DataFolder = null, Owner = (id, owner.PublicKey) });
        await using var home = new TestDevice(AddressOf(server), owner);
        await using var a = new TestDevice(AddressOf(server));
        await using var b = new TestDevice(AddressOf(server));
        await home.Online();
        await a.Online();
        var other = await b.Online();

        Assert.Equal(Availability.Offline, await a.Client.CheckAsync(other));
        await a.Client.SendAsync(Call(other));
        Assert.Equal(ConnectFailure.Offline, (await a.Next<ConnectFailed>()).Reason);
        await home.Client.SendAsync(Call(other));
        Assert.Equal(ConnectFailure.Offline, (await home.Next<ConnectFailed>()).Reason);
        await Join(a, home, id);
    }

    [Fact]
    public async Task A_host_can_say_that_it_is_busy()
    {
        await using var server = RelayServer.Start(Options);
        await using var controller = new TestDevice(AddressOf(server));
        await using var host = new TestDevice(AddressOf(server));
        await controller.Online();
        await controller.Client.SendAsync(Call(await host.Online()));
        await host.Client.SendAsync(new Answer((await host.Next<Incoming>()).Session, AnswerKind.Busy));
        Assert.Equal(ConnectFailure.Busy, (await controller.Next<ConnectFailed>()).Reason);
    }

    [Fact]
    public async Task A_client_for_one_visit_does_not_come_back()
    {
        var server = RelayServer.Start(Options);
        await using var visitor = new TestDevice(AddressOf(server), options: new ClientOptions { Once = true });
        await visitor.Online();
        await server.DisposeAsync();
        Assert.Equal(LinkProblem.Lost, (await visitor.Next<LinkChanged>(l => l.State == LinkState.Stopped)).Problem);
    }

    [Fact]
    public async Task An_app_with_another_protocol_version_is_told_so()
    {
        await using var server = RelayServer.Start(Options);
        await using var raw = await RawClient.Open(server.Port);
        await raw.Send(new Hello(999, new DeviceId(123456789), DeviceKey.Create().PublicKey));
        Assert.Equal(new Error(ErrorCode.WrongVersion), await raw.Read());
    }

    [Theory]
    [InlineData("00000000")] // empty frame
    [InlineData("7FFFFFFF28")] // 2 GB
    [InlineData("0000000163")] // unknown type
    [InlineData("0000000204" + "00")] // a server message
    [InlineData("000000052400000001")] // Answer without its last byte
    public async Task A_broken_client_is_dropped_and_others_do_not_notice(string bytes)
    {
        await using var server = RelayServer.Start(Options);
        await using var good = new TestDevice(AddressOf(server));
        var id = await good.Online();

        await using var bad = await RawClient.Open(server.Port);
        await bad.Login(DeviceKey.Create());
        await bad.SendBytes(bytes);
        Assert.Equal(new Error(ErrorCode.Malformed), await bad.Read());
        Assert.Null(await bad.Read());
        Assert.Equal(Availability.Online, await good.Client.CheckAsync(id));
    }

    [Fact]
    public async Task A_client_that_never_logs_in_is_dropped()
    {
        await using var server = RelayServer.Start(Options with { LoginTime = TimeSpan.FromSeconds(1) });
        await using var raw = await RawClient.Open(server.Port);
        var clock = Stopwatch.StartNew();
        Assert.Null(await raw.Read());
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.5, 8);
    }

    [Fact]
    public async Task A_client_that_asks_but_never_reads_is_dropped()
    {
        await using var server = RelayServer.Start(Options);
        await using var greedy = await RawClient.Open(server.Port);
        await using var watcher = new TestDevice(AddressOf(server));
        var id = await greedy.Login(DeviceKey.Create());
        await watcher.Online();

        var flood = Task.Run(async () =>
        {
            try
            {
                while (true)
                    await greedy.Send(new Ping());
            }
            catch (IOException)
            {
                // dropped
            }
        });
        await Wait.Until(async () => await watcher.Client.CheckAsync(id) == Availability.Offline, "the greedy client to go");
        await flood.WaitAsync(Wait.Long);
    }

    [Fact]
    public async Task The_log_has_ids_but_no_addresses_or_keys()
    {
        var log = new StringBuilder();
        await using (var server = RelayServer.Start(Options, line => { lock (log) log.AppendLine(line); }))
        await using (var device = new TestDevice(AddressOf(server)))
            Assert.Contains((await device.Online()).ToString(), log.ToString());
        Assert.DoesNotContain("127.0.0.1", log.ToString());
        Assert.DoesNotContain("MFkw", log.ToString());
    }
}

public class MirrorTests
{
    [Fact]
    public async Task The_server_tells_an_app_its_address()
    {
        using var folder = new TempFolder();
        await using var server = RelayServer.Start(new ServerOptions { Port = 0, DataFolder = folder.Path });
        var network = new UdpNetwork(new ServerAddress("127.0.0.1", server.Port, null));
        var (socket, addresses) = (await network.OpenAsync(CancellationToken.None))!.Value;
        var port = ((UdpDatagrams)socket).Port;
        Assert.True(addresses.Contains(new IPEndPoint(IPAddress.Loopback, port))); // as the server sees it
        Assert.True(addresses.Length <= 8 && addresses.All(a => a.Port == port));
        socket.Dispose();
    }

    [Fact]
    public async Task Without_an_answer_the_own_addresses_are_enough()
    {
        var network = new UdpNetwork(new ServerAddress("127.0.0.1", 9, null));
        if (await network.OpenAsync(CancellationToken.None) is var (socket, addresses))
        {
            Assert.True(!addresses.Any(a => IPAddress.IsLoopback(a.Address)));
            socket.Dispose();
        }
    }
}
