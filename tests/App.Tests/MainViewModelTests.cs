using System.IO;
using DeskFerry.App;
using DeskFerry.Core.Client;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using DeskFerry.Core.Session;
using DeskFerry.Core.Tests;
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

    private sealed class Pc(string folder, TimeSpan? passwordTime = null, bool isService = false)
    {
        private readonly Lock _ui = new();
        private MainViewModel? _app;

        public FakeScreen Screen { get; } = new();
        public FakeInput Input { get; } = new();
        public FakeClipboard Clipboard { get; } = new();
        public FakeSound Sound { get; } = new();
        public FakeCloudflare Cloudflare { get; } = new();
        public string Folder => folder;

        public MainViewModel App => _app ??= new(DeviceKey.Create(), new AppSettings(folder), new AppDevices("TEST\u202EPC", Path.Combine(folder, "received"), () => Screen, new FakeCodec(), new FakeVideo(), Input, Clipboard, Sound, server => new UdpNetwork(server), new FakeSecrets(), new FakeStartup())
        {
            NeedsAccessPassword = isService,
            Cloud = Cloudflare.Setup("workers.invalid"),
            Limit = isService ? Permissions.Screen | Permissions.Control | Permissions.CtrlAltDel : Permissions.All,
        }, action =>
        {
            lock (_ui)
                action();
            return Task.CompletedTask;
        }, passwordTime);

        public Task Until(Func<MainViewModel, bool> condition, string what) =>
            Wait.Until(() =>
            {
                lock (_ui) // in the app only the UI thread looks at the view model
                    return Task.FromResult(condition(App));
            }, what);
    }

    private Pc NewPc(TimeSpan? passwordTime = null, string? folder = null, bool isService = false)
    {
        var pc = new Pc(folder ?? _folder.File($"pc{_pcs.Count}"), passwordTime, isService);
        _pcs.Add(pc);
        return pc;
    }

    private async Task<Pc> OnlinePc(TimeSpan? passwordTime = null, string? folder = null, bool isService = false)
    {
        var pc = NewPc(passwordTime, folder, isService);
        await pc.App.StartAsync();
        pc.App.ServerCode = ServerCode;
        await pc.App.SaveServerAsync();
        await pc.Until(a => a.IsOnline, "online");
        return pc;
    }

    private async Task<(Pc Controller, Pc Host)> Calling(TimeSpan? hostPasswordTime = null, SessionMode mode = SessionMode.RemoteControl)
    {
        var controller = await OnlinePc();
        var host = await OnlinePc(hostPasswordTime);
        controller.App.Mode = mode;
        controller.App.PartnerId = host.App.MyId;
        await controller.App.ConnectAsync();
        await host.Until(a => a.Stage == Stage.Asked, "the question");
        await controller.Until(a => a.Stage == Stage.Calling, "calling");
        return (controller, host);
    }

    private async Task<(Pc Controller, Pc Host)> Accepted(TimeSpan? hostPasswordTime = null, SessionMode mode = SessionMode.RemoteControl, Action<MainViewModel>? choose = null)
    {
        var (controller, host) = await Calling(hostPasswordTime, mode);
        choose?.Invoke(host.App);
        await host.App.AcceptAsync();
        await host.Until(a => a.Stage == Stage.Verifying, "the host to wait for the password");
        await controller.Until(a => a.Stage == Stage.Verifying, "the question for the password");
        return (controller, host);
    }

    private static async Task Enter(Pc controller, string password)
    {
        controller.App.PasswordInput = password;
        await controller.App.EnterPasswordAsync();
        await controller.Until(a => !a.IsCheckingPassword, "the end of the password check");
    }

    private async Task<(Pc Controller, Pc Host)> InSession(SessionMode mode = SessionMode.RemoteControl, Action<MainViewModel>? choose = null)
    {
        var (controller, host) = await Accepted(mode: mode, choose: choose);
        await Enter(controller, host.App.Password);
        await host.Until(a => a.Stage == Stage.InSession, "session on the host");
        await controller.Until(a => a.Stage == Stage.InSession, "session on the controller");
        await controller.Until(a => a.Remote is { } r && (r.CanSee || r.CanControl || r.CanChat), "the permissions");
        return (controller, host);
    }

    private static async Task<FrameUpdate> NextFrame(Pc controller)
    {
        var frame = new TaskCompletionSource<FrameUpdate>();
        void Take(FrameUpdate f) => frame.TrySetResult(f);
        controller.App.Remote!.FrameArrived += Take;
        try
        {
            return await frame.Task.WaitAsync(Wait.Long);
        }
        finally
        {
            if (controller.App.Remote is { } remote)
                remote.FrameArrived -= Take;
        }
    }

    [Fact]
    public async Task First_start_asks_nothing_and_another_server_can_be_chosen()
    {
        var pc = NewPc();
        await pc.App.StartAsync();
        Assert.False(pc.App.IsEditingServer);
        Assert.Matches(@"^\d{3} \d{3} \d{3}$", pc.App.MyId);
        var id = pc.App.MyId;

        await pc.App.EditServer();
        pc.App.ServerCode = "not a code";
        await pc.App.SaveServerAsync();
        Assert.NotNull(pc.App.ServerCodeError);
        Assert.True(pc.App.IsEditingServer);

        pc.App.ServerCode = ServerCode;
        await pc.App.SaveServerAsync();
        Assert.Null(pc.App.ServerCodeError);
        Assert.False(pc.App.IsEditingServer);
        await pc.Until(a => a.IsOnline, "online");
        Assert.Equal(id, pc.App.MyId); // no server gives out IDs

        Assert.Equal(ServerCode, new AppSettings(_folder.File("pc0")).Now.InternetServer);
        var again = new Pc(_folder.File("pc0"));
        _pcs.Add(again);
        await again.App.StartAsync();
        await again.Until(a => a.IsOnline, "online after the next start");

        again.App.NoServerCommand.Execute(null);
        await again.Until(a => !a.IsOnline && a.LinkText != "Connecting…", "no server");
        Assert.Null(new AppSettings(_folder.File("pc0")).Now.InternetServer);
        Assert.Equal("None", again.App.ServerText);
    }

    [Fact]
    public async Task The_password_of_an_internet_server_is_asked_for_kept_secret_and_shared_as_one_code()
    {
        var pc = NewPc();
        await pc.App.StartAsync();
        Assert.False(pc.App.CanShareServer);
        Assert.Equal("Set up", pc.App.ServerButtonText);
        await pc.App.EditServer();
        pc.App.ServerCode = "https://ferry.invalid";
        await pc.App.SaveServerAsync();
        Assert.Contains("password", pc.App.ServerCodeError);
        pc.App.ServerCode = "https://ferry.invalid/#too-short";
        await pc.App.SaveServerAsync();
        Assert.Contains("12", pc.App.ServerCodeError);
        pc.App.ServerCode = " https://ferry.invalid/#my-server-password ";
        await pc.App.SaveServerAsync();
        Assert.Null(pc.App.ServerCodeError);

        Assert.Equal("ferry.invalid", pc.App.ServerText);
        Assert.Equal("https://ferry.invalid/#my-server-password", pc.App.UsedServerCode);
        Assert.True(pc.App.CanShareServer);
        Assert.Equal("Change", pc.App.ServerButtonText);
        Assert.DoesNotContain("my-server-password", File.ReadAllText(Path.Combine(_folder.File("pc0"), "settings.json")));
        await pc.App.EditServer();
        Assert.Equal("https://ferry.invalid/", pc.App.ServerCode); // not shown again
        await pc.App.SaveServerAsync();
        Assert.Equal("https://ferry.invalid/#my-server-password", pc.App.UsedServerCode); // and not lost either

        // A friend pastes only the code.
        var friend = NewPc();
        await friend.App.StartAsync();
        friend.App.ServerCode = pc.App.UsedServerCode;
        await friend.App.SaveServerAsync();
        Assert.Null(friend.App.ServerCodeError);
        Assert.Equal(pc.App.UsedServerCode, friend.App.UsedServerCode);

        // Another server does not get the old password.
        await friend.App.EditServer();
        friend.App.ServerCode = "https://other.invalid";
        await friend.App.SaveServerAsync();
        Assert.Contains("password", friend.App.ServerCodeError);
    }

    /// <summary>All that somebody needs for a server of his own is an account at Cloudflare.</summary>
    [Fact]
    public async Task A_token_is_enough_to_get_an_own_server_and_is_not_saved()
    {
        var pc = NewPc();
        await pc.App.StartAsync();
        await pc.App.EditServer();
        pc.App.CloudToken = "hello";
        await pc.App.SetUpServerAsync();
        Assert.Contains("token", pc.App.ServerCodeError);
        Assert.Empty(pc.Cloudflare.Requests);

        pc.App.CloudToken = $" {FakeCloudflare.Token} ";
        await pc.App.SetUpServerAsync();
        Assert.Null(pc.App.ServerCodeError);
        Assert.Equal($"deskferry.{pc.Cloudflare.Subdomain}.workers.invalid", pc.App.ServerText);
        Assert.StartsWith($"https://{pc.App.ServerText}/#", pc.App.UsedServerCode);
        Assert.False(pc.App.IsEditingServer);
        Assert.False(pc.App.IsSettingUpServer);
        Assert.Equal("", pc.App.CloudToken);
        foreach (var file in Directory.EnumerateFiles(pc.Folder, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain(FakeCloudflare.Token[5..], File.ReadAllText(file));

        // The same again only updates the server. A new password comes only when it is wanted.
        var code = pc.App.UsedServerCode;
        pc.Cloudflare.MigrationTag = "v1";
        pc.App.CloudToken = FakeCloudflare.Token;
        await pc.App.SetUpServerAsync();
        Assert.Equal(code, pc.App.UsedServerCode);
        pc.App.WantsNewServerPassword = true;
        pc.App.CloudToken = FakeCloudflare.Token;
        await pc.App.SetUpServerAsync();
        Assert.NotEqual(code, pc.App.UsedServerCode);
        Assert.False(pc.App.WantsNewServerPassword);
    }

    [Fact]
    public async Task A_server_that_another_pc_made_is_replaced_only_after_a_second_yes()
    {
        var pc = NewPc();
        pc.Cloudflare.Subdomain = "example";
        pc.Cloudflare.MigrationTag = "v1";
        await pc.App.StartAsync();
        await pc.App.EditServer();
        pc.App.CloudToken = FakeCloudflare.Token;
        await pc.App.SetUpServerAsync();
        Assert.Contains("already", pc.App.ServerCodeError);
        Assert.True(pc.App.IsEditingServer);
        Assert.False(pc.App.CanShareServer);
        Assert.Null(pc.Cloudflare.Metadata);

        await pc.App.SetUpServerAsync();
        Assert.Null(pc.App.ServerCodeError);
        Assert.Equal("deskferry.example.workers.invalid", pc.App.ServerText);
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
    public async Task Without_the_password_nothing_can_be_sent()
    {
        var (controller, host) = await Accepted();
        Assert.True(host.App.IsHost);
        Assert.False(controller.App.IsHost);
        foreach (var pc in new[] { controller, host })
        {
            pc.App.Draft = "too early";
            Assert.False(pc.App.SendCommand.CanExecute(null));
            await pc.App.SendAsync();
            Assert.Empty(pc.App.Messages);
        }
    }

    [Fact]
    public async Task The_password_can_be_typed_loosely_and_works_only_once()
    {
        var (controller, host) = await Accepted();
        var password = host.App.Password;
        Assert.Matches("^[2-9A-Z]{4} [2-9A-Z]{4}$", password);
        await Enter(controller, " " + password.ToLowerInvariant().Replace(" ", "-"));
        await controller.Until(a => a.Stage == Stage.InSession, "the session");
        Assert.NotEqual(password, host.App.Password);
        Assert.Equal("", controller.App.PasswordInput);
    }

    [Fact]
    public async Task A_typing_mistake_does_not_use_up_a_try()
    {
        var (controller, host) = await Accepted();
        await Enter(controller, "K7M4 X2Q0");
        Assert.Contains("never used", controller.App.PasswordError);
        await Enter(controller, "WRXN GPWD");
        Assert.Equal("Wrong password. 4 tries left.", controller.App.PasswordError);
        await host.Until(a => a.Notice.Contains("4 tries left"), "the warning on the host");

        await Enter(controller, host.App.Password);
        await controller.Until(a => a.Stage == Stage.InSession, "the session");
        Assert.Equal("", controller.App.PasswordError);
    }

    [Fact]
    public async Task Five_wrong_passwords_end_the_session_and_block_new_requests()
    {
        var (controller, host) = await Accepted();
        for (var i = 0; i < 5; i++)
            await Enter(controller, "WRXN GPWD");
        await controller.Until(a => a.Stage == Stage.Idle, "the end on the controller");
        await host.Until(a => a.Stage == Stage.Idle, "the end on the host");
        Assert.Contains("wrong passwords", controller.App.Notice);
        Assert.Contains("blocked", host.App.Notice);

        await controller.App.ConnectAsync();
        await controller.Until(a => a.Stage == Stage.Idle && a.Notice != "", "the refusal");
        Assert.Contains("declined", controller.App.Notice);
        Assert.Equal(Stage.Idle, host.App.Stage);
        Assert.Contains("blocked", host.App.Notice);

        host.App.NewPasswordCommand.Execute(null); // the owner lifts the block
        await controller.App.ConnectAsync();
        await host.Until(a => a.Stage == Stage.Asked, "a normal question again");
    }

    [Fact]
    public async Task A_session_without_a_password_ends_after_a_while()
    {
        var (controller, host) = await Accepted(hostPasswordTime: TimeSpan.FromSeconds(1));
        await host.Until(a => a.Stage == Stage.Idle, "the end on the host");
        await controller.Until(a => a.Stage == Stage.Idle, "the end on the controller");
        Assert.Contains("in time", host.App.Notice);
    }

    [Fact]
    public async Task The_time_limit_does_not_end_a_session_that_is_open()
    {
        var (controller, host) = await Accepted(hostPasswordTime: TimeSpan.FromSeconds(2));
        await Enter(controller, host.App.Password);
        await Task.Delay(2500);
        Assert.Equal(Stage.InSession, host.App.Stage);
    }

    [Fact]
    public async Task A_host_that_cancels_gets_a_new_password()
    {
        var (controller, host) = await Accepted();
        var told = host.App.Password;
        await host.App.DisconnectAsync();
        Assert.NotEqual(told, host.App.Password);
        await controller.Until(a => a.Stage == Stage.Idle, "the end on the controller");
    }

    [Fact]
    public async Task The_password_can_be_hidden()
    {
        var pc = await OnlinePc();
        Assert.Equal(pc.App.Password, pc.App.ShownPassword);
        pc.App.HidePasswordCommand.Execute(null);
        Assert.Equal("•••• ••••", pc.App.ShownPassword);
        pc.App.HidePasswordCommand.Execute(null);
        Assert.Equal(pc.App.Password, pc.App.ShownPassword);
    }

    [Fact]
    public async Task Id_and_password_can_be_copied_together()
    {
        var pc = await OnlinePc();
        Assert.Equal($"DeskFerry ID: {pc.App.MyId}\nPassword: {pc.App.Password}", pc.App.IdAndPassword);
    }

    [Fact]
    public async Task The_controller_sees_the_screen_and_can_control()
    {
        var (controller, host) = await InSession();
        host.Screen.Colour = 77;
        while ((await NextFrame(controller)).Parts[0].Pixels[0] != 77)
        {
            // A frame with the colour from before was still on its way.
        }

        await controller.Until(a => a.Remote!.CanControl, "control");
        await controller.App.Remote!.Send(new MouseMove(0, 3, 4));
        await host.Until(_ => host.Input.Done.Count == 1, "the mouse move");
        Assert.Contains("can see and control", host.App.HostText);

        await controller.App.DisconnectAsync();
        await host.Until(a => a.Stage == Stage.Idle, "the end");
        await Task.Delay(300);
        var captures = host.Screen.Captures;
        await Task.Delay(300);
        Assert.Equal(captures, host.Screen.Captures);
        Assert.True(host.Input.Released > 0);
        Assert.Equal("", host.App.HostText);
        Assert.Null(controller.App.Remote);
    }

    [Fact]
    public async Task View_only_shows_the_screen_but_does_not_control()
    {
        var (controller, host) = await InSession(SessionMode.ViewOnly);
        host.Screen.Colour = 77;
        await NextFrame(controller);
        Assert.False(controller.App.Remote!.CanControl);
        await controller.App.Remote!.Send(new MouseButton(PointerButton.Left, true));
        await Task.Delay(200);
        Assert.Empty(host.Input.Done);
        Assert.Contains("can see this PC", host.App.HostText);
        Assert.False(host.App.CanGiveControl);
    }

    [Fact]
    public async Task Chat_only_never_touches_the_screen()
    {
        var (controller, host) = await InSession(SessionMode.ChatOnly);
        Assert.False(controller.App.Remote!.CanSee);
        await Task.Delay(300);
        Assert.Equal(0, host.Screen.Captures);
        controller.App.Draft = "hi";
        await controller.App.SendAsync();
        await host.Until(a => a.Messages.Count == 1, "the message");
    }

    [Fact]
    public async Task The_host_chooses_what_is_allowed()
    {
        var (controller, host) = await InSession(choose: a =>
        {
            a.AllowControl = false;
            a.AllowChat = false;
        });
        Assert.True(controller.App.Remote!.CanSee);
        Assert.False(controller.App.Remote!.CanControl || controller.App.CanChat || host.App.CanChat);
        controller.App.Draft = "hello?";
        Assert.False(controller.App.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_host_can_take_the_mouse_back_and_give_it_again()
    {
        var (controller, host) = await InSession();
        await controller.Until(a => a.Remote!.CanControl, "control");
        host.App.ToggleControlCommand.Execute(null);
        await controller.Until(a => !a.Remote!.CanControl, "no control");
        Assert.False(host.App.PeerHasControl);
        host.App.ToggleControlCommand.Execute(null);
        await controller.Until(a => a.Remote!.CanControl, "control again");
    }

    [Fact]
    public async Task The_request_says_who_asks_for_what()
    {
        var (controller, host) = await Calling(mode: SessionMode.ViewOnly);
        Assert.Contains("see the screen", host.App.AskedText);
        Assert.Equal("TESTPC", host.App.AskedName); // the invisible character is gone
        Assert.True(host.App.IsFirstTime && host.App.WantsScreen && !host.App.WantsControl);
        Assert.InRange(host.App.SecondsLeft, 25, 30);
        await host.Until(a => a.SecondsLeft <= 28, "the count down");
        await host.App.DeclineAsync();
        await controller.Until(a => a.Stage == Stage.Idle, "the answer");
    }

    [Fact]
    public async Task Only_sessions_with_the_right_password_are_remembered()
    {
        var (controller, host) = await Accepted();
        await Enter(controller, "WRXN GPWD");
        await controller.App.DisconnectAsync();
        await host.Until(a => a.Stage == Stage.Idle, "the end");
        Assert.Empty(new SessionHistory(_folder.File("pc1")).All);

        await controller.App.ConnectAsync();
        await host.Until(a => a.Stage == Stage.Asked, "the question");
        Assert.True(host.App.IsFirstTime);
        await host.App.AcceptAsync();
        await controller.Until(a => a.Stage == Stage.Verifying, "the password question");
        await Enter(controller, host.App.Password);
        await host.Until(a => a.Stage == Stage.InSession, "the session");
        await host.App.DisconnectAsync();
        await controller.Until(a => a.Stage == Stage.Idle, "the end");

        var past = Assert.Single(new SessionHistory(_folder.File("pc1")).All);
        Assert.Equal((controller.App.MyId, "TESTPC", true, SessionMode.RemoteControl), (past.PeerId, past.PeerName, past.IsHost, past.Mode));
        Assert.False(Assert.Single(new SessionHistory(_folder.File("pc0")).All).IsHost);

        await controller.App.ConnectAsync();
        await host.Until(a => a.Stage == Stage.Asked, "the next question");
        Assert.False(host.App.IsFirstTime);
    }

    [Fact]
    public async Task A_file_goes_to_the_other_pc_after_its_user_allows_it()
    {
        var (controller, host) = await InSession();
        await controller.Until(a => a.CanSendFiles, "the permission");
        var path = _folder.File("driver.zip");
        await File.WriteAllBytesAsync(path, new byte[700_000]);
        controller.App.Files!.Send([path]);
        await host.Until(a => a.Files!.Questions.Count == 1, "the question");
        Assert.Contains("Downloads", host.App.Files!.Questions[0].AskText);
        Assert.Equal("Waiting for them to allow", controller.App.Files!.Transfers[0].StatusText);

        host.App.Files!.Questions[0].AllowCommand.Execute(null);
        await controller.Until(a => a.Files!.Transfers[0].StatusText == "Sent", "the end of the transfer");
        await host.Until(a => a.Files!.Transfers[0].HasFile, "the file");
        Assert.Empty(host.App.Files!.Questions);
        Assert.Equal(700_000, new FileInfo(host.App.Files!.Transfers[0].SavedAs!).Length);

        await host.App.DisconnectAsync();
        Assert.Null(host.App.Files);
    }

    [Fact]
    public async Task Copied_text_is_shared_only_during_the_session()
    {
        var (controller, host) = await InSession();
        await controller.Until(a => a.Remote!.Allowed.HasFlag(Permissions.Clipboard), "the permission");
        controller.Clipboard.Copy("from controller");
        await host.Until(_ => host.Clipboard.Text == "from controller", "the text on the host");
        host.Clipboard.Copy("from host");
        await controller.Until(_ => controller.Clipboard.Text == "from host", "the text on the controller");

        await controller.App.DisconnectAsync();
        await host.Until(a => a.Stage == Stage.Idle, "the end");
        host.Clipboard.Copy("later");
        await Task.Delay(300);
        Assert.Equal("from host", controller.Clipboard.Text);
    }

    [Fact]
    public async Task The_session_leaves_the_server_if_there_is_a_direct_way()
    {
        var (controller, host) = await InSession();
        await controller.Until(a => a.Remote!.Status.StartsWith("Direct"), "the direct way");
        host.App.Draft = "still here";
        await host.App.SendAsync();
        await controller.Until(a => a.Messages.Count == 1, "the message");
        controller.Clipboard.Copy("directly");
        await host.Until(_ => host.Clipboard.Text == "directly", "the text");
        await host.App.DisconnectAsync();
        await controller.Until(a => a.Stage == Stage.Idle, "the end");
    }

    private const string GoodPassword = "blue house 47 river";

    /// <summary>A PC whose owner turned on unattended access, and another one of his.</summary>
    private async Task<(Pc Mine, Pc Home)> OwnPcs()
    {
        var (mine, home) = (await OnlinePc(), await OnlinePc());
        (home.App.Settings.NewPassword, home.App.Settings.Repeated) = (GoodPassword, GoodPassword);
        await home.App.Settings.TurnOnAsync();
        Assert.True(home.App.Settings.IsAccessOn, home.App.Settings.AccessError);
        return (mine, home);
    }

    private static async Task CallOwn(Pc mine, Pc home)
    {
        mine.App.PartnerId = home.App.MyId;
        mine.App.UsesAccessPassword = true;
        await mine.App.ConnectAsync();
        await mine.Until(a => a.Stage != Stage.Calling, "the answer");
    }

    [Fact]
    public async Task The_own_pc_opens_with_its_access_password_and_nobody_there()
    {
        var (mine, home) = await OwnPcs();
        await CallOwn(mine, home);
        Assert.Equal(Stage.Verifying, mine.App.Stage);
        Assert.Equal(Stage.Unattended, home.App.Stage); // no window that asks
        await Enter(mine, GoodPassword);
        await mine.Until(a => a.Stage == Stage.InSession && a.CanBrowse, "the session with all permissions");
        await home.Until(a => a.Stage == Stage.InSession, "the session on the host");
        Assert.Contains("can see and control this PC", home.App.HostText); // but it is always shown

        // A file is saved without a question.
        var path = _folder.File("report.pdf");
        await File.WriteAllBytesAsync(path, new byte[100_000]);
        mine.App.Files!.Send([path]);
        await mine.Until(a => a.Files!.Transfers[0].StatusText == "Sent", "the file");
        await mine.App.DisconnectAsync();
        await home.Until(a => a.Stage == Stage.Idle, "the end");
        Assert.Contains("with the access password", home.App.History[0].What);
    }

    [Fact]
    public async Task Without_turning_it_on_nobody_gets_in_with_a_password()
    {
        var (mine, home) = (await OnlinePc(), await OnlinePc());
        await CallOwn(mine, home);
        Assert.Equal(Stage.Idle, mine.App.Stage);
        Assert.Contains("declined", mine.App.Notice);
        Assert.Equal(Stage.Idle, home.App.Stage);
    }

    [Fact]
    public async Task The_service_gives_only_screen_and_control_and_never_asks()
    {
        var (mine, service) = (await OnlinePc(), await OnlinePc(isService: true));
        mine.App.PartnerId = service.App.MyId;
        await mine.App.ConnectAsync();
        await mine.Until(a => a.Stage == Stage.Idle, "the no");
        Assert.Contains("declined", mine.App.Notice);
        Assert.Equal(Stage.Idle, service.App.Stage);

        (service.App.Settings.NewPassword, service.App.Settings.Repeated) = (GoodPassword, GoodPassword);
        await service.App.Settings.TurnOnAsync();
        await CallOwn(mine, service);
        await Enter(mine, GoodPassword);
        await mine.Until(a => a.Remote?.CanControl == true, "control");
        Assert.Equal(Permissions.Screen | Permissions.Control | Permissions.CtrlAltDel, mine.App.Remote!.Allowed);
        mine.App.Remote.CtrlAltDelCommand.Execute(null);
        await service.Until(_ => service.Input.Done.Any(d => d is CtrlAltDel), "the keys");
    }

    [Fact]
    public async Task A_one_time_password_does_not_open_unattended_access()
    {
        var (mine, home) = await OwnPcs();
        await CallOwn(mine, home);
        await Enter(mine, home.App.Password + home.App.Password);
        Assert.Contains("4 tries left", mine.App.PasswordError);
        Assert.Equal(Stage.Unattended, home.App.Stage);
        await home.Until(a => a.WrongTries.Count > 0, "the note on the host"); // it answers before it writes it down
        var wrong = Assert.Single(home.App.WrongTries);
        Assert.Equal((mine.App.MyId, true), (wrong.PeerId, wrong.WasAccessPassword));
    }

    [Fact]
    public async Task Wrong_access_passwords_block_only_the_access_password()
    {
        var (mine, home) = await OwnPcs();
        await CallOwn(mine, home);
        for (var i = 0; i < 5; i++)
            await Enter(mine, "wrong password 1");
        await mine.Until(a => a.Stage == Stage.Idle, "the end");
        await home.Until(a => a.Stage == Stage.Idle, "the end on the host");
        Assert.Equal(5, home.App.WrongTries.Count);
        await CallOwn(mine, home);
        Assert.Equal(Stage.Idle, mine.App.Stage); // blocked

        mine.App.UsesAccessPassword = false; // asking still works
        await mine.App.ConnectAsync();
        await home.Until(a => a.Stage == Stage.Asked, "the question");
    }

    [Fact]
    public async Task A_remembered_password_is_used_until_it_is_changed()
    {
        var (mine, home) = await OwnPcs();
        await CallOwn(mine, home);
        mine.App.RemembersPassword = true;
        await Enter(mine, GoodPassword);
        await mine.Until(a => a.Stage == Stage.InSession, "the session");
        await mine.App.DisconnectAsync();
        await home.Until(a => a.Stage == Stage.Idle, "the end");

        var device = Assert.Single(mine.App.Devices.Items);
        Assert.True(device.HasSavedPassword);
        Assert.DoesNotContain(GoodPassword, await File.ReadAllTextAsync(Path.Combine(mine.Folder, "settings.json")));
        Assert.DoesNotContain(GoodPassword, await File.ReadAllTextAsync(Path.Combine(home.Folder, "settings.json")));
        device.ConnectCommand.Execute(null);
        await mine.Until(a => a.Stage == Stage.InSession, "the session without typing");
        await mine.App.DisconnectAsync();
        await home.Until(a => a.Stage == Stage.Idle, "the end");

        (home.App.Settings.NewPassword, home.App.Settings.Repeated) = (GoodPassword + "!", GoodPassword + "!");
        await home.App.Settings.TurnOnAsync();
        mine.App.Devices.Items[0].ConnectCommand.Execute(null);
        await mine.Until(a => a.PasswordError.Contains("Wrong password"), "the question for the new password");
        await mine.Until(a => !a.Devices.Items[0].HasSavedPassword, "the old password to be forgotten");
    }

    [Fact]
    public async Task The_access_password_must_be_good_and_typed_twice()
    {
        var pc = await OnlinePc();
        var settings = pc.App.Settings;
        (settings.NewPassword, settings.Repeated) = ("short", "short");
        await settings.TurnOnAsync();
        Assert.Contains("at least 12", settings.AccessError);
        (settings.NewPassword, settings.Repeated) = (GoodPassword, GoodPassword + "x");
        await settings.TurnOnAsync();
        Assert.Contains("not the same", settings.AccessError);
        Assert.False(settings.IsAccessOn);
        settings.SuggestCommand.Execute(null);
        await settings.TurnOnAsync();
        Assert.True(settings.IsAccessOn && settings.KeepsRunning);
        Assert.Equal("", settings.NewPassword + settings.Repeated + settings.Suggested);
        settings.TurnOffCommand.Execute(null);
        Assert.False(settings.IsAccessOn);
    }

    [Fact]
    public async Task With_a_new_id_the_access_password_is_turned_off()
    {
        var folder = _folder.File("moved");
        new AppSettings(folder).Change(s => s with { Access = new SavedAccess("999 999 999", "protected:x") });
        var pc = await OnlinePc(folder: folder);
        Assert.False(pc.App.Settings.IsAccessOn);
        Assert.Contains("new ID", pc.App.Notice);
    }

    [Fact]
    public async Task Devices_are_added_checked_and_removed()
    {
        var (mine, other) = (await OnlinePc(), await OnlinePc());
        var devices = mine.App.Devices;
        devices.NewId = "12 34";
        devices.AddCommand.Execute(null);
        Assert.Contains("nine digits", devices.Error);
        (devices.NewId, devices.NewName) = (other.App.MyId, "Office");
        devices.AddCommand.Execute(null);
        await mine.Until(a => a.Devices.Items is [{ Name: "Office", Status: "Online" }], "the status");
        Assert.Equal("Office", Assert.Single(new AppSettings(mine.Folder).Now.Devices).Name);
        devices.Items[0].RemoveCommand.Execute(null);
        Assert.True(devices.IsEmpty);

        mine.App.PartnerId = other.App.MyId;
        Assert.True(mine.App.CanSaveDevice);
        mine.App.SaveDeviceCommand.Execute(null);
        Assert.Single(devices.Items);
        Assert.False(mine.App.CanSaveDevice);
    }

    [Fact]
    public async Task Settings_are_used_and_kept()
    {
        var (mine, other) = (await OnlinePc(), await OnlinePc());
        mine.App.Settings.PcName = "Kitchen PC";
        mine.App.Settings.SaveNameCommand.Execute(null);
        mine.App.Settings.ConnectsDirectly = false;
        mine.App.Settings.StartsWithWindows = true;
        mine.App.PartnerId = other.App.MyId;
        await mine.App.ConnectAsync();
        await other.Until(a => a.Stage == Stage.Asked, "the question");
        Assert.Equal("Kitchen PC", other.App.AskedName);
        var kept = new AppSettings(mine.Folder).Now;
        Assert.Equal(("Kitchen PC", true), (kept.PcName, kept.AlwaysUsesServer));
        Assert.True(mine.App.Settings.StartsWithWindows);
    }

    [Fact]
    public async Task Each_user_turns_on_only_his_own_microphone()
    {
        var (controller, host) = await InSession();
        await controller.Until(a => a.CanTalk && host.App.CanTalk, "the permission");
        Assert.False(controller.App.IsMicrophoneOn || host.App.IsMicrophoneOn);
        controller.App.IsMicrophoneOn = true;
        await host.Until(a => a.SoundText == "Their microphone is on", "the information");
        Assert.True(controller.App.IsMicrophoneOn);
        Assert.Null(host.Sound.Microphone);
        host.App.IsMicrophoneOn = true;
        Assert.NotNull(host.Sound.Microphone);

        await controller.App.DisconnectAsync();
        await host.Until(a => a.Stage == Stage.Idle, "the end");
        Assert.Null(controller.Sound.Microphone);
        Assert.Null(host.Sound.Microphone);
        Assert.False(host.App.IsMicrophoneOn);
    }

    [Fact]
    public async Task The_sound_of_a_pc_is_shared_only_if_its_user_allows_it()
    {
        var (controller, host) = await InSession();
        await controller.Until(a => a.CanTalk, "the permissions");
        Assert.False(controller.App.CanListen); // off unless the host turns it on
        controller.App.IsSoundOn = true;
        await Task.Delay(200);
        Assert.Null(host.Sound.System);
        Assert.False(controller.App.IsSoundOn);
    }

    [Fact]
    public async Task With_permission_the_controller_can_listen_to_the_host()
    {
        var (controller, host) = await InSession(choose: a => a.AllowSound = true);
        await controller.Until(a => a.CanListen, "the permission");
        Assert.Null(host.Sound.System); // only when he asks
        controller.App.IsSoundOn = true;
        await host.Until(a => a.SoundText == "They hear the sound of this PC", "the information");
        await host.Until(_ => host.Sound.System is not null, "the recording"); // it starts a moment after the text
        Assert.False(host.App.CanListen);
    }

    [Fact]
    public async Task Folders_are_closed_unless_the_host_opens_them()
    {
        var (controller, host) = await InSession(SessionMode.FilesOnly);
        await controller.Until(a => a.CanSendFiles, "the permission");
        Assert.False(controller.App.CanBrowse);
        Assert.Equal(0, host.Screen.Captures);
        await controller.App.Files!.OpenAsync("");
        await controller.Until(a => a.Files!.BrowseNotice.Contains("cannot be opened"), "the refusal");
    }

    [Fact]
    public async Task With_permission_the_folders_can_be_seen()
    {
        var (controller, _) = await InSession(SessionMode.FilesOnly, a => a.AllowBrowse = true);
        await controller.Until(a => a.CanBrowse, "the permission");
        await controller.App.Files!.OpenAsync("");
        await controller.Until(a => a.Files!.Items.Count > 0, "the drives");
        Assert.True(controller.App.Files!.Items.All(i => i.IsFolder));
    }

    [Theory]
    [InlineData(@"C:\Users\me", @"C:\Users")]
    [InlineData(@"C:\Users", @"C:\")]
    [InlineData(@"C:\", "")]
    public void The_folder_above_is_found(string path, string parent)
    {
        Assert.Equal(parent, FilesViewModel.Parent(path));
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
        Assert.Equal("Online", pc.App.LinkText);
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
        Assert.Null(new AppSettings(_folder.File("pc9")).Now.InternetServer);
    }
}
