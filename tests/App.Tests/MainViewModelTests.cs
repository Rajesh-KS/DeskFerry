using System.IO;
using DeskFerry.App;
using DeskFerry.Core.Client;
using DeskFerry.Core.Security;
using DeskFerry.Server;
using DeskFerry.Server.Tests;
using Xunit;

namespace DeskFerry.App.Tests;

/// <summary>The app without its window, against a real server.</summary>
public class MainViewModelTests : IAsyncLifetime
{
    private readonly TempFolder _folder = new();
    private readonly RelayServer _server;
    private readonly List<Pc> _pcs = [];

    public MainViewModelTests() => _server = RelayServer.Start(new ServerOptions
    {
        DataFolder = _folder.File("server"), Port = 0, ConnectionsPerMinute = 1000, NewDevicesPerHour = 1000,
    });

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var pc in _pcs)
            await pc.App.DisposeAsync();
        await _server.DisposeAsync();
        _folder.Dispose();
    }

    private string ServerCode => $"127.0.0.1:{_server.Port}#{_server.Fingerprint}";

    private sealed class Pc(string folder)
    {
        public MainViewModel App { get; } = new(DeviceKey.Create(), new AppSettings(folder), action =>
        {
            action();
            return Task.CompletedTask;
        });

        public Task Until(Func<MainViewModel, bool> condition, string what) =>
            Wait.Until(() => Task.FromResult(condition(App)), what);
    }

    private Pc NewPc()
    {
        var pc = new Pc(_folder.File($"pc{_pcs.Count}"));
        _pcs.Add(pc);
        return pc;
    }

    private async Task<Pc> OnlinePc()
    {
        var pc = NewPc();
        await pc.App.StartAsync();
        pc.App.ServerCode = ServerCode;
        await pc.App.SaveServerAsync();
        await pc.Until(a => a.IsOnline, "online");
        return pc;
    }

    private async Task<(Pc Controller, Pc Host)> Calling()
    {
        var controller = await OnlinePc();
        var host = await OnlinePc();
        controller.App.PartnerId = host.App.MyId;
        await controller.App.ConnectAsync();
        await host.Until(a => a.Stage == Stage.Asked, "the question");
        await controller.Until(a => a.Stage == Stage.Calling, "calling");
        return (controller, host);
    }

    private async Task<(Pc Controller, Pc Host)> InSession()
    {
        var (controller, host) = await Calling();
        await host.App.AcceptAsync();
        await host.Until(a => a.Stage == Stage.InSession, "session on the host");
        await controller.Until(a => a.Stage == Stage.InSession, "session on the controller");
        return (controller, host);
    }

    [Fact]
    public async Task First_start_asks_for_the_server_and_remembers_it()
    {
        var pc = NewPc();
        await pc.App.StartAsync();
        Assert.True(pc.App.IsEditingServer);

        pc.App.ServerCode = "not a code";
        await pc.App.SaveServerAsync();
        Assert.NotNull(pc.App.ServerCodeError);
        Assert.True(pc.App.IsEditingServer);

        pc.App.ServerCode = ServerCode;
        await pc.App.SaveServerAsync();
        Assert.Null(pc.App.ServerCodeError);
        Assert.False(pc.App.IsEditingServer);
        await pc.Until(a => a.IsOnline, "online");
        Assert.Matches(@"^\d{3} \d{3} \d{3}$", pc.App.MyId);

        Assert.Equal(ServerCode, new AppSettings(_folder.File("pc0")).ServerCode);
        var again = new Pc(_folder.File("pc0"));
        _pcs.Add(again);
        await again.App.StartAsync();
        Assert.False(again.App.IsEditingServer);
        await again.Until(a => a.IsOnline, "online after the next start");
    }

    [Fact]
    public async Task Typing_an_id_shows_whether_that_pc_is_online()
    {
        var me = await OnlinePc();
        var other = await OnlinePc();
        me.App.PartnerId = other.App.MyId.Replace(" ", "");
        await me.Until(a => a.PartnerStatus == "Online", "online status");

        await other.App.DisposeAsync();
        await Wait.Until(async () =>
        {
            await me.App.CheckPartnerAsync();
            return me.App.PartnerStatus == "Offline";
        }, "offline status");

        me.App.PartnerId = "123";
        Assert.Equal("", me.App.PartnerStatus);
        Assert.False(me.App.ConnectCommand.CanExecute(null));
    }

    [Fact]
    public async Task Accept_opens_a_session_and_messages_go_both_ways()
    {
        var (controller, host) = await InSession();
        Assert.Equal(host.App.MyId, controller.App.PeerId);
        Assert.Equal(controller.App.MyId, host.App.PeerId);

        controller.App.Draft = "  नमस्ते  ";
        await controller.App.SendAsync();
        Assert.Equal("", controller.App.Draft);
        host.App.Draft = "Hello";
        await host.App.SendAsync();
        await host.Until(a => a.Messages.Count == 2, "both messages on the host");
        await controller.Until(a => a.Messages.Count == 2, "both messages on the controller");
        Assert.Equal("नमस्ते", host.App.Messages.Single(m => !m.IsMine).Text);
        Assert.Equal("Hello", controller.App.Messages.Single(m => !m.IsMine).Text);

        await host.App.DisconnectAsync();
        await controller.Until(a => a.Stage == Stage.Idle, "the end on the controller");
        await host.Until(a => a.Stage == Stage.Idle, "the end on the host");
        Assert.Equal("The session has ended.", controller.App.Notice);
    }

    [Fact]
    public async Task Decline_opens_nothing_and_says_so()
    {
        var (controller, host) = await Calling();
        await host.App.DeclineAsync();
        Assert.Equal(Stage.Idle, host.App.Stage);
        await controller.Until(a => a.Stage == Stage.Idle, "the answer");
        Assert.Equal($"{host.App.MyId} declined.", controller.App.Notice);
    }

    [Fact]
    public async Task Cancel_takes_the_question_away_from_the_host()
    {
        var (controller, host) = await Calling();
        await controller.App.DisconnectAsync();
        await host.Until(a => a.Stage == Stage.Idle, "the question to close");
        await controller.Until(a => a.Stage == Stage.Idle, "idle");
    }

    [Fact]
    public async Task Cancel_works_even_before_the_server_has_answered()
    {
        var controller = await OnlinePc();
        var host = await OnlinePc();
        controller.App.PartnerId = host.App.MyId;
        var connecting = controller.App.ConnectAsync();
        await controller.App.DisconnectAsync();
        await connecting;
        await Task.Delay(500);
        Assert.Equal(Stage.Idle, controller.App.Stage);
        Assert.Equal(Stage.Idle, host.App.Stage);
    }

    [Fact]
    public async Task Connect_cancel_connect_in_a_hurry_does_not_leave_the_host_waiting()
    {
        var controller = await OnlinePc();
        var host = await OnlinePc();
        controller.App.PartnerId = host.App.MyId;
        await controller.App.ConnectAsync();
        await controller.App.DisconnectAsync();
        await controller.App.ConnectAsync();
        await Task.Delay(500);
        Assert.Equal(controller.App.Stage == Stage.Calling, host.App.Stage == Stage.Asked);
    }

    [Fact]
    public async Task Pressing_save_twice_does_not_start_two_connections()
    {
        var pc = NewPc();
        await pc.App.StartAsync();
        pc.App.ServerCode = ServerCode;
        var seen = "";
        pc.App.PropertyChanged += (_, _) => seen += pc.App.LinkText;
        await Task.WhenAll(pc.App.SaveServerAsync(), pc.App.SaveServerAsync(), pc.App.SaveServerAsync());
        await Task.Delay(1500);
        Assert.Equal("Server online", pc.App.LinkText);
        Assert.DoesNotContain("already open", seen);
    }

    [Fact]
    public async Task A_lost_server_ends_the_session_on_the_screen()
    {
        var (controller, host) = await InSession();
        await _server.DisposeAsync();
        await controller.Until(a => a.Stage == Stage.Idle && !a.IsOnline, "idle and not online");
        await host.Until(a => a.Stage == Stage.Idle && !a.IsOnline, "idle and not online");
        Assert.Contains("Trying again", controller.App.LinkText);
    }

    [Fact]
    public async Task An_offline_partner_is_explained()
    {
        var controller = await OnlinePc();
        controller.App.PartnerId = controller.App.MyId == "100 000 000" ? "100000001" : "100000000";
        await controller.App.ConnectAsync();
        await controller.Until(a => a.Notice != "", "an explanation");
        Assert.Equal(Stage.Idle, controller.App.Stage);
        Assert.Contains("offline", controller.App.Notice);
    }

    [Fact]
    public async Task A_very_long_or_empty_message_cannot_be_sent()
    {
        var (controller, _) = await InSession();
        controller.App.Draft = "   ";
        Assert.False(controller.App.SendCommand.CanExecute(null));
        controller.App.Draft = new string('x', MainViewModel.MaxMessage + 1);
        Assert.False(controller.App.SendCommand.CanExecute(null));
        controller.App.Draft = new string('x', MainViewModel.MaxMessage);
        Assert.True(controller.App.SendCommand.CanExecute(null));
    }

    [Fact]
    public void Damaged_settings_do_not_stop_the_app()
    {
        Directory.CreateDirectory(_folder.File("pc9"));
        File.WriteAllText(_folder.File("pc9/settings.json"), "{ broken");
        Assert.Null(new AppSettings(_folder.File("pc9")).ServerCode);
    }
}
