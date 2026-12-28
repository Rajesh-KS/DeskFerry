using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using DeskFerry.Core;
using DeskFerry.Core.Client;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;

namespace DeskFerry.Server.Tests;

internal static class Wait
{
    public static readonly TimeSpan Long = TimeSpan.FromSeconds(15);

    public static async Task Until(Func<Task<bool>> condition, string what)
    {
        var end = DateTime.UtcNow + Long;
        while (!await condition())
        {
            if (DateTime.UtcNow > end)
                throw new TimeoutException($"Waited too long for: {what}");
            await Task.Delay(50);
        }
    }
}

/// <summary>A real client that keeps its events until a test asks for them.</summary>
internal sealed class TestDevice : IAsyncDisposable
{
    private readonly Channel<ClientEvent> _events = Channel.CreateUnbounded<ClientEvent>();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _running;

    public TestDevice(ServerAddress server, DeviceKey? key = null, ClientOptions? options = null, DeviceId? id = null)
    {
        Key = key ?? DeviceKey.Create();
        Client = new ServerClient(server, Key, id ?? DeviceId.For(Key.PublicKey, 0), async e =>
        {
            if (e is Received { Message: Data })
                await HoldData;
            _events.Writer.TryWrite(e);
        }, options ?? new ClientOptions { FirstRetry = TimeSpan.FromMilliseconds(100) });
        _running = Client.RunAsync(_stop.Token);
    }

    public ServerClient Client { get; }
    public DeviceKey Key { get; }

    /// <summary>Set to an unfinished task to act like an app that is too slow to handle data.</summary>
    public Task HoldData { get; set; } = Task.CompletedTask;

    /// <summary>Skips events until one of this kind arrives.</summary>
    public async Task<T> Next<T>(Func<T, bool>? where = null) where T : class
    {
        using var timeout = new CancellationTokenSource(Wait.Long);
        try
        {
            while (true)
            {
                var e = await _events.Reader.ReadAsync(timeout.Token);
                var candidate = e is Received received && typeof(T).IsAssignableTo(typeof(Message))
                    ? received.Message as T
                    : e as T;
                if (candidate is not null && where?.Invoke(candidate) != false)
                    return candidate;
            }
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"No {typeof(T).Name} arrived.");
        }
    }

    public async Task<DeviceId> Online() => (_id = (await Next<LinkChanged>(l => l.State == LinkState.Online)).Id!.Value).Value;
    public DeviceId OwnId => _id ?? throw new InvalidOperationException("Not online yet.");
    private DeviceId? _id;

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _running;
    }
}

/// <summary>Speaks TLS and frames, but follows no rules. For testing how the server handles bad clients.</summary>
internal sealed class RawClient : IAsyncDisposable
{
    private readonly TcpClient _tcp = new();
    private SslStream _tls = null!;
    public FrameStream Frames { get; private set; } = null!;

    public static async Task<RawClient> Open(int port)
    {
        var raw = new RawClient();
        await raw._tcp.ConnectAsync(IPAddress.Loopback, port);
        raw._tls = new SslStream(raw._tcp.GetStream(), false, (_, _, _, _) => true);
        await raw._tls.AuthenticateAsClientAsync("test");
        raw.Frames = new FrameStream(raw._tls);
        return raw;
    }

    public ValueTask Send(Message message) => Frames.WriteAsync(message.Encode(), default);
    public ValueTask SendBytes(string hex) => _tls.WriteAsync(Convert.FromHexString(hex));

    /// <summary>Null when the server closed the connection.</summary>
    public async Task<Message?> Read()
    {
        using var timeout = new CancellationTokenSource(Wait.Long);
        try
        {
            return await Frames.ReadAsync(FrameStream.MaxPayload, timeout.Token) is { } frame ? Message.Decode(frame) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public async Task<DeviceId> Login(DeviceKey key)
    {
        var id = DeviceId.For(key.PublicKey, 0);
        await Send(new Hello(ProductInfo.ProtocolVersion, id, key.PublicKey));
        var challenge = (Challenge)(await Read())!;
        var hash = SHA256.HashData(_tls.RemoteCertificate!.GetRawCertData());
        await Send(new Proof(LoginProof.Create(key, id, challenge.Nonce, hash)));
        return ((Welcome)(await Read())!).Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _tls.DisposeAsync();
        _tcp.Dispose();
    }
}

/// <summary>A cable between client and server that a test can cut without either side being told.</summary>
internal sealed class Cable : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly int _target;
    private volatile CancellationTokenSource _cut = new();

    public Cable(int target)
    {
        _target = target;
        _listener.Start();
        _ = Accept();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Running connections go silent. New connections work.</summary>
    public void Cut() => Interlocked.Exchange(ref _cut, new CancellationTokenSource()).Cancel();

    private async Task Accept()
    {
        while (true)
        {
            TcpClient near;
            try { near = await _listener.AcceptTcpClientAsync(); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { return; }
            var far = new TcpClient();
            await far.ConnectAsync(IPAddress.Loopback, _target);
            var cut = _cut.Token;
            _ = Copy(near, far, cut);
            _ = Copy(far, near, cut);
        }
    }

    private static async Task Copy(TcpClient from, TcpClient to, CancellationToken cut)
    {
        try
        {
            await from.GetStream().CopyToAsync(to.GetStream(), cut);
            to.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Cut or closed. The sockets stay open on purpose.
        }
    }

    public void Dispose() => _listener.Stop();
}
