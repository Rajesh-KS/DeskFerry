using System.Security.Cryptography;

namespace DeskFerry.Core.Security;

/// <summary>
/// How a device proves that it owns its key: it signs a random challenge from the server.
/// The hash of the server certificate is signed too, so a fake server cannot reuse the proof
/// to log in to the real server.
/// </summary>
public static class LoginProof
{
    public static byte[] Create(DeviceKey key, byte[] challenge, byte[] certificateHash) =>
        key.Sign(Content(key.PublicKey, challenge, certificateHash));

    /// <summary>False for a wrong signature and for anything that is not a normal P-256 key.</summary>
    public static bool Verify(byte[] publicKey, byte[] challenge, byte[] certificateHash, byte[] signature)
    {
        if (!DeviceKey.IsWellFormed(publicKey))
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            return key.VerifyData(Content(publicKey, challenge, certificateHash), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException)
        {
            // Windows reports a point that is not on the curve as "not supported".
            return false;
        }
    }

    private static byte[] Content(byte[] publicKey, byte[] challenge, byte[] certificateHash) =>
        [.. "DeskFerry login v1"u8, .. challenge, .. certificateHash, .. SHA256.HashData(publicKey)];
}
