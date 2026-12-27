using System.Net;
using Xunit;

namespace DeskFerry.Server.Tests;

public class LocalNetworkTests
{
    [Fact]
    public void The_network_with_a_router_comes_first_and_useless_addresses_are_left_out()
    {
        LocalNetwork[] all =
        [
            new("vEthernet", IPAddress.Parse("172.20.0.1"), HasRouter: false),
            new("Unplugged", IPAddress.Parse("169.254.10.20"), HasRouter: false),
            new("Loopback", IPAddress.Loopback, HasRouter: false),
            new("Six", IPAddress.Parse("fe80::1"), HasRouter: true),
            new("Wi-Fi", IPAddress.Parse("192.168.1.7"), HasRouter: true),
            new("Tailscale", IPAddress.Parse("100.100.1.2"), HasRouter: false),
        ];
        Assert.Equal(["Wi-Fi", "vEthernet", "Tailscale"], LocalNetwork.Usable(all).Select(n => n.Name));
    }

    [Fact]
    public void This_computer_can_be_asked()
    {
        foreach (var network in LocalNetwork.Now())
            Assert.False(IPAddress.IsLoopback(network.Address));
    }
}
