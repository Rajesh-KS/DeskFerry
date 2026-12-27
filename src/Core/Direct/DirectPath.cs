using System.Net;
using System.Security.Cryptography;
using DeskFerry.Core.Security;
using DeskFerry.Core.Session;

namespace DeskFerry.Core.Direct;

/// <summary>What a direct connection needs from the network of this PC.</summary>
public interface IDirectNetwork
{
    /// <summary>Opens a socket and finds the addresses where the other PC could reach it. Null if there is none.</summary>
    Task<(IDatagrams Socket, IPEndPoint[] Addresses)?> OpenAsync(CancellationToken stop);
}

/// <summary>Finds a direct way for an open session and changes the route to it. Without one, nothing happens.</summary>
public sealed class DirectPath(SecureSession secure, SessionRoute route, IDirectNetwork network, bool isHost, DirectTimes? times = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<DirectOffer> _theirs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(DirectOffer.SecretSize);
    private Task _running = Task.CompletedTask;

    public void Start() => _running = Task.Run(RunAsync);

    /// <summary>In the order of arrival, like all messages.</summary>
    /// <exception cref="Protocol.ProtocolException">The other PC broke the rules.</exception>
    public void Handle(SessionMessage message)
    {
        if (message is DirectOffer offer)
            _theirs.TrySetResult(offer);
        else if (message is DirectSwitch)
            route.ReceiveDirectly();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
        await route.DisposeAsync();
    }

    private async Task RunAsync()
    {
        IDatagrams? socket = null;
        try
        {
            if (await network.OpenAsync(_stop.Token) is not var (opened, addresses))
                return;
            socket = opened;
            if (!await secure.SendAsync(new DirectOffer(_secret, addresses).Encode()))
                return;
            var theirs = await _theirs.Task.WaitAsync(_stop.Token);
            var (send, receive, resume) = Keys(theirs.Secret);
            var link = new DirectLink(socket, send, receive, theirs.Addresses.Where(IsPossible), Protocol.Data.MaxBytes, times);
            socket = null; // the link closes it
            route.Add(link, resume);
            if (await link.Ready.WaitAsync(_stop.Token))
                await secure.SendAsync(new DirectSwitch().Encode(), then: route.SendDirectly);
        }
        catch (OperationCanceledException)
        {
            // the session is over
        }
        finally
        {
            socket?.Dispose();
        }
    }

    private (byte[] Send, byte[] Receive, byte[] Resume) Keys(byte[] theirs)
    {
        byte[] both = isHost ? [.. theirs, .. _secret] : [.. _secret, .. theirs]; // the controller comes first
        var keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, both, 128, info: "DeskFerry direct v4"u8.ToArray());
        var (fromController, fromHost) = (keys[..32], keys[32..64]);
        var (resumeController, resumeHost) = (keys[64..96], keys[96..]);
        return isHost
            ? (fromHost, fromController, [.. resumeHost, .. resumeController])
            : (fromController, fromHost, [.. resumeController, .. resumeHost]);
    }

    /// <summary>The other PC must not make this one send datagrams to a whole network.</summary>
    private static bool IsPossible(IPEndPoint endpoint)
    {
        var address = endpoint.Address;
        return endpoint.Port >= 1024 && !IPAddress.IsLoopback(address) && !address.IsIPv6Multicast && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any)
            && !address.Equals(IPAddress.Broadcast) && address.GetAddressBytes() is not [>= 224 and < 240, _, _, _];
    }
}
