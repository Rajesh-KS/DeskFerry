using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace DeskFerry.Core.Security;

/// <summary>The password that the host reads out to the person who should connect.</summary>
public static class OneTimePassword
{
    // Without 0, O, 1 and I, which people mix up. 32 characters, so 8 of them are 40 random bits.
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const int Length = 8;

    public static string Create() => RandomNumberGenerator.GetString(Alphabet, Length);

    public static string Format(string password) => $"{password[..4]} {password[4..]}";

    /// <summary>Accepts small letters, spaces and dashes. False if it cannot be a one-time password.</summary>
    public static bool TryRead(string? text, [NotNullWhen(true)] out string? password)
    {
        password = string.Concat((text ?? "").Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
        if (password.Length == Length && password.All(Alphabet.Contains))
            return true;
        password = null;
        return false;
    }
}
