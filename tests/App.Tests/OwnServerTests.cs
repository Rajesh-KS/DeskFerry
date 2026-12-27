using System.IO;
using System.Net;
using System.Net.Sockets;
using DeskFerry.App;
using DeskFerry.Core;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Security;
using DeskFerry.Core.Tests;
using DeskFerry.Server;
using DeskFerry.Server.Tests;
using Xunit;

namespace DeskFerry.App.Tests;

/// <summary>The server inside the app: one PC starts it and gives its code to the other one.</summary>
public class OwnServerTests : IAsyncLifetime
{
    private readonly TempFolder _folder = new();
    private readonly List<MainViewModel> _apps = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var app in _apps)
            await app.DisposeAsync();
        _folder.Dispose();
    }

    private async Task<MainViewModel> Start(string name, int port = 0, DeviceKey? key = null)
    {
        var ui = new Lock();
        var app = new MainViewModel(key ?? DeviceKey.Create(), new AppSettings(_folder.File(name)), new AppDevices(name, _folder.File("received"), () => new FakeScreen(), new FakeCodec(), new FakeVideo(),
            new FakeInput(), new FakeClipboard(), new FakeSound(), server => new UdpNetwork(server), new FakeSecrets(), new FakeStartup()), action =>
            {
                lock (ui)
                    action();
                return Task.CompletedTask;
            }, serverPort: port);
        _apps.Add(app);
        await app.StartAsync();
        return app;
    }

    private static Task Until(MainViewModel app, Func<MainViewModel, bool> condition, string what) => Wait.Until(() => Task.FromResult(condition(app)), what);

    [Fact]
    public async Task One_pc_becomes_the_server_and_the_other_one_only_needs_its_code()
    {
        var first = await Start("first");
        Assert.True(first.IsEditingServer && first.NeedsServer && !first.CanCancelEditing);

        await first.StartServerAsync();
        Assert.Null(first.ServerCodeError);
        Assert.True(first.IsServer && !first.NeedsServer);
        Assert.True(first.IsEditingServer, "the code to give away must stay in sight");
        await Until(first, a => a.IsOnline, "the server PC online");
        Assert.Equal("This PC is the server", first.LinkText);
        Assert.Equal("This PC", first.ServerText);

        var second = await Start("second");
        second.ServerCode = first.UsedServerCode; // a test machine may have no network, so not one of SharedCodes
        await second.SaveServerAsync();
        await Until(second, a => a.IsOnline, "the second PC online");
        Assert.False(second.IsServer);
        Assert.Equal("Server online", second.LinkText);

        second.PartnerId = first.MyId;
        await Until(second, a => a.PartnerStatus == "Online", "the first PC seen by the second");
        await second.ConnectAsync();
        await Until(first, a => a.Stage == Stage.Asked, "the question");
    }

    [Fact]
    public async Task Codes_to_give_away_name_the_network_and_never_mean_only_this_pc()
    {
        var app = await Start("pc");
        Assert.Empty(app.SharedCodes);
        await app.StartServerAsync();
        Assert.Equal(LocalNetwork.Now().Select(n => n.Name), app.SharedCodes.Select(c => c.Network));
        Assert.Equal(app.SharedCodes.Count == 0, app.HasNoNetwork);
        Assert.True(ServerAddress.TryParse(app.UsedServerCode, out var own));
        foreach (var shared in app.SharedCodes)
        {
            Assert.True(ServerAddress.TryParse(shared.Code, out var code));
            Assert.False(IPAddress.IsLoopback(IPAddress.Parse(code!.Host)));
            Assert.Equal((own!.Port, own.Fingerprint), (code.Port, code.Fingerprint));
        }
    }

    [Fact]
    public async Task It_starts_again_with_the_app_and_every_pc_keeps_its_id_and_code()
    {
        var port = FreePort();
        var key = DeviceKey.Create();
        var app = await Start("pc", port, key);
        await app.StartServerAsync();
        await Until(app, a => a.IsOnline, "online");
        Assert.True(app.Settings.KeepsRunning, "closing the window must not switch the server off");
        var (id, code) = (app.MyId, app.UsedServerCode);
        await app.DisposeAsync();
        _apps.Remove(app);

        var again = await Start("pc", port, key);
        Assert.True(again.IsServer);
        Assert.False(again.IsEditingServer);
        await Until(again, a => a.IsOnline, "online again");
        Assert.Equal((id, code), (again.MyId, again.UsedServerCode));
    }

    [Fact]
    public async Task A_used_port_is_explained_and_the_old_server_stays()
    {
        await using var other = RelayServer.Start(new ServerOptions { DataFolder = _folder.File("other"), Port = 0 });
        var app = await Start("pc", other.Port);
        var code = $"127.0.0.1:{other.Port}#{other.Fingerprint}";
        app.ServerCode = code;
        await app.SaveServerAsync();
        await Until(app, a => a.IsOnline, "online");

        await app.StartServerAsync();
        Assert.Contains($"Port {other.Port} is used by another program", app.ServerCodeError);
        Assert.False(app.IsServer);
        Assert.False(app.Settings.KeepsRunning);
        Assert.Equal(code, app.UsedServerCode);
        await Until(app, a => a.IsOnline, "online with the old server");
    }

    [Fact]
    public async Task If_it_cannot_start_with_the_app_try_again_starts_it()
    {
        var port = FreePort();
        var app = await Start("pc", port);
        await app.StartServerAsync();
        await app.DisposeAsync();
        _apps.Remove(app);

        var blocker = TcpListener.Create(port);
        blocker.Start();
        var again = await Start("pc", port);
        Assert.True(again.IsStopped && again.IsEditingServer && !again.IsServer);
        Assert.Contains("is used by another program", again.ServerCodeError);
        Assert.Equal("The server on this PC is not running.", again.LinkText);

        blocker.Stop();
        Assert.True(again.RetryCommand.CanExecute(null));
        again.RetryCommand.Execute(null);
        await Until(again, a => a.IsOnline, "online");
        Assert.True(again.IsServer);
        Assert.Null(again.ServerCodeError);
    }

    [Fact]
    public async Task Stopping_it_goes_back_to_the_server_used_before()
    {
        await using var other = RelayServer.Start(new ServerOptions { DataFolder = _folder.File("other"), Port = 0 });
        var app = await Start("pc");
        app.ServerCode = $"127.0.0.1:{other.Port}#{other.Fingerprint}";
        await app.SaveServerAsync();
        await app.StartServerAsync();
        await Until(app, a => a.IsOnline, "online on its own server");
        Assert.True(ServerAddress.TryParse(app.UsedServerCode, out var own));

        await app.StopServerAsync();
        Assert.True(app.NeedsServer && !app.IsServer);
        Assert.Empty(app.SharedCodes);
        await Until(app, a => a.IsOnline, "online on the server used before");
        Assert.Equal($"127.0.0.1:{other.Port}#{other.Fingerprint}", app.UsedServerCode);
        Assert.False(await IsOpen(own!.Port), "the server must be gone");
    }

    [Fact]
    public async Task Without_a_server_used_before_stopping_asks_again()
    {
        var app = await Start("pc");
        await app.StartServerAsync();
        await app.StopServerAsync();
        Assert.True(app.IsEditingServer && app.NeedsServer && !app.CanCancelEditing);
        Assert.Equal("", app.ServerCode);
    }

    [Fact]
    public async Task The_server_never_runs_on_the_ui_thread()
    {
        // WPF would show this as a window that hangs while data passes through.
        var old = SynchronizationContext.Current;
        var ui = new CountingContext();
        var server = new OwnServer(_folder.File("server"), 0);
        SynchronizationContext.SetSynchronizationContext(ui);
        Task<string?> starting;
        try
        {
            starting = server.StartAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(old);
        }

        Assert.Null(await starting.ConfigureAwait(false));
        var afterStart = ui.Posts;
        Assert.True(ServerAddress.TryParse(server.Code, out var address));
        for (var i = 0; i < 5; i++)
            Assert.True(await IsOpen(address!.Port));

        await Task.Delay(200);
        Assert.Equal(afterStart, ui.Posts);
        await server.StopAsync();
        Assert.Null(server.Code);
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

    private static async Task<bool> IsOpen(int port)
    {
        using var socket = new TcpClient();
        try
        {
            await socket.ConnectAsync("127.0.0.1", port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
