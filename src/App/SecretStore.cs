using System.Security.Cryptography;
using System.Text;

namespace DeskFerry.App;

/// <summary>DPAPI of Windows for the current user.</summary>
public sealed class SecretStore : ISecretStore
{
    private static readonly byte[] Purpose = "DeskFerry access password"u8.ToArray();

    public string Protect(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Purpose, DataProtectionScope.CurrentUser));

    public string? Unprotect(string text)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
