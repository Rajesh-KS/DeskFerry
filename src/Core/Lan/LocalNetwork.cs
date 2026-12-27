using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace DeskFerry.Core.Lan;

/// <summary>Finds PCs in the same network by their ID, without any server.</summary>
/// <param name="port">All PCs listen on the same port for questions.</param>
/// <param name="targets">Whom to ask. Null means everybody in the networks of this PC; tests name them.</param>
public sealed class LocalNetwork(int port = LocalNetwork.DefaultPort, IPEndPoint[]? targets = null)
{
    public const int DefaultPort = 7444;

    /// <summary>Datagrams get lost, so the question goes out several times.</summary>
    private static readonly TimeSpan AskAgain = TimeSpan.FromMilliseconds(200);

    /// <summary>False if this PC is in no network where it can ask everybody.</summary>
    public static bool HasBroadcast => Broadcasts().Any();

    /// <summary>Answers questions for <paramref name="id"/> until it is disposed.</summary>
    /// <exception cref="SocketException">The port cannot be used.</exception>
    public IDisposable Announce(DeviceId id, int serverPort, string fingerprint) => new Beacon(port, id, serverPort, fingerprint);

    /// <summary>The server inside the app of that PC, or null if nobody answers in time.</summary>
    public async Task<ServerAddress?> FindAsync(DeviceId id, TimeSpan time, CancellationToken stop = default)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        IgnoreResets(socket);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        var nonce = RandomNumberGenerator.GetBytes(LanMessages.NonceSize);
        var question = LanMessages.Ask(nonce, id);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
        ended.CancelAfter(time);
        var asking = AskAsync(socket, question, ended.Token);
        try
        {
            var buffer = new byte[2048];
            while (true)
            {
                try
                {
                    var got = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ended.Token);
                    if (LanMessages.Read(buffer.AsSpan(0, got.ReceivedBytes), nonce) is var (serverPort, fingerprint))
                        return new ServerAddress(((IPEndPoint)got.RemoteEndPoint).Address.ToString(), serverPort, fingerprint);
                }
                catch (SocketException)
                {
                    await Task.Delay(10, ended.Token);
                }
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            await ended.CancelAsync();
            await asking;
        }
    }

    private async Task AskAsync(Socket socket, byte[] question, CancellationToken ended)
    {
        var all = targets ?? [.. Broadcasts().Select(a => new IPEndPoint(a, port))];
        try
        {
            while (true)
            {
                foreach (var target in all)
                {
                    try
                    {
                        await socket.SendToAsync(question, SocketFlags.None, target, ended);
                    }
                    catch (SocketException)
                    {
                        // one of the networks does not work now
                    }
                }

                await Task.Delay(AskAgain, ended);
            }
        }
        catch (OperationCanceledException)
        {
            // found, or time is over
        }
    }

    /// <summary>The address that means "everybody" in each network of this PC.</summary>
    private static IEnumerable<IPAddress> Broadcasts()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength is > 0 and < 31)
                .Select(a => Broadcast(a.Address, a.PrefixLength))
                .Distinct()];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static IPAddress Broadcast(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < 32; i++)
            if (i >= prefix)
                bytes[i / 8] |= (byte)(0x80 >> (i % 8));
        return new IPAddress(bytes);
    }

    private static void IgnoreResets(Socket socket)
    {
        // Without this, one address that does not answer makes the next receive fail.
        if (OperatingSystem.IsWindows())
            socket.IOControl(-1744830452, [0, 0, 0, 0], null);
    }

    private sealed class Beacon : IDisposable
    {
        private const int MostPerSecond = 50;
        private readonly Socket _socket;

        public Beacon(int port, DeviceId id, int serverPort, string fingerprint)
        {
            // Shared, because the app and the service of the locked PC, or two users, all listen here.
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = false };
            try
            {
                _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                IgnoreResets(_socket);
                _socket.Bind(new IPEndPoint(IPAddress.Any, port));
            }
            catch
            {
                _socket.Dispose();
                throw;
            }

            _ = Task.Run(() => AnswerAsync(id, serverPort, fingerprint));
        }

        public void Dispose() => _socket.Dispose();

        private async Task AnswerAsync(DeviceId id, int serverPort, string fingerprint)
        {
            var buffer = new byte[2048];
            var (since, answered) = (Stopwatch.GetTimestamp(), 0);
            while (true)
            {
                try
                {
                    var got = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0));
                    if (LanMessages.Answer(buffer.AsSpan(0, got.ReceivedBytes), id, serverPort, fingerprint) is not { } answer)
                        continue;
                    if (Stopwatch.GetElapsedTime(since) > TimeSpan.FromSeconds(1))
                        (since, answered) = (Stopwatch.GetTimestamp(), 0);
                    if (++answered <= MostPerSecond)
                        await _socket.SendToAsync(answer, SocketFlags.None, got.RemoteEndPoint);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted or SocketError.NotSocket)
                {
                    return; // closed
                }
                catch (SocketException)
                {
                    await Task.Delay(10); // for example the network just went away
                }
            }
        }
    }
}
