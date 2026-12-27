using System.Security.Cryptography;
using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Security;

/// <summary>
/// How a device proves that it owns its key: it signs a random challenge from the server.
/// What the server is known by is signed too, the hash of its certificate or of its name on the web,
/// so a fake server cannot reuse the proof to log in to the real server.
/// </summary>
public static class LoginProof
{
    public static byte[] Create(DeviceKey key, DeviceId id, byte[] challenge, byte[] serverHash) =>
        key.Sign(Content(key.PublicKey, id, challenge, serverHash));

    /// <summary>False for a wrong signature and for anything that is not a normal P-256 key.</summary>
    public static bool Verify(byte[] publicKey, DeviceId id, byte[] challenge, byte[] serverHash, byte[] signature)
    {
        if (!DeviceKey.IsWellFormed(publicKey))
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            return key.VerifyData(Content(publicKey, id, challenge, serverHash), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException)
        {
            // Windows reports a point that is not on the curve as "not supported".
            return false;
        }
    }

    private static byte[] Content(byte[] publicKey, DeviceId id, byte[] challenge, byte[] serverHash) =>
        [.. "DeskFerry login v5"u8, .. challenge, .. serverHash, .. PayloadReader.U32(id.Value), .. SHA256.HashData(publicKey)];
}
