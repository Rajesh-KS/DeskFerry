using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeskFerry.Core;

/// <summary>
/// A "server code": <c>host:port#fingerprint</c>. The fingerprint is the SHA-256 of the server's
/// certificate. With it, only that server is trusted. Without it, the certificate must pass the
/// normal check, like a website.
/// </summary>
public sealed record ServerAddress(string Host, int Port, string? Fingerprint)
{
    public const int DefaultPort = 7443;

    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out ServerAddress? address)
    {
        address = null;
        var parts = (text ?? "").Trim().Split('#');
        if (parts.Length > 2)
            return false;

        string? fingerprint = null;
        if (parts.Length == 2)
        {
            fingerprint = parts[1].ToUpperInvariant();
            if (fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigit))
                return false;
        }

        // Uri knows the rules for names, IPv4, [IPv6] and ports.
        var endpoint = parts[0];
        if (endpoint.IndexOfAny(['/', '@', '?', ' ', '\\']) >= 0
            || !Uri.TryCreate($"deskferry://{endpoint}", UriKind.Absolute, out var uri)
            || uri.Host.Length == 0
            || uri.Port == 0
            || uri.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic)
            return false;

        address = new ServerAddress(uri.Host.Trim('[', ']'), uri.Port < 0 ? DefaultPort : uri.Port, fingerprint);
        return true;
    }

    public bool Trusts(X509Certificate? certificate, SslPolicyErrors errors)
    {
        if (certificate is null)
            return false;
        return Fingerprint is null
            ? errors == SslPolicyErrors.None
            : Fingerprint == Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
    }

    public override string ToString()
    {
        var host = Host.Contains(':') ? $"[{Host}]" : Host;
        return Fingerprint is null ? $"{host}:{Port}" : $"{host}:{Port}#{Fingerprint}";
    }
}
