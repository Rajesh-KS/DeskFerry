using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using DeskFerry.Core;
using DeskFerry.Core.Direct;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Security;
using DeskFerry.Core.Session;
using DeskFerry.Core.Tests;
using DeskFerry.Server;
using DeskFerry.Server.Tests;
using Xunit;

namespace DeskFerry.App.Tests;

/// <summary>The app must protect its user even when the server lies.</summary>
public class RogueServerTests : IDisposable
{
    private static readonly DeviceId Stranger = new(222_222_222);
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    /// <summary>Logs the app in, sends the given messages, and returns the app's answers until it is quiet.</summary>
    private async Task<(MainViewModel App, List<Message> Answers, Stage Stage)> RunAgainst(bool userAccepts, params Message[] lies)
    {
        using var certificate = ServerCertificate.LoadOrCreate(_folder.File("rogue.pfx"));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var app = new MainViewModel(DeviceKey.Create(), new AppSettings(_folder.File("app")), new AppDevices("PC", _folder.File("received"), () => new FakeScreen(), new FakeCodec(), new FakeVideo(), new FakeInput(), new FakeClipboard(), new FakeSound(), server => new UdpNetwork(server), new FakeSecrets(), new FakeStartup()), a =>
        {
            a();
            return Task.CompletedTask;
        });
        app.ServerCode = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}#{ServerCertificate.FingerprintOf(certificate)}";
        await app.SaveServerAsync();

        using var client = await listener.AcceptTcpClientAsync();
        await using var tls = new SslStream(client.GetStream());
        await tls.AuthenticateAsServerAsync(certificate);
        var frames = new FrameStream(tls);
        var hello = (Hello)Message.Decode((await frames.ReadAsync(1024, default))!.Value);
        await frames.WriteAsync(new Challenge(new byte[32]).Encode(), default);
        await frames.ReadAsync(1024, default);
        await frames.WriteAsync(new Welcome(hello.Id).Encode(), default);
        foreach (var lie in lies)
        {
            await frames.WriteAsync(lie.Encode(), default);
            if (lie is not Incoming { Session: 5 } || !userAccepts)
                continue;
            await Wait.Until(() => Task.FromResult(app.Stage == Stage.Asked), "the question");
            await app.AcceptAsync();
        }

        var answers = new List<Message>();
        using var quiet = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            while (await frames.ReadAsync(FrameStream.MaxPayload, quiet.Token) is { } frame)
                answers.Add(Message.Decode(frame));
        }
        catch (OperationCanceledException)
        {
            // quiet
        }

        var stage = app.Stage;
        await app.DisposeAsync();
        return (app, answers, stage);
    }

    [Fact]
    public async Task A_session_that_the_user_did_not_accept_is_refused()
    {
        var (app, answers, _) = await RunAgainst(userAccepts: false,
            new Incoming(5, Stranger, SessionMode.RemoteControl, ""),
            new SessionStarted(5, Stranger, SessionRole.Host),
            new Data(5, [65]));
        Assert.Empty(app.Messages);
        Assert.Equal(new EndSession(5), Assert.Single(answers));
    }

    [Fact]
    public async Task A_session_out_of_nowhere_is_refused()
    {
        var (app, answers, _) = await RunAgainst(userAccepts: false,
            new SessionStarted(6, Stranger, SessionRole.Controller),
            new Data(6, [65]));
        Assert.Empty(app.Messages);
        Assert.Equal(new EndSession(6), Assert.Single(answers));
    }

    [Fact]
    public async Task A_new_request_cannot_push_away_a_session()
    {
        var (app, answers, stage) = await RunAgainst(userAccepts: true,
            new Incoming(5, Stranger, SessionMode.RemoteControl, ""),
            new SessionStarted(5, Stranger, SessionRole.Host),
            new Incoming(9, new DeviceId(333_333_333), SessionMode.RemoteControl, ""));
        Assert.Equal(new Answer(9, AnswerKind.Busy), answers[^1]);
        Assert.Equal(Stage.Verifying, stage);
        Assert.Equal(Stranger.ToString(), app.PeerId);
    }

    [Fact]
    public async Task Text_that_is_not_encrypted_is_never_shown()
    {
        var (app, answers, _) = await RunAgainst(userAccepts: true,
            new Incoming(5, Stranger, SessionMode.RemoteControl, ""),
            new SessionStarted(5, Stranger, SessionRole.Host),
            new Data(5, [1, 65]));
        Assert.Empty(app.Messages);
        Assert.Equal(new EndSession(5), answers[^1]);
        Assert.Contains("changed or lost", app.Notice);
    }
}
