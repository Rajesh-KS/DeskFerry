using System.Net;
using System.Threading.Channels;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using DeskFerry.Core.Session;
using Xunit;

namespace DeskFerry.Core.Tests;

/// <summary>Two PCs with a password check, a pretended server and a pretended network.</summary>
public class DirectPathTests
{
    private sealed class Pc
    {
        public SecureSession Secure = null!;
        public SessionRoute Route = null!;
        public DirectPath Path = null!;
        public Channel<string> Got { get; } = Channel.CreateUnbounded<string>();
        public TaskCompletionSource Open { get; } = new();
        public Exception? Problem;
        public int Answers; // sends one back for each message, from inside the handler
    }

    private sealed class Network(BadNetwork network, IPEndPoint mine, IPEndPoint told) : IDirectNetwork
    {
        public Task<(IDatagrams Socket, IPEndPoint[] Addresses)?> OpenAsync(CancellationToken stop) =>
            Task.FromResult<(IDatagrams, IPEndPoint[])?>((network.Open(mine), [told]));
    }

    private sealed class World
    {
        public BadNetwork Network { get; } = new();
        public Pc Controller { get; } = new();
        public Pc Host { get; } = new();
        public int Relayed;
        public Func<byte[], byte[]?> Server { get; set; } = b => b;

        public async Task<World> Start(bool canReach = true)
        {
            var guard = new PasswordGuard(TimeProvider.System);
            var context = new SessionContext(7, SessionMode.RemoteControl, new DeviceId(111_111_111), new DeviceId(222_222_222));
            var (toHost, toController) = (Channel.CreateUnbounded<byte[]>(), Channel.CreateUnbounded<byte[]>());
            Make(Controller, toHost, send => SecureSession.ForController(context, send), BadNetwork.At(1), canReach, isHost: false);
            Make(Host, toController, send => SecureSession.ForHost(context, guard, send), BadNetwork.At(2), canReach, isHost: true);
            _ = Carry(toHost, Host);
            _ = Carry(toController, Controller);
            await Controller.Secure.TryPasswordAsync(guard.Password);
            await Controller.Open.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Host.Open.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Controller.Path.Start();
            Host.Path.Start();
            return this;
        }

        private void Make(Pc pc, Channel<byte[]> relay, Func<Func<byte[], ValueTask<bool>>, SecureSession> open, IPEndPoint address, bool canReach, bool isHost)
        {
            pc.Route = new SessionRoute(m =>
            {
                Interlocked.Increment(ref Relayed);
                if (Server(m) is { } passed)
                    relay.Writer.TryWrite(passed);
                return ValueTask.FromResult(true);
            }, m => Deliver(pc, m));
            pc.Secure = open(pc.Route.SendAsync);
            pc.Path = new DirectPath(pc.Secure, pc.Route, new Network(Network, address, canReach ? address : BadNetwork.At(200)), isHost,
                new DirectTimes { Search = TimeSpan.FromSeconds(2), Silence = TimeSpan.FromSeconds(3) });
        }

        private static async Task Carry(Channel<byte[]> relay, Pc to)
        {
            await foreach (var message in relay.Reader.ReadAllAsync())
                await to.Route.ReceiveRelayedAsync(message);
        }

        private static async Task Deliver(Pc pc, byte[] bytes)
        {
            try
            {
                switch (await pc.Secure.ReceiveAsync(bytes))
                {
                    case Opened:
                        pc.Open.SetResult();
                        break;
                    case Plain plain when SessionMessage.Decode(plain.Bytes) is { } message:
                        if (message is Chat chat)
                        {
                            pc.Got.Writer.TryWrite(chat.Text);
                            if (Interlocked.Decrement(ref pc.Answers) >= 0)
                                await pc.Secure.SendAsync(new Chat("answer to " + chat.Text).Encode());
                        }
                        else
                        {
                            pc.Path.Handle(message);
                        }

                        break;
                }
            }
            catch (Exception e)
            {
                pc.Problem = e;
            }
        }

        public async Task Until(Func<bool> condition)
        {
            for (var end = DateTime.UtcNow.AddSeconds(15); !condition(); await Task.Delay(10))
                if (DateTime.UtcNow > end)
                    throw new TimeoutException($"{Controller.Problem} {Host.Problem}");
        }

        public async ValueTask End()
        {
            await Controller.Path.DisposeAsync();
            await Host.Path.DisposeAsync();
        }
    }

    private static async Task Say(Pc from, int first, int count, int size = 0)
    {
        for (var i = first; i < first + count; i++)
            Assert.True(await from.Secure.SendAsync(new Chat($"{i}" + new string(' ', size)).Encode()));
    }

    private static async Task Hear(Pc at, int first, int count)
    {
        for (var i = first; i < first + count; i++)
            Assert.Equal($"{i}", (await at.Got.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20))).TrimEnd());
    }

    [Fact]
    public async Task The_session_changes_to_the_direct_way_while_it_is_used()
    {
        var world = await new World().Start();
        var talking = Task.WhenAll(Say(world.Controller, 0, 3000, 100), Say(world.Host, 0, 3000, 100), Hear(world.Host, 0, 3000), Hear(world.Controller, 0, 3000));
        await world.Until(() => world.Controller.Route.IsDirect && world.Host.Route.IsDirect);
        await talking;
        var relayed = world.Relayed;
        await Say(world.Controller, 3000, 200);
        await Hear(world.Host, 3000, 200);
        Assert.Equal(relayed, world.Relayed); // the server sees nothing more
        await world.End();
    }

    [Fact]
    public async Task Without_a_direct_way_the_server_goes_on()
    {
        var world = await new World().Start(canReach: false);
        await Task.Delay(2500);
        Assert.False(world.Controller.Route.IsDirect || world.Host.Route.IsDirect);
        await Say(world.Controller, 0, 50);
        await Hear(world.Host, 0, 50);
        await world.End();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task When_the_direct_way_breaks_nothing_is_lost_or_repeated(int round)
    {
        var world = await new World().Start();
        world.Network.Loss = 0.05;
        await world.Until(() => world.Controller.Route.IsDirect && world.Host.Route.IsDirect);
        world.Host.Answers = 100; // sent from inside the handler, where waiting would block everything
        var hearing = Hear(world.Host, 0, 400);
        var sending = Task.Run(async () =>
        {
            await Say(world.Controller, 0, 200, 3000);
            await Task.Delay(20 * round);
            world.Network.IsCut = true;
            await Say(world.Controller, 200, 200, 3000); // while the link is dying
        });
        await sending;
        await hearing;
        for (var i = 0; i < 100; i++)
            Assert.Equal($"answer to {i}", (await world.Controller.Got.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20))).TrimEnd());
        await world.Until(() => !world.Controller.Route.IsDirect && !world.Host.Route.IsDirect);
        await Say(world.Host, 0, 50);
        await Hear(world.Controller, 0, 50);
        Assert.Null(world.Host.Problem);
        Assert.Null(world.Controller.Problem);
        await world.End();
    }

    [Fact]
    public async Task The_server_cannot_invent_a_broken_link()
    {
        var world = await new World().Start();
        await world.Until(() => world.Controller.Route.IsDirect && world.Host.Route.IsDirect);
        var invented = new byte[41];
        invented[0] = SessionRoute.Resume;
        await world.Host.Route.ReceiveRelayedAsync(invented);
        await world.Host.Route.ReceiveRelayedAsync([SessionRoute.Resume]);
        await Say(world.Controller, 0, 20);
        await Hear(world.Host, 0, 20);
        Assert.True(world.Host.Route.IsDirect);
        await world.End();
    }

    [Fact]
    public async Task A_switch_without_a_link_breaks_the_rules()
    {
        var world = await new World().Start(canReach: false);
        await world.Until(() => world.Relayed > 5);
        var secure = SecureSession.ForController(new SessionContext(1, SessionMode.ChatOnly, new DeviceId(111_111_111), new DeviceId(222_222_222)), _ => ValueTask.FromResult(true));
        var route = new SessionRoute(_ => ValueTask.FromResult(true), _ => Task.CompletedTask);
        var path = new DirectPath(secure, route, new Network(world.Network, BadNetwork.At(9), BadNetwork.At(9)), isHost: false);
        Assert.Throws<ProtocolException>(() => path.Handle(new DirectSwitch()));
        await world.End();
    }
}
