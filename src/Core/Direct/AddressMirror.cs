using System.Buffers.Binary;
using System.Net;

namespace DeskFerry.Core.Direct;

/// <summary>
/// A router gives a PC another address than the one it knows. The server tells it: an app asks with one
/// datagram and gets back where it came from. The reply is smaller than the question, so nobody can use
/// it to flood others.
/// </summary>
public static class AddressMirror
{
    public const int QuestionSize = 48;
    public const int NonceSize = 16;
    private const int ReplySize = 8 + NonceSize + 16 + 2;
    private static ReadOnlySpan<byte> QuestionMark => "DFwhoami"u8;
    private static ReadOnlySpan<byte> ReplyMark => "DFyouare"u8;

    public static byte[] Ask(byte[] nonce)
    {
        var question = new byte[QuestionSize];
        QuestionMark.CopyTo(question);
        nonce.CopyTo(question, 8);
        return question;
    }

    /// <summary>Null if this is not a question.</summary>
    public static byte[]? Answer(ReadOnlySpan<byte> question, IPEndPoint from)
    {
        if (question.Length != QuestionSize || !question.StartsWith(QuestionMark))
            return null;
        var reply = new byte[ReplySize];
        ReplyMark.CopyTo(reply);
        question.Slice(8, NonceSize).CopyTo(reply.AsSpan(8));
        from.Address.MapToIPv6().TryWriteBytes(reply.AsSpan(8 + NonceSize), out _);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(ReplySize - 2), (ushort)from.Port);
        return reply;
    }

    /// <summary>Null if this is not the reply to that question.</summary>
    public static IPEndPoint? Read(ReadOnlySpan<byte> reply, byte[] nonce)
    {
        if (reply.Length != ReplySize || !reply.StartsWith(ReplyMark) || !reply.Slice(8, NonceSize).SequenceEqual(nonce))
            return null;
        var address = new IPAddress(reply.Slice(8 + NonceSize, 16));
        return new IPEndPoint(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, BinaryPrimitives.ReadUInt16BigEndian(reply[(ReplySize - 2)..]));
    }
}
