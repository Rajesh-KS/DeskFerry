using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeskFerry.Server;

/// <summary>
/// The server makes its own certificate once and keeps it. Apps trust it by its fingerprint,
/// which is part of the server code, so no domain or certificate company is needed.
/// </summary>
public static class ServerCertificate
{
    public static X509Certificate2 LoadOrCreate(string path)
    {
        if (!File.Exists(path))
            Create(path);
        return X509CertificateLoader.LoadPkcs12FromFile(path, password: null);
    }

    public static string FingerprintOf(X509Certificate2 certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.RawData));

    private static void Create(string path)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=DeskFerry server", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));

        // Write to a second file first, so a crash cannot leave half a certificate behind.
        var temporary = path + ".new";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(temporary, options))
            file.Write(certificate.Export(X509ContentType.Pfx));
        File.Move(temporary, path, overwrite: false);
    }
}
