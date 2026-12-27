using System.Security.Cryptography;

namespace DeskFerry.Core.Security;

/// <summary>The secret key that proves an ID belongs to this PC. It never leaves the PC.</summary>
public sealed class DeviceKey
{
    // Every P-256 SubjectPublicKeyInfo with an uncompressed point starts with these bytes.
    // Checking them gives each key exactly one spelling, so one PC cannot collect many IDs.
    private static readonly byte[] Header =
        Convert.FromHexString("3059301306072A8648CE3D020106082A8648CE3D03010703420004");

    private readonly ECDsa _key;

    private DeviceKey(ECDsa key)
    {
        _key = key;
        PublicKey = key.ExportSubjectPublicKeyInfo();
        if (!IsWellFormed(PublicKey))
            throw new CryptographicException("Not a P-256 key.");
    }

    public byte[] PublicKey { get; }

    public static DeviceKey Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <exception cref="CryptographicException">The bytes are damaged or are not a P-256 key.</exception>
    public static DeviceKey Import(byte[] secret)
    {
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(secret, out _);
        return new DeviceKey(key);
    }

    /// <summary>The secret key (PKCS#8). Protect it before saving.</summary>
    public byte[] Export() => _key.ExportPkcs8PrivateKey();

    internal byte[] Sign(byte[] data) =>
        _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <summary>Checks the format only, not that the point is on the curve.</summary>
    internal static bool IsWellFormed(byte[] publicKey) =>
        publicKey.Length == Header.Length + 64 && publicKey.AsSpan().StartsWith(Header);
}
