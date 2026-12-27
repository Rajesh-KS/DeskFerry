using Xunit;

namespace DeskFerry.Server.Tests;

public class ServerCertificateTests : IDisposable
{
    private readonly TempFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void The_server_keeps_its_certificate_after_a_restart()
    {
        var path = _folder.File("server.pfx");
        using var first = ServerCertificate.LoadOrCreate(path);
        using var second = ServerCertificate.LoadOrCreate(path);
        Assert.True(second.HasPrivateKey);
        Assert.Equal(first.RawData, second.RawData);
        Assert.True(second.NotAfter > DateTime.Now.AddYears(5));
    }

    [Fact]
    public void Other_users_of_the_machine_cannot_read_the_key()
    {
        if (OperatingSystem.IsWindows())
            return; // Windows uses the permissions of the folder.
        var path = _folder.File("server.pfx");
        ServerCertificate.LoadOrCreate(path).Dispose();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }
}
