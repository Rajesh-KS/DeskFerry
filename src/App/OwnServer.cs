using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using DeskFerry.Core;
using DeskFerry.Server;

namespace DeskFerry.App;

/// <summary>A server code to give to the user of another PC.</summary>
/// <param name="Network">Where it works, for example "Wi-Fi".</param>
public sealed record SharedCode(string Network, string Code);

/// <summary>
/// The server inside the app, so that nobody needs a second program. It is the same server as the
/// one for Linux. Its folder holds its key and the IDs: with it every PC keeps its ID.
/// </summary>
public sealed class OwnServer(string folder, int port)
{
    private RelayServer? _server;

    /// <summary>This PC came into another network or left one, so the codes to give away changed.</summary>
    public event Action? NetworkChanged;

    public bool IsRunning => _server is not null;

    /// <summary>For the app on this PC. It works without a network and never changes.</summary>
    public string? Code => _server is null ? null : CodeFor(_server, IPAddress.Loopback);

    /// <summary>For the other PCs, the most likely one first.</summary>
    public IReadOnlyList<SharedCode> Shared =>
        _server is not { } server ? [] : [.. LocalNetwork.Now().Select(n => new SharedCode(n.Name, CodeFor(server, n.Address)))];

    /// <summary>Does nothing if it runs already.</summary>
    /// <returns>What went wrong, or null.</returns>
    public async Task<string?> StartAsync()
    {
        if (_server is not null)
            return null;
        try
        {
            // Not on the UI thread: the server would stay there with everything that it passes on.
            _server = await Task.Run(() => RelayServer.Start(new ServerOptions { DataFolder = folder, Port = port }));
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            return $"Port {port} is used by another program. If the separate DeskFerry server runs on this PC, close it and try again.";
        }
        catch (SocketException e)
        {
            return $"Windows did not let the server use port {port}: {e.Message}";
        }
        catch (CryptographicException)
        {
            return $"The key of the server is damaged. Restore it from a backup, or rename this file to get a new server code:\n{Path.Combine(folder, "server.pfx")}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"The server cannot use its folder: {e.Message}";
        }

        NetworkChange.NetworkAddressChanged += Follow;
        return null;
    }

    public async Task StopAsync()
    {
        if (_server is not { } server)
            return;
        NetworkChange.NetworkAddressChanged -= Follow;
        _server = null;
        await server.DisposeAsync();
    }

    private void Follow(object? sender, EventArgs e) => NetworkChanged?.Invoke();

    private static string CodeFor(RelayServer server, IPAddress address) => new ServerAddress(address.ToString(), server.Port, server.Fingerprint).ToString();
}
