using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskFerry.Core.Direct;

/// <summary>What was received, so that the sender knows what to send again.</summary>
/// <param name="Delay">How long the receiver waited before it sent this.</param>
/// <param name="Credit">The sender must not go beyond this place in the stream.</param>
/// <param name="Ranges">Packet numbers, the highest range first. The end is not part of a range.</param>
internal sealed record Ack(TimeSpan Delay, ulong Credit, IReadOnlyList<(ulong Start, ulong End)> Ranges)
{
    public const int MaxRanges = 32;
}

/// <summary>The content of one datagram.</summary>
/// <param name="Probe">Asks for a reply with the same number, to find a way that works in both directions.</param>
internal sealed record DirectContent(ulong? Probe = null, ulong? ProbeReply = null, Ack? Ack = null, ulong Offset = 0, byte[]? Data = null);

/// <summary>Encrypts datagrams. Used by one thread for each direction.</summary>
/// <remarks>Format: u64 number, then AES-256-GCM of the content with its tag. Documented in docs/protocol.md.</remarks>
internal sealed class DirectCipher(byte[] sendKey, byte[] receiveKey) : IDisposable
{
    /// <summary>Goes through practically every network without being split.</summary>
    public const int MaxDatagram = 1200;

    private const int NumberSize = 8, TagSize = 16, DataHeader = 11;
    private const int MaxContent = MaxDatagram - NumberSize - TagSize;
    public const int MaxData = MaxContent - DataHeader;

    private const byte KindProbe = 1, KindReply = 2, KindAck = 3, KindData = 4;

    private readonly AesGcm _send = new(sendKey, TagSize);
    private readonly AesGcm _receive = new(receiveKey, TagSize);
    private ulong _sent;

    /// <summary>The number of the next datagram.</summary>
    public ulong NextNumber => _sent;

    public byte[] Seal(DirectContent content)
    {
        Span<byte> plain = stackalloc byte[MaxContent];
        var length = Write(plain, content);
        var datagram = new byte[NumberSize + length + TagSize];
        Span<byte> nonce = stackalloc byte[12];
        nonce.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], _sent);
        nonce[4..].CopyTo(datagram);
        checked { _sent++; }
        _send.Encrypt(nonce, plain[..length], datagram.AsSpan(NumberSize, length), datagram.AsSpan(NumberSize + length));
        return datagram;
    }

    /// <summary>Null if it is not from the other PC. Anyone can send us datagrams, so that is no error.</summary>
    public (ulong Number, DirectContent Content)? Open(ReadOnlySpan<byte> datagram)
    {
        var length = datagram.Length - NumberSize - TagSize;
        if (length is <= 0 or > MaxContent)
            return null;
        Span<byte> nonce = stackalloc byte[12];
        nonce.Clear();
        datagram[..NumberSize].CopyTo(nonce[4..]);
        Span<byte> plain = stackalloc byte[length];
        try
        {
            _receive.Decrypt(nonce, datagram.Slice(NumberSize, length), datagram[(NumberSize + length)..], plain);
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }

        return Read(plain) is { } content ? (BinaryPrimitives.ReadUInt64BigEndian(datagram), content) : null;
    }

    public void Dispose()
    {
        _send.Dispose();
        _receive.Dispose();
    }

    private static int Write(Span<byte> to, DirectContent content)
    {
        if ((content.Probe ?? content.ProbeReply) is { } token)
        {
            to.Clear(); // the full size, so that a way that cannot carry it is not chosen
            to[0] = content.Probe is null ? KindReply : KindProbe;
            BinaryPrimitives.WriteUInt64BigEndian(to[1..], token);
            return to.Length;
        }

        var at = 0;
        if (content.Ack is { } ack)
        {
            to[0] = KindAck;
            BinaryPrimitives.WriteUInt32BigEndian(to[1..], (uint)Math.Clamp(ack.Delay.TotalMicroseconds, 0, uint.MaxValue));
            BinaryPrimitives.WriteUInt64BigEndian(to[5..], ack.Credit);
            to[13] = (byte)ack.Ranges.Count;
            at = 14;
            foreach (var (start, end) in ack.Ranges)
            {
                BinaryPrimitives.WriteUInt64BigEndian(to[at..], start);
                BinaryPrimitives.WriteUInt64BigEndian(to[(at + 8)..], end);
                at += 16;
            }
        }

        if (content.Data is { } data)
        {
            to[at] = KindData;
            BinaryPrimitives.WriteUInt64BigEndian(to[(at + 1)..], content.Offset);
            BinaryPrimitives.WriteUInt16BigEndian(to[(at + 9)..], (ushort)data.Length);
            data.CopyTo(to[(at + DataHeader)..]);
            at += DataHeader + data.Length;
        }

        return at;
    }

    private static DirectContent? Read(ReadOnlySpan<byte> from)
    {
        if (from[0] is KindProbe or KindReply && from.Length == MaxContent)
        {
            var token = BinaryPrimitives.ReadUInt64BigEndian(from[1..]);
            return from[0] == KindProbe ? new DirectContent(Probe: token) : new DirectContent(ProbeReply: token);
        }

        Ack? ack = null;
        if (from[0] == KindAck)
        {
            if (from.Length < 14 || from[13] is 0 or > Ack.MaxRanges || from.Length < 14 + from[13] * 16)
                return null;
            var ranges = new (ulong, ulong)[from[13]];
            for (var i = 0; i < ranges.Length; i++)
                ranges[i] = (BinaryPrimitives.ReadUInt64BigEndian(from[(14 + i * 16)..]), BinaryPrimitives.ReadUInt64BigEndian(from[(22 + i * 16)..]));
            ack = new Ack(TimeSpan.FromMicroseconds(BinaryPrimitives.ReadUInt32BigEndian(from[1..])), BinaryPrimitives.ReadUInt64BigEndian(from[5..]), ranges);
            from = from[(14 + ranges.Length * 16)..];
            if (from.IsEmpty)
                return new DirectContent(Ack: ack);
        }

        if (from[0] != KindData || from.Length < DataHeader || from.Length != DataHeader + BinaryPrimitives.ReadUInt16BigEndian(from[9..]))
            return null;
        return new DirectContent(Ack: ack, Offset: BinaryPrimitives.ReadUInt64BigEndian(from[1..]), Data: from[DataHeader..].ToArray());
    }
}
