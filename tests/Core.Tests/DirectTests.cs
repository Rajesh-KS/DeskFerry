using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;
using DeskFerry.Core.Direct;
using Xunit;

namespace DeskFerry.Core.Tests;

/// <summary>A network that loses, delays, repeats and mixes up datagrams.</summary>
internal sealed class BadNetwork
{
    public double Loss { get; set; }
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(5);
    public TimeSpan Jitter { get; set; }
    public double Repeats { get; set; }
    public double BytesPerSecond { get; set; } = double.MaxValue;
    public int QueueBytes { get; set; } = 100_000;
    public bool IsCut { get; set; }

    /// <summary>Now and then nothing arrives for this time, as on a busy PC or in a bad Wi-Fi.</summary>
    public TimeSpan Stalls { get; set; }

    /// <summary>Who can reach whom. Everybody, if it is not set.</summary>
    public Func<IPEndPoint, IPEndPoint, bool> Reaches { get; set; } = (_, _) => true;
    public int Dropped;
    public long Carried;

    private readonly Dictionary<IPEndPoint, Socket> _sockets = [];
    private readonly Random _random = new(5);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<IPEndPoint, double> _busyUntil = [];
    private readonly PriorityQueue<(byte[] Datagram, IPEndPoint From, IPEndPoint To), double> _flying = new();
    private Task? _delivering;

    public static IPEndPoint At(int number) => new(IPAddress.Parse($"10.0.0.{number}"), 5000);

    public IDatagrams Open(params IPEndPoint[] addresses)
    {
        var socket = new Socket(this, addresses);
        lock (_sockets)
            foreach (var address in addresses)
                _sockets[address] = socket;
        return socket;
    }

    /// <summary>The same PC gets a new address, as after a restart of the router.</summary>
    public void Move(IPEndPoint from, IPEndPoint to)
    {
        lock (_sockets)
        {
            var socket = _sockets[from];
            _sockets.Remove(from);
            _sockets[to] = socket;
            socket.Addresses = [to];
        }
    }

    private void Send(byte[] datagram, IPEndPoint from, IPEndPoint to)
    {
        double delay;
        var copies = 1;
        lock (_sockets)
        {
            if (IsCut || !_sockets.ContainsKey(to) || !Reaches(from, to) || _random.NextDouble() < Loss)
            {
                Dropped++;
                return;
            }

            var now = _clock.Elapsed.TotalSeconds;
            var start = Math.Max(now, _busyUntil.GetValueOrDefault(from));
            if ((start - now) * BytesPerSecond > QueueBytes)
            {
                Dropped++;
                return;
            }

            _busyUntil[from] = start + datagram.Length / BytesPerSecond;
            delay = _busyUntil[from] - now + Delay.TotalSeconds + Jitter.TotalSeconds * _random.NextDouble();
            if (_random.NextDouble() < Repeats)
                copies = 2;
            Carried += datagram.Length;
        }

        lock (_sockets)
        {
            for (var i = 0; i < copies; i++)
                _flying.Enqueue((datagram, from, to), _clock.Elapsed.TotalSeconds + delay);
            _delivering ??= Task.Run(DeliverAsync);
        }
    }

    /// <summary>In the order of the arrival times. Only jitter mixes them up.</summary>
    private async Task DeliverAsync()
    {
        while (true)
        {
            lock (_sockets)
                while (_flying.TryPeek(out var next, out var due) && due <= _clock.Elapsed.TotalSeconds)
                {
                    _flying.Dequeue();
                    if (_sockets.TryGetValue(next.To, out var target))
                        target.Incoming.Writer.TryWrite((next.Datagram, next.From));
                }

            await Task.Delay(Stalls > TimeSpan.Zero && _random.Next(100) == 0 ? Stalls : TimeSpan.FromMilliseconds(1));
        }
    }

    private sealed class Socket(BadNetwork network, IPEndPoint[] addresses) : IDatagrams
    {
        public IPEndPoint[] Addresses { get; set; } = addresses;
        public Channel<(byte[], IPEndPoint)> Incoming { get; } = Channel.CreateUnbounded<(byte[], IPEndPoint)>();

        public ValueTask SendAsync(byte[] datagram, IPEndPoint to)
        {
            foreach (var from in Addresses)
                if (network.Reaches(from, to))
                {
                    network.Send(datagram, from, to);
                    break;
                }
            return ValueTask.CompletedTask;
        }

        public async ValueTask<(byte[] Datagram, IPEndPoint From)?> ReceiveAsync() =>
            await Incoming.Reader.WaitToReadAsync() && Incoming.Reader.TryRead(out var next) ? next : null;

        public void Dispose() => Incoming.Writer.TryComplete();
    }
}

public class RangeSetTests
{
    [Fact]
    public void Ranges_join_in_any_order()
    {
        var random = new Random(3);
        for (var round = 0; round < 200; round++)
        {
            var (set, all) = (new RangeSet(), new HashSet<ulong>());
            for (var i = 0; i < 30; i++)
            {
                var start = (ulong)random.Next(100);
                var end = start + (ulong)random.Next(0, 10);
                set.Add(start, end);
                for (var n = start; n < end; n++)
                    all.Add(n);
            }

            if (random.Next(2) == 0)
            {
                set.RemoveBelow(50);
                all.RemoveWhere(n => n < 50);
            }

            for (ulong n = 0; n < 120; n++)
                Assert.Equal(all.Contains(n), set.Contains(n, n + 1));
            for (var i = 1; i < set.Ranges.Count; i++)
                Assert.True(set.Ranges[i - 1].End < set.Ranges[i].Start);
        }
    }
}

public class DirectLinkTests
{
    private static readonly byte[] KeyA = RandomNumberGenerator.GetBytes(32), KeyB = RandomNumberGenerator.GetBytes(32);
    private static readonly IPEndPoint A = BadNetwork.At(1), B = BadNetwork.At(2);
    private static readonly DirectTimes Quick = new() { Search = TimeSpan.FromSeconds(2), Silence = TimeSpan.FromSeconds(3) };

    private static (DirectLink A, DirectLink B) Connect(BadNetwork network, IPEndPoint[]? a = null, IPEndPoint[]? b = null) =>
        (new DirectLink(network.Open(a ?? [A]), KeyA, KeyB, b ?? [B], 70_000, Quick), new DirectLink(network.Open(b ?? [B]), KeyB, KeyA, a ?? [A], 70_000, Quick));

    private static async Task<bool> Both(DirectLink a, DirectLink b) => await a.Ready.WaitAsync(TimeSpan.FromSeconds(10)) & await b.Ready.WaitAsync(TimeSpan.FromSeconds(10));

    /// <summary>Sends messages with sizes from 0 to 65,000 bytes and checks each on the other side.</summary>
    private static async Task Exchange(DirectLink from, DirectLink to, int count, int seed)
    {
        var sending = Task.Run(async () =>
        {
            var random = new Random(seed);
            for (var i = 0; i < count; i++)
                Assert.True(await from.SendAsync(Message(random)));
        });
        var expected = new Random(seed);
        for (var i = 0; i < count; i++)
        {
            var got = await to.ReceiveAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(got is not null && got.AsSpan().SequenceEqual(Message(expected)), $"message {i} is wrong");
        }

        await sending;

        static byte[] Message(Random random)
        {
            var bytes = new byte[random.Next(3) == 0 ? random.Next(65_000) : random.Next(200)];
            random.NextBytes(bytes);
            return bytes;
        }
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0.05, 0, 0)]
    [InlineData(0.2, 20, 0.1)]
    public async Task Everything_arrives_in_order_on_a_bad_network(double loss, int jitter, double repeats)
    {
        var network = new BadNetwork { Loss = loss, Jitter = TimeSpan.FromMilliseconds(jitter), Repeats = repeats };
        var (a, b) = Connect(network);
        Assert.True(await Both(a, b));
        await Task.WhenAll(Exchange(a, b, 150, 1), Exchange(b, a, 150, 2));
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task It_uses_most_of_a_connection_without_flooding_it()
    {
        // 20 Mbit/s and 40 ms there and back, with a small router
        var network = new BadNetwork { BytesPerSecond = 2_500_000, Delay = TimeSpan.FromMilliseconds(20), QueueBytes = 60_000 };
        var (a, b) = Connect(network);
        Assert.True(await Both(a, b));
        var watch = Stopwatch.StartNew();
        var sending = Task.Run(async () =>
        {
            for (var i = 0; i < 160; i++)
                await a.SendAsync(new byte[50_000]); // 8 MB
        });
        for (var i = 0; i < 160; i++)
            await b.ReceiveAsync();
        await sending;
        var speed = 8_000_000 / watch.Elapsed.TotalSeconds;
        Assert.True(speed > 1_300_000, $"{speed / 1e6:0.0} MB/s of 2.5");
        Assert.True(network.Dropped < 900, $"{network.Dropped} of {network.Carried / 1200} datagrams lost");
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task The_way_that_works_is_found_among_several_addresses()
    {
        // Only one address of each PC can reach the other.
        var (a2, b2) = (BadNetwork.At(11), BadNetwork.At(12));
        var network = new BadNetwork { Reaches = (from, to) => from.Equals(a2) && to.Equals(b2) || from.Equals(b2) && to.Equals(a2) };
        var (a, b) = Connect(network, [A, a2], [B, b2]);
        Assert.True(await Both(a, b));
        await Exchange(a, b, 10, 1);
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task An_unknown_address_is_learned_from_what_it_sends()
    {
        // B is behind a router that changes its address, so A was told a wrong one.
        var network = new BadNetwork();
        var a = new DirectLink(network.Open(A), KeyA, KeyB, [BadNetwork.At(99)], 70_000, Quick);
        var b = new DirectLink(network.Open(B), KeyB, KeyA, [A], 70_000, Quick);
        Assert.True(await Both(a, b));
        await Exchange(a, b, 10, 1);
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task Without_a_way_it_gives_up()
    {
        var (a, b) = Connect(new BadNetwork { Reaches = (from, _) => from.Equals(A) }); // only one direction
        Assert.False(await a.Ready.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.False(await b.Ready.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.False(await a.SendAsync([1]));
        Assert.Null(await b.ReceiveAsync());
    }

    [Fact]
    public async Task Somebody_without_the_key_changes_nothing()
    {
        var network = new BadNetwork();
        var (a, b) = Connect(network);
        Assert.True(await Both(a, b));
        var stranger = network.Open(BadNetwork.At(3));
        var random = new Random(1);
        for (var i = 0; i < 300; i++)
        {
            var junk = new byte[random.Next(0, 1300)];
            random.NextBytes(junk);
            await stranger.SendAsync(junk, B);
        }

        await Exchange(a, b, 30, 1);
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task It_goes_on_when_the_address_changes()
    {
        var network = new BadNetwork();
        var (a, b) = Connect(network);
        Assert.True(await Both(a, b));
        await Exchange(a, b, 10, 1);
        network.Move(A, BadNetwork.At(7));
        await Exchange(a, b, 10, 2);
        await Exchange(b, a, 10, 3);
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task A_quiet_link_stays_and_a_cut_one_ends()
    {
        var network = new BadNetwork();
        var (a, b) = Connect(network);
        Assert.True(await Both(a, b));
        await Task.Delay(5000); // longer than the limit for silence
        await Exchange(a, b, 5, 1);
        var failed = new TaskCompletionSource();
        b.Failed += failed.SetResult;
        network.IsCut = true;
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(6));
        await a.DisposeAsync();
    }

    [Fact]
    public async Task After_a_cut_both_know_exactly_what_is_missing()
    {
        for (var round = 0; round < 5; round++)
        {
            var network = new BadNetwork { Loss = 0.1, Jitter = TimeSpan.FromMilliseconds(5) };
            var (a, b) = Connect(network);
            Assert.True(await Both(a, b));
            var sent = new List<byte[]>();
            var random = new Random(round);
            for (var i = 0; i < 40; i++)
            {
                var message = new byte[random.Next(20_000)];
                random.NextBytes(message);
                sent.Add(message);
                await a.SendAsync(message);
            }

            await Task.Delay(random.Next(60));
            network.IsCut = true;
            a.Stop();
            b.Stop();
            var got = new List<byte[]>();
            while (await b.ReceiveAsync() is { } message)
                got.Add(message);
            Assert.Equal(b.Received, (ulong)got.Count);
            got.AddRange(a.NotReceived(b.Received)!);
            Assert.Equal(sent.Count, got.Count);
            for (var i = 0; i < sent.Count; i++)
                Assert.True(sent[i].AsSpan().SequenceEqual(got[i]), $"round {round}, message {i}");
            Assert.Null(a.NotReceived(41)); // more than was ever sent
        }
    }

    [Fact]
    public async Task A_reader_that_is_too_slow_stops_the_sender()
    {
        var (a, b) = Connect(new BadNetwork());
        Assert.True(await Both(a, b));
        var sent = 0;
        var sending = Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++) // 10 MB
            {
                await a.SendAsync(new byte[50_000]);
                sent++;
            }
        });
        await Task.Delay(1500);
        Assert.InRange(sent, 20, 65); // about 1 MB here and 2 MB there
        for (var i = 0; i < 200; i++)
            Assert.NotNull(await b.ReceiveAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        await sending;
        await a.DisposeAsync();
        await b.DisposeAsync();
    }
}
