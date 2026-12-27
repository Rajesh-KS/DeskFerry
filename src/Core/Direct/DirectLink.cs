using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace DeskFerry.Core.Direct;

/// <summary>Sends and receives datagrams. Real ones come from <see cref="UdpDatagrams"/>.</summary>
public interface IDatagrams : IDisposable
{
    /// <summary>Datagrams can get lost, so this never fails.</summary>
    ValueTask SendAsync(byte[] datagram, IPEndPoint to);

    /// <summary>Null when it is closed.</summary>
    ValueTask<(byte[] Datagram, IPEndPoint From)?> ReceiveAsync();
}

/// <summary>
/// A connection between two PCs without a server between them. Messages arrive complete and in order.
/// First both sides try all addresses of each other at the same moment, which also opens the way
/// through routers and firewalls.
/// </summary>
public sealed class DirectLink : IAsyncDisposable
{
    private static readonly TimeSpan ProbeEvery = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan StayAwake = TimeSpan.FromSeconds(2); // routers forget unused ways
    private static readonly TimeSpan ChooseTime = TimeSpan.FromMilliseconds(300);

    private readonly IDatagrams _socket;
    private readonly DirectCipher _cipher;
    private readonly DirectSender _sender = new();
    private readonly DirectReceiver _receiver;
    private readonly DirectTimes _times;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _wake = new(0, 1), _room = new(0, 1), _arrived = new(0, 1);
    private readonly Dictionary<IPEndPoint, (ulong Token, TimeSpan SentAt)> _probes = [];
    private readonly List<(IPEndPoint To, ulong Token)> _replies = [];
    private readonly HashSet<IPEndPoint> _addresses;
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly Task _sending, _receiving;
    private (IPEndPoint To, TimeSpan RoundTrip)? _way;
    private TimeSpan _firstAnswerAt = TimeSpan.MaxValue, _heardAt, _sentAt, _probedAt = -ProbeEvery;
    private ulong _newest;
    private bool _isOver;

    /// <param name="addresses">Where the other PC could be reached. More are found when it sends something.</param>
    public DirectLink(IDatagrams socket, byte[] sendKey, byte[] receiveKey, IEnumerable<IPEndPoint> addresses, int maxMessage, DirectTimes? times = null)
    {
        _socket = socket;
        _cipher = new DirectCipher(sendKey, receiveKey);
        _receiver = new DirectReceiver(maxMessage);
        _addresses = [.. addresses];
        _times = times ?? new DirectTimes();
        _sending = Task.Run(() => RunAsync(SendLoopAsync));
        _receiving = Task.Run(() => RunAsync(ReceiveLoopAsync));
    }

    /// <summary>True when a way in both directions was found, false if there is none.</summary>
    public Task<bool> Ready => _ready.Task;

    /// <summary>Comes once. After that nothing more is sent or received; what arrived before can still be read.</summary>
    public event Action? Failed;

    public bool IsOver { get { lock (_lock) return _isOver; } }

    /// <summary>How many complete messages arrived. Does not change any more after <see cref="Stop"/>.</summary>
    public ulong Received { get { lock (_lock) return _receiver.Count; } }

    public TimeSpan RoundTrip { get { lock (_lock) return _sender.RoundTrip; } }

    private TimeSpan Now => Stopwatch.GetElapsedTime(_start);

    /// <summary>False if the link is over. Then this message was not taken.</summary>
    public async ValueTask<bool> SendAsync(byte[] message)
    {
        while (true)
        {
            lock (_lock)
            {
                if (_isOver)
                    return false;
                if (_sender.Room >= message.Length + 4)
                {
                    _sender.Write(message);
                    break;
                }
            }

            await _room.WaitAsync(TimeSpan.FromSeconds(1));
        }

        Signal(_wake);
        return true;
    }

    /// <summary>The next message, or null when the link is over and everything was read. For one reader.</summary>
    public async ValueTask<byte[]?> ReceiveAsync()
    {
        while (true)
        {
            lock (_lock)
            {
                if (_receiver.TryTake(out var message))
                {
                    if (_receiver.OwesAck)
                        Signal(_wake);
                    return message;
                }

                if (_isOver)
                    return null;
            }

            await _arrived.WaitAsync(TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>Ends the link. Nothing that arrives later counts.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_isOver)
                return;
            _isOver = true;
        }

        _socket.Dispose();
        _ready.TrySetResult(false);
        Signal(_wake);
        Signal(_room);
        Signal(_arrived);
        Failed?.Invoke();
    }

    /// <summary>After <see cref="Stop"/>: what the other PC does not have. Null if its number cannot be true.</summary>
    public List<byte[]>? NotReceived(ulong count)
    {
        lock (_lock)
            return _sender.From(count);
    }

    public async ValueTask DisposeAsync()
    {
        Failed = null;
        Stop();
        await _sending;
        await _receiving;
        _cipher.Dispose();
    }

    /// <summary>When one half ends, for whatever reason, the link is over.</summary>
    private async Task RunAsync(Func<Task> half)
    {
        try
        {
            await half();
        }
        finally
        {
            Stop();
        }
    }

    private async Task ReceiveLoopAsync()
    {
        while (await _socket.ReceiveAsync() is var (datagram, from))
        {
            if (_cipher.Open(datagram) is not var (number, content))
                continue; // anyone can send something here
            bool isFine;
            lock (_lock)
            {
                if (_isOver)
                    break;
                isFine = Take(number, content, from);
            }

            if (!isFine)
                break;
            Signal(_wake);
        }
    }

    private bool Take(ulong number, DirectContent content, IPEndPoint from)
    {
        var now = Now;
        if (!_receiver.IsNew(number, now))
            return true;
        _heardAt = now;
        _addresses.Add(from);

        // Its address can change, for example when the router restarts. Only the newest packet counts,
        // or somebody could repeat an old one from elsewhere.
        if (number >= _newest && _way is { } way && !way.To.Equals(from) && _ready.Task.IsCompleted && content.Data is not null)
            _way = (from, way.RoundTrip);
        _newest = Math.Max(_newest, number);

        if (content.Probe is { } question)
            _replies.Add((from, question));
        if (content.ProbeReply is { } answer && _probes.TryGetValue(from, out var probe) && probe.Token == answer)
            Found(from, now - probe.SentAt, now);
        if (content.Ack is { } ack)
        {
            var room = _sender.Room;
            _sender.Acked(ack, now);
            if (_sender.Room > room)
                Signal(_room);
        }

        if (content.Data is { } data)
        {
            var count = _receiver.Count;
            if (!_receiver.Add(content.Offset, data))
                return false;
            if (_receiver.Count > count)
                Signal(_arrived);
        }

        return true;
    }

    private void Found(IPEndPoint address, TimeSpan roundTrip, TimeSpan now)
    {
        _probes.Remove(address);
        if (_ready.Task.IsCompleted)
            return;
        if (_way is null || roundTrip < _way.Value.RoundTrip)
            _way = (address, roundTrip);
        if (_firstAnswerAt == TimeSpan.MaxValue)
            _firstAnswerAt = now;
    }

    private async Task SendLoopAsync()
    {
        while (true)
        {
            var datagrams = new List<(byte[] Bytes, IPEndPoint To)>();
            TimeSpan wait;
            lock (_lock)
            {
                if (_isOver)
                    return;
                var now = Now;
                if (now - _heardAt > (_way is null ? _times.Search : _times.Silence))
                    return;
                Collect(datagrams, now);
                if (datagrams.Count > 0)
                    _sentAt = now;
                wait = NextTime(now) - now;
            }

            foreach (var (bytes, to) in datagrams)
                await _socket.SendAsync(bytes, to);
            if (wait > TimeSpan.Zero)
                await _wake.WaitAsync(wait);
        }
    }

    private void Collect(List<(byte[], IPEndPoint)> datagrams, TimeSpan now)
    {
        foreach (var (to, token) in _replies)
            datagrams.Add((_cipher.Seal(new DirectContent(ProbeReply: token)), to));
        _replies.Clear();

        // The best of the first answers wins: a way inside the house is faster than one around it.
        if (!_ready.Task.IsCompleted && _firstAnswerAt != TimeSpan.MaxValue && now - _firstAnswerAt >= ChooseTime)
            _ready.TrySetResult(true);
        if (!_ready.Task.IsCompleted && now - _probedAt >= ProbeEvery)
        {
            _probedAt = now;
            foreach (var address in _addresses.Take(32))
                Ask(address);
        }

        if (_way is not { } way)
            return;
        if (_ready.Task.IsCompleted && now - _sentAt >= StayAwake)
            Ask(way.To);

        _sender.CheckTime(now);
        while (_sender.Take(_cipher.NextNumber, now) is var (offset, data))
            datagrams.Add((_cipher.Seal(new DirectContent(Offset: offset, Data: data)), way.To));
        if (_receiver.OwesAck)
            datagrams.Add((_cipher.Seal(new DirectContent(Ack: _receiver.MakeAck(now))), way.To));

        void Ask(IPEndPoint to)
        {
            var token = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
            _probes[to] = (token, now);
            datagrams.Add((_cipher.Seal(new DirectContent(Probe: token)), to));
        }
    }

    private TimeSpan NextTime(TimeSpan now)
    {
        var next = _ready.Task.IsCompleted ? _sentAt + StayAwake : _probedAt + ProbeEvery;
        if (_way is not null && _sender.Deadline(now) is { } deadline && deadline < next)
            next = deadline;
        if (_firstAnswerAt != TimeSpan.MaxValue && !_ready.Task.IsCompleted && _firstAnswerAt + ChooseTime < next)
            next = _firstAnswerAt + ChooseTime;
        return next > now ? next : now + TimeSpan.FromMilliseconds(1);
    }

    private static void Signal(SemaphoreSlim semaphore)
    {
        try
        {
            semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // already signalled
        }
    }
}

public sealed record DirectTimes
{
    /// <summary>How long to look for a way.</summary>
    public TimeSpan Search { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Without any packet for this time the link is dead. The other side sends something every 2 seconds.</summary>
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(8);
}
