using System.Buffers.Binary;

namespace DeskFerry.Core.Direct;

/// <summary>
/// The sending half of the direct connection, without sockets and clocks: what to send next, what was
/// lost, and how much the network can carry. Messages form one stream of bytes, each with its length
/// (u32) in front. Lost bytes are sent again in new datagrams.
/// </summary>
internal sealed class DirectSender
{
    private const int Datagram = DirectCipher.MaxDatagram;
    private const int Capacity = 1024 * 1024; // a power of two
    private const double LessAfterLoss = 0.7;
    private const double SmallestWindow = 4 * Datagram;
    private static readonly TimeSpan FirstGuess = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ShortestTimeout = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan ShortStop = TimeSpan.FromMilliseconds(25); // of a busy PC, or in a Wi-Fi

    private readonly record struct Piece(ulong Offset, int Length);

    private sealed record Sent(ulong Number, TimeSpan At, Piece Piece);

    private readonly byte[] _ring = new byte[Capacity];
    private readonly Queue<ulong> _messageEnds = []; // of the messages that are not completely confirmed
    private readonly RangeSet _confirmed = new();
    private readonly LinkedList<Sent> _onTheWay = []; // in the order of their numbers
    private readonly Queue<Piece> _again = [];
    private ulong _written, _next, _done; // places in the stream: end, first byte that was never sent, everything below is confirmed
    private ulong _firstKept; // where the first message in _messageEnds starts. It can be confirmed partly.
    private ulong _credit = Capacity;
    private ulong _doneMessages;
    private int _bytesOnTheWay;
    private double _window = 32 * Datagram;
    private double _slowStartEnd = double.MaxValue;
    private (double Window, double SlowStartEnd, ulong ReducedAt)? _beforeJam;
    private int _jam, _lostInJam;
    private int _lostAfterPackets = 3; // more on networks that mix up the order
    private readonly Dictionary<ulong, int> _givenUp = []; // packets that seem to be lost, and in which jam
    private ulong _reducedAt; // losses of older packets belong to the same jam
    private TimeSpan _smooth = FirstGuess, _variance = FirstGuess / 2, _shortest = TimeSpan.MaxValue;
    private bool _isMeasured;
    private int _timeouts;
    private double _budget; // for sending evenly
    private TimeSpan _budgetAt;

    /// <summary>What still fits in.</summary>
    public int Room => Capacity - (int)(_written - _firstKept);

    public TimeSpan RoundTrip => _smooth;
    public double Window => _window;
    public bool IsIdle => _done == _written;

    public void Write(ReadOnlySpan<byte> message)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)message.Length);
        Put(length);
        Put(message);
        _messageEnds.Enqueue(_written);
    }

    /// <summary>The next bytes to send, or null if nothing may be sent now.</summary>
    public (ulong Offset, byte[] Data)? Take(ulong number, TimeSpan now)
    {
        if (_bytesOnTheWay + Datagram > _window || !HasBudget(now) || NextPiece() is not { } piece)
            return null;
        _onTheWay.AddLast(new Sent(number, now, piece));
        _bytesOnTheWay += Datagram;
        _budget -= Datagram;
        var data = new byte[piece.Length];
        Get(piece.Offset, data);
        return (piece.Offset, data);
    }

    public void Acked(Ack ack, TimeSpan now)
    {
        _credit = Math.Max(_credit, ack.Credit);
        ulong? newest = null;
        var bytes = 0;
        for (var node = _onTheWay.First; node is not null && node.Value.Number < ack.Ranges[0].End;)
        {
            var (next, sent) = (node.Next, node.Value);
            if (ack.Ranges.Any(r => r.Start <= sent.Number && sent.Number < r.End))
            {
                _onTheWay.Remove(node);
                bytes += Datagram;
                newest = sent.Number;
                _confirmed.Add(sent.Piece.Offset, sent.Piece.Offset + (ulong)sent.Piece.Length);
                if (sent.Number + 1 == ack.Ranges[0].End)
                    Measure(now - sent.At - ack.Delay); // the delay is that of the newest packet
            }

            node = next;
        }

        CheckGivenUp(ack);
        if (newest is null)
            return;
        var wasFull = _bytesOnTheWay + 2 * Datagram > _window;
        _bytesOnTheWay -= bytes;
        _timeouts = 0;
        FindLost(newest.Value, now);
        if (newest >= _reducedAt && wasFull)
            Grow(bytes); // not together with a loss
        Forget();
    }

    /// <summary>A packet was only late, not lost: wait longer from now on. If that is true for all of them, there was no jam.</summary>
    private void CheckGivenUp(Ack ack)
    {
        var late = _givenUp.Where(p => ack.Ranges.Any(r => r.Start <= p.Key && p.Key < r.End)).ToArray();
        if (late.Length == 0)
            return;
        foreach (var (number, _) in late)
            _givenUp.Remove(number);
        _lostAfterPackets = Math.Min(_lostAfterPackets * 2, 48);
        _lostInJam -= late.Count(p => p.Value == _jam);
        if (_lostInJam > 0 || _beforeJam is not { } before)
            return;
        _window = Math.Max(_window, before.Window);
        _slowStartEnd = Math.Min(before.SlowStartEnd, _window); // but no more doubling
        _reducedAt = before.ReducedAt; // a real loss among the same packets still counts
        _beforeJam = null;
    }

    /// <summary>When <see cref="CheckTime"/> must be called, or null.</summary>
    public TimeSpan? Deadline(TimeSpan now)
    {
        TimeSpan? first = _onTheWay.First is { } oldest ? oldest.Value.At + Timeout : null;
        if (_bytesOnTheWay + Datagram <= _window && HasWork && !HasBudget(now))
        {
            var evenly = now + TimeSpan.FromSeconds((Datagram - _budget) / BytesPerSecond);
            first = first < evenly ? first : evenly;
        }

        return first;
    }

    /// <summary>Nothing came back for too long: send the oldest again.</summary>
    public void CheckTime(TimeSpan now)
    {
        if (_onTheWay.First is not { } oldest || now < oldest.Value.At + Timeout)
            return;
        _timeouts++;
        // One packet can get lost at the end, where no later one shows it. Several silent times mean a jam.
        if (_timeouts >= 2)
            Reduce(oldest.Value.Number, SmallestWindow);
        for (var i = 0; i < 2 && _onTheWay.First is { } first; i++)
            Lose(first);
    }

    /// <summary>The messages that the other PC did not get, from this one on. Null if that cannot be true.</summary>
    /// <param name="count">How many complete messages the other PC has.</param>
    public List<byte[]>? From(ulong count)
    {
        if (count < _doneMessages || count > _doneMessages + (ulong)_messageEnds.Count)
            return null;
        var messages = new List<byte[]>();
        var ends = _messageEnds.ToArray();
        var start = _firstKept;
        for (var i = 0; i < ends.Length; i++)
        {
            var message = new byte[(int)(ends[i] - start) - 4];
            Get(start + 4, message);
            if (_doneMessages + (ulong)i >= count)
                messages.Add(message);
            start = ends[i];
        }

        return messages;
    }

    private TimeSpan Timeout => (Max(_smooth + 4 * _variance, ShortestTimeout) + ShortStop) * Math.Pow(2, Math.Min(_timeouts, 5));
    private double BytesPerSecond => 1.25 * _window / Math.Max(_smooth.TotalSeconds, 0.001);
    private bool HasWork => _again.Count > 0 || _next < Math.Min(_written, _credit);

    /// <summary>
    /// Sending a whole window at once would fill the queue of a small router. The budget allows about
    /// 20 ms at once, because timers are not more exact than that.
    /// </summary>
    private bool HasBudget(TimeSpan now)
    {
        var most = Math.Max(16 * Datagram, BytesPerSecond * 0.02);
        _budget = Math.Min(most, _budget + (now - _budgetAt).TotalSeconds * BytesPerSecond);
        _budgetAt = now;
        return _budget >= Datagram;
    }

    private Piece? NextPiece()
    {
        while (_again.TryDequeue(out var piece))
            if (piece.Offset + (ulong)piece.Length > _done && !_confirmed.Contains(piece.Offset, piece.Offset + (ulong)piece.Length))
                return piece;
        var length = (int)Math.Min(Math.Min(_written, _credit) - Math.Min(_next, _credit), DirectCipher.MaxData);
        if (length <= 0)
            return null;
        var fresh = new Piece(_next, length);
        _next += (ulong)length;
        return fresh;
    }

    private void Measure(TimeSpan took)
    {
        if (took <= TimeSpan.Zero)
            took = TimeSpan.FromMicroseconds(50);
        _shortest = took < _shortest ? took : _shortest;
        if (!_isMeasured)
            (_smooth, _variance, _isMeasured) = (took, took / 2, true);
        else
        {
            _variance = 0.75 * _variance + 0.25 * (_smooth - took).Duration();
            _smooth = 0.875 * _smooth + 0.125 * took;
        }

        // The delay grows before anything is lost: the connection is full.
        if (_window < _slowStartEnd && took > _shortest + Max(TimeSpan.FromMilliseconds(16), _shortest / 2))
            _slowStartEnd = _window;
    }

    private void Grow(int bytes)
    {
        _window = Math.Min(Capacity, _window < _slowStartEnd ? _window + bytes : _window + (double)Datagram * bytes / _window);
    }

    private void FindLost(ulong newest, TimeSpan now)
    {
        var late = now - Max(_smooth + 2 * _variance, _smooth * 1.125) - TimeSpan.FromMilliseconds(1);
        for (var node = _onTheWay.First; node is not null && node.Value.Number < newest;)
        {
            var next = node.Next;
            if (node.Value.Number + (ulong)_lostAfterPackets <= newest || node.Value.At <= late)
            {
                Reduce(node.Value.Number, _window * LessAfterLoss);
                Lose(node);
            }

            node = next;
        }
    }

    private void Reduce(ulong number, double window)
    {
        if (number < _reducedAt)
            return;
        _beforeJam = (_window, _slowStartEnd, _reducedAt);
        (_jam, _lostInJam) = (_jam + 1, 0);
        _reducedAt = _onTheWay.Last!.Value.Number + 1;
        _window = Math.Max(window, SmallestWindow);
        _slowStartEnd = _window;
    }

    private void Lose(LinkedListNode<Sent> node)
    {
        _again.Enqueue(node.Value.Piece);
        if (_givenUp.Count >= 1000)
            _givenUp.Clear();
        var isInJam = node.Value.Number < _reducedAt;
        _givenUp[node.Value.Number] = isInJam ? _jam : -1;
        if (isInJam)
            _lostInJam++;
        _onTheWay.Remove(node);
        _bytesOnTheWay -= Datagram;
    }

    /// <summary>Frees the memory of what is confirmed from the beginning.</summary>
    private void Forget()
    {
        if (_confirmed.Ranges.Count == 0 || _confirmed.Ranges[0].Start > _done)
            return;
        _done = _confirmed.Ranges[0].End;
        _confirmed.RemoveBelow(_done);
        while (_messageEnds.TryPeek(out var end) && end <= _done)
        {
            _messageEnds.Dequeue();
            _doneMessages++;
            _firstKept = end;
        }
    }

    private void Put(ReadOnlySpan<byte> bytes)
    {
        var at = (int)(_written % Capacity);
        var first = Math.Min(bytes.Length, Capacity - at);
        bytes[..first].CopyTo(_ring.AsSpan(at));
        bytes[first..].CopyTo(_ring);
        _written += (ulong)bytes.Length;
    }

    private void Get(ulong offset, Span<byte> bytes)
    {
        var at = (int)(offset % Capacity);
        var first = Math.Min(bytes.Length, Capacity - at);
        _ring.AsSpan(at, first).CopyTo(bytes);
        _ring.AsSpan(0, bytes.Length - first).CopyTo(bytes[first..]);
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
