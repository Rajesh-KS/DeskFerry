using System.Net;
using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Session;

/// <summary>How the other PC can reach this one without the server. Both sides send it once.</summary>
/// <param name="Secret">A random half of the key for the direct connection.</param>
public sealed record DirectOffer(byte[] Secret, IPEndPoint[] Addresses) : SessionMessage
{
    public const byte Kind = 70;
    public const int SecretSize = 32;
    public const int MaxAddresses = 8;

    public override byte[] Encode() => [Kind, .. Secret, (byte)Addresses.Length, .. Addresses.SelectMany(a =>
        (byte[])[.. a.Address.MapToIPv6().GetAddressBytes(), .. U16(a.Port)])];

    internal static DirectOffer Read(ref PayloadReader r)
    {
        var secret = r.Bytes(SecretSize);
        var addresses = new IPEndPoint[r.U8()];
        if (addresses.Length > MaxAddresses)
            throw new ProtocolException("Too many addresses.");
        for (var i = 0; i < addresses.Length; i++)
        {
            var address = new IPAddress(r.Bytes(16));
            addresses[i] = new IPEndPoint(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, r.U16());
        }

        return new DirectOffer(secret, addresses);
    }
}

/// <summary>The last message of this side through the server. All later ones come directly.</summary>
public sealed record DirectSwitch : SessionMessage
{
    public const byte Kind = 71;
    public override byte[] Encode() => [Kind];
}
