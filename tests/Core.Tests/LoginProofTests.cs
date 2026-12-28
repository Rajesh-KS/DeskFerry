using System.Security.Cryptography;
using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Core.Tests;

public class LoginProofTests
{
    private readonly DeviceKey _key = DeviceKey.Create();
    private readonly byte[] _challenge = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _certHash = RandomNumberGenerator.GetBytes(32);

    private static readonly DeviceId Id = new(123456789);

    private byte[] Proof() => LoginProof.Create(_key, Id, _challenge, _certHash);

    [Fact]
    public void The_owner_of_the_key_is_accepted()
    {
        Assert.Equal(64, Proof().Length);
        Assert.True(LoginProof.Verify(_key.PublicKey, Id, _challenge, _certHash, Proof()));
    }

    [Fact]
    public void A_proof_cannot_be_replayed_for_another_challenge()
    {
        Assert.False(LoginProof.Verify(_key.PublicKey, Id, RandomNumberGenerator.GetBytes(32), _certHash, Proof()));
    }

    [Fact]
    public void A_fake_server_cannot_pass_a_proof_on_to_the_real_one()
    {
        Assert.False(LoginProof.Verify(_key.PublicKey, Id, _challenge, RandomNumberGenerator.GetBytes(32), Proof()));
    }

    [Fact]
    public void The_proof_is_for_one_id()
    {
        Assert.False(LoginProof.Verify(_key.PublicKey, new DeviceId(123456788), _challenge, _certHash, Proof()));
    }

    [Fact]
    public void Another_device_is_refused()
    {
        Assert.False(LoginProof.Verify(DeviceKey.Create().PublicKey, Id, _challenge, _certHash, Proof()));
    }

    [Fact]
    public void Junk_keys_are_refused_without_an_exception()
    {
        Assert.False(LoginProof.Verify([], Id, _challenge, _certHash, Proof()));
        Assert.False(LoginProof.Verify(new byte[91], Id, _challenge, _certHash, Proof()));
        Assert.False(LoginProof.Verify([.. _key.PublicKey, 0], Id, _challenge, _certHash, Proof()));
    }

    [Fact]
    public void A_point_that_is_not_on_the_curve_is_refused()
    {
        var bad = (byte[])_key.PublicKey.Clone();
        bad[^1] ^= 1;
        Assert.False(LoginProof.Verify(bad, Id, _challenge, _certHash, Proof()));
    }

    [Fact]
    public void Only_P256_keys_are_accepted()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.False(LoginProof.Verify(other.ExportSubjectPublicKeyInfo(), Id, _challenge, _certHash, new byte[64]));
    }
}
