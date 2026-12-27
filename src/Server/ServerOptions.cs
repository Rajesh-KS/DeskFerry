namespace DeskFerry.Server;

public sealed record ServerOptions
{
    /// <summary>Holds the certificate and the list of device IDs. Back this folder up.</summary>
    public string DataFolder { get; init; } = "data";
    public int Port { get; init; } = Core.ServerAddress.DefaultPort;

    public int MaxConnections { get; init; } = 1000;

    // Limits for one internet address. Everyone behind the same router shares them.
    public int MaxConnectionsPerAddress { get; init; } = 20;
    public double ConnectionsPerMinute { get; init; } = 60;
    public double NewDevicesPerHour { get; init; } = 10;
    public double QueriesPerMinute { get; init; } = 120;
    public double ConnectsPerMinute { get; init; } = 20;
    public double BytesPerSecond { get; init; } = 4 * 1024 * 1024;

    public TimeSpan LoginTime { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>A device that says nothing for this long is offline. Apps ping every 10 seconds.</summary>
    public TimeSpan IdleTime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>A device that cannot take one frame in this time is offline.</summary>
    public TimeSpan WriteTime { get; init; } = TimeSpan.FromSeconds(30);
}
