using System.Security.Cryptography;
using System.Text;

namespace DeskFerry.Core.Security;

/// <summary>The password that opens a PC while nobody is there. Its owner chooses it and types it on the other PC.</summary>
public static class AccessPassword
{
    public const int MinLength = 12;
    private const int MinDifferent = 6;
    private const int Rounds = 600_000;
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>Why this password is too easy to guess, or null.</summary>
    public static string? Problem(string password) =>
        password.Length < MinLength ? $"Use at least {MinLength} characters."
        : password.All(char.IsDigit) ? "Use letters too, not only numbers."
        : password.Distinct().Count() < MinDifferent ? "Use more different characters."
        : null;

    /// <summary>One that nobody can guess: 80 random bits, easy to write down.</summary>
    public static string Create() => string.Join('-', Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString(Alphabet, 4)));

    /// <summary>
    /// What both PCs use instead of the password, so that the password itself is saved nowhere. The many
    /// rounds make guessing slow for someone who steals it. Takes about a second on an old PC.
    /// </summary>
    public static string Stretch(string password, DeviceId host) => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(
        password.Normalize(), Encoding.UTF8.GetBytes($"DeskFerry access {host.Value}"), Rounds, HashAlgorithmName.SHA256, 32));
}
