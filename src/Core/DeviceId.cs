using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace DeskFerry.Core;

/// <summary>
/// The nine-digit ID that people type to reach a PC. A PC calculates it from its key, so it has the same ID
/// everywhere and needs no server for it. Two PCs can get the same one by chance. Then the second one uses
/// the next of its choices.
/// </summary>
public readonly record struct DeviceId(uint Value)
{
    public const uint Min = 100_000_000;
    public const uint Max = 999_999_999;

    /// <summary>How many IDs a key can have.</summary>
    public const int Choices = 16;

    /// <param name="choice">From 0 to <see cref="Choices"/> - 1.</param>
    public static DeviceId For(byte[] publicKey, int choice)
    {
        var hash = SHA256.HashData([.. "DeskFerry ID"u8, (byte)choice, .. publicKey]);
        return new DeviceId((uint)(BinaryPrimitives.ReadUInt64BigEndian(hash) % (Max - Min + 1)) + Min);
    }

    /// <summary>Not a secret and not a proof, but it takes work to find a key for the ID of someone else.</summary>
    public bool BelongsTo(byte[] publicKey)
    {
        var id = this;
        return Enumerable.Range(0, Choices).Any(n => For(publicKey, n) == id);
    }

    public bool IsValid => Value is >= Min and <= Max;

    public override string ToString() => $"{Value / 1_000_000:000} {Value / 1000 % 1000:000} {Value % 1000:000}";

    /// <summary>Accepts spaces and dashes anywhere, because people copy IDs from chats.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out DeviceId id)
    {
        id = default;
        ulong value = 0;
        foreach (var c in text ?? "")
        {
            if (char.IsWhiteSpace(c) || c == '-')
                continue;
            if (!char.IsAsciiDigit(c) || value > Max)
                return false;
            value = value * 10 + (uint)(c - '0');
        }

        if (value is < Min or > Max)
            return false;
        id = new DeviceId((uint)value);
        return true;
    }
}
