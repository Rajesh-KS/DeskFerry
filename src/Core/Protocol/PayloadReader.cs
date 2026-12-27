using System.Buffers.Binary;
using System.Text;

namespace DeskFerry.Core.Protocol;

/// <summary>Reads the fields of a message and refuses anything that does not fit exactly.</summary>
internal ref struct PayloadReader(byte[] payload)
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

    public byte U8() => Bytes(1)[0];
    public int I32() => BinaryPrimitives.ReadInt32BigEndian(Bytes(4));

    /// <summary>A size or time: never negative.</summary>
    public long Size()
    {
        var value = BinaryPrimitives.ReadInt64BigEndian(Bytes(8));
        return value >= 0 ? value : throw new ProtocolException("A negative size.");
    }

    public readonly bool IsAtEnd => _left.IsEmpty;

    /// <summary>Text with its length in front.</summary>
    public string ShortText() => Encoding.UTF8.GetString(Bytes(U16()));

    /// <summary>The rest of the message as UTF-8 text.</summary>
    public string Text(int maxBytes) => _left.Length <= maxBytes
        ? Encoding.UTF8.GetString(Rest())
        : throw new ProtocolException("Text is too long.");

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

    public static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];

    public static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] Size(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] ShortText(string text, int maxBytes = 1000)
    {
        var bytes = Text(text, maxBytes);
        return [.. U16(bytes.Length), .. bytes];
    }

    /// <summary>UTF-8, cut at a whole character if it is too long.</summary>
    public static byte[] Text(string text, int maxBytes)
    {
        var bytes = new byte[maxBytes];
        Encoding.UTF8.GetEncoder().Convert(text, bytes, flush: true, out _, out var used, out _);
        return bytes[..used];
    }
}
