using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;

namespace DeskFerry.App;

public enum Stage
{
    Idle,

    /// <summary>This PC asked to connect and waits for the other one.</summary>
    Calling,

    /// <summary>Someone wants to connect to this PC.</summary>
    Asked,
    InSession,
}

public sealed record ChatLine(string Text, bool IsMine);

/// <summary>
/// Everything the main window shows and does, without any window code.
/// All members are used on the UI thread; <paramref name="onUi"/> brings network events there.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    public const int MaxMessage = 2000;
    private const int MaxLines = 500;

    private readonly DeviceKey _key;
    private readonly AppSettings _settings;
    private readonly Func<Action, Task> _onUi;
    private readonly Command[] _commands;

    private ServerClient? _client;
    private CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;
    private Task _restarting = Task.CompletedTask;
    private uint _session;
    private bool _accepted;

    public MainViewModel(DeviceKey key, AppSettings settings, Func<Action, Task> onUi)
    {
        _key = key;
        _settings = settings;
        _onUi = onUi;
        _commands =
        [
            SaveServerCommand = new Command(SaveServerAsync),
            EditServerCommand = new Command(EditServer),
            RetryCommand = new Command(RestartAsync, () => _link.State == LinkState.Stopped),
            CheckCommand = new Command(CheckPartnerAsync, () => IsOnline && DeviceId.TryParse(PartnerId, out _)),
            ConnectCommand = new Command(ConnectAsync, () => CanConnect && DeviceId.TryParse(PartnerId, out _)),
            AcceptCommand = new Command(AcceptAsync, () => Stage == Stage.Asked),
            DeclineCommand = new Command(DeclineAsync, () => Stage == Stage.Asked),
            DisconnectCommand = new Command(DisconnectAsync, () => Stage is Stage.Calling or Stage.InSession),
            SendCommand = new Command(SendAsync, () => Stage == Stage.InSession && Draft.Trim().Length is > 0 and <= MaxMessage),
        ];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Command SaveServerCommand { get; }
    public Command EditServerCommand { get; }
    public Command RetryCommand { get; }
    public Command CheckCommand { get; }
    public Command ConnectCommand { get; }
    public Command AcceptCommand { get; }
    public Command DeclineCommand { get; }
    public Command DisconnectCommand { get; }
    public Command SendCommand { get; }

    // Server

    public string ServerCode { get => field; set => Set(ref field, value); } = "";
    public string? ServerCodeError { get => field; private set => Set(ref field, value); }
    public bool IsEditingServer { get => field; private set => Set(ref field, value); }
    public bool CanCancelEditing => _settings.ServerCode is not null;

    private LinkChanged _link = new(LinkState.Connecting);
    public bool IsOnline => _link.State == LinkState.Online;
    public bool IsStopped => _link.State == LinkState.Stopped;
    public string LinkText => _link switch
    {
        { State: LinkState.Online } => "Server online",
        { State: LinkState.Connecting } => "Connecting to the server…",
        { Problem: LinkProblem.Unreachable } => "Cannot reach the server. Trying again…",
        { Problem: LinkProblem.Lost } => "Lost the server. Trying again…",
        { Problem: LinkProblem.TooMany } => "The server is limiting this network. Trying again…",
        { Problem: LinkProblem.ServerProblem } => "The server has a problem. Trying again…",
        { Problem: LinkProblem.NotTrusted } => "This is not the server in your server code. Check the code.",
        { Problem: LinkProblem.WrongVersion } => "The app and the server have different versions.",
        { Problem: LinkProblem.Replaced } => "DeskFerry is already open with this ID somewhere else.",
        { Problem: LinkProblem.LoginFailed } => "The server refused this PC.",
        _ => "Not connected.",
    };

    // This PC

    public string MyId { get => field; private set => Set(ref field, value); } = "--- --- ---";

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

    // Session

    public Stage Stage { get => field; private set => Set(ref field, value); }
    public string PeerId { get => field; private set => Set(ref field, value); } = "";
    public ObservableCollection<ChatLine> Messages { get; } = [];
    public string Draft { get => field; set => Set(ref field, value); } = "";

    /// <summary>One sentence about the last thing that happened, or empty.</summary>
    public string Notice { get => field; private set => Set(ref field, value); } = "";

    public async Task StartAsync()
    {
        ServerCode = _settings.ServerCode ?? "";
        IsEditingServer = _settings.ServerCode is null;
        await RestartAsync();
    }

    public async Task SaveServerAsync()
    {
        if (!ServerAddress.TryParse(ServerCode, out var address))
        {
            ServerCodeError = "This is not a server code. It looks like address:7443#long-code.";
            return;
        }

        try
        {
            _settings.SaveServerCode(address.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ServerCodeError = $"Could not save: {e.Message}";
            return;
        }

        ServerCodeError = null;
        ServerCode = address.ToString();
        IsEditingServer = false;
        await RestartAsync();
    }

    public Task EditServer()
    {
        if (IsEditingServer && !CanCancelEditing)
            return Task.CompletedTask;
        ServerCode = _settings.ServerCode ?? "";
        ServerCodeError = null;
        IsEditingServer = !IsEditingServer;
        return Task.CompletedTask;
    }

    public async Task CheckPartnerAsync()
    {
        if (_client is null || !IsOnline || !DeviceId.TryParse(PartnerId, out var id))
            return;
        var answer = await _client.CheckAsync(id);
        await _onUi(() =>
        {
            if (DeviceId.TryParse(PartnerId, out var now) && now == id) // not typed over in the meantime
                PartnerStatus = answer switch
                {
                    Availability.Online => "Online",
                    Availability.Offline => "Offline",
                    _ => "Try again later",
                };
        });
    }

    /// <summary>Cancelled so quickly that the server's answer to the request is still on its way.</summary>
    private bool Cancelled { get => field; set => Set(ref field, value); }

    private bool CanConnect => IsOnline && Stage == Stage.Idle && !Cancelled;

    public async Task ConnectAsync()
    {
        if (_client is null || !CanConnect || !DeviceId.TryParse(PartnerId, out var id))
            return;
        _session = 0;
        Notice = "";
        PeerId = id.ToString();
        Stage = Stage.Calling;
        await _client.SendAsync(new Connect(id)); // if the link is gone, the link event resets the stage
    }

    public Task AcceptAsync()
    {
        if (Stage != Stage.Asked)
            return Task.CompletedTask;
        _accepted = true;
        return SendAsync(new Answer(_session, true));
    }

    public Task DeclineAsync()
    {
        if (Stage != Stage.Asked)
            return Task.CompletedTask;
        Stage = Stage.Idle;
        return SendAsync(new Answer(_session, false));
    }

    /// <summary>Ends the session, or cancels the request if the other PC has not answered yet.</summary>
    public async Task DisconnectAsync()
    {
        if (Stage is not (Stage.Calling or Stage.InSession))
            return;
        Notice = Stage == Stage.InSession ? "The session has ended." : "";
        Cancelled = _session == 0;
        Stage = Stage.Idle;
        if (!Cancelled)
            await SendAsync(new EndSession(_session));
    }

    public async Task SendAsync()
    {
        var text = Draft.Trim();
        if (Stage != Stage.InSession || text.Length is 0 or > MaxMessage)
            return;
        Draft = "";
        AddLine(new ChatLine(text, IsMine: true));
        await SendAsync(new Data(_session, Encoding.UTF8.GetBytes(text)));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
    }

    private async Task SendAsync(Message message)
    {
        if (_client is not null)
            await _client.SendAsync(message);
    }

    /// <summary>One restart at a time, or two connections with the same key would fight.</summary>
    private Task RestartAsync() => _restarting = RestartAfterAsync(_restarting);

    private async Task RestartAfterAsync(Task previous)
    {
        await previous;
        await _stop.CancelAsync();
        await _running;
        SetLink(new LinkChanged(LinkState.Connecting));
        if (!ServerAddress.TryParse(_settings.ServerCode, out var address))
        {
            IsEditingServer = true;
            return;
        }

        _stop = new CancellationTokenSource();
        _client = new ServerClient(address, _key, e => _onUi(() => Handle(e)));
        _running = RunAsync(_client, _stop.Token);
    }

    private async Task RunAsync(ServerClient client, CancellationToken stop)
    {
        try
        {
            await client.RunAsync(stop);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            // A mistake in the app itself. Show it instead of waiting forever.
            await _onUi(() =>
            {
                SetLink(new LinkChanged(LinkState.Stopped));
                Notice = $"Unexpected error: {e.Message}";
            });
        }
    }

    private void Handle(ClientEvent e)
    {
        switch (e)
        {
            case LinkChanged link:
                SetLink(link);
                break;
            case Received { Message: ConnectPending pending } when Cancelled:
                Cancelled = false;
                _ = SendAsync(new EndSession(pending.Session));
                break;
            case Received { Message: ConnectPending pending }:
                _session = pending.Session;
                break;
            case Received { Message: ConnectFailed failed }:
                Cancelled = false;
                if (Stage != Stage.Calling)
                    break;
                Stage = Stage.Idle;
                Notice = Explain(failed);
                break;
            case Received { Message: Incoming incoming }:
                _session = incoming.Session;
                _accepted = false;
                PeerId = incoming.Controller.ToString();
                Notice = "";
                Stage = Stage.Asked;
                break;
            // The user of this PC decides, not the server: no session without Accept or Connect.
            case Received { Message: SessionStarted started } when started.Session != _session
                || !(Stage == Stage.Calling || Stage == Stage.Asked && _accepted):
                _ = SendAsync(new EndSession(started.Session));
                break;
            case Received { Message: SessionStarted }:
                Messages.Clear();
                Draft = "";
                Notice = "";
                Stage = Stage.InSession;
                break;
            case Received { Message: SessionEnded ended } when ended.Session == _session:
                if (Stage != Stage.Idle)
                    Notice = Explain(ended);
                _session = 0;
                Stage = Stage.Idle;
                break;
            case Received { Message: Data data } when data.Session == _session && Stage == Stage.InSession:
                var text = Encoding.UTF8.GetString(data.Bytes);
                AddLine(new ChatLine(text.Length > MaxMessage ? text[..MaxMessage] : text, IsMine: false));
                break;
        }
    }

    private void SetLink(LinkChanged link)
    {
        if (link.State != LinkState.Online && Stage != Stage.Idle)
        {
            Stage = Stage.Idle;
            Notice = "The connection to the server was lost.";
        }

        if (link.State != LinkState.Online)
            Cancelled = false;
        _link = link;
        if (link.Id is { } id)
            MyId = id.ToString();
        else
            PartnerStatus = "";
        Changed(nameof(IsOnline));
        Changed(nameof(IsStopped));
        Changed(nameof(LinkText));
        if (IsOnline)
            _ = CheckPartnerAsync();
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

    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Changed(name);
        return true;
    }

    private void Changed(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        foreach (var command in _commands ?? [])
            command.Refresh();
    }
}
