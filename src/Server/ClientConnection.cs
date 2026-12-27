using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading.Channels;
using DeskFerry.Core;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;

namespace DeskFerry.Server;

/// <summary>One app: TLS, login, then a reading and a writing loop until either stops.</summary>
internal sealed class ClientConnection(RelayServer server, Socket socket, string address) : IPeer
{
    private const int SocketBuffer = 256 * 1024;

    /// <summary>A device that lets this many control messages pile up is not reading.</summary>
    private const int MaxQueued = 256;

    /// <summary>Data frames that may wait for a slow receiver. The sender then has to wait too.</summary>
    private const int DataSlots = 8;

    /// <summary>What a control message counts as in the traffic limit, so that floods are slowed down.</summary>
    private const int ControlCost = 1024;

    private static readonly TimeSpan GoodbyeTime = TimeSpan.FromSeconds(3);

    private readonly Channel<Message> _outbox = Channel.CreateUnbounded<Message>(new() { SingleReader = true });
    private readonly SemaphoreSlim _dataSlots = new(DataSlots);
    private readonly CancellationTokenSource _abort = new();
    private int _queued;

    public DeviceId Id { get; private set; }

    public void Send(Message message)
    {
        if (Interlocked.Increment(ref _queued) > MaxQueued)
            _ = _abort.CancelAsync(); // not Cancel(): the hub holds its lock while it calls us
        _outbox.Writer.TryWrite(message);
    }

    public void Close(ErrorCode code)
    {
        _outbox.Writer.TryWrite(new Error(code));
        _outbox.Writer.TryComplete();
    }

    public async Task RunAsync(CancellationToken stop)
    {
        using var _ = socket;
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop, _abort.Token);
        try
        {
            socket.NoDelay = true;
            socket.SendBufferSize = SocketBuffer;
            socket.ReceiveBufferSize = SocketBuffer;
            await using var tls = new SslStream(new NetworkStream(socket), leaveInnerStreamOpen: false);
            var frames = new FrameStream(tls);

            using (var login = CancellationTokenSource.CreateLinkedTokenSource(ended.Token))
            {
                login.CancelAfter(server.Options.LoginTime);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = server.CertificateContext,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, login.Token);

                if (await LoginAsync(frames, login.Token) is { } refused)
                {
                    await frames.WriteAsync(new Error(refused).Encode(), login.Token);
                    await SayGoodbyeAsync(tls);
                    return;
                }
            }

            await ServeAsync(frames, ended);
            await SayGoodbyeAsync(tls);
        }
        catch (Exception e) when (IsNetworkProblem(e))
        {
            // The device left or broke the rules. Nothing to do.
        }
    }

    private async Task<ErrorCode?> LoginAsync(FrameStream frames, CancellationToken ct)
    {
        try
        {
            if (await Next() is not Hello hello)
                return ErrorCode.Malformed;
            if (hello.Version != ProductInfo.ProtocolVersion)
                return ErrorCode.WrongVersion;

            var nonce = RandomNumberGenerator.GetBytes(Challenge.Size);
            await frames.WriteAsync(new Challenge(nonce).Encode(), ct);
            if (await Next() is not Proof proof)
                return ErrorCode.Malformed;
            var id = hello.Id;
            if (!id.BelongsTo(hello.PublicKey) || !LoginProof.Verify(hello.PublicKey, id, nonce, Convert.FromHexString(server.Fingerprint), proof.Signature))
                return ErrorCode.LoginFailed;

            if (server.Registry.IsOwner(id, hello.PublicKey) is not { } isOwner)
            {
                isOwner = true;
                if (!server.NewDevices.TryTake(address))
                    return ErrorCode.TooMany;
                try
                {
                    server.Registry.Register(id, hello.PublicKey);
                }
                catch (InvalidOperationException)
                {
                    isOwner = false; // the other one was faster
                }
                catch (IOException)
                {
                    server.Log("Could not save a new device. Is the disk full?");
                    return ErrorCode.ServerProblem;
                }
            }

            Id = id;
            return isOwner ? null : ErrorCode.IdTaken;
        }
        catch (ProtocolException)
        {
            return ErrorCode.Malformed;
        }

        async ValueTask<Message> Next() => Message.Decode(
            await frames.ReadAsync(FrameStream.MaxPayloadBeforeLogin, ct) ?? throw new EndOfStreamException());
    }

    private async Task ServeAsync(FrameStream frames, CancellationTokenSource ended)
    {
        Send(new Welcome(Id)); // first in the queue, before anything the hub may send
        server.Hub.Add(this);
        server.Log($"{Id} online");
        var writing = WriteAsync(frames, ended.Token);
        var reading = ReadAsync(frames, ended.Token);
        await Task.WhenAny(writing, reading);

        server.Hub.Remove(this);
        server.Log($"{Id} offline");
        _outbox.Writer.TryComplete();
        ended.CancelAfter(GoodbyeTime); // time for a last error message
        await writing;
        await ended.CancelAsync();
        await reading;
    }

    private async Task WriteAsync(FrameStream frames, CancellationToken ct)
    {
        try
        {
            await foreach (var message in _outbox.Reader.ReadAllAsync(ct))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(server.Options.WriteTime);
                await frames.WriteAsync(message.Encode(), timeout.Token);
                if (message is Data)
                    _dataSlots.Release();
                else
                    Interlocked.Decrement(ref _queued);
            }
        }
        catch (Exception e) when (IsNetworkProblem(e))
        {
            await _abort.CancelAsync(); // wakes senders that wait for this device
        }
    }

    private async Task ReadAsync(FrameStream frames, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                Frame? frame;
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    idle.CancelAfter(server.Options.IdleTime);
                    frame = await frames.ReadAsync(FrameStream.MaxPayload, idle.Token);
                }

                if (frame is null)
                    return;
                await HandleAsync(Message.Decode(frame.Value), ct);
            }
        }
        catch (ProtocolException)
        {
            Close(ErrorCode.Malformed);
        }
        catch (Exception e) when (IsNetworkProblem(e))
        {
            // Left, silent for too long, or stopped.
        }
    }

    private async ValueTask HandleAsync(Message message, CancellationToken ct)
    {
        var pause = server.Traffic.Reserve(address, message is Data { Bytes.Length: > ControlCost } big ? big.Bytes.Length : ControlCost);
        if (pause > TimeSpan.Zero)
            await Task.Delay(pause, ct);

        switch (message)
        {
            case Ping:
                Send(new Pong());
                break;
            case StatusQuery query:
                Send(new StatusReply(query.Id, !server.Queries.TryTake(address) ? Availability.TryLater
                    : server.Hub.IsOnline(query.Id) ? Availability.Online : Availability.Offline));
                break;
            case Connect connect when !server.Connects.TryTake(address):
                Send(new ConnectFailed(connect.Target, ConnectFailure.TooMany));
                break;
            case Connect connect:
                server.Hub.Connect(this, connect);
                break;
            case Answer answer:
                server.Hub.Answer(this, answer.Session, answer.Kind);
                break;
            case EndSession end:
                server.Hub.End(this, end.Session);
                break;
            case Data data:
                if (server.Hub.DataTarget(this, data.Session) is ClientConnection target)
                    await target.TakeDataAsync(data, ct);
                break;
            default:
                throw new ProtocolException("Not a message for the server.");
        }
    }

    /// <summary>Waits until this device has room. Called by the connection of the sender.</summary>
    private async Task TakeDataAsync(Data data, CancellationToken senderEnded)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(senderEnded, _abort.Token);
        try
        {
            await _dataSlots.WaitAsync(either.Token);
        }
        catch (OperationCanceledException) when (!senderEnded.IsCancellationRequested)
        {
            return; // this device is gone; the hub tells the sender
        }

        _outbox.Writer.TryWrite(data);
    }

    /// <summary>
    /// Closes in a way that lets the last message arrive. Closing a socket with unread bytes
    /// would reset the connection and could throw that message away.
    /// </summary>
    private async Task SayGoodbyeAsync(SslStream tls)
    {
        using var timeout = new CancellationTokenSource(GoodbyeTime);
        try
        {
            await tls.ShutdownAsync().WaitAsync(timeout.Token);
        }
        catch (Exception e) when (IsNetworkProblem(e))
        {
            // The part below matters more.
        }

        socket.Shutdown(SocketShutdown.Send);
        var rest = new byte[4096];
        while (await socket.ReceiveAsync(rest, timeout.Token) > 0)
        {
        }
    }

    private static bool IsNetworkProblem(Exception e) => e
        is IOException or SocketException or AuthenticationException
        or OperationCanceledException or ObjectDisposedException;
}
