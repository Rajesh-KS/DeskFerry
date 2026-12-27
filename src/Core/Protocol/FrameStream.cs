using System.Buffers.Binary;

namespace DeskFerry.Core.Protocol;

/// <summary>One message on the wire: u32 length of what follows, u8 type, payload. Big endian.</summary>
public readonly record struct Frame(byte Type, byte[] Payload);

/// <summary>The frames of one connection to a server.</summary>
public interface IFrames
{
    /// <summary>Returns null when the other side closed the connection between two frames.</summary>
    ValueTask<Frame?> ReadAsync(int maxPayload, CancellationToken ct);

    /// <summary>Safe to call from several tasks; frames never mix.</summary>
    ValueTask WriteAsync(Frame frame, CancellationToken ct);
}

public sealed class FrameStream(Stream stream) : IFrames
{
    /// <summary>Largest payload once a device has logged in.</summary>
    public const int MaxPayload = 65_536;

    /// <summary>Largest payload before login, so that strangers cannot make us allocate much.</summary>
    public const int MaxPayloadBeforeLogin = 1_024;

    private const int LengthSize = 4;
    private readonly SemaphoreSlim _writing = new(1, 1);

    public async ValueTask<Frame?> ReadAsync(int maxPayload, CancellationToken ct)
    {
        var header = new byte[LengthSize];
        var read = await stream.ReadAtLeastAsync(header, LengthSize, throwOnEndOfStream: false, ct);
        if (read == 0)
            return null;
        if (read < LengthSize)
            throw new EndOfStreamException();

        var length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length == 0 || length - 1 > maxPayload)
            throw new ProtocolException($"Frame length {length} is not allowed.");

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, ct);
        return new Frame(body[0], body[1..]);
    }

    public async ValueTask WriteAsync(Frame frame, CancellationToken ct)
    {
        var bytes = new byte[LengthSize + 1 + frame.Payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)(1 + frame.Payload.Length));
        bytes[LengthSize] = frame.Type;
        frame.Payload.CopyTo(bytes, LengthSize + 1);

        await _writing.WaitAsync(ct);
        try
        {
            await stream.WriteAsync(bytes, ct);
            await stream.FlushAsync(ct);
        }
        finally
        {
            _writing.Release();
        }
    }
}
