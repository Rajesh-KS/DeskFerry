using System.Buffers.Binary;

namespace DeskFerry.Core.Lan;

/// <summary>
/// "Who has this ID?" and "I do". Nobody proves anything here. A PC that lies gets a connection, but it does
/// not know the password, and the check of the password notices that.
/// </summary>
public static class LanMessages
{
    public const int NonceSize = 16;
    private const int QuestionSize = 64; // more than the answer, so that nobody can use the answers to flood others
    private const int AnswerSize = 8 + NonceSize + 2 + 32;
    private static ReadOnlySpan<byte> QuestionMark => "DFfindID"u8;
    private static ReadOnlySpan<byte> AnswerMark => "DFhereme"u8;

    public static byte[] Ask(byte[] nonce, DeviceId id)
    {
        var question = new byte[QuestionSize];
        QuestionMark.CopyTo(question);
        nonce.CopyTo(question, 8);
        BinaryPrimitives.WriteUInt32BigEndian(question.AsSpan(8 + NonceSize), id.Value);
        return question;
    }

    /// <summary>Null if this is not a question for <paramref name="mine"/>.</summary>
    /// <param name="port">TCP port of the server inside this app.</param>
    public static byte[]? Answer(ReadOnlySpan<byte> question, DeviceId mine, int port, string fingerprint)
    {
        if (question.Length != QuestionSize || !question.StartsWith(QuestionMark)
            || BinaryPrimitives.ReadUInt32BigEndian(question[(8 + NonceSize)..]) != mine.Value)
            return null;
        var answer = new byte[AnswerSize];
        AnswerMark.CopyTo(answer);
        question.Slice(8, NonceSize).CopyTo(answer.AsSpan(8));
        BinaryPrimitives.WriteUInt16BigEndian(answer.AsSpan(8 + NonceSize), (ushort)port);
        Convert.FromHexString(fingerprint).CopyTo(answer, AnswerSize - 32);
        return answer;
    }

    /// <summary>Null if this is not the answer to that question.</summary>
    public static (int Port, string Fingerprint)? Read(ReadOnlySpan<byte> answer, byte[] nonce)
    {
        if (answer.Length != AnswerSize || !answer.StartsWith(AnswerMark) || !answer.Slice(8, NonceSize).SequenceEqual(nonce))
            return null;
        var port = BinaryPrimitives.ReadUInt16BigEndian(answer[(8 + NonceSize)..]);
        return port == 0 ? null : (port, Convert.ToHexString(answer[^32..]));
    }
}
