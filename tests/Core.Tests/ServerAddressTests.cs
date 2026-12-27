using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeskFerry.Core;
using Xunit;

namespace DeskFerry.Core.Tests;

public class ServerAddressTests
{
    private const string Pin = "00112233445566778899AABBCCDDEEFF00112233445566778899AABBCCDDEEFF";

    [Theory]
    [InlineData("203.0.113.5:8443#" + Pin, "203.0.113.5", 8443, true)]
    [InlineData("  relay.example.org:443  ", "relay.example.org", 443, false)]
    [InlineData("relay.example.org", "relay.example.org", 7443, false)]
    [InlineData("[2001:db8::1]:8443", "2001:db8::1", 8443, false)]
    [InlineData("[2001:db8::1]", "2001:db8::1", 7443, false)]
    public void Reads_a_server_code(string text, string host, int port, bool pinned)
    {
        Assert.True(ServerAddress.TryParse(text, out var address));
        Assert.Equal(host, address!.Host);
        Assert.Equal(port, address.Port);
        Assert.Equal(pinned ? Pin : null, address.Fingerprint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(":7443")]
    [InlineData("host:0")]
    [InlineData("host:70000")]
    [InlineData("host:abc")]
    [InlineData("host name:7443")]
    [InlineData("https://host:7443")]
    [InlineData("host:7443#")] // a cut-off code must not silently lose the pin
    [InlineData("host:7443#0011")]
    [InlineData("host:7443#ZZ112233445566778899AABBCCDDEEFF00112233445566778899AABBCCDDEEFF")]
    [InlineData("2001:db8::1")]
    public void Refuses_a_wrong_server_code(string? text)
    {
        Assert.False(ServerAddress.TryParse(text, out _));
    }

    [Theory]
    [InlineData("203.0.113.5:8443#" + Pin)]
    [InlineData("[2001:db8::1]:8443")]
    [InlineData("relay.example.org:7443")]
    public void Can_be_saved_and_read_again(string text)
    {
        Assert.True(ServerAddress.TryParse(text, out var address));
        Assert.Equal(text, address!.ToString());
    }

    [Fact]
    public void Reads_the_fingerprint_in_small_letters_too()
    {
        Assert.True(ServerAddress.TryParse("host:1#" + Pin.ToLowerInvariant(), out var address));
        Assert.Equal(Pin, address!.Fingerprint);
    }

    [Fact]
    public void A_pinned_address_trusts_only_that_certificate()
    {
        using var mine = SelfSigned();
        using var other = SelfSigned();
        var address = new ServerAddress("host", 1, Convert.ToHexString(SHA256.HashData(mine.RawData)));

        Assert.True(address.Trusts(mine, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(address.Trusts(other, SslPolicyErrors.None));
        Assert.False(address.Trusts(null, SslPolicyErrors.None));
    }

    [Fact]
    public void Without_a_pin_the_normal_certificate_check_decides()
    {
        using var certificate = SelfSigned();
        var address = new ServerAddress("host", 1, null);

        Assert.True(address.Trusts(certificate, SslPolicyErrors.None));
        Assert.False(address.Trusts(certificate, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(address.Trusts(certificate, SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
