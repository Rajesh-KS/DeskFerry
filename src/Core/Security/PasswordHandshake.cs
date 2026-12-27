using System.Buffers.Binary;
using System.Security.Cryptography;
using DeskFerry.Core.Protocol;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Utilities;

namespace DeskFerry.Core.Security;

/// <summary>Who is in a session. Both sides must see the same, or the password check fails.</summary>
public sealed record SessionContext(uint Session, SessionMode Mode, DeviceId Controller, DeviceId Host, Access Access = Access.Ask);

/// <summary>
/// One try of one password. J-PAKE (RFC 8236, three passes) turns the same password on both sides
/// into the same strong key. Someone in between can test only one guess per try and learns nothing
/// else. The mathematics is BouncyCastle's; this class orders the steps and checks the sizes.
/// </summary>
internal sealed class PasswordHandshake(SessionRole role, SessionContext context, string password)
{
    // Sizes of the 3072-bit group from NIST: elements modulo p, numbers modulo q.
    private const int Element = 384;
    private const int Number = 32;
    private const int Proof = Element + Number;
    private const int Round1Size = 2 * Element + 2 * Proof;
    private const int Round2Size = Element + Proof;
    private const int TagSize = 32;
    private const int KeySize = 32;

    private readonly JPakeParticipant _me = new(Name(role, context), password.ToCharArray(), JPakePrimeOrderGroups.NIST_3072);
    private readonly string _other = Name(role == SessionRole.Host ? SessionRole.Controller : SessionRole.Host, context);
    private readonly IncrementalHash _transcript = StartTranscript(context);
    private byte[] _hostTag = [];
    private SessionCipher? _cipher;

    /// <summary>Controller: message 1.</summary>
    public byte[] First()
    {
        var first = Write(_me.CreateRound1PayloadToSend());
        _transcript.AppendData(first);
        return first;
    }

    /// <summary>Host: message 2, the answer to message 1.</summary>
    public byte[] Second(byte[] first) => Guarded(() =>
    {
        RequireSize(first, Round1Size);
        _transcript.AppendData(first);
        var round1 = Write(_me.CreateRound1PayloadToSend());
        _me.ValidateRound1PayloadReceived(ReadRound1(first));
        byte[] second = [.. round1, .. Write(_me.CreateRound2PayloadToSend())];
        _transcript.AppendData(second);
        return second;
    });

    /// <summary>Controller: message 3. It ends with a tag that proves the password.</summary>
    public byte[] Third(byte[] second) => Guarded(() =>
    {
        RequireSize(second, Round1Size + Round2Size);
        _transcript.AppendData(second);
        _me.ValidateRound1PayloadReceived(ReadRound1(second.AsSpan(0, Round1Size)));
        var round2 = Write(_me.CreateRound2PayloadToSend());
        _transcript.AppendData(round2);
        _me.ValidateRound2PayloadReceived(ReadRound2(second.AsSpan(Round1Size)));
        return (byte[])[.. round2, .. MakeKeys()];
    });

    /// <summary>
    /// Host: checks message 3. Null means a wrong password. Otherwise message 4 and the cipher.
    /// The host's own tag must not leave this PC before the controller's tag was right.
    /// </summary>
    public (byte[] Fourth, SessionCipher Cipher)? Fourth(byte[] third) => Guarded<(byte[], SessionCipher)?>(() =>
    {
        RequireSize(third, Round2Size + TagSize);
        var round2 = third.AsSpan(0, Round2Size);
        _transcript.AppendData(round2);
        _me.ValidateRound2PayloadReceived(ReadRound2(round2));
        var expected = MakeKeys();
        return CryptographicOperations.FixedTimeEquals(expected, third.AsSpan(Round2Size)) ? (_hostTag, _cipher!) : null;
    });

    /// <summary>Controller: checks message 4, which proves that the host knows the password too.</summary>
    public SessionCipher Finish(byte[] fourth) =>
        _cipher is not null && CryptographicOperations.FixedTimeEquals(_hostTag, fourth)
            ? _cipher
            : throw new TamperedException("The other PC does not know the password.");

    /// <summary>Makes the cipher and the host's tag, and returns the controller's tag.</summary>
    private byte[] MakeKeys()
    {
        var secret = BigIntegers.AsUnsignedByteArray(Element, _me.CalculateKeyingMaterial());
        var keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 2 * TagSize + 2 * KeySize,
            salt: _transcript.GetHashAndReset(), info: "DeskFerry session keys"u8.ToArray());
        CryptographicOperations.ZeroMemory(secret);

        var controllerTag = keys[..TagSize];
        _hostTag = keys[TagSize..(2 * TagSize)];
        var fromController = keys[(2 * TagSize)..(2 * TagSize + KeySize)];
        var fromHost = keys[(2 * TagSize + KeySize)..];
        CryptographicOperations.ZeroMemory(keys);
        _cipher = role == SessionRole.Controller
            ? new SessionCipher(sendKey: fromController, receiveKey: fromHost)
            : new SessionCipher(sendKey: fromHost, receiveKey: fromController);
        return controllerTag;
    }

    private static string Name(SessionRole role, SessionContext context) =>
        role == SessionRole.Controller ? $"controller {context.Controller.Value}" : $"host {context.Host.Value}";

    private static IncrementalHash StartTranscript(SessionContext context)
    {
        var ids = new byte[14];
        BinaryPrimitives.WriteUInt32BigEndian(ids, context.Session);
        BinaryPrimitives.WriteUInt32BigEndian(ids.AsSpan(4), context.Controller.Value);
        BinaryPrimitives.WriteUInt32BigEndian(ids.AsSpan(8), context.Host.Value);
        ids[12] = (byte)context.Mode;
        ids[13] = (byte)context.Access;
        var transcript = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        transcript.AppendData("DeskFerry session v4"u8);
        transcript.AppendData(ids);
        return transcript;
    }

    private static T Guarded<T>(Func<T> step)
    {
        try
        {
            return step();
        }
        catch (CryptoException e)
        {
            throw new TamperedException(e.Message);
        }
    }

    private static void RequireSize(byte[] message, int size)
    {
        if (message.Length != size)
            throw new TamperedException("Wrong length in the password check.");
    }

    private static byte[] Write(JPakeRound1Payload round) =>
        [.. Bytes(round.Gx1), .. Bytes(round.Gx2), .. Write(round.KnowledgeProofForX1), .. Write(round.KnowledgeProofForX2)];

    private static byte[] Write(JPakeRound2Payload round) => [.. Bytes(round.A), .. Write(round.KnowledgeProofForX2s)];

    private static byte[] Write(BigInteger[] proof) => [.. Bytes(proof[0]), .. BigIntegers.AsUnsignedByteArray(Number, proof[1])];

    private static byte[] Bytes(BigInteger element) => BigIntegers.AsUnsignedByteArray(Element, element);

    private JPakeRound1Payload ReadRound1(ReadOnlySpan<byte> m) => new(_other,
        Read(m[..Element]), Read(m[Element..(2 * Element)]),
        ReadProof(m.Slice(2 * Element, Proof)), ReadProof(m.Slice(2 * Element + Proof, Proof)));

    private JPakeRound2Payload ReadRound2(ReadOnlySpan<byte> m) => new(_other, Read(m[..Element]), ReadProof(m.Slice(Element, Proof)));

    private static BigInteger[] ReadProof(ReadOnlySpan<byte> m) => [Read(m[..Element]), Read(m[Element..])];

    private static BigInteger Read(ReadOnlySpan<byte> m) => new(1, m.ToArray());
}
