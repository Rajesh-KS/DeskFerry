using Xunit;

namespace DeskFerry.Server.Tests;

public class CommandLineTests
{
    [Fact]
    public void Without_arguments_the_defaults_are_used()
    {
        Assert.Null(CommandLine.Read([], out var options));
        Assert.Equal(7443, options.Port);
        Assert.Equal("data", options.DataFolder);
    }

    [Fact]
    public void Port_and_data_folder_can_be_chosen()
    {
        Assert.Null(CommandLine.Read(["--port", "443", "--data", "/var/lib/deskferry"], out var options));
        Assert.Equal(443, options.Port);
        Assert.Equal("/var/lib/deskferry", options.DataFolder);
    }

    [Theory]
    [InlineData("--port")]
    [InlineData("--port 0")]
    [InlineData("--port 65536")]
    [InlineData("--port abc")]
    [InlineData("--data")]
    [InlineData("--prot 443")]
    [InlineData("443")]
    public void A_typing_mistake_is_reported_and_not_ignored(string line)
    {
        Assert.NotNull(CommandLine.Read(line.Split(' '), out _));
    }
}
