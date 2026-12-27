using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using DeskFerry.Core.Session;

namespace DeskFerry.Core.Direct;

/// <summary>Real datagrams over IPv4 and IPv6.</summary>
public sealed class UdpDatagrams : IDatagrams
{
    private readonly Socket _socket;
    private readonly byte[] _buffer = new byte[2048];
    private readonly bool _isV6 = Socket.OSSupportsIPv6; // then it does IPv4 too

    public UdpDatagrams(int port = 0)
    {
        _socket = _isV6
            ? new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true }
            : new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.ReceiveBufferSize = 2 * 1024 * 1024;
        _socket.SendBufferSize = 1024 * 1024;
        if (OperatingSystem.IsWindows())
        {
            // Without this, one address that does not answer makes the next receive fail.
            const int resetErrors = -1744830452;
            _socket.IOControl(resetErrors, [0, 0, 0, 0], null);
        }

        try
        {
            _socket.Bind(new IPEndPoint(Any, port));
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
    }

    private IPAddress Any => _isV6 ? IPAddress.IPv6Any : IPAddress.Any;

    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    public async ValueTask SendAsync(byte[] datagram, IPEndPoint to)
    {
        if (!_isV6 && to.AddressFamily == AddressFamily.InterNetworkV6)
            return;
        try
        {
            await _socket.SendToAsync(datagram, SocketFlags.None, _isV6 ? new IPEndPoint(to.Address.MapToIPv6(), to.Port) : to);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // the same as a lost datagram
        }
    }

    public ValueTask<(byte[] Datagram, IPEndPoint From)?> ReceiveAsync() => ReceiveAsync(CancellationToken.None);

    /// <exception cref="OperationCanceledException">The datagram, if one comes, waits for the next call.</exception>
    public async ValueTask<(byte[] Datagram, IPEndPoint From)?> ReceiveAsync(CancellationToken stop)
    {
        while (true)
        {
            try
            {
                var result = await _socket.ReceiveFromAsync(_buffer, SocketFlags.None, new IPEndPoint(Any, 0), stop);
                var from = (IPEndPoint)result.RemoteEndPoint;
                if (from.Address.IsIPv4MappedToIPv6)
                    from = new IPEndPoint(from.Address.MapToIPv4(), from.Port);
                return (_buffer[..result.ReceivedBytes], from);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted or SocketError.NotSocket)
            {
                return null; // closed
            }
            catch (SocketException)
            {
                await Task.Delay(10, stop); // for example too big, or a short problem of the network
            }
        }
    }

    public void Dispose() => _socket.Dispose();
}

/// <summary>Finds the addresses of this PC: those of its networks, and the public one with the help of the server.</summary>
public sealed class UdpNetwork(ServerAddress server) : IDirectNetwork
{
    private static readonly TimeSpan AskAgain = TimeSpan.FromMilliseconds(400);

    public async Task<(IDatagrams Socket, IPEndPoint[] Addresses)?> OpenAsync(CancellationToken stop)
    {
        UdpDatagrams socket;
        try
        {
            socket = new UdpDatagrams();
        }
        catch (SocketException)
        {
            return null;
        }

        try
        {
            var addresses = LocalAddresses().Select(a => new IPEndPoint(a, socket.Port)).ToList();
            if (await AskServerAsync(socket, stop) is { } seen && !addresses.Contains(seen))
                addresses.Insert(Math.Min(addresses.Count, DirectOffer.MaxAddresses - 1), seen);
            if (addresses.Count > 0)
                return (socket, [.. addresses.Take(DirectOffer.MaxAddresses)]);
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<IPEndPoint?> AskServerAsync(UdpDatagrams socket, CancellationToken stop)
    {
        var (host, port) = server.Web is null ? (server.Host, server.Port) : (Stun.PublicServer, Stun.Port);
        IPAddress[] targets;
        try
        {
            targets = await Dns.GetHostAddressesAsync(host, stop).WaitAsync(TimeSpan.FromSeconds(3), stop);
        }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException)
        {
            return null;
        }

        var nonce = RandomNumberGenerator.GetBytes(server.Web is null ? AddressMirror.NonceSize : Stun.NumberSize);
        var question = server.Web is null ? AddressMirror.Ask(nonce) : Stun.Ask(nonce);
        for (var tries = 0; tries < 3; tries++)
        {
            foreach (var target in targets.Take(4))
                await socket.SendAsync(question, new IPEndPoint(target, port));
            using var time = CancellationTokenSource.CreateLinkedTokenSource(stop);
            time.CancelAfter(AskAgain);
            try
            {
                while (await socket.ReceiveAsync(time.Token) is var (datagram, _))
                    if ((server.Web is null ? AddressMirror.Read(datagram, nonce) : Stun.Read(datagram, nonce)) is { } seen)
                        return seen;
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                // ask again
            }
        }

        return null;
    }

    private static IEnumerable<IPAddress> LocalAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0) // virtual networks usually have none
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address))
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork || a.AddressFamily == AddressFamily.InterNetworkV6 && (a.GetAddressBytes()[0] & 0xE0) == 0x20)
                .Where(a => !a.ToString().StartsWith("169.254."))
                .Distinct()];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}
