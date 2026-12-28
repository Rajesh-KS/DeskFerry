using System.Net;
using System.Net.Sockets;
using DeskFerry.Core;
using DeskFerry.Core.Lan;
using DeskFerry.Server;

namespace DeskFerry.App;

/// <summary>
/// Lets PCs in the same network reach this one without any other computer: a small server inside the app that
/// leads only to this PC, and an answer for everybody who asks for its ID.
/// </summary>
public sealed class LanHost : IAsyncDisposable
{
    private readonly RelayServer _server;
    private readonly LanFinder _network;
    private readonly DeviceId _me;
    private IDisposable? _beacon;

    private LanHost(RelayServer server, LanFinder network, DeviceId me) => (_server, _network, _me) = (server, network, me);

    /// <summary>For the app itself.</summary>
    public ServerAddress Address => new(IPAddress.Loopback.ToString(), _server.Port, _server.Fingerprint);

    /// <summary>Null if Windows does not allow it. Nobody finds this PC before <see cref="Announce"/>.</summary>
    public static async Task<LanHost?> StartAsync(LanFinder network, DeviceId me, byte[] publicKey)
    {
        // Not on the UI thread: the server would stay there with everything that it passes on.
        return await Task.Run(() =>
        {
            var options = new ServerOptions { DataFolder = null, Owner = (me, publicKey) };
            foreach (var port in (int[])[ServerAddress.DefaultPort, 0]) // another user or the service can have the usual one
            {
                try
                {
                    return new LanHost(RelayServer.Start(options with { Port = port }), network, me);
                }
                catch (SocketException)
                {
                    // try the next one
                }
            }

            return null;
        });
    }

    /// <summary>Call it when the app is logged in to this server, so that whoever finds this PC can also call it.</summary>
    public void Announce()
    {
        try
        {
            _beacon ??= _network.Announce(_me, _server.Port, _server.Fingerprint);
        }
        catch (SocketException)
        {
            // Then nobody finds this PC here, but the internet still works.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _beacon?.Dispose();
        await _server.DisposeAsync();
    }
}
