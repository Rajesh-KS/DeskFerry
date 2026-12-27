using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeskFerry.Core;

/// <summary>
/// A "server code": <c>host:port#fingerprint</c>. The fingerprint is the SHA-256 of the server's
/// certificate. With it, only that server is trusted. Without it, the certificate must pass the
/// normal check, like a website. A server on the web has an address like a website: <c>wss://name/</c>.
/// </summary>
public sealed record ServerAddress(string Host, int Port, string? Fingerprint)
{
    public const int DefaultPort = 7443;

    /// <summary>Null for a server with a port and frames of its own.</summary>
    public Uri? Web { get; private init; }

    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out ServerAddress? address)
    {
        address = null;
        if ((text ?? "").Contains("://"))
            return TryParseWeb(text!.Trim(), out address);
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

    private static bool TryParseWeb(string text, [NotNullWhen(true)] out ServerAddress? address)
    {
        address = null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.Host.Length == 0)
            return false;
        var isSecure = uri.Scheme is "wss" or "https";
        if (!isSecure && !(uri.IsLoopback && uri.Scheme is "ws" or "http")) // without encryption only for tests on one computer
            return false;
        var web = new UriBuilder(uri) { Scheme = isSecure ? "wss" : "ws", Port = uri.IsDefaultPort ? -1 : uri.Port }.Uri;
        address = new ServerAddress(web.IdnHost, web.Port, null) { Web = web };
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
        if (Web is not null)
            return Web.ToString();
        var host = Host.Contains(':') ? $"[{Host}]" : Host;
        return Fingerprint is null ? $"{host}:{Port}" : $"{host}:{Port}#{Fingerprint}";
    }
}
