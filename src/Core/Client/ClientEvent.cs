using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Client;

public enum LinkState
{
    Connecting,
    Online,

    /// <summary>Not connected. The client will try again by itself.</summary>
    Waiting,

    /// <summary>Not connected, and trying again would not help until something is changed.</summary>
    Stopped,
}

public enum LinkProblem
{
    Unreachable,
    Lost,
    TooMany,
    ServerProblem,

    /// <summary>The server is not the one in the server code.</summary>
    NotTrusted,
    WrongVersion,
    LoginFailed,

    /// <summary>The same device key logged in somewhere else.</summary>
    Replaced,

    /// <summary>The password of the server is wrong or missing.</summary>
    WrongServerKey,

    /// <summary>Another PC has the ID.</summary>
    IdTaken,
}

public abstract record ClientEvent;

/// <summary>Any session is over when the state is not <see cref="LinkState.Online"/>.</summary>
public sealed record LinkChanged(LinkState State, DeviceId? Id = null, LinkProblem? Problem = null) : ClientEvent;

/// <summary>A message about a session, or data from the other PC.</summary>
public sealed record Received(Message Message) : ClientEvent;

public sealed record ClientOptions
{
    public TimeSpan ConnectTime { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan PingEvery { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The link counts as lost when the server says nothing for this long.</summary>
    public TimeSpan SilenceLimit { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan LongestRetry { get; init; } = TimeSpan.FromSeconds(30);

    // A server on the web sleeps while nobody talks to it, and answers these pings asleep.
    public TimeSpan WebPingEvery { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan WebSilenceLimit { get; init; } = TimeSpan.FromSeconds(75);

    /// <summary>Stop at the first problem instead of trying again.</summary>
    public bool Once { get; init; }
}
