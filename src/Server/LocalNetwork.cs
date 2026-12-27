using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DeskFerry.Server;

/// <summary>A network that this computer is in, and its address there. For the server code that others need.</summary>
/// <param name="Name">As the system calls it, for example "Wi-Fi".</param>
/// <param name="HasRouter">It leads to other networks, so it is probably the one that people mean.</param>
public sealed record LocalNetwork(string Name, IPAddress Address, bool HasRouter)
{
    public static IReadOnlyList<LocalNetwork> Now() => [.. Usable(NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up)
        .SelectMany(n =>
        {
            var properties = n.GetIPProperties();
            var hasRouter = properties.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any));
            return properties.UnicastAddresses.Select(a => new LocalNetwork(n.Name, a.Address, hasRouter));
        }))];

    internal static IEnumerable<LocalNetwork> Usable(IEnumerable<LocalNetwork> all) => all
        .Where(n => n.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(n.Address))
        .Where(n => n.Address.GetAddressBytes() is not [169, 254, ..]) // made up, because nobody gave out a real one
        .OrderByDescending(n => n.HasRouter);
}
