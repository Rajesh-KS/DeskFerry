using DeskFerry.Core.Protocol;
using DeskFerry.Core.Screen;

namespace DeskFerry.Core.Session;

/// <summary>
/// The PC that gives access, after the password was right. Every permission is checked here,
/// whatever the other side asks for.
/// </summary>
public sealed class HostSide(
    SessionMode mode, Permissions allowed, Func<IScreenSource> openScreen, IPictureCodec images, IVideoCodec video, IInput input,
    Func<SessionMessage, ValueTask<bool>> send) : IAsyncDisposable
{
    private volatile ScreenSender? _screen;
    private volatile bool _over;

    public Permissions Allowed { get; private set; }

    public Task StartAsync() => AllowAsync(allowed);

    /// <summary>Changes what the controller may use, also in the middle of a session.</summary>
    public async Task AllowAsync(Permissions permissions)
    {
        permissions &= mode.Limit();
        if (!permissions.HasFlag(Permissions.Screen))
            permissions &= ~Permissions.Control; // nobody clicks blindly
        if (!permissions.HasFlag(Permissions.Control))
            permissions &= ~Permissions.CtrlAltDel;
        var before = Allowed;
        Allowed = permissions;

        if (before.HasFlag(Permissions.Control) && !permissions.HasFlag(Permissions.Control))
            input.ReleaseAll();
        await send(new Allowed(permissions));

        var drawCursor = !permissions.HasFlag(Permissions.Control);
        if (!permissions.HasFlag(Permissions.Screen))
            await StopScreenAsync();
        else if (_screen is { } running)
            running.DrawCursor = drawCursor;
        else
            _screen = new ScreenSender(openScreen, images, video, drawCursor, send);
    }

    /// <summary>Handles everything except chat, which the window shows itself.</summary>
    public async Task HandleAsync(SessionMessage message)
    {
        if (_over)
            return;
        switch (message)
        {
            case Echo echo:
                await send(new EchoReply(echo.Number));
                break;
            case EchoReply reply:
                _screen?.Answered(reply);
                break;
            case View view:
                _screen?.Want(view);
                break;
            case FrameShown shown:
                _screen?.Shown(shown.Frame);
                break;
            case ReleaseAll:
                input.ReleaseAll();
                break;
            case CtrlAltDel when Allowed.HasFlag(Permissions.CtrlAltDel):
                input.CtrlAltDel();
                break;
            case MouseMove or MouseButton or MouseWheel or Key when Allowed.HasFlag(Permissions.Control):
                input.Do(message, message is MouseMove move ? MonitorOf(move) : null);
                _screen?.Wake();
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _over = true;
        input.ReleaseAll();
        await StopScreenAsync();
    }

    private MonitorInfo? MonitorOf(MouseMove move) =>
        _screen?.Monitors is { } monitors && move.Monitor < monitors.Length ? monitors[move.Monitor] : null;

    private async Task StopScreenAsync()
    {
        if (_screen is not { } screen)
            return;
        _screen = null;
        await screen.DisposeAsync();
    }
}
