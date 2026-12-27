using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using DeskFerry.Core;
using DeskFerry.Server;

if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(CommandLine.Help);
    return 0;
}

if (CommandLine.Read(args, out var options) is { } mistake)
{
    Console.Error.WriteLine($"{mistake}\n\n{CommandLine.Help}");
    return 2;
}

// Selecting text in a Windows console freezes everything that writes to it. The log has its own
// task and drops old lines, so that the server keeps working meanwhile.
var log = Channel.CreateBounded<string>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
_ = Task.Run(async () =>
{
    await foreach (var line in log.Reader.ReadAllAsync())
        Console.WriteLine(line);
});

RelayServer server;
try
{
    server = RelayServer.Start(options, line => log.Writer.TryWrite($"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z {line}"));
}
catch (SocketException e)
{
    Console.Error.WriteLine($"Cannot use port {options.Port}: {e.Message}");
    return 1;
}
catch (CryptographicException e)
{
    Console.Error.WriteLine($"The certificate (server.pfx) in the data folder is damaged. Restore it from a backup.\n{e.Message}");
    return 1;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Cannot use the data folder. Is another server running?\n{e.Message}");
    return 1;
}

await using (server)
{
    Console.WriteLine($"{ProductInfo.Title} server, protocol {ProductInfo.ProtocolVersion}");
    Console.WriteLine($"Data folder: {Path.GetFullPath(options.DataFolder)}");
    Console.WriteLine("\nServer code for the app, over the internet (put the public address of this computer in it):");
    Console.WriteLine($"  PUBLIC-ADDRESS:{server.Port}#{server.Fingerprint}");
    Console.WriteLine("Server code for PCs on the same network:");
    foreach (var address in LocalAddresses())
        Console.WriteLine($"  {address}:{server.Port}#{server.Fingerprint}");
    Console.WriteLine("\nRunning. Press Ctrl+C to stop.");

    var stop = new TaskCompletionSource();
    using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
    await stop.Task;
    Console.WriteLine("Stopping.");

    void Stop(PosixSignalContext context)
    {
        context.Cancel = true;
        stop.TrySetResult();
    }
}

return 0;

static IEnumerable<string> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
    .Select(a => a.Address.ToString());
