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
    [InlineData("ftp://host")]
    [InlineData("http://host.example")] // not encrypted
    [InlineData("ws://host.example")]
    [InlineData("wss://user@host.example")]
    [InlineData("wss://host.example/?a=b")]
    [InlineData("wss://")]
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

    [Theory]
    [InlineData("https://DeskFerry.example.workers.dev", "wss://deskferry.example.workers.dev/")]
    [InlineData(" wss://deskferry.example.org:8443/ferry ", "wss://deskferry.example.org:8443/ferry")]
    [InlineData("ws://127.0.0.1:8787", "ws://127.0.0.1:8787/")]
    [InlineData("http://localhost:8787/", "ws://localhost:8787/")]
    public void Reads_a_web_address(string text, string saved)
    {
        Assert.True(ServerAddress.TryParse(text, out var address));
        Assert.Equal(saved, address!.ToString());
        Assert.Equal(new Uri(saved), address.Web);
        Assert.Null(address.Fingerprint);
        Assert.Null(address.Key);
        Assert.True(ServerAddress.TryParse(saved, out var again));
        Assert.Equal(address, again);
    }

    [Fact]
    public void A_server_on_the_web_has_a_password_that_travels_in_its_code()
    {
        Assert.True(ServerAddress.TryParse("https://ferry.example.workers.dev/", out var address));
        var full = address! with { Key = "my secret # 100% नमस्ते" };
        Assert.DoesNotContain("secret", full.ToString()); // safe to show and to write down
        Assert.True(full.Code.StartsWith("https://ferry.example.workers.dev/#", StringComparison.Ordinal));
        Assert.DoesNotContain(" ", full.Code);
        Assert.True(ServerAddress.TryParse(full.Code, out var again));
        Assert.Equal(full, again);
        Assert.Equal("my secret # 100% नमस्ते", again!.Key);
        Assert.Equal(address.ToString(), full.ToString());

        // The server in the folder "cloud" calculates the same.
        Assert.Equal("794F676A0F31E64AF9788F6E200AB5A7ACC26574BCC96E7EE536346926808C2C", (address with { Key = "test-server-password" }).KeyProof);
        Assert.Null(address.KeyProof);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("elevenchars", false)]
    [InlineData("  elevenchars  ", false)]
    [InlineData("twelve-chars", true)]
    public void A_server_password_is_long_enough(string key, bool isFine) => Assert.Equal(isFine, ServerAddress.KeyProblem(key) is null);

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
