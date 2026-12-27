using System.Security.Cryptography;
using System.Text;

namespace DeskFerry.App;

/// <summary>DPAPI of Windows.</summary>
/// <param name="scope">For this PC instead of the current user, only in a folder that no other user can read.</param>
public sealed class SecretStore(DataProtectionScope scope = DataProtectionScope.CurrentUser) : ISecretStore
{
    private static readonly byte[] Purpose = "DeskFerry access password"u8.ToArray();

    public string Protect(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Purpose, scope));

    public string? Unprotect(string text)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), Purpose, scope));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
