using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;

namespace DeskFerry.App;

/// <summary>
/// One connection over which sessions can come and go. The app has up to three: to the server in this app (for
/// PCs in the same network), to the server on the internet, and to the server in the app of a PC that it calls.
/// </summary>
internal sealed class Line
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ServerClient _client;
    private Task _running = Task.CompletedTask;

    public Line(ServerAddress server, DeviceKey key, DeviceId me, Func<Line, ClientEvent, Task> onEvent, ClientOptions? options = null)
    {
        Server = server;
        _client = new ServerClient(server, key, me, e => onEvent(this, e), options);
    }

    public ServerAddress Server { get; }

    /// <summary>Keeps the network off the UI thread.</summary>
    /// <param name="onMistake">For a mistake in the app itself. It is shown instead of waiting forever.</param>
    public void Start(Func<Exception, Task> onMistake) => _running = Task.Run(async () =>
    {
        try
        {
            await _client.RunAsync(_stop.Token);
        }
        catch (Exception e) when (!_stop.IsCancellationRequested)
        {
            await onMistake(e);
        }
    });

    public ValueTask<bool> SendAsync(Message message) => _client.SendAsync(message);
    public Task<Availability> CheckAsync(DeviceId id) => _client.CheckAsync(id);

    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await _running;
    }
}
