using System.IO;
using System.Security.Cryptography;
using DeskFerry.Core.Security;

namespace DeskFerry.App;

/// <summary>
/// Keeps the device key in a file that Windows encrypts for the current user (DPAPI),
/// so a copy of the file is useless on another PC or for another user.
/// </summary>
public static class KeyStore
{
    private static readonly byte[] Purpose = "DeskFerry device key"u8.ToArray();

    public static string FileIn(string folder) => Path.Combine(folder, "device.key");

    /// <exception cref="CryptographicException">The file is damaged or from another user or PC. It is left as it is.</exception>
    public static DeviceKey LoadOrCreate(string folder)
    {
        var file = FileIn(folder);
        if (File.Exists(file))
            return DeviceKey.Import(ProtectedData.Unprotect(File.ReadAllBytes(file), Purpose, DataProtectionScope.CurrentUser));

        Directory.CreateDirectory(folder);
        var key = DeviceKey.Create();
        var temporary = file + ".new";
        File.WriteAllBytes(temporary, ProtectedData.Protect(key.Export(), Purpose, DataProtectionScope.CurrentUser));
        File.Move(temporary, file);
        return key;
    }
}
