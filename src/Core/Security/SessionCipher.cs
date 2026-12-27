using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskFerry.Core.Security;

/// <summary>Someone between the two PCs changed, repeated, dropped or reordered data. End the session.</summary>
public sealed class TamperedException(string message) : Exception(message);

/// <summary>
/// AES-256-GCM with one key for each direction. The nonce is a counter that is never sent, so a
/// message that is missing, repeated or out of order cannot be decrypted.
/// </summary>
/// <remarks>Encrypt in the order of sending. Not safe for several threads in the same direction.</remarks>
public sealed class SessionCipher(byte[] sendKey, byte[] receiveKey) : IDisposable
{
    public const int TagSize = 16;
    private const int NonceSize = 12;

    private readonly AesGcm _send = new(sendKey, TagSize);
    private readonly AesGcm _receive = new(receiveKey, TagSize);
    private ulong _sent;
    private ulong _received;
    private bool _broken;

    /// <summary>Returns the encrypted bytes followed by the tag.</summary>
    public byte[] Encrypt(ReadOnlySpan<byte> plain)
    {
        var result = new byte[plain.Length + TagSize];
        _send.Encrypt(Nonce(checked(_sent++)), plain, result.AsSpan(0, plain.Length), result.AsSpan(plain.Length));
        return result;
    }

    /// <exception cref="TamperedException">Not the next message of the other side. All later ones are refused too.</exception>
    public byte[] Decrypt(ReadOnlySpan<byte> encrypted)
    {
        if (_broken || encrypted.Length < TagSize)
        {
            _broken = true;
            throw new TamperedException("Not a valid message.");
        }

        var plain = new byte[encrypted.Length - TagSize];
        try
        {
            _receive.Decrypt(Nonce(checked(_received++)), encrypted[..plain.Length], encrypted[plain.Length..], plain);
            return plain;
        }
        catch (AuthenticationTagMismatchException)
        {
            _broken = true;
            throw new TamperedException("Not the next message of the other PC.");
        }
    }

    public void Dispose()
    {
        _send.Dispose();
        _receive.Dispose();
    }

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[NonceSize];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(NonceSize - sizeof(ulong)), counter);
        return nonce;
    }
}
