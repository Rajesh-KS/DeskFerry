using DeskFerry.Core.Security;
using Xunit;

namespace DeskFerry.Server.Tests;

public class DeviceRegistryTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private string File => _folder.File("devices.txt");
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void A_device_keeps_its_id_after_a_server_restart()
    {
        var key = DeviceKey.Create().PublicKey;
        uint id;
        using (var first = DeviceRegistry.Open(File))
        {
            Assert.Null(first.Find(key));
            var registered = first.Register(key);
            Assert.True(registered.IsValid);
            id = registered.Value;
        }

        using var second = DeviceRegistry.Open(File);
        Assert.Equal(id, second.Find(key)?.Value);
        Assert.Equal(id, second.Register(key).Value);
        Assert.Equal(1, second.Count);
    }

    [Fact]
    public void Different_devices_get_different_ids()
    {
        using var registry = DeviceRegistry.Open(File);
        var ids = Enumerable.Range(0, 50).Select(_ => registry.Register(DeviceKey.Create().PublicKey)).ToHashSet();
        Assert.Equal(50, ids.Count);
    }

    [Fact]
    public void A_line_cut_off_by_a_crash_does_not_damage_other_devices()
    {
        var kept = DeviceKey.Create().PublicKey;
        var added = DeviceKey.Create().PublicKey;
        uint keptId, addedId;
        using (var registry = DeviceRegistry.Open(File))
            keptId = registry.Register(kept).Value;
        System.IO.File.AppendAllText(File, "123456789 MFkwEwYH");

        using (var registry = DeviceRegistry.Open(File))
        {
            Assert.Equal(1, registry.SkippedLines);
            addedId = registry.Register(added).Value;
        }

        using var reopened = DeviceRegistry.Open(File);
        Assert.Equal(keptId, reopened.Find(kept)?.Value);
        Assert.Equal(addedId, reopened.Find(added)?.Value);
    }

    [Fact]
    public void Two_servers_cannot_use_the_same_file()
    {
        using var first = DeviceRegistry.Open(File);
        Assert.Throws<IOException>(() => DeviceRegistry.Open(File));
    }
}
