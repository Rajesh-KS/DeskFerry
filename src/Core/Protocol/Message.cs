using System.Buffers.Binary;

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

public enum EndReason : byte { Ended = 1, ConnectionLost = 2, TimedOut = 3 }

public abstract record Message
{
    public abstract Frame Encode();

    /// <exception cref="ProtocolException">The type, a length or a code is not in the protocol.</exception>
    public static Message Decode(Frame frame)
    {
        var r = new Reader(frame.Payload);
        Message message = frame.Type switch
        {
            Hello.Type => new Hello(r.U16(), r.Rest()),
            Challenge.Type => new Challenge(r.Bytes(Challenge.Size)),
            Proof.Type => new Proof(r.Bytes(Proof.Size)),
            Welcome.Type => new Welcome(r.Id()),
            Ping.Type => new Ping(),
            Pong.Type => new Pong(),
            Error.Type => new Error(r.Code<ErrorCode>()),
            StatusQuery.Type => new StatusQuery(r.Id()),
            StatusReply.Type => new StatusReply(r.Id(), r.Code<Availability>()),
            Connect.Type => new Connect(r.Id()),
            ConnectPending.Type => new ConnectPending(r.U32(), r.Id()),
            ConnectFailed.Type => new ConnectFailed(r.Id(), r.Code<ConnectFailure>()),
            Incoming.Type => new Incoming(r.U32(), r.Id()),
            Answer.Type => new Answer(r.U32(), r.YesNo()),
            SessionStarted.Type => new SessionStarted(r.U32(), r.Id(), r.Code<SessionRole>()),
            EndSession.Type => new EndSession(r.U32()),
            SessionEnded.Type => new SessionEnded(r.U32(), r.Code<EndReason>()),
            Data.Type => new Data(r.U32(), r.Rest()),
            _ => throw new ProtocolException($"Unknown message type {frame.Type}."),
        };
        r.End();
        return message;
    }

    protected static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private ref struct Reader(byte[] payload)
    {
        private ReadOnlySpan<byte> _left = payload;

        public byte[] Bytes(int count)
        {
            if (_left.Length < count)
                throw new ProtocolException("Message is too short.");
            var bytes = _left[..count].ToArray();
            _left = _left[count..];
            return bytes;
        }

        public byte[] Rest() => Bytes(_left.Length);
        public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));
        public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));

        public DeviceId Id()
        {
            var id = new DeviceId(U32());
            return id.IsValid ? id : throw new ProtocolException("Not a nine-digit ID.");
        }

        public bool YesNo() => Bytes(1)[0] switch
        {
            0 => false,
            1 => true,
            _ => throw new ProtocolException("Not a yes or no."),
        };

        public T Code<T>() where T : struct, Enum
        {
            var code = (T)Enum.ToObject(typeof(T), Bytes(1)[0]);
            return Enum.IsDefined(code) ? code : throw new ProtocolException($"Unknown {typeof(T).Name}.");
        }

        public readonly void End()
        {
            if (!_left.IsEmpty)
                throw new ProtocolException("Message is too long.");
        }
    }
}

// Login

/// <summary>App to server. The key is an ECDSA P-256 SubjectPublicKeyInfo.</summary>
public sealed record Hello(ushort Version, byte[] PublicKey) : Message
{
    public const byte Type = 1;
    public override Frame Encode() => new(Type, [(byte)(Version >> 8), (byte)Version, .. PublicKey]);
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

/// <summary>Server to app: login worked, and this is the ID of this PC.</summary>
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

/// <summary>Controller to server.</summary>
public sealed record Connect(DeviceId Target) : Message
{
    public const byte Type = 32;
    public override Frame Encode() => new(Type, U32(Target.Value));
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
public sealed record Incoming(uint Session, DeviceId Controller) : Message
{
    public const byte Type = 35;
    public override Frame Encode() => new(Type, [.. U32(Session), .. U32(Controller.Value)]);
}

/// <summary>Host to server.</summary>
public sealed record Answer(uint Session, bool Accept) : Message
{
    public const byte Type = 36;
    public override Frame Encode() => new(Type, [.. U32(Session), (byte)(Accept ? 1 : 0)]);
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
