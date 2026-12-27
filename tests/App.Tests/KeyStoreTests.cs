using System.IO;
using System.Security.Cryptography;
using DeskFerry.Server.Tests;
using Xunit;

namespace DeskFerry.App.Tests;

public class KeyStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void The_pc_keeps_its_key()
    {
        var first = KeyStore.LoadOrCreate(_folder.Path);
        Assert.Equal(first.PublicKey, KeyStore.LoadOrCreate(_folder.Path).PublicKey);
    }

    [Fact]
    public void The_file_does_not_contain_the_readable_key()
    {
        var secret = KeyStore.LoadOrCreate(_folder.Path).Export();
        var saved = File.ReadAllBytes(KeyStore.FileIn(_folder.Path));
        Assert.True(saved.AsSpan().IndexOf(secret.AsSpan(secret.Length - 32)) < 0);
        Assert.True(saved.AsSpan().IndexOf(secret.AsSpan(0, 32)) < 0);
    }

    [Fact]
    public void A_damaged_key_file_is_reported_and_never_replaced()
    {
        var file = KeyStore.FileIn(_folder.Path);
        File.WriteAllText(file, "damaged");
        Assert.ThrowsAny<CryptographicException>(() => KeyStore.LoadOrCreate(_folder.Path));
        Assert.Equal("damaged", File.ReadAllText(file));
    }
}
