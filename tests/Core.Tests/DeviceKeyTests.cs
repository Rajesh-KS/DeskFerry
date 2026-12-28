using System.Security.Cryptography;
using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Core.Tests;

public class DeviceKeyTests
{
    [Fact]
    public void A_saved_key_is_the_same_device_after_loading()
    {
        var key = DeviceKey.Create();
        var loaded = DeviceKey.Import(key.Export());
        Assert.Equal(key.PublicKey, loaded.PublicKey);

        var proof = LoginProof.Create(loaded, new DeviceId(123456789), new byte[32], new byte[32]);
        Assert.True(LoginProof.Verify(key.PublicKey, new DeviceId(123456789), new byte[32], new byte[32], proof));
    }

    [Fact]
    public void Two_devices_never_share_a_key()
    {
        Assert.NotEqual(DeviceKey.Create().PublicKey, DeviceKey.Create().PublicKey);
    }

    [Fact]
    public void A_damaged_or_foreign_key_file_is_an_error()
    {
        Assert.Throws<CryptographicException>(() => DeviceKey.Import([1, 2, 3]));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Throws<CryptographicException>(() => DeviceKey.Import(other.ExportPkcs8PrivateKey()));
    }
}
