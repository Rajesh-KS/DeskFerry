using System.Diagnostics.CodeAnalysis;

namespace DeskFerry.Core;

/// <summary>The nine-digit ID that people type to reach a PC.</summary>
public readonly record struct DeviceId(uint Value)
{
    public const uint Min = 100_000_000;
    public const uint Max = 999_999_999;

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
