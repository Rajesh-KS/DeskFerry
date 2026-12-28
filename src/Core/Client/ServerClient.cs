using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;

namespace DeskFerry.Core.Client;

/// <summary>
/// Keeps this PC logged in to the server and reconnects when the network comes back.
/// Events are delivered one at a time and in order. While the handler is busy nothing more is
/// read, which slows the sender down instead of filling the memory.
/// </summary>
public sealed class ServerClient(
    ServerAddress server, DeviceKey key, DeviceId id, Func<ClientEvent, Task> onEvent, ClientOptions? options = null)
{
    // Small enough that pings are not stuck behind seconds of queued data.
    private const int SocketBuffer = 256 * 1024;
    private static readonly TimeSpan CheckTime = TimeSpan.FromSeconds(10);

    private readonly ClientOptions _options = options ?? new ClientOptions();
    private readonly ConcurrentDictionary<DeviceId, TaskCompletionSource<Availability>> _checks = new();
    private volatile Link? _link;

    private sealed record Link(IFrames Frames, CancellationToken Closed);

    /// <summary>Runs until cancelled, or until a problem that retrying cannot solve.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var delay = _options.FirstRetry;
        while (!ct.IsCancellationRequested)
        {
            await onEvent(new LinkChanged(LinkState.Connecting));
            var (problem, wasOnline) = await RunLinkAsync(ct);
            if (ct.IsCancellationRequested)
                return;

            if (_options.Once || problem is LinkProblem.NotTrusted or LinkProblem.WrongVersion or LinkProblem.LoginFailed or LinkProblem.Replaced or LinkProblem.IdTaken or LinkProblem.WrongServerKey)
            {
                await onEvent(new LinkChanged(LinkState.Stopped, Problem: problem));
                return;
            }

            await onEvent(new LinkChanged(LinkState.Waiting, Problem: problem));
            if (wasOnline)
                delay = _options.FirstRetry;
            else if (problem == LinkProblem.TooMany)
                delay = _options.LongestRetry;
            try
            {
                // The random part keeps thousands of apps from returning in the same second.
                await Task.Delay(delay * (0.75 + Random.Shared.NextDouble() / 2), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            delay = TimeSpan.FromTicks(Math.Min((delay * 2).Ticks, _options.LongestRetry.Ticks));
        }
    }

    /// <summary>Returns false if there is no link to the server.</summary>
    public async ValueTask<bool> SendAsync(Message message)
    {
        if (_link is not { } link)
            return false;
        try
        {
            await link.Frames.WriteAsync(message.Encode(), link.Closed);
            return true;
        }
        catch (Exception e) when (IsNetworkProblem(e))
        {
            return false;
        }
    }

    /// <summary>Asks the server whether an ID is online. "Try later" also means: could not ask.</summary>
    public async Task<Availability> CheckAsync(DeviceId other)
    {
        var mine = new TaskCompletionSource<Availability>(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = _checks.GetOrAdd(other, mine);
        if (check == mine && !await SendAsync(new StatusQuery(other)))
            Finish(other, Availability.TryLater);
        try
        {
            return await check.Task.WaitAsync(CheckTime);
        }
        catch (TimeoutException)
        {
            Finish(other, Availability.TryLater);
            return Availability.TryLater;
        }
    }

    private void Finish(DeviceId other, Availability answer)
    {
        if (_checks.TryRemove(other, out var check))
            check.TrySetResult(answer);
    }

    private async Task<(LinkProblem Problem, bool WasOnline)> RunLinkAsync(CancellationToken ct)
    {
        var online = false;
        var trusted = true;
        using var close = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task pinging = Task.CompletedTask;
        try
        {
            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connecting.CancelAfter(_options.ConnectTime);
            if (server.Web is { } web)
            {
                using var browser = new ClientWebSocket();
                browser.Options.KeepAliveInterval = Timeout.InfiniteTimeSpan; // our own pings do that
                browser.Options.CollectHttpResponseDetails = true;
                if (server.KeyProof is { } proof)
                    browser.Options.SetRequestHeader("Authorization", $"Bearer {proof}");
                try
                {
                    await browser.ConnectAsync(web, connecting.Token);
                }
                catch (WebSocketException) when (browser.HttpStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                {
                    return (browser.HttpStatusCode == HttpStatusCode.Unauthorized ? LinkProblem.WrongServerKey : LinkProblem.TooMany, false);
                }

                await UseAsync(new WebFrames(browser), SHA256.HashData(Encoding.ASCII.GetBytes(server.Host.ToLowerInvariant())), _options.WebPingEvery, _options.WebSilenceLimit);
                return (LinkProblem.Lost, online);
            }

            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
                SendBufferSize = SocketBuffer,
                ReceiveBufferSize = SocketBuffer,
            };
            await socket.ConnectAsync(server.Host, server.Port, connecting.Token);
            await using var tls = new SslStream(new NetworkStream(socket), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = server.Host,
                // The system picks the TLS version; the server refuses anything below 1.2.
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    trusted = server.Trusts(certificate, errors),
            }, connecting.Token);

            await UseAsync(new FrameStream(tls), SHA256.HashData(tls.RemoteCertificate!.GetRawCertData()), _options.PingEvery, _options.SilenceLimit);
            return (LinkProblem.Lost, online);

            async Task UseAsync(IFrames frames, byte[] serverHash, TimeSpan pingEvery, TimeSpan silenceLimit)
            {
                await LoginAsync(frames, serverHash, connecting.Token);
                online = true;
                _link = new Link(frames, close.Token);
                pinging = PingAsync(frames, pingEvery, close.Token);
                await onEvent(new LinkChanged(LinkState.Online, id));
                await ReadAsync(frames, silenceLimit, ct);
            }
        }
        catch (ServerRefused refused)
        {
            return (refused.Problem, online);
        }
        catch (AuthenticationException) when (!trusted)
        {
            return (LinkProblem.NotTrusted, online);
        }
        catch (Exception e) when (IsNetworkProblem(e))
        {
            return (online ? LinkProblem.Lost : LinkProblem.Unreachable, online);
        }
        finally
        {
            _link = null;
            await close.CancelAsync();
            await pinging;
            foreach (var asked in _checks.Keys)
                Finish(asked, Availability.TryLater);
        }
    }

    private async Task LoginAsync(IFrames frames, byte[] serverHash, CancellationToken ct)
    {
        await frames.WriteAsync(new Hello(ProductInfo.ProtocolVersion, id, key.PublicKey).Encode(), ct);
        if (await Next() is not Challenge challenge)
            throw new ProtocolException("Expected a challenge.");
        await frames.WriteAsync(new Proof(LoginProof.Create(key, id, challenge.Nonce, serverHash)).Encode(), ct);
        if (await Next() is not Welcome welcome || welcome.Id != id)
            throw new ProtocolException("Expected a welcome.");

        async ValueTask<Message> Next()
        {
            var frame = await frames.ReadAsync(FrameStream.MaxPayloadBeforeLogin, ct) ?? throw new EndOfStreamException();
            var message = Message.Decode(frame);
            return message is Error error ? throw new ServerRefused(error.Code) : message;
        }
    }

    private async Task ReadAsync(IFrames frames, TimeSpan silenceLimit, CancellationToken ct)
    {
        while (true)
        {
            Frame? frame;
            using (var silence = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                silence.CancelAfter(silenceLimit);
                frame = await frames.ReadAsync(FrameStream.MaxPayload, silence.Token);
            }

            if (frame is null)
                return;
            var message = Message.Decode(frame.Value);
            switch (message)
            {
                case Pong:
                    break;
                case StatusReply reply:
                    Finish(reply.Id, reply.Availability);
                    break;
                case Error error:
                    throw new ServerRefused(error.Code);
                case ConnectPending or ConnectFailed or Incoming or SessionStarted or SessionEnded or Data:
                    await onEvent(new Received(message));
                    break;
                default:
                    throw new ProtocolException("Not a message for an app.");
            }
        }
    }

    private async Task PingAsync(IFrames frames, TimeSpan every, CancellationToken closed)
    {
        try
        {
            using var timer = new PeriodicTimer(every);
            while (await timer.WaitForNextTickAsync(closed))
                await frames.WriteAsync(new Ping().Encode(), closed);
        }
        catch (Exception e) when (IsNetworkProblem(e))
        {
            // The reading side notices the same problem and ends the link.
        }
    }

    private static bool IsNetworkProblem(Exception e) => e
        is IOException or SocketException or WebSocketException or ProtocolException or AuthenticationException
        or OperationCanceledException or ObjectDisposedException;

    private sealed class ServerRefused(ErrorCode code) : Exception
    {
        public LinkProblem Problem => code switch
        {
            ErrorCode.WrongVersion => LinkProblem.WrongVersion,
            ErrorCode.LoginFailed => LinkProblem.LoginFailed,
            ErrorCode.Replaced => LinkProblem.Replaced,
            ErrorCode.TooMany => LinkProblem.TooMany,
            ErrorCode.IdTaken => LinkProblem.IdTaken,
            _ => LinkProblem.ServerProblem,
        };
    }
}
