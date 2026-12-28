namespace DeskFerry.Core.Protocol;

// Documented in docs/protocol.md. Never renumber a type or a code: old apps depend on them.

public enum ErrorCode : byte
{
    Malformed = 1,
    WrongVersion = 2,
    LoginFailed = 3,
    TooMany = 4,
    Replaced = 5,
    ServerProblem = 6,

    /// <summary>Another key has this ID. The app takes its next one.</summary>
    IdTaken = 7,
}

public enum Availability : byte { Offline = 0, Online = 1, TryLater = 2 }

public enum ConnectFailure : byte
{
    /// <summary>Also the answer for an ID that does not exist.</summary>
    Offline = 1,
    Busy = 2,
    Declined = 3,
    TimedOut = 4,
    TooMany = 5,
    OwnId = 6,
}

public enum SessionRole : byte { Controller = 1, Host = 2 }

/// <summary>What the controller asks for. The host can allow less, never more.</summary>
public enum SessionMode : byte { RemoteControl = 1, ViewOnly = 2, FilesOnly = 3, ChatOnly = 4 }

public enum Access : byte
{
    /// <summary>The user of the host has to accept, and tells the one-time password.</summary>
    Ask = 1,

    /// <summary>With the access password of the host, also when nobody is there. Its owner has to turn that on.</summary>
    Password = 2,
}

public enum AnswerKind : byte
{
    No = 0,
    Yes = 1,

    /// <summary>This PC is in a session that this server knows nothing about.</summary>
    Busy = 2,
}

public enum EndReason : byte { Ended = 1, ConnectionLost = 2, TimedOut = 3 }

public abstract record Message
{
    public abstract Frame Encode();

    /// <exception cref="ProtocolException">The type, a length or a code is not in the protocol.</exception>
    public static Message Decode(Frame frame)
    {
        var r = new PayloadReader(frame.Payload);
        Message message = frame.Type switch
        {
            Hello.Type => new Hello(r.U16(), r.Id(), r.Rest()),
            Challenge.Type => new Challenge(r.Bytes(Challenge.Size)),
            Proof.Type => new Proof(r.Bytes(Proof.Size)),
            Welcome.Type => new Welcome(r.Id()),
            Ping.Type => new Ping(),
            Pong.Type => new Pong(),
            Error.Type => new Error(r.Code<ErrorCode>()),
            StatusQuery.Type => new StatusQuery(r.Id()),
            StatusReply.Type => new StatusReply(r.Id(), r.Code<Availability>()),
            Connect.Type => ReadConnect(ref r),
            ConnectPending.Type => new ConnectPending(r.U32(), r.Id()),
            ConnectFailed.Type => new ConnectFailed(r.Id(), r.Code<ConnectFailure>()),
            Incoming.Type => ReadIncoming(ref r),
            Answer.Type => new Answer(r.U32(), r.Code<AnswerKind>()),
            SessionStarted.Type => new SessionStarted(r.U32(), r.Id(), r.Code<SessionRole>()),
            EndSession.Type => new EndSession(r.U32()),
            SessionEnded.Type => new SessionEnded(r.U32(), r.Code<EndReason>()),
            Data.Type => new Data(r.U32(), r.Rest()),
            _ => throw new ProtocolException($"Unknown message type {frame.Type}."),
        };
        r.End();
        return message;
    }

    private static Connect ReadConnect(ref PayloadReader r)
    {
        var (target, mode, access) = (r.Id(), r.Code<SessionMode>(), r.Code<Access>());
        return new Connect(target, mode, r.Text(Connect.MaxName), access);
    }

    private static Incoming ReadIncoming(ref PayloadReader r)
    {
        var (session, controller, mode, access) = (r.U32(), r.Id(), r.Code<SessionMode>(), r.Code<Access>());
        return new Incoming(session, controller, mode, r.Text(Connect.MaxName), access);
    }

    protected static byte[] U32(uint value) => PayloadReader.U32(value);
}

// Login

/// <summary>App to server. The key is an ECDSA P-256 SubjectPublicKeyInfo, and the ID is one that belongs to it.</summary>
public sealed record Hello(ushort Version, DeviceId Id, byte[] PublicKey) : Message
{
    public const byte Type = 1;
    public override Frame Encode() => new(Type, [(byte)(Version >> 8), (byte)Version, .. U32(Id.Value), .. PublicKey]);
}

/// <summary>Server to app: random bytes to sign.</summary>
public sealed record Challenge(byte[] Nonce) : Message
{
    public const byte Type = 2;
    public const int Size = 32;
    public override Frame Encode() => new(Type, Nonce);
}

/// <summary>App to server: see <see cref="Security.LoginProof"/>.</summary>
public sealed record Proof(byte[] Signature) : Message
{
    public const byte Type = 3;
    public const int Size = 64;
    public override Frame Encode() => new(Type, Signature);
}

/// <summary>Server to app: login worked, and others can reach this PC with this ID.</summary>
public sealed record Welcome(DeviceId Id) : Message
{
    public const byte Type = 4;
    public override Frame Encode() => new(Type, U32(Id.Value));
}

public sealed record Ping : Message
{
    public const byte Type = 5;
    public override Frame Encode() => new(Type, []);
}

public sealed record Pong : Message
{
    public const byte Type = 6;
    public override Frame Encode() => new(Type, []);
}

/// <summary>Server to app, just before the server closes the connection.</summary>
public sealed record Error(ErrorCode Code) : Message
{
    public const byte Type = 7;
    public override Frame Encode() => new(Type, [(byte)Code]);
}

// Online status

public sealed record StatusQuery(DeviceId Id) : Message
{
    public const byte Type = 16;
    public override Frame Encode() => new(Type, U32(Id.Value));
}

public sealed record StatusReply(DeviceId Id, Availability Availability) : Message
{
    public const byte Type = 17;
    public override Frame Encode() => new(Type, [.. U32(Id.Value), (byte)Availability]);
}

// Sessions

/// <summary>Controller to server. The name is what the controller's PC calls itself; nobody checks it.</summary>
public sealed record Connect(DeviceId Target, SessionMode Mode, string Name, Access Access = Access.Ask) : Message
{
    public const byte Type = 32;
    public const int MaxName = 64;
    public override Frame Encode() => new(Type, [.. U32(Target.Value), (byte)Mode, (byte)Access, .. PayloadReader.Text(Name, MaxName)]);
}

/// <summary>Server to controller: the host is being asked.</summary>
public sealed record ConnectPending(uint Session, DeviceId Target) : Message
{
    public const byte Type = 33;
    public override Frame Encode() => new(Type, [.. U32(Session), .. U32(Target.Value)]);
}

/// <summary>Server to controller: no session.</summary>
public sealed record ConnectFailed(DeviceId Target, ConnectFailure Reason) : Message
{
    public const byte Type = 34;
    public override Frame Encode() => new(Type, [.. U32(Target.Value), (byte)Reason]);
}

/// <summary>Server to host: someone wants to connect.</summary>
public sealed record Incoming(uint Session, DeviceId Controller, SessionMode Mode, string Name, Access Access = Access.Ask) : Message
{
    public const byte Type = 35;
    public override Frame Encode() => new(Type, [.. U32(Session), .. U32(Controller.Value), (byte)Mode, (byte)Access, .. PayloadReader.Text(Name, Connect.MaxName)]);
}

/// <summary>Host to server.</summary>
public sealed record Answer(uint Session, AnswerKind Kind) : Message
{
    public const byte Type = 36;
    public override Frame Encode() => new(Type, [.. U32(Session), (byte)Kind]);
}

/// <summary>Server to both. The role is the receiver's own role.</summary>
public sealed record SessionStarted(uint Session, DeviceId Peer, SessionRole Role) : Message
{
    public const byte Type = 37;
    public override Frame Encode() => new(Type, [.. U32(Session), .. U32(Peer.Value), (byte)Role]);
}

/// <summary>Either side to server. Also cancels a session that the host has not answered yet.</summary>
public sealed record EndSession(uint Session) : Message
{
    public const byte Type = 38;
    public override Frame Encode() => new(Type, U32(Session));
}

/// <summary>Server to both.</summary>
public sealed record SessionEnded(uint Session, EndReason Reason) : Message
{
    public const byte Type = 39;
    public override Frame Encode() => new(Type, [.. U32(Session), (byte)Reason]);
}

/// <summary>Passed on to the other side of the session without looking inside.</summary>
public sealed record Data(uint Session, byte[] Bytes) : Message
{
    public const byte Type = 40;
    public const int MaxBytes = FrameStream.MaxPayload - 4;
    public override Frame Encode() => new(Type, [.. U32(Session), .. Bytes]);
}
