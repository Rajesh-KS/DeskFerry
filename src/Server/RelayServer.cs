using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DeskFerry.Core.Direct;

namespace DeskFerry.Server;

/// <summary>Accepts connections and owns everything that they share.</summary>
public sealed class RelayServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Task, byte> _running = new();
    private readonly Dictionary<string, int> _perAddress = [];
    private readonly RateLimiter _newConnections;
    private readonly Task _accepting;
    private readonly Task _expiring;
    private readonly UdpDatagrams? _mirror;
    private readonly Task _mirroring = Task.CompletedTask;

    private RelayServer(ServerOptions options, Action<string> log)
    {
        Options = options;
        Log = log;
        if (options.DataFolder is not null)
            Directory.CreateDirectory(options.DataFolder);
        _certificate = ServerCertificate.LoadOrCreate(InFolder("server.pfx"));
        Fingerprint = ServerCertificate.FingerprintOf(_certificate);
        CertificateContext = SslStreamCertificateContext.Create(_certificate, additionalCertificates: null, offline: true);
        Registry = DeviceRegistry.Open(InFolder("devices.txt"));
        if (options.Owner is var (owner, ownerKey))
            Registry.Register(owner, ownerKey);
        Hub = new SessionHub(TimeProvider.System, options.Owner?.Id);

        _newConnections = PerMinute(options.ConnectionsPerMinute);
        NewDevices = new RateLimiter(options.NewDevicesPerHour / 3600, options.NewDevicesPerHour, TimeProvider.System);
        Queries = PerMinute(options.QueriesPerMinute);
        Connects = PerMinute(options.ConnectsPerMinute);
        Traffic = new RateLimiter(options.BytesPerSecond, options.BytesPerSecond, TimeProvider.System);

        _listener = TcpListener.Create(options.Port); // IPv4 and IPv6
        try
        {
            _listener.Start();
        }
        catch
        {
            Registry.Dispose();
            throw;
        }

        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        if (Registry.SkippedLines > 0)
            Log($"Warning: ignored {Registry.SkippedLines} damaged line(s) in devices.txt.");
        try
        {
            _mirror = new UdpDatagrams(Port);
            _mirroring = MirrorAsync(_mirror);
        }
        catch (SocketException e)
        {
            Log($"Warning: cannot use UDP port {Port} ({e.SocketErrorCode}). PCs in different networks may not find a direct way.");
        }

        _accepting = AcceptAsync();
        _expiring = ExpireAsync();
    }

    public int Port { get; }

    /// <summary>Goes after the # in the server code.</summary>
    public string Fingerprint { get; }

    internal ServerOptions Options { get; }
    internal Action<string> Log { get; }
    internal SslStreamCertificateContext CertificateContext { get; }
    internal DeviceRegistry Registry { get; }
    internal SessionHub Hub { get; }
    internal RateLimiter NewDevices { get; }
    internal RateLimiter Queries { get; }
    internal RateLimiter Connects { get; }
    internal RateLimiter Traffic { get; }

    /// <exception cref="IOException">The data folder is used by another server.</exception>
    /// <exception cref="SocketException">The port is in use or not allowed.</exception>
    public static RelayServer Start(ServerOptions options, Action<string>? log = null) => new(options, log ?? (_ => { }));

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        _mirror?.Dispose();
        await _mirroring;
        await _accepting;
        await _expiring;
        await Task.WhenAll(_running.Keys);
        Registry.Dispose();
        _certificate.Dispose();
    }

    private string? InFolder(string file) => Options.DataFolder is { } folder ? Path.Combine(folder, file) : null;

    private static RateLimiter PerMinute(double count) => new(count / 60, count, TimeProvider.System);

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await _listener.AcceptSocketAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException e)
            {
                // For example too many open files. Keep the server alive and try again.
                Log($"Could not accept a connection: {e.SocketErrorCode}");
                await Task.Delay(200);
                continue;
            }

            if (Admit(socket) is not { } address)
            {
                socket.Dispose();
                continue;
            }

            var task = ServeAsync(socket, address);
            _running.TryAdd(task, 0);
            _ = task.ContinueWith(done => _running.TryRemove(done, out _), TaskScheduler.Default);
        }
    }

    private string? Admit(Socket socket)
    {
        string address;
        try
        {
            address = RateLimiter.GroupOf(((IPEndPoint)socket.RemoteEndPoint!).Address);
        }
        catch (SocketException)
        {
            return null; // already gone
        }

        if (!_newConnections.TryTake(address))
            return null;
        lock (_perAddress)
        {
            var count = _perAddress.GetValueOrDefault(address);
            if (count >= Options.MaxConnectionsPerAddress || _running.Count >= Options.MaxConnections)
                return null;
            _perAddress[address] = count + 1;
        }

        return address;
    }

    private async Task ServeAsync(Socket socket, string address)
    {
        await Task.Yield();
        try
        {
            await new ClientConnection(this, socket, address).RunAsync(_stop.Token);
        }
        catch (Exception e)
        {
            // One connection must never stop the server.
            Log($"Unexpected error in a connection: {e.GetType().Name} at {e.StackTrace?.Split('\n')[0].Trim()}");
        }
        finally
        {
            lock (_perAddress)
            {
                if (--_perAddress[address] == 0)
                    _perAddress.Remove(address);
            }
        }
    }

    /// <summary>Tells apps their public address. One limit for all, because the sender of a datagram can be a lie.</summary>
    private async Task MirrorAsync(UdpDatagrams mirror)
    {
        var limit = new RateLimiter(perSecond: 1000, burst: 2000, TimeProvider.System);
        while (await mirror.ReceiveAsync() is var (question, from))
            if (AddressMirror.Answer(question, from) is { } reply && limit.TryTake(""))
                await mirror.SendAsync(reply, from);
    }

    private async Task ExpireAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
                Hub.ExpirePending();
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }
}
