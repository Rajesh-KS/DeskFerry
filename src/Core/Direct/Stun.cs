using System.Buffers.Binary;
using System.Net;

namespace DeskFerry.Core.Direct;

/// <summary>
/// The usual way to ask a public server for one's own address (RFC 8489): the Binding request, which needs no
/// account. It does the same as <see cref="AddressMirror"/>, for a server on the web that has no UDP.
/// </summary>
public static class Stun
{
    public const string PublicServer = "stun.cloudflare.com";
    public const int Port = 3478;
    public const int NumberSize = 12;
    private const int HeaderSize = 20;
    private const uint Cookie = 0x2112A442;
    private const ushort Request = 0x0001, Success = 0x0101, XorMappedAddress = 0x0020;

    /// <param name="number">12 random bytes that the reply repeats.</param>
    public static byte[] Ask(byte[] number)
    {
        var question = new byte[HeaderSize];
        BinaryPrimitives.WriteUInt16BigEndian(question, Request);
        BinaryPrimitives.WriteUInt32BigEndian(question.AsSpan(4), Cookie);
        number.CopyTo(question, 8);
        return question;
    }

    /// <summary>Null if this is not a good reply to that question.</summary>
    public static IPEndPoint? Read(ReadOnlySpan<byte> reply, byte[] number)
    {
        if (reply.Length < HeaderSize || BinaryPrimitives.ReadUInt16BigEndian(reply) != Success || BinaryPrimitives.ReadUInt16BigEndian(reply[2..]) != reply.Length - HeaderSize
            || BinaryPrimitives.ReadUInt32BigEndian(reply[4..]) != Cookie || !reply.Slice(8, NumberSize).SequenceEqual(number))
            return null;
        var mask = reply.Slice(4, 16); // the address is mixed with these bytes, because some routers rewrite addresses that they see
        for (var rest = reply[HeaderSize..]; rest.Length >= 4;)
        {
            var (type, length) = (BinaryPrimitives.ReadUInt16BigEndian(rest), BinaryPrimitives.ReadUInt16BigEndian(rest[2..]));
            rest = rest[4..];
            if (length > rest.Length)
                return null;
            var value = rest[..length];
            if (type == XorMappedAddress)
            {
                if (length is not (8 or 20) || value[1] != (length == 8 ? 1 : 2))
                    return null;
                var address = value[4..].ToArray();
                for (var i = 0; i < address.Length; i++)
                    address[i] ^= mask[i];
                return new IPEndPoint(new IPAddress(address), BinaryPrimitives.ReadUInt16BigEndian(value[2..]) ^ (int)(Cookie >> 16));
            }

            rest = rest[Math.Min(rest.Length, (length + 3) & ~3)..];
        }

        return null;
    }
}
