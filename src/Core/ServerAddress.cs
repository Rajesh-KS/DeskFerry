using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DeskFerry.Core;

/// <summary>
/// A "server code": <c>host:port#fingerprint</c>. The fingerprint is the SHA-256 of the server's
/// certificate. With it, only that server is trusted. Without it, the certificate must pass the
/// normal check, like a website. A server on the web has a code like <c>https://name/#password</c>.
/// </summary>
public sealed record ServerAddress(string Host, int Port, string? Fingerprint)
{
    public const int DefaultPort = 7443;

    /// <summary>Null for a server with a port and frames of its own.</summary>
    public Uri? Web { get; private init; }

    /// <summary>
    /// The password of a server on the web. It protects the account of its owner: only people with the code can use
    /// up what is free there. It has nothing to do with the access to a PC.
    /// </summary>
    public string? Key { get; init; }

    public const int ShortestKey = 12, LongestKey = 100;

    /// <summary>What is wrong with a password for a server, or null.</summary>
    public static string? KeyProblem(string key) => key.Trim().Length switch
    {
        0 => "The password of the server is missing. A code looks like https://name/#password.",
        < ShortestKey => $"The password of a server has at least {ShortestKey} characters.",
        > LongestKey => $"The password of a server has at most {LongestKey} characters.",
        _ => null,
    };

    /// <summary>What the app shows to the server instead of the password itself.</summary>
    public string? KeyProof => string.IsNullOrEmpty(Key) ? null : Convert.ToHexString(SHA256.HashData([.. "DeskFerry server password v1"u8, .. Encoding.UTF8.GetBytes(Key)]));

    /// <summary>Everything that another PC needs to use the same server. It contains the password.</summary>
    public string Code => Web is null ? ToString()
        : new UriBuilder(Web) { Scheme = Web.Scheme == "wss" ? "https" : "http", Port = Web.IsDefaultPort ? -1 : Web.Port }.Uri + (string.IsNullOrEmpty(Key) ? "" : "#" + Uri.EscapeDataString(Key));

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
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Host.Length == 0)
            return false;
        var isSecure = uri.Scheme is "wss" or "https";
        if (!isSecure && !(uri.IsLoopback && uri.Scheme is "ws" or "http")) // without encryption only for tests on one computer
            return false;
        var web = new UriBuilder(uri) { Scheme = isSecure ? "wss" : "ws", Port = uri.IsDefaultPort ? -1 : uri.Port, Fragment = "" }.Uri;
        var key = Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        address = new ServerAddress(web.IdnHost, web.Port, null) { Web = web, Key = key.Length > 0 ? key : null };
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

    /// <summary>Without the password.</summary>
    public override string ToString()
    {
        if (Web is not null)
            return Web.ToString();
        var host = Host.Contains(':') ? $"[{Host}]" : Host;
        return Fingerprint is null ? $"{host}:{Port}" : $"{host}:{Port}#{Fingerprint}";
    }
}
