using System.IO;
using DeskFerry.Core;
using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Server.Tests;

public class DeviceRegistryTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly byte[] _key = DeviceKey.Create().PublicKey, _other = DeviceKey.Create().PublicKey;
    private static readonly DeviceId A = new(111_111_111), B = new(222_222_222);
    private string File => _folder.File("devices.txt");
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void An_id_belongs_to_the_first_key_that_uses_it_also_after_a_restart()
    {
        using (var first = DeviceRegistry.Open(File))
        {
            Assert.Null(first.IsOwner(A, _key));
            first.Register(A, _key);
            Assert.True(first.IsOwner(A, _key));
            Assert.False(first.IsOwner(A, _other));
        }

        using var second = DeviceRegistry.Open(File);
        Assert.True(second.IsOwner(A, _key));
        Assert.False(second.IsOwner(A, _other));
        Assert.Null(second.IsOwner(B, _other));
        Assert.Throws<InvalidOperationException>(() => second.Register(A, _other));
        Assert.Equal(1, second.Count);
    }

    [Fact]
    public void A_key_can_move_to_another_id()
    {
        using var registry = DeviceRegistry.Open(File);
        registry.Register(A, _key);
        registry.Register(B, _key);
        Assert.True(registry.IsOwner(A, _key) == true && registry.IsOwner(B, _key) == true);
    }

    [Fact]
    public void Without_a_file_it_works_until_it_is_closed()
    {
        using var registry = DeviceRegistry.Open(null);
        registry.Register(A, _key);
        Assert.False(registry.IsOwner(A, _other));
    }

    [Fact]
    public void A_line_cut_off_by_a_crash_does_not_damage_other_devices()
    {
        using (var registry = DeviceRegistry.Open(File))
            registry.Register(A, _key);
        System.IO.File.AppendAllText(File, "123456789 MFkwEwYH");

        using (var registry = DeviceRegistry.Open(File))
        {
            Assert.Equal(1, registry.SkippedLines);
            registry.Register(B, _other);
        }

        using var reopened = DeviceRegistry.Open(File);
        Assert.True(reopened.IsOwner(A, _key));
        Assert.True(reopened.IsOwner(B, _other));
    }

    [Fact]
    public void Two_servers_cannot_use_the_same_file()
    {
        using var first = DeviceRegistry.Open(File);
        Assert.Throws<IOException>(() => DeviceRegistry.Open(File));
    }
}
