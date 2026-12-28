using System.IO;
using System.Net;
using System.Net.Sockets;
using DeskFerry.App;
using DeskFerry.Core;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Lan;
using DeskFerry.Core.Security;
using DeskFerry.Core.Tests;
using DeskFerry.Server;
using DeskFerry.Server.Tests;
using Xunit;

namespace DeskFerry.App.Tests;

/// <summary>PCs in the same network need nobody else, and no PC ever depends on a third one.</summary>
public class NetworkTests : IAsyncLifetime
{
    private readonly TempFolder _folder = new();
    private readonly List<MainViewModel> _apps = [];
    private readonly Dictionary<MainViewModel, Lock> _uis = [];
    private readonly IPEndPoint[] _network = [.. Enumerable.Range(0, 4).Select(_ => new IPEndPoint(IPAddress.Loopback, FreePort()))];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var app in _apps)
            await app.DisposeAsync();
        _folder.Dispose();
    }

    /// <param name="place">Each PC of the pretended network has its own port here, because they share one address.</param>
    private async Task<MainViewModel> Start(int place, RelayServer? internet = null, DeviceKey? key = null, bool isInNetwork = true, string? server = null)
    {
        var ui = new Lock();
        var app = new MainViewModel(key ?? DeviceKey.Create(), new AppSettings(_folder.File($"pc{_apps.Count}")), new AppDevices($"PC {place}", _folder.File("received"), () => new FakeScreen(), new FakeCodec(), new FakeVideo(),
            new FakeInput(), new FakeClipboard(), new FakeSound(), server => new UdpNetwork(server), new FakeSecrets(), new FakeStartup())
        {
            Network = isInNetwork ? new LanFinder(_network[place].Port, _network) : null,
        }, action =>
        {
            lock (ui)
                action();
            return Task.CompletedTask;
        });
        _apps.Add(app);
        _uis[app] = ui;
        server ??= internet is null ? null : $"127.0.0.1:{internet.Port}#{internet.Fingerprint}";
        app.ServerCode = server ?? "";
        await (server is null ? app.StartAsync() : app.SaveServerAsync());
        if (server is not null)
            await Until(app, a => a.IsOnline, "online");
        return app;
    }

    private RelayServer Internet() => RelayServer.Start(new ServerOptions { DataFolder = null, Port = 0, ConnectionsPerMinute = 1000, NewDevicesPerHour = 1000 });

    /// <summary>In the app only the UI thread looks at the view model. Here the lock stands for it.</summary>
    private bool Look(MainViewModel app, Func<MainViewModel, bool> condition)
    {
        lock (_uis[app])
            return condition(app);
    }

    private async Task Until(MainViewModel app, Func<MainViewModel, bool> condition, string what)
    {
        try
        {
            await Wait.Until(() => Task.FromResult(Look(app, condition)), what);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Waited too long for: {what}. {string.Join(" | ", _apps.Select(a => $"{a.MyId}: {a.Stage}, {a.LinkText}, \"{a.Notice}\""))}");
        }
    }

    private async Task Connect(MainViewModel controller, MainViewModel host)
    {
        controller.PartnerId = host.MyId;
        await controller.ConnectAsync();
        await Until(host, a => a.Stage == Stage.Asked, "the question");
        Assert.Equal(controller.MyId, host.PeerId);
        await host.AcceptAsync();
        await Until(controller, a => a.Stage == Stage.Verifying, "the question for the password");
        controller.PasswordInput = host.Password;
        await controller.EnterPasswordAsync();
        await Until(controller, a => a.Stage == Stage.InSession && a.CanChat, "the session of the controller");
        await Until(host, a => a.Stage == Stage.InSession, "the session of the host");
        controller.Draft = $"hello {host.MyId}";
        await controller.SendAsync();
        await Until(host, a => a.Messages.Any(m => m.Text == $"hello {host.MyId}"), "the message");
    }

    private async Task End(MainViewModel one, MainViewModel other)
    {
        await one.DisconnectAsync();
        await Until(other, a => a.Stage == Stage.Idle, "the end");
        Assert.Equal(Stage.Idle, one.Stage);
    }

    [Fact]
    public async Task Every_pc_can_connect_with_every_other_one_without_any_server()
    {
        var (a, b, c) = (await Start(0), await Start(1), await Start(2));
        var ids = (a.MyId, b.MyId, c.MyId);
        await Until(a, x => x.LinkText != "Connecting…", "the state of the network");
        a.PartnerId = b.MyId;
        await Until(a, x => x.PartnerStatus == "Online", "the other PC");

        await Connect(a, b);
        await End(a, b);
        await Connect(b, a); // the other way round
        await End(a, b);
        await Connect(b, c);
        await End(b, c);

        await a.DisposeAsync(); // switched off: the others do not care
        await Connect(c, b);
        await End(b, c);
        Assert.Equal(ids, (a.MyId, b.MyId, c.MyId));

        b.PartnerId = a.MyId;
        await b.CheckPartnerAsync();
        Assert.Equal("Not in this network", b.PartnerStatus);
        await b.ConnectAsync();
        Assert.Equal((Stage.Idle, $"{a.MyId} is not in this network."), (b.Stage, b.Notice));
    }

    [Fact]
    public async Task Different_networks_use_the_internet_server()
    {
        await using var internet = Internet();
        var here = await Start(0, internet);
        var far = await Start(1, internet, isInNetwork: false);
        Assert.Equal("Online", here.LinkText);
        await Connect(here, far);
        await End(here, far);
        await Connect(far, here);
        await End(here, far);
    }

    /// <summary>Two apps over the server in the folder "cloud", see CloudTests.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_server_in_the_cloud_connects_two_apps(bool directly)
    {
        if (Environment.GetEnvironmentVariable("DESKFERRY_CLOUD") is not { Length: > 0 } cloud)
            return;
        var (a, b) = (await Start(0, isInNetwork: false, server: cloud), await Start(1, isInNetwork: false, server: cloud));
        a.Settings.ConnectsDirectly = b.Settings.ConnectsDirectly = directly;
        await Connect(a, b);
        if (directly)
            await Until(a, x => x.Remote!.Status.StartsWith("Direct"), "the direct way");
        var data = new byte[12_000_000];
        Random.Shared.NextBytes(data);
        var file = _folder.File("big.bin");
        await File.WriteAllBytesAsync(file, data);
        a.Files!.Send([file]);
        await Until(b, x => x.Files!.Questions.Count == 1, "the question for the file");
        b.Files!.Questions[0].AllowCommand.Execute(null);
        await Until(b, x => x.Files!.Transfers[0].HasFile, "the file");
        Assert.Equal(data, await File.ReadAllBytesAsync(b.Files.Transfers[0].SavedAs!));
        Assert.Equal(directly, a.Remote!.Status.StartsWith("Direct"));
        await End(a, b);
        await Connect(b, a);
    }

    [Fact]
    public async Task In_the_same_network_the_internet_is_not_needed_even_if_it_breaks()
    {
        await using var internet = Internet();
        var (a, b) = (await Start(0, internet), await Start(1, internet));
        await Connect(a, b);
        await internet.DisposeAsync();
        await Until(a, x => !x.IsOnline, "the loss of the internet server");
        await Task.Delay(300);
        Assert.Equal((Stage.InSession, Stage.InSession), (a.Stage, b.Stage));
        a.Draft = "still here";
        await a.SendAsync();
        await Until(b, x => x.Messages.Any(m => m.Text == "still here"), "a message without the internet");
        await End(a, b);
        await Connect(b, a);
    }

    [Fact]
    public async Task If_the_way_inside_the_network_is_blocked_the_internet_helps()
    {
        // Like a firewall that lets the question for the ID through, but not the connection.
        await using var internet = Internet();
        var key = DeviceKey.Create();
        var a = await Start(0, internet);
        var b = await Start(1, internet, key, isInNetwork: false);
        using var liar = new LanFinder(_network[2].Port).Announce(DeviceId.For(key.PublicKey, 0), FreePort(), new string('0', 64));
        await Connect(a, b);
    }

    [Fact]
    public async Task A_pc_in_a_session_is_busy_for_everyone_else()
    {
        await using var internet = Internet();
        var (a, b) = (await Start(0), await Start(1, internet));
        await Connect(a, b); // inside the network
        var far = await Start(2, internet, isInNetwork: false);
        far.PartnerId = b.MyId;
        await far.ConnectAsync(); // over the internet
        await Until(far, x => x.Stage == Stage.Idle && x.Notice.Contains("is busy"), "the reason");
        var c = await Start(3);
        c.PartnerId = b.MyId;
        await c.ConnectAsync();
        await Until(c, x => x.Stage == Stage.Idle && x.Notice.Contains("is busy"), "the reason in the network");
        Assert.Equal((Stage.InSession, a.MyId), (b.Stage, b.PeerId));
        await End(a, b);
        await Connect(far, b);
    }

    [Fact]
    public async Task A_cancelled_call_never_rings_and_leaves_both_free()
    {
        var (a, b) = (await Start(0), await Start(1));
        a.PartnerId = b.MyId;
        var calling = a.ConnectAsync();
        await a.DisconnectAsync(); // while it still looks for the PC
        await calling;
        Assert.Equal(Stage.Idle, a.Stage);
        await Task.Delay(300);
        Assert.Equal(Stage.Idle, b.Stage);

        await a.ConnectAsync();
        await Until(b, x => x.Stage == Stage.Asked, "the question");
        await a.DisconnectAsync();
        await Until(b, x => x.Stage == Stage.Idle, "the end of the question");
        await Connect(b, a);
    }

    [Fact]
    public async Task A_refused_or_lost_connection_is_explained()
    {
        var (a, b) = (await Start(0), await Start(1));
        a.PartnerId = b.MyId;
        await a.ConnectAsync();
        await Until(b, x => x.Stage == Stage.Asked, "the question");
        await b.DeclineAsync();
        await Until(a, x => x.Stage == Stage.Idle && x.Notice.Contains("declined"), "the answer");

        await Connect(a, b);
        await b.DisposeAsync(); // its power is gone
        await Until(a, x => x.Stage == Stage.Idle, "the end");
        Assert.Contains("lost", a.Notice);

        a.PartnerId = a.MyId;
        await a.ConnectAsync();
        Assert.Contains("ID of this PC", a.Notice);
    }

    [Fact]
    public async Task A_pc_can_hide_from_its_network()
    {
        var (a, b) = (await Start(0), await Start(1));
        b.Settings.IsFoundInNetwork = false;
        a.PartnerId = b.MyId;
        await Wait.Until(async () =>
        {
            await a.CheckPartnerAsync();
            return a.PartnerStatus == "Not in this network";
        }, "nobody there");
        await Connect(b, a); // it can still call others
        await End(a, b);
        b.Settings.IsFoundInNetwork = true;
        await Wait.Until(async () =>
        {
            await a.CheckPartnerAsync();
            return a.PartnerStatus == "Online";
        }, "found again");
    }

    [Fact]
    public async Task If_someone_else_has_the_id_the_pc_takes_its_next_one_and_keeps_it()
    {
        await using var internet = Internet();
        var key = DeviceKey.Create();
        internet.Registry.Register(DeviceId.For(key.PublicKey, 0), DeviceKey.Create().PublicKey);
        var a = await Start(0, internet, key);
        Assert.Equal(DeviceId.For(key.PublicKey, 1).ToString(), a.MyId);
        await Until(a, x => x.Notice.Contains("new one"), "the explanation");
        Assert.Equal(1, new AppSettings(_folder.File("pc0")).Now.IdChoice);
        var b = await Start(1);
        await Connect(b, a); // the network knows it by the new ID, too
    }

    [Fact]
    public async Task The_server_in_the_app_never_runs_on_the_ui_thread()
    {
        // WPF would show this as a window that hangs while data passes through.
        var old = SynchronizationContext.Current;
        var ui = new CountingContext();
        var key = DeviceKey.Create();
        SynchronizationContext.SetSynchronizationContext(ui);
        Task<LanHost?> starting;
        try
        {
            starting = LanHost.StartAsync(new LanFinder(_network[0].Port, _network), DeviceId.For(key.PublicKey, 0), key.PublicKey);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(old);
        }

        await using var host = await starting;
        await using var second = await LanHost.StartAsync(new LanFinder(_network[1].Port, _network), DeviceId.For(key.PublicKey, 1), key.PublicKey);
        Assert.NotEqual(host!.Address.Port, second!.Address.Port); // two on one PC
        var before = ui.Posts;
        for (var i = 0; i < 5; i++)
        {
            using var socket = new TcpClient();
            await socket.ConnectAsync("127.0.0.1", host.Address.Port);
        }

        await Task.Delay(200);
        Assert.Equal(before, ui.Posts);
    }

    private sealed class CountingContext : SynchronizationContext
    {
        private int _posts;
        public int Posts => _posts;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
    }

    private static int FreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }
}
