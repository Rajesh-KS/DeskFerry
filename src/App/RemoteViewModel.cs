using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;

namespace DeskFerry.App;

/// <summary>What the controller sees of the other PC, and the choices in the toolbar.</summary>
public sealed class RemoteViewModel : Observable, IDisposable
{
    private readonly ControllerSide _side;
    private readonly Func<bool> _isDirect;
    private readonly DateTimeOffset _start = DateTimeOffset.Now;

    public RemoteViewModel(IPictureCodec images, IVideoCodec video, SessionMode mode, Func<SessionMessage, ValueTask<bool>> send, Func<bool> isDirect, Func<Action, Task> onUi)
    {
        Mode = mode;
        _isDirect = isDirect;
        Send = send;
        _side = new ControllerSide(images, video, send) { ShowFrame = frame => onUi(() => FrameArrived?.Invoke(frame)) };
        _side.Changed += () => _ = onUi(Refresh);
        CtrlAltDelCommand = new Command(() => send(new CtrlAltDel()).AsTask());
        NextMonitorCommand = new Command(NextMonitorAsync, () => _side.Monitors.Length > 1);
        FitCommand = new Command(() =>
        {
            IsFit = !IsFit;
            return Task.CompletedTask;
        });
    }

    public SessionMode Mode { get; }

    /// <summary>For mouse and keyboard. The host ignores them if they are not allowed.</summary>
    public Func<SessionMessage, ValueTask<bool>> Send { get; }

    /// <summary>On the UI thread.</summary>
    public event Action<FrameUpdate>? FrameArrived;

    public Command CtrlAltDelCommand { get; }
    public Command NextMonitorCommand { get; }
    public Command FitCommand { get; }

    public Permissions Allowed => _side.Allowed;
    public bool CanSee => _side.Allowed.HasFlag(Permissions.Screen);
    public bool CanControl => _side.Allowed.HasFlag(Permissions.Control);
    public bool CanCtrlAltDel => _side.Allowed.HasFlag(Permissions.CtrlAltDel);
    public bool CanChat => _side.Allowed.HasFlag(Permissions.Chat);
    public bool HasSeveralMonitors => _side.Monitors.Length > 1;
    public byte Monitor { get; private set; }
    public string MonitorText => $"Screen {Monitor + 1} of {Math.Max(1, _side.Monitors.Length)}";
    public CursorShape Cursor => CanControl ? _side.Cursor : CursorShape.Arrow;

    /// <summary>True: the whole screen fits into the window. False: real size.</summary>
    public bool IsFit { get => field; set => Set(ref field, value); } = true;

    public ViewQuality Quality
    {
        get => field;
        set
        {
            if (Set(ref field, value))
                _ = ViewAsync();
        }
    } = ViewQuality.Auto;

    public bool IsAuto { get => Quality == ViewQuality.Auto; set { if (value) Quality = ViewQuality.Auto; } }
    public bool IsFast { get => Quality == ViewQuality.Fast; set { if (value) Quality = ViewQuality.Fast; } }
    public bool IsSharp { get => Quality == ViewQuality.Sharp; set { if (value) Quality = ViewQuality.Sharp; } }

    /// <summary>Shown over the picture, or empty.</summary>
    public string Hint => !CanSee ? "The other PC does not share its screen."
        : !_side.IsScreenVisible ? "The other PC is locked or shows a Windows security prompt. DeskFerry cannot show that yet."
        : "";

    public string Status
    {
        get
        {
            var time = DateTimeOffset.Now - _start;
            var ping = _side.Ping is { } p ? $"{p.TotalMilliseconds:0} ms" : "…";
            return $"{(_isDirect() ? "Direct" : "Via server")}   Ping {ping}   {_side.FramesPerSecond:0} FPS{(_side.IsVideo ? " video" : "")}   {time:hh\\:mm\\:ss}";
        }
    }

    public Task HandleAsync(SessionMessage message) => HandleAndViewAsync(message);

    public Task TickAsync() => _side.TickAsync();

    public void Dispose() => _side.Dispose();

    private async Task HandleAndViewAsync(SessionMessage message)
    {
        var couldSee = CanSee;
        await _side.HandleAsync(message);
        if (CanSee && !couldSee)
            await ViewAsync();
    }

    private Task NextMonitorAsync()
    {
        Monitor = (byte)((Monitor + 1) % Math.Max(1, _side.Monitors.Length));
        Refresh();
        return ViewAsync();
    }

    private Task ViewAsync() => _side.ViewAsync(Monitor, Quality).AsTask();

    private void Refresh()
    {
        if (Monitor >= _side.Monitors.Length)
            Monitor = 0;
        NextMonitorCommand.Refresh();
        Changed(""); // everything
    }
}
