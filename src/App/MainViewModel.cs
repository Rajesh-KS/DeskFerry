using System.Collections.ObjectModel;
using System.IO;
using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Audio;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Files;
using DeskFerry.Core.Lan;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using DeskFerry.Core.Session;

namespace DeskFerry.App;

public enum Stage
{
    Idle,

    /// <summary>This PC asked to connect and waits for the other one.</summary>
    Calling,

    /// <summary>Someone wants to connect to this PC.</summary>
    Asked,

    /// <summary>The host said yes. Nothing is sent or shown until the password is right.</summary>
    Verifying,

    /// <summary>On the host: someone types the access password. Nobody here has to do anything.</summary>
    Unattended,

    /// <summary>The password was right. Data is encrypted from PC to PC.</summary>
    InSession,
}

public enum Page { Home, Devices, History, Security, Settings }

public sealed record ChatLine(string Text, bool IsMine);

/// <summary>
/// Everything the main window shows and does, without any window code.
/// All members are used on the UI thread; <paramref name="onUi"/> brings network events there.
/// </summary>
public sealed class MainViewModel : Observable, IAsyncDisposable
{
    public const int MaxMessage = 2000;
    private const int MaxLines = 500;

    /// <summary>For the access password. Nobody else can connect meanwhile, so it is short.</summary>
    private static readonly TimeSpan UnattendedTime = TimeSpan.FromMinutes(1);

    /// <summary>A PC in the same network answers within milliseconds, if it is there.</summary>
    private static readonly TimeSpan FindTime = TimeSpan.FromMilliseconds(700);

    private readonly DeviceKey _key;
    private readonly AppSettings _settings;
    private readonly AppDevices _devices;
    private readonly SessionHistory _history;
    private readonly Func<Action, Task> _onUi;
    private readonly TimeSpan _passwordTime;
    private readonly PasswordGuard _guard = new(TimeProvider.System);
    private readonly Command[] _commands;

    private LanHost? _lanHost;
    private Line? _home; // to the server in this app, for calls from the same network
    private Line? _net; // to the server on the internet
    private Line? _visit; // to the server in the app of the PC that we call
    private volatile Line? _line; // the one of the session or call
    private TaskCompletionSource<bool>? _visiting;
    private uint _calls; // counts calls, to notice that one was cancelled while it looked for the PC
    private Task _restarting = Task.CompletedTask;
    private volatile uint _session;
    private volatile SecureSession? _secure;
    private volatile SessionRoute? _route;
    private volatile DirectPath? _path;
    private volatile HostSide? _host;
    private volatile RemoteViewModel? _remote;
    private volatile FileTransfers? _files;
    private volatile ClipboardShare? _clipboard;
    private volatile SessionSound? _sound;
    private DateTimeOffset _openedAt;
    private SessionMode _sessionMode;
    private DeviceId _me;
    private DeviceId _peer;
    private bool _accepted;
    private Access _access = Access.Ask;
    private string? _savedSecret; // the stretched access password of the PC that we connect to
    private readonly OwnAccess _ownAccess;

    public MainViewModel(DeviceKey key, AppSettings settings, AppDevices devices, Func<Action, Task> onUi, TimeSpan? passwordTime = null)
    {
        _passwordTime = passwordTime ?? TimeSpan.FromMinutes(5);
        _key = key;
        _settings = settings;
        _devices = devices;
        _history = new SessionHistory(settings.Folder);
        _onUi = onUi;
        _ownAccess = new OwnAccess(settings, devices.Secrets);
        Settings = new SettingsViewModel(settings, devices, _ownAccess, () => _me, RestartAsync);
        Devices = new DevicesViewModel(settings, CheckAsync, ConnectAsync);
        _commands =
        [
            SaveServerCommand = new Command(SaveServerAsync),
            EditServerCommand = new Command(EditServer),
            SetUpServerCommand = new Command(SetUpServerAsync, () => !IsSettingUpServer),
            NoServerCommand = new Command(UseNoServerAsync, () => _settings.Now.InternetServer is not null),
            SaveDeviceCommand = new Command(SaveDevice, () => CanSaveDevice),
            RetryCommand = new Command(RestartAsync, () => _link.State == LinkState.Stopped),
            CheckCommand = new Command(CheckPartnerAsync, () => DeviceId.TryParse(PartnerId, out _)),
            ConnectCommand = new Command(ConnectAsync, () => CanConnect && DeviceId.TryParse(PartnerId, out _)),
            AcceptCommand = new Command(AcceptAsync, () => Stage == Stage.Asked),
            DeclineCommand = new Command(DeclineAsync, () => Stage == Stage.Asked),
            NewPasswordCommand = new Command(NewPassword),
            HidePasswordCommand = new Command(HidePassword),
            EnterPasswordCommand = new Command(EnterPasswordAsync, () => CanEnterPassword && !string.IsNullOrWhiteSpace(PasswordInput)),
            DisconnectCommand = new Command(DisconnectAsync, () => Stage is Stage.Calling or Stage.Verifying or Stage.Unattended or Stage.InSession),
            ToggleControlCommand = new Command(ToggleControlAsync, () => CanGiveControl),
            SendCommand = new Command(SendAsync, () => Stage == Stage.InSession && CanChat && Draft.Trim().Length is > 0 and <= MaxMessage),
        ];
        _guard.Changed += () => _ = _onUi(() =>
        {
            Changed(nameof(Password));
            Changed(nameof(ShownPassword));
        });
    }

    public SettingsViewModel Settings { get; }
    public DevicesViewModel Devices { get; }

    public Command SaveDeviceCommand { get; }
    public Command SaveServerCommand { get; }
    public Command EditServerCommand { get; }
    public Command SetUpServerCommand { get; }
    public Command NoServerCommand { get; }
    public Command RetryCommand { get; }
    public Command CheckCommand { get; }
    public Command ConnectCommand { get; }
    public Command AcceptCommand { get; }
    public Command DeclineCommand { get; }
    public Command NewPasswordCommand { get; }
    public Command HidePasswordCommand { get; }
    public Command EnterPasswordCommand { get; }
    public Command DisconnectCommand { get; }
    public Command ToggleControlCommand { get; }
    public Command SendCommand { get; }

    // Pages of the window. A session or its password question covers them.

    public Page Page { get => field; set => Set(ref field, value); } = Page.Home;
    public bool IsHome { get => Page == Page.Home; set { if (value) Page = Page.Home; } }
    public bool IsDevices { get => Page == Page.Devices; set { if (value) Page = Page.Devices; } }
    public bool IsHistory { get => Page == Page.History; set { if (value) Page = Page.History; } }
    public bool IsSecurity { get => Page == Page.Security; set { if (value) Page = Page.Security; } }
    public bool IsSettings { get => Page == Page.Settings; set { if (value) Page = Page.Settings; } }
    private bool ShowsPages => Stage is not (Stage.Verifying or Stage.InSession);
    public bool ShowsHome => ShowsPages && IsHome;
    public bool ShowsDevices => ShowsPages && IsDevices;
    public bool ShowsHistory => ShowsPages && IsHistory;
    public bool ShowsSecurity => ShowsPages && IsSecurity;
    public bool ShowsSettings => ShowsPages && IsSettings;

    // The network. The user does not have to care about servers; the settings show the one on the internet.

    /// <summary>The address or the whole code that the user types or pastes.</summary>
    public string ServerCode { get => field; set => Set(ref field, value); } = "";

    /// <summary>Lets DeskFerry put a server into the Cloudflare account of the user. It is never saved.</summary>
    public string CloudToken { get => field; set => Set(ref field, value); } = "";
    public bool WantsNewServerPassword { get => field; set => Set(ref field, value); }
    public bool IsSettingUpServer { get => field; private set => Set(ref field, value); }
    public string? SetupText { get => field; private set => Set(ref field, value); }
    private string? _replacing; // the token with which the user was told that a server would get a new password

    public string? ServerCodeError { get => field; private set => Set(ref field, value); }
    public bool IsEditingServer { get => field; private set => Set(ref field, value); }

    /// <summary>The server for PCs in other networks, from the settings.</summary>
    private ServerAddress? InternetServer => !ServerAddress.TryParse(_settings.Now.InternetServer, out var address) ? null
        : _settings.Now.InternetServerKey is { } key ? address with { Key = _devices.Secrets.Unprotect(key) }
        : address;

    /// <summary>All that a friend needs to use the same server. Empty without a server. It contains the password.</summary>
    public string UsedServerCode => InternetServer?.Code ?? "";
    public bool CanShareServer => InternetServer is not null;
    public string ServerButtonText => CanShareServer ? "Change" : "Set up";
    public string ServerText => InternetServer is not { } server ? "None"
        : server.Web is { } web ? web.Authority
        : $"{server.Host}:{server.Port}";

    private LinkChanged _link = new(LinkState.Connecting);

    /// <summary>Reachable from other networks.</summary>
    public bool IsOnline => _link.State == LinkState.Online;
    public bool IsStopped => _link is { State: LinkState.Stopped, Problem: not null };

    /// <summary>This PC can connect at least in its own network.</summary>
    public bool IsReady => IsOnline || _devices.Network is not null && IsInNetwork;
    private bool IsInNetwork { get; set; }

    public string LinkText => _link switch
    {
        { State: LinkState.Online } => "Online",
        { State: LinkState.Connecting } => "Connecting…",
        { Problem: LinkProblem.NotTrusted } => "This is not the server in your server code. Check the code.",
        { Problem: LinkProblem.WrongVersion } => "The app and the internet server have different versions.",
        { Problem: LinkProblem.Replaced } => "DeskFerry is already open with this ID somewhere else.",
        { Problem: LinkProblem.LoginFailed } => "The internet server refused this PC.",
        { Problem: LinkProblem.WrongServerKey } => "Wrong password for the internet server. Change it in the settings.",
        _ when IsReady => "This network only",
        { Problem: LinkProblem.TooMany } => "The server is limiting this network. Trying again…",
        { Problem: LinkProblem.ServerProblem } => "The server has a problem. Trying again…",
        { Problem: LinkProblem.Lost } => "Lost the internet server. Trying again…",
        { Problem: LinkProblem.Unreachable } => "Cannot reach the internet server. Trying again…",
        _ => "No network",
    };

    /// <summary>What <see cref="LinkText"/> means for the user.</summary>
    public string LinkHint => IsOnline ? "This PC can connect with any PC that is online."
        : _link.State == LinkState.Connecting ? ""
        : !IsReady ? ""
        : !CanShareServer ? "PCs in the same network can connect. For other networks, set an internet server in the settings."
        : "PCs in the same network can connect. The internet server does not answer.";

    // This PC

    public string MyId { get => field; private set => Set(ref field, value); } = "--- --- ---";

    /// <summary>The one-time password. Whoever this PC accepts must type it.</summary>
    public string Password => OneTimePassword.Format(_guard.Password);
    public string ShownPassword => IsPasswordHidden ? "•••• ••••" : Password;
    public bool IsPasswordHidden { get => field; private set => Set(ref field, value); }
    public string IdAndPassword => $"DeskFerry ID: {MyId}\nPassword: {Password}";

    // The other PC

    public string PartnerId
    {
        get => field;
        set
        {
            if (!Set(ref field, value))
                return;
            PartnerStatus = "";
            if (DeviceId.TryParse(value, out _))
                _ = CheckPartnerAsync();
        }
    } = "";

    /// <summary>Online, Offline, Try again later, or empty.</summary>
    public string PartnerStatus { get => field; private set => Set(ref field, value); } = "";

    /// <summary>What Connect asks for.</summary>
    public SessionMode Mode
    {
        get => field;
        set
        {
            if (!Set(ref field, value))
                return;
            Changed(nameof(IsControlMode));
            Changed(nameof(IsViewMode));
            Changed(nameof(IsFilesMode));
            Changed(nameof(IsChatMode));
        }
    } = SessionMode.RemoteControl;

    public bool IsControlMode { get => Mode == SessionMode.RemoteControl; set { if (value) Mode = SessionMode.RemoteControl; } }
    public bool IsViewMode { get => Mode == SessionMode.ViewOnly; set { if (value) Mode = SessionMode.ViewOnly; } }
    public bool IsFilesMode { get => Mode == SessionMode.FilesOnly; set { if (value) Mode = SessionMode.FilesOnly; } }
    public bool IsChatMode { get => Mode == SessionMode.ChatOnly; set { if (value) Mode = SessionMode.ChatOnly; } }

    // The request on the screen of the host

    public string AskedText { get => field; private set => Set(ref field, value); } = "";

    /// <summary>What the other PC calls itself. Nobody has checked it.</summary>
    public string AskedName { get => field; private set => Set(ref field, value); } = "";
    public bool IsFirstTime { get => field; private set => Set(ref field, value); }
    public int SecondsLeft { get => field; private set => Set(ref field, value); }
    public bool WantsControl { get => field; private set => Set(ref field, value); }
    public bool WantsScreen { get => field; private set => Set(ref field, value); }
    public bool WantsFiles { get => field; private set => Set(ref field, value); }
    public bool AllowControl { get => field; set => Set(ref field, value); }
    public bool AllowClipboard { get => field; set => Set(ref field, value); }
    public bool AllowFiles { get => field; set => Set(ref field, value); }

    /// <summary>Lets them look through all folders. Copying a file still needs a yes each time.</summary>
    public bool AllowBrowse { get => field; set => Set(ref field, value); }
    public bool AllowChat { get => field; set => Set(ref field, value); }
    public bool WantsVoice { get => field; private set => Set(ref field, value); }

    /// <summary>To talk with each other. The microphone of this PC stays off until its user turns it on.</summary>
    public bool AllowVoice { get => field; set => Set(ref field, value); }

    /// <summary>They can listen to everything that this PC plays.</summary>
    public bool AllowSound { get => field; set => Set(ref field, value); }

    // Session

    public Stage Stage { get => field; private set => Set(ref field, value); }
    public string PeerId { get => field; private set => Set(ref field, value); } = "";

    /// <summary>On the controller while a session is open.</summary>
    public RemoteViewModel? Remote { get => field; private set => Set(ref field, value); }

    /// <summary>True while the window should show the other PC's screen instead of the usual pages.</summary>
    public bool IsRemoteScreen => Remote is { Mode: SessionMode.RemoteControl or SessionMode.ViewOnly };

    /// <summary>For the sign that the host always sees, for example "123 456 789 can see and control this PC".</summary>
    public string HostText => _host is not { } host ? ""
        : host.Allowed.HasFlag(Permissions.Control) ? $"{PeerId} can see and control this PC"
        : host.Allowed.HasFlag(Permissions.Screen) ? $"{PeerId} can see this PC"
        : $"{PeerId} is connected to this PC";

    /// <summary>The host can take the mouse and keyboard back, and give them again.</summary>
    public bool PeerHasControl => _host?.Allowed.HasFlag(Permissions.Control) == true;
    public bool CanGiveControl => _host is not null && _sessionMode == SessionMode.RemoteControl;
    public bool CanChat => Has(Permissions.Chat);
    public bool CanSendFiles => Has(Permissions.Files);
    public bool CanBrowse => !IsHost && Has(Permissions.Browse);

    public bool CanTalk => Has(Permissions.Voice);
    public bool CanListen => !IsHost && Has(Permissions.SystemSound);

    public bool IsMicrophoneOn { get => _sound?.IsMicrophoneOn == true; set => _ = _sound?.SetMicrophoneAsync(value); }

    /// <summary>On the controller: play the sound of the other PC here.</summary>
    public bool IsSoundOn { get => !IsHost && _sound?.IsSoundOn == true; set => _ = _sound?.SetSoundAsync(value); }

    /// <summary>Who can be heard, or what is wrong with the devices. Can be empty.</summary>
    public string SoundText => _sound is not { } sound ? ""
        : sound.Problem.Length > 0 ? sound.Problem
        : sound.IsTheirMicrophoneOn ? "Their microphone is on"
        : IsHost && sound.IsSoundOn ? "They hear the sound of this PC"
        : "";

    /// <summary>While a session is open.</summary>
    public FilesViewModel? Files { get => field; private set => Set(ref field, value); }

    public IReadOnlyList<HistoryItem> History => [.. _history.All.Select(HistoryItem.From)];
    public bool IsHistoryEmpty => _history.All.Count == 0;

    /// <summary>Wrong passwords that others typed for this PC, the newest first.</summary>
    public IReadOnlyList<WrongTry> WrongTries => _history.Wrong;
    public bool HasNoWrongTries => _history.Wrong.Count == 0;

    private bool Has(Permissions permission) => (_host?.Allowed ?? _remote?.Allowed ?? Permissions.None).HasFlag(permission);

    /// <summary>True if the other PC connects to this one.</summary>
    public bool IsHost { get => field; private set => Set(ref field, value); }

    public string PasswordInput { get => field; set => Set(ref field, value); } = "";
    public string PasswordError { get => field; private set => Set(ref field, value); } = "";
    public bool IsCheckingPassword { get => field; private set => Set(ref field, value); }
    private bool CanEnterPassword => Stage == Stage.Verifying && !IsHost && !IsCheckingPassword;

    public ObservableCollection<ChatLine> Messages { get; } = [];
    public string Draft { get => field; set => Set(ref field, value); } = "";

    /// <summary>One sentence about the last thing that happened, or empty.</summary>
    public string Notice { get => field; private set => Set(ref field, value); } = "";

    public async Task StartAsync()
    {
        await RestartAsync();
    }

    public async Task SaveServerAsync()
    {
        if (ServerCode.Trim().Length == 0)
        {
            await UseNoServerAsync();
            return;
        }

        if (!ServerAddress.TryParse(ServerCode, out var address))
        {
            ServerCodeError = "This is not the code of a server. It looks like https://name/#password or address:7443#long-code.";
            return;
        }

        if (address.Web is not null)
        {
            var key = address.Key ?? (InternetServer is { } used && used.Web == address.Web ? used.Key : null) ?? "";
            if (ServerAddress.KeyProblem(key) is { } problem)
            {
                ServerCodeError = problem;
                return;
            }

            address = address with { Key = key };
        }

        if (SaveServer(address))
            await RestartAsync();
    }

    /// <summary>Puts a server into the user's own account at Cloudflare and uses it.</summary>
    public async Task SetUpServerAsync()
    {
        if (CloudSetup.FindToken(CloudToken) is not { } token)
        {
            ServerCodeError = "Paste the token here that Cloudflare shows after \"Create token\".";
            return;
        }

        ServerCodeError = null;
        IsSettingUpServer = true;
        try
        {
            var server = await _devices.Cloud.RunAsync(token, InternetServer, WantsNewServerPassword || token == _replacing, text => SetupText = text);
            if (!SaveServer(server.Address))
                return;
            CloudToken = "";
            WantsNewServerPassword = false;
            await RestartAsync();
            if (!server.Answers)
            {
                IsEditingServer = true;
                ServerCodeError = "The server is in your account now, but it does not answer yet. A new address can take some minutes. DeskFerry keeps trying.";
            }
        }
        catch (CloudSetupException e) when (e.Problem == CloudProblem.ServerExists)
        {
            _replacing = token;
            ServerCodeError = "Your account has a DeskFerry server already. To use it here, press \"Copy code for a friend\" on your other PC and paste the code above. If you do not have the code anymore, press \"Set up my server\" again: the server then gets a new password, and all other PCs need the new code.";
        }
        catch (CloudSetupException e)
        {
            ServerCodeError = e.Message;
        }
        finally
        {
            IsSettingUpServer = false;
            SetupText = null;
        }
    }

    private async Task UseNoServerAsync()
    {
        if (SaveServer(null))
            await RestartAsync();
    }

    private bool SaveServer(ServerAddress? server)
    {
        try
        {
            var key = server?.Key is { } secret ? _devices.Secrets.Protect(secret) : null;
            _settings.Change(s => s with { InternetServer = server?.ToString(), InternetServerKey = key });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ServerCodeError = $"Could not save: {e.Message}";
            return false;
        }

        ServerCodeError = null;
        IsEditingServer = false;
        return true;
    }

    public Task EditServer()
    {
        ServerCode = InternetServer is { } server ? (server with { Key = null }).Code : "";
        CloudToken = "";
        WantsNewServerPassword = false;
        ServerCodeError = null;
        IsEditingServer = !IsEditingServer;
        return Task.CompletedTask;
    }

    public async Task CheckPartnerAsync()
    {
        if (!DeviceId.TryParse(PartnerId, out var id))
            return;
        var status = await CheckAsync(id);
        await _onUi(() =>
        {
            if (DeviceId.TryParse(PartnerId, out var now) && now == id) // not typed over in the meantime
                PartnerStatus = status;
        });
    }

    /// <summary>Cancelled so quickly that the server's answer to the request is still on its way.</summary>
    private bool Cancelled { get => field; set => Set(ref field, value); }

    private bool CanConnect => (IsOnline || _devices.Network is not null) && Stage == Stage.Idle && !Cancelled;

    private Task<ServerAddress?> FindAsync(DeviceId id) => _devices.Network?.FindAsync(id, FindTime) ?? Task.FromResult<ServerAddress?>(null);

    /// <summary>For a PC of one's own: nobody has to accept, but it needs the access password of that PC.</summary>
    public bool UsesAccessPassword { get => field; set => Set(ref field, value); }

    /// <summary>While the password is asked: it is an access password and not a one-time password.</summary>
    public bool NeedsAccessPassword { get => field; private set => Set(ref field, value); }

    /// <summary>Save the access password for the next time, encrypted for this Windows user.</summary>
    public bool RemembersPassword { get => field; set => Set(ref field, value); }

    public bool CanSaveDevice => DeviceId.TryParse(PartnerId, out var id) && id != _me && Devices.Find(id.ToString()) is null;

    private Task SaveDevice()
    {
        if (DeviceId.TryParse(PartnerId, out var id) && CanSaveDevice && Devices.Save(new SavedDevice(id.ToString(), "PC", UsesAccessPassword, null)))
            Notice = $"{id} is now on the page My devices.";
        Changed(nameof(CanSaveDevice));
        return Task.CompletedTask;
    }

    private async Task<string> CheckAsync(DeviceId id)
    {
        var near = FindAsync(id);
        var isOnline = IsOnline;
        var far = isOnline && _net is { } net ? net.CheckAsync(id) : Task.FromResult(Availability.Offline);
        if (await Task.WhenAny(near, far) == near && await near is not null)
            return "Online"; // the internet can take longer
        return await far == Availability.Online || await near is not null ? "Online"
            : await far == Availability.TryLater ? "Try again later"
            : isOnline ? "Offline"
            : _devices.Network is null ? ""
            : "Not in this network";
    }

    private Task ConnectAsync(SavedDevice device)
    {
        Page = Page.Home;
        PartnerId = device.Id;
        UsesAccessPassword = device.IsMine;
        return ConnectAsync();
    }

    public async Task ConnectAsync()
    {
        if (!CanConnect || !DeviceId.TryParse(PartnerId, out var id))
            return;
        _access = UsesAccessPassword ? Access.Password : Access.Ask;
        NeedsAccessPassword = UsesAccessPassword;
        RemembersPassword = false;
        _savedSecret = UsesAccessPassword && Devices.Find(id.ToString())?.Secret is { } secret ? _devices.Secrets.Unprotect(secret) : null;
        _session = 0;
        Notice = "";
        _peer = id;
        PeerId = id.ToString();
        AskedName = "";
        Stage = Stage.Calling;
        _sessionMode = Mode;
        var call = ++_calls;
        if (id == _me)
        {
            BecomeIdle("That is the ID of this PC.");
            return;
        }

        // The same network first: it is faster and needs nobody else.
        var line = await FindAsync(id) is { } near && IsStillCalling() ? await VisitAsync(near) : null;
        await _onUi(() =>
        {
            if (!IsStillCalling())
                return;
            line ??= IsOnline ? _net : null;
            _line = line;
            if (line is null)
                BecomeIdle(!CanShareServer
                    ? $"{id} is not in this network."
                    : $"{id} is not in this network, and the internet server does not answer.");
        });
        if (line is not null && line == _line)
            await line.SendAsync(new Connect(id, Mode, Settings.UsedName, _access)); // if the link is gone, the link event resets the stage

        bool IsStillCalling() => call == _calls && Stage == Stage.Calling;
    }

    /// <summary>Opens a connection to the server in the app of the other PC. Null if that does not work.</summary>
    private async Task<Line?> VisitAsync(ServerAddress near)
    {
        await EndVisitAsync();
        var visiting = _visiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var visit = _visit = new Line(near, _key, _me, ReceiveAsync, new ClientOptions { Once = true, ConnectTime = TimeSpan.FromSeconds(4) });
        visit.Start(ShowMistakeAsync);
        return await visiting.Task ? visit : null;
    }

    private Task EndVisitAsync()
    {
        var visit = _visit;
        _visit = null;
        _visiting?.TrySetResult(false);
        return visit?.StopAsync() ?? Task.CompletedTask;
    }

    public Task AcceptAsync()
    {
        if (Stage != Stage.Asked)
            return Task.CompletedTask;
        _accepted = true;
        return SendAsync(new Answer(_session, AnswerKind.Yes));
    }

    public Task DeclineAsync()
    {
        if (Stage != Stage.Asked)
            return Task.CompletedTask;
        var line = _line;
        _line = null;
        Stage = Stage.Idle;
        return line?.SendAsync(new Answer(_session, AnswerKind.No)).AsTask() ?? Task.CompletedTask;
    }

    /// <summary>Also lifts a block after wrong passwords.</summary>
    private Task NewPassword()
    {
        _guard.Renew();
        return Task.CompletedTask;
    }

    private Task HidePassword()
    {
        IsPasswordHidden = !IsPasswordHidden;
        Changed(nameof(ShownPassword));
        return Task.CompletedTask;
    }

    public async Task EnterPasswordAsync()
    {
        if (!CanEnterPassword || _secure is not { } secure)
            return;
        if (NeedsAccessPassword)
        {
            if (PasswordInput.Length < AccessPassword.MinLength)
            {
                PasswordError = $"An access password has at least {AccessPassword.MinLength} characters.";
                return;
            }

            var typed = PasswordInput;
            await TryAsync(secure, () => AccessPassword.Stretch(typed, _peer));
            return;
        }

        if (!OneTimePassword.TryRead(PasswordInput, out var password))
        {
            PasswordError = "The password has 8 letters and numbers. 0, O, 1 and I are never used.";
            return;
        }

        await TryAsync(secure, () => password);
    }

    private async Task TryAsync(SecureSession secure, Func<string> password)
    {
        PasswordError = "";
        IsCheckingPassword = true;
        await Task.Run(async () => // a moment of heavy mathematics
        {
            var used = password();
            _savedSecret = used;
            await secure.TryPasswordAsync(used);
        });
    }

    /// <summary>Ends the session, or cancels the request if the other PC has not answered yet.</summary>
    public async Task DisconnectAsync()
    {
        if (Stage is not (Stage.Calling or Stage.Verifying or Stage.Unattended or Stage.InSession))
            return;
        if (Stage == Stage.Verifying && IsHost)
            _guard.Renew(); // it may have been told to the wrong person
        Cancelled = _session == 0 && _line is not null && _line == _net; // its answer is still on the way
        if (_session == 0)
            BecomeIdle("");
        else
            await EndAsync(Stage == Stage.Calling ? "" : "The session has ended.");
    }

    public async Task SendAsync()
    {
        var text = Draft.Trim();
        if (Stage != Stage.InSession || !CanChat || text.Length is 0 or > MaxMessage)
            return;
        Draft = "";
        AddLine(new ChatLine(text, IsMine: true));
        if (_secure is { } secure)
            await secure.SendAsync(new Chat(text).Encode());
    }

    private async Task ToggleControlAsync()
    {
        if (_host is not { } host || !CanGiveControl)
            return;
        await host.AllowAsync(host.Allowed ^ Permissions.Control);
        ShowPermissions();
    }

    private void ShowPermissions()
    {
        Changed(nameof(IsRemoteScreen));
        Changed(nameof(HostText));
        Changed(nameof(PeerHasControl));
        Changed(nameof(CanGiveControl));
        Changed(nameof(CanChat));
        Changed(nameof(CanSendFiles));
        Changed(nameof(CanBrowse));
        Changed(nameof(CanTalk));
        Changed(nameof(CanListen));
        ShowSound();
    }

    private void ShowSound()
    {
        Changed(nameof(IsMicrophoneOn));
        Changed(nameof(IsSoundOn));
        Changed(nameof(SoundText));
    }

    /// <summary>Can come from any thread. A session may just be opening on the one of the UI.</summary>
    public async ValueTask DisposeAsync()
    {
        await _onUi(() =>
        {
            if (Stage != Stage.Idle)
                BecomeIdle("The connection was closed.");
        });
        await StopLinesAsync();
    }

    private async Task EndAsync(string notice)
    {
        var (session, line, visit) = (_session, _line, _visit);
        _visit = null; // it still has to say goodbye
        BecomeIdle(notice);
        if (line is not null)
            await line.SendAsync(new EndSession(session));
        if (visit is not null)
            await visit.StopAsync();
    }

    /// <summary>Every way out of a session goes through here.</summary>
    private void BecomeIdle(string notice)
    {
        if (Stage == Stage.InSession)
        {
            _history.Add(new PastSession(_openedAt, DateTimeOffset.Now - _openedAt, PeerId, AskedName, IsHost, _sessionMode, _access == Access.Password));
            Changed(nameof(History));
            Changed(nameof(IsHistoryEmpty));
        }

        _line = null;
        _ = EndVisitAsync();
        _secure?.Close();
        _secure = null;
        _route = null;
        if (_path is { } path)
            _ = path.DisposeAsync().AsTask(); // closes the direct connection
        _path = null;
        if (_host is { } host)
            _ = host.DisposeAsync().AsTask(); // stops the screen and lets go of all keys
        if (_files is { } files)
            _ = files.DisposeAsync().AsTask(); // removes half files
        _clipboard?.Dispose();
        _sound?.Dispose(); // the microphone is off from here on
        _host = null;
        _remote = null;
        _files = null;
        _clipboard = null;
        _sound = null;
        Remote?.Dispose();
        Remote = null;
        Files = null;
        ShowPermissions();
        PasswordInput = "";
        PasswordError = "";
        _savedSecret = null;
        IsCheckingPassword = false;
        Notice = notice;
        Stage = Stage.Idle;
    }

    private async Task SendAsync(Message message)
    {
        if (_line is { } line)
            await line.SendAsync(message);
    }

    /// <summary>One restart at a time, or two connections with the same key would fight.</summary>
    private Task RestartAsync() => _restarting = RestartAfterAsync(_restarting);

    private async Task RestartAfterAsync(Task previous)
    {
        await previous;
        await StopLinesAsync();
        _me = DeviceId.For(_key.PublicKey, _settings.Now.IdChoice);
        MyId = _me.ToString();
        if (!_ownAccess.Follow(_me))
            Notice = "This PC has a new ID, so its access password was turned off. Set it again in the settings.";
        Settings.ShowAccess();

        if (_devices.Network is { } network && !_settings.Now.HidesInNetwork && await LanHost.StartAsync(network, _me, _key.PublicKey) is { } host)
        {
            _lanHost = host;
            _home = new Line(host.Address, _key, _me, ReceiveAsync);
            _home.Start(ShowMistakeAsync);
        }

        if (InternetServer is { } address)
        {
            SetLink(new LinkChanged(LinkState.Connecting));
            _net = new Line(address, _key, _me, ReceiveAsync);
            _net.Start(ShowMistakeAsync);
        }
        else
            SetLink(new LinkChanged(LinkState.Stopped)); // nothing is wrong, there is just none
    }

    private async Task StopLinesAsync()
    {
        var (net, home, host) = (_net, _home, _lanHost);
        (_net, _home, _lanHost) = (null, null, null);
        if (Stage != Stage.Idle)
            BecomeIdle("The connection was closed.");
        Cancelled = false;
        await EndVisitAsync();
        await (net?.StopAsync() ?? Task.CompletedTask);
        await (home?.StopAsync() ?? Task.CompletedTask);
        if (host is not null)
            await host.DisposeAsync();
    }

    /// <summary>A mistake in the app itself.</summary>
    private Task ShowMistakeAsync(Exception e) => _onUi(() => Notice = $"Unexpected error: {e.Message}");

    /// <summary>Events arrive one at a time. Decryption happens here, before the UI thread is used.</summary>
    private async Task ReceiveAsync(Line line, ClientEvent e)
    {
        if (e is not Received { Message: Data data })
        {
            await _onUi(() => Handle(line, e));
            return;
        }

        if (_route is { } route && line == _line && data.Session == _session)
            await route.ReceiveRelayedAsync(data.Bytes);
    }

    /// <summary>For messages through the server and direct ones, one at a time and in order.</summary>
    private async Task ReceiveAsync(SecureSession secure, byte[] bytes)
    {
        if (secure != _secure)
            return;
        try
        {
            switch (await secure.ReceiveAsync(bytes))
            {
                case Plain plain:
                    await HandleAsync(secure, SessionMessage.Decode(plain.Bytes));
                    break;
                case { } result:
                    await _onUi(() => Handle(secure, result));
                    break;
            }
        }
        catch (ProtocolException)
        {
            await _onUi(() =>
            {
                if (secure == _secure)
                    _ = EndAsync("The session was closed because the other PC sent something that this version does not understand.");
            });
        }
        catch (TamperedException)
        {
            await _onUi(() =>
            {
                if (secure == _secure)
                    _ = EndAsync("The session was closed because data was changed or lost on the way.");
            });
        }
    }

    private async Task HandleAsync(SecureSession secure, SessionMessage? message)
    {
        if (message is Chat chat)
            await _onUi(() =>
            {
                if (secure == _secure && Stage == Stage.InSession && CanChat)
                    AddLine(new ChatLine(chat.Text.Length > MaxMessage ? chat.Text[..MaxMessage] : chat.Text, IsMine: false));
            });
        else if (message is ClipboardPart copied)
            await (_clipboard?.HandleAsync(copied) ?? Task.CompletedTask);
        else if (message is FileOffer or FileAnswer or FilePart or FileEnd or FileResult or FileCancel or FileProgress
                 or ListFolder or FolderListing or GetFile or GetFileRefused)
            await (_files?.HandleAsync(message) ?? Task.CompletedTask);
        else if (message is DirectOffer or DirectSwitch)
            _path?.Handle(message);
        else if (message is Voice or MicState or WantSound or PcSound)
            _sound?.Handle(message);
        else if (message is not null)
            await (_host?.HandleAsync(message) ?? _remote?.HandleAsync(message) ?? Task.CompletedTask);
    }

    /// <summary>The password was right: start what the mode and the permissions allow.</summary>
    private void OpenSession(SecureSession secure)
    {
        Messages.Clear();
        Draft = "";
        PasswordInput = "";
        IsCheckingPassword = false;
        Notice = "";
        _openedAt = DateTimeOffset.Now;
        ValueTask<bool> SendAsync(SessionMessage message) => secure.SendAsync(message.Encode());
        var isUnattended = IsHost && _access == Access.Password;
        var files = new FileTransfers(Settings.ReceiveFolder, SendAsync, () => Has(Permissions.Files), canBrowse: () => IsHost && Has(Permissions.Browse), isUnattended);
        _files = files;
        Files = new FilesViewModel(files, _onUi);
        _clipboard = new ClipboardShare(_devices.Clipboard, SendAsync, () => Has(Permissions.Clipboard));
        var sound = new SessionSound(_devices.Sound, SendAsync, () => _host?.Allowed ?? _remote?.Allowed ?? Permissions.None, IsHost);
        sound.Changed += () => _ = _onUi(ShowSound);
        _sound = sound;
        if (IsHost)
        {
            var allowed = Permissions.Screen
                | (AllowControl ? Permissions.Control : 0)
                | (AllowClipboard ? Permissions.Clipboard : 0)
                | (AllowFiles ? Permissions.Files : 0)
                | (AllowFiles && AllowBrowse ? Permissions.Browse : 0)
                | (AllowChat ? Permissions.Chat : 0)
                | (AllowVoice ? Permissions.Voice : 0)
                | (AllowSound ? Permissions.SystemSound : 0)
                | (_devices.Limit & Permissions.CtrlAltDel);
            allowed &= _devices.Limit;
            var host = new HostSide(_sessionMode, allowed, _devices.OpenScreen, _devices.Images, _devices.Video, _devices.Input, SendAsync);
            _host = host;
            _ = host.StartAsync();
            ShowPermissions();
        }
        else
        {
            var (route, isFar) = (_route!, _line == _net);
            var remote = new RemoteViewModel(_devices.Images, _devices.Video, _sessionMode, SendAsync, () => route.IsDirect ? "Direct" : isFar ? "Via server" : "Same network", _onUi);
            remote.PropertyChanged += (_, _) =>
            {
                ShowPermissions();
                _ = sound.CheckAsync();
            };
            _remote = remote;
            Remote = remote;
            _ = TickAsync(secure, remote);
        }

        Stage = Stage.InSession;
        if (!IsHost && NeedsAccessPassword && RemembersPassword && _savedSecret is { } secret)
        {
            var device = Devices.Find(PeerId) ?? new SavedDevice(PeerId, "My PC", true, null);
            Devices.Save(device with { IsMine = true, Secret = _devices.Secrets.Protect(secret) });
        }

        _path = Settings.ConnectsDirectly ? new DirectPath(secure, _route!, _devices.OpenNetwork(_line!.Server), IsHost) : null;
        _path?.Start();
    }

    private async Task TickAsync(SecureSession secure, RemoteViewModel remote)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (secure == _secure)
        {
            await remote.TickAsync();
            await timer.WaitForNextTickAsync();
        }
    }

    private async Task CountDownAsync(uint session)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync())
        {
            var goesOn = false;
            await _onUi(() =>
            {
                goesOn = Stage == Stage.Asked && _session == session && SecondsLeft > 0;
                if (goesOn && --SecondsLeft == 0)
                {
                    _ = DeclineAsync();
                    Notice = $"You did not answer {PeerId} in time.";
                }
            });
            if (!goesOn)
                return;
        }
    }

    /// <summary>Removes characters that could make a name look like something else.</summary>
    private static string Clean(string name) => string.Concat(name.Where(c => !char.IsControl(c)
        && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator
            or System.Globalization.UnicodeCategory.ParagraphSeparator))).Trim();

    private void Handle(SecureSession secure, SecureEvent e)
    {
        if (secure != _secure)
            return;
        switch (e)
        {
            case Opened:
                OpenSession(secure);
                break;
            case WrongPassword wrong when IsHost && _access == Access.Password:
                NoteWrongTry();
                if (wrong.TriesLeft == 0)
                    _ = EndAsync($"{PasswordGuard.MaxTries} wrong access passwords from {PeerId}. The access password does not work for a while.");
                break;
            case WrongPassword { TriesLeft: 0 }:
                if (IsHost)
                    NoteWrongTry();
                _ = EndAsync(IsHost
                    ? $"{PasswordGuard.MaxTries} wrong passwords. New requests are blocked for {PasswordGuard.BlockTime.TotalMinutes} minutes. Make a new password to allow them now."
                    : "Too many wrong passwords. The other PC refuses requests for a while.");
                break;
            case WrongPassword wrong when IsHost:
                NoteWrongTry();
                Notice = $"{PeerId} typed a wrong password. {wrong.TriesLeft} tries left.";
                break;
            case WrongPassword wrong:
                IsCheckingPassword = false;
                PasswordInput = "";
                PasswordError = $"Wrong password. {wrong.TriesLeft} tries left.";
                if (NeedsAccessPassword && Devices.Find(PeerId) is { Secret: not null } device)
                    Devices.Save(device with { Secret = null }); // it was changed on that PC
                break;
        }
    }

    private void NoteWrongTry()
    {
        _history.Add(new WrongTry(DateTimeOffset.Now, PeerId, AskedName, _access == Access.Password));
        Changed(nameof(WrongTries));
        Changed(nameof(HasNoWrongTries));
    }

    private void Handle(Line line, ClientEvent e)
    {
        if (e is LinkChanged link)
        {
            Follow(line, link);
            return;
        }

        if (line != _net && line != _home && line != _visit)
            return; // it was just closed
        if (e is Received { Message: Incoming asked } && !CanTake(line))
        {
            _ = line.SendAsync(new Answer(asked.Session, AnswerKind.Busy));
            return;
        }

        if (line == _net && Cancelled && e is Received { Message: ConnectPending or ConnectFailed } answer)
        {
            Cancelled = false;
            if (answer.Message is ConnectPending late)
                _ = line.SendAsync(new EndSession(late.Session));
            return;
        }

        if (e is Received { Message: Incoming })
            _line = line;
        else if (line != _line)
        {
            // The user of this PC decides, not the server: no session without Accept or Connect.
            if (e is Received { Message: SessionStarted unwanted })
                _ = line.SendAsync(new EndSession(unwanted.Session));
            return;
        }

        switch (e)
        {
            case Received { Message: ConnectPending pending }:
                _session = pending.Session;
                break;
            case Received { Message: ConnectFailed failed }:
                if (Stage != Stage.Calling)
                    break;
                BecomeIdle(Explain(failed));
                break;
            case Received { Message: Incoming { Access: Access.Password } incoming }:
                AnswerUnattended(incoming);
                break;
            case Received { Message: Incoming incoming } when _devices.NeedsAccessPassword:
                Refuse(incoming);
                break;
            case Received { Message: Incoming incoming } when _guard.IsBlocked:
                Notice = $"Refused a request from {incoming.Controller}: requests are blocked after {PasswordGuard.MaxTries} wrong passwords. Make a new password to allow them now.";
                Refuse(incoming);
                break;
            case Received { Message: Incoming incoming }:
                _session = incoming.Session;
                _accepted = false;
                _peer = incoming.Controller;
                PeerId = incoming.Controller.ToString();
                ShowRequest(incoming);
                break;
            case Received { Message: SessionStarted started } when Stage == Stage.Unattended && _ownAccess.Guard is null: // just turned off
                _ = EndAsync("");
                break;
            // The user of this PC decides, not the server: no session without Accept or Connect.
            case Received { Message: SessionStarted started } when started.Session != _session
                || !(Stage is Stage.Calling or Stage.Unattended || Stage == Stage.Asked && _accepted):
                _ = SendAsync(new EndSession(started.Session));
                break;
            case Received { Message: SessionStarted }:
                StartPasswordCheck();
                break;
            case Received { Message: SessionEnded ended } when ended.Session == _session:
                if (Stage != Stage.Idle)
                    BecomeIdle(Explain(ended));
                _session = 0;
                break;
        }
    }

    /// <summary>Only the access password decides. Without a guard this PC does not have one.</summary>
    private void AnswerUnattended(Incoming incoming)
    {
        if (_ownAccess.Guard is not { IsBlocked: false })
        {
            Refuse(incoming);
            return;
        }

        _session = incoming.Session;
        _peer = incoming.Controller;
        PeerId = incoming.Controller.ToString();
        AskedName = Clean(incoming.Name);
        _sessionMode = incoming.Mode;
        _access = Access.Password;
        AllowAll(incoming.Mode.Limit());
        Notice = $"{PeerId} is typing the access password of this PC.";
        Stage = Stage.Unattended;
        _ = SendAsync(new Answer(incoming.Session, AnswerKind.Yes));
    }

    /// <summary>One session at a time, over whichever line it comes.</summary>
    private bool CanTake(Line line) => Stage == Stage.Idle || Stage == Stage.Calling && _session == 0 && line == _line; // then our call was too late

    private void Refuse(Incoming incoming)
    {
        _ = SendAsync(new Answer(incoming.Session, AnswerKind.No));
        if (Stage == Stage.Idle)
            _line = null;
    }

    private void AllowAll(Permissions limit)
    {
        AllowControl = limit.HasFlag(Permissions.Control);
        AllowClipboard = limit.HasFlag(Permissions.Clipboard);
        AllowFiles = limit.HasFlag(Permissions.Files);
        AllowBrowse = limit.HasFlag(Permissions.Browse);
        AllowChat = limit.HasFlag(Permissions.Chat);
        AllowVoice = limit.HasFlag(Permissions.Voice);
        AllowSound = limit.HasFlag(Permissions.SystemSound);
    }

    private void ShowRequest(Incoming incoming)
    {
        _access = Access.Ask;
        _sessionMode = incoming.Mode;
        var limit = incoming.Mode.Limit();
        WantsScreen = limit.HasFlag(Permissions.Screen);
        WantsControl = limit.HasFlag(Permissions.Control);
        WantsFiles = limit.HasFlag(Permissions.Files);
        AllowControl = WantsControl;
        AllowClipboard = limit.HasFlag(Permissions.Clipboard);
        AllowFiles = WantsFiles;
        AllowBrowse = false;
        AllowChat = true;
        WantsVoice = limit.HasFlag(Permissions.Voice);
        AllowVoice = WantsVoice;
        AllowSound = false;
        AskedText = incoming.Mode switch
        {
            SessionMode.RemoteControl => "Someone wants to see and control this PC.",
            SessionMode.ViewOnly => "Someone wants to see the screen of this PC.",
            SessionMode.FilesOnly => "Someone wants to exchange files with this PC.",
            _ => "Someone wants to chat with you.",
        };
        AskedName = Clean(incoming.Name);
        IsFirstTime = !_history.WasHere(PeerId);
        SecondsLeft = 30;
        Notice = "";
        Stage = Stage.Asked;
        _ = CountDownAsync(incoming.Session);
    }

    private void StartPasswordCheck()
    {
        // Both sides use what they know themselves, so a lie of the server makes the check fail.
        IsHost = Stage is Stage.Asked or Stage.Unattended;
        Page = Page.Home;
        var (session, line) = (_session, _line!);
        SecureSession? secure = null;
        var route = new SessionRoute(bytes => line.SendAsync(new Data(session, bytes)), bytes => ReceiveAsync(secure!, bytes));
        secure = IsHost
            ? SecureSession.ForHost(new SessionContext(session, _sessionMode, Controller: _peer, Host: _me, _access), _access == Access.Password ? _ownAccess.Guard! : _guard, route.SendAsync)
            : SecureSession.ForController(new SessionContext(session, _sessionMode, Controller: _me, Host: _peer, _access), route.SendAsync);
        _secure = secure;
        _route = route;
        _ = EndIfNoPasswordAsync(secure);
        if (Stage == Stage.Unattended)
            return; // nothing to see or do on this PC
        Notice = "";
        Stage = Stage.Verifying;
        if (_savedSecret is { } saved)
            _ = TryAsync(secure, () => saved);
    }

    private async Task EndIfNoPasswordAsync(SecureSession secure)
    {
        await Task.Delay(Stage == Stage.Unattended && _passwordTime > UnattendedTime ? UnattendedTime : _passwordTime);
        await _onUi(() =>
        {
            if (secure == _secure && Stage is Stage.Verifying or Stage.Unattended)
                _ = EndAsync("The password was not entered in time.");
        });
    }

    private void Follow(Line line, LinkChanged link)
    {
        if (line == _home && link.State == LinkState.Online)
            _lanHost?.Announce();
        if (line == _visit && link.State is LinkState.Online or LinkState.Stopped)
            _visiting?.TrySetResult(link.State == LinkState.Online);
        if (link.State != LinkState.Online && line == _line && Stage != Stage.Idle)
            BecomeIdle(line == _net ? "The connection to the server was lost." : $"The connection to {PeerId} was lost.");
        if (line != _net)
            return;
        if (link.State != LinkState.Online)
            Cancelled = false;
        if (link.Problem == LinkProblem.IdTaken)
            TakeNextId();
        else
            SetLink(link);
    }

    private void SetLink(LinkChanged link)
    {
        _link = link;
        IsInNetwork = LanFinder.HasBroadcast;
        if (link.State != LinkState.Online)
            PartnerStatus = "";
        foreach (var name in (string[])[nameof(IsOnline), nameof(IsStopped), nameof(IsReady), nameof(LinkText), nameof(LinkHint), nameof(ServerText), nameof(CanShareServer), nameof(ServerButtonText)])
            Changed(name);
        if (link.State is LinkState.Online or LinkState.Stopped)
            _ = CheckPartnerAsync();
    }

    /// <summary>Another PC had this ID first. That is rare, and all devices keep their old ID of this PC.</summary>
    private void TakeNextId()
    {
        try
        {
            _settings.Change(s => s with { IdChoice = (s.IdChoice + 1) % DeviceId.Choices });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"Another PC has the ID of this PC, and a new one could not be saved: {e.Message}";
            SetLink(new LinkChanged(LinkState.Stopped, Problem: LinkProblem.LoginFailed));
            return;
        }

        _ = RestartWithNewIdAsync();

        async Task RestartWithNewIdAsync()
        {
            await RestartAsync();
            Notice = "Another PC already uses the old ID of this PC, so it has a new one.";
        }
    }

    private void AddLine(ChatLine line)
    {
        Messages.Add(line);
        if (Messages.Count > MaxLines)
            Messages.RemoveAt(0);
    }

    private static string Explain(ConnectFailed failed) => failed.Reason switch
    {
        ConnectFailure.Offline => $"{failed.Target} is offline or does not exist.",
        ConnectFailure.Busy => $"{failed.Target} is busy.",
        ConnectFailure.Declined => $"{failed.Target} declined.",
        ConnectFailure.TimedOut => $"{failed.Target} did not answer.",
        ConnectFailure.OwnId => "That is the ID of this PC.",
        _ => "Too many attempts. Wait a minute and try again.",
    };

    private string Explain(SessionEnded ended) => (ended.Reason, Stage) switch
    {
        (EndReason.TimedOut, _) => $"You did not answer {PeerId} in time.",
        (EndReason.ConnectionLost, _) => $"{PeerId} lost its connection.",
        (_, Stage.Asked) => $"{PeerId} cancelled the request.",
        _ => "The session has ended.",
    };

    protected override void Changed(string name)
    {
        base.Changed(name);
        if (name is nameof(Stage) or nameof(Page))
            foreach (var page in (string[])[nameof(IsHome), nameof(IsDevices), nameof(IsHistory), nameof(IsSecurity), nameof(IsSettings),
                nameof(ShowsHome), nameof(ShowsDevices), nameof(ShowsHistory), nameof(ShowsSecurity), nameof(ShowsSettings)])
                base.Changed(page);
        if (name is nameof(Page) && Page == Page.Devices)
            _ = Devices.CheckAsync();
        if (name is nameof(PartnerId))
            base.Changed(nameof(CanSaveDevice));
        foreach (var command in _commands ?? [])
            command.Refresh();
    }
}
