using System.Buffers.Binary;

namespace DeskFerry.Core.Direct;

/// <summary>The receiving half: puts the stream together again and tells the sender what has arrived.</summary>
internal sealed class DirectReceiver(int maxMessage)
{
    private const int Capacity = 2 * 1024 * 1024; // a power of two

    private readonly byte[] _ring = new byte[Capacity];
    private readonly RangeSet _arrived = new();
    private readonly RangeSet _numbers = new();
    private readonly Queue<byte[]> _messages = [];
    private ulong _read, _taken; // places in the stream: everything before is cut into messages, and taken out of the queue
    private ulong _oldest; // packets below this number are too old
    private TimeSpan _newestAt;

    /// <summary>Complete messages so far, in order and without gaps.</summary>
    public ulong Count { get; private set; }

    /// <summary>A confirmation should go out.</summary>
    public bool OwesAck { get; private set; }

    /// <summary>False if this packet was here before, for example because someone repeats it.</summary>
    public bool IsNew(ulong number, TimeSpan now)
    {
        if (number < _oldest || _numbers.Contains(number, number + 1))
            return false;
        if (_numbers.Ranges.Count == 0 || number >= _numbers.Ranges[^1].End)
            _newestAt = now;
        _numbers.Add(number, number + 1);
        if (_numbers.Ranges.Count > Ack.MaxRanges)
            _numbers.RemoveBelow(_oldest = _numbers.Ranges[^Ack.MaxRanges].Start);
        return true;
    }

    /// <summary>False if the other PC breaks the rules. Then the connection is useless.</summary>
    public bool Add(ulong offset, ReadOnlySpan<byte> data)
    {
        OwesAck = true;
        if (offset > Credit || offset + (ulong)data.Length > Credit)
            return false;
        if (offset < _read) // a part of it is known
        {
            var known = Math.Min(_read - offset, (ulong)data.Length);
            offset += known;
            data = data[(int)known..];
        }

        if (data.IsEmpty)
            return true;
        var at = (int)(offset % Capacity);
        var first = Math.Min(data.Length, Capacity - at);
        data[..first].CopyTo(_ring.AsSpan(at));
        data[first..].CopyTo(_ring);
        _arrived.Add(offset, offset + (ulong)data.Length);
        return Cut();
    }

    public bool TryTake(out byte[]? message)
    {
        if (!_messages.TryDequeue(out message))
            return false;
        var before = Credit;
        _taken += 4 + (ulong)message.Length;
        // The sender may be waiting for this.
        OwesAck |= Credit / (Capacity / 4) != before / (Capacity / 4);
        return true;
    }

    public Ack MakeAck(TimeSpan now)
    {
        OwesAck = false;
        return new Ack(now - _newestAt, Credit, [.. _numbers.Ranges.Reverse()]);
    }

    private ulong Credit => _taken + Capacity;

    private bool Cut()
    {
        Span<byte> size = stackalloc byte[4];
        while (_arrived.Ranges.Count > 0 && _arrived.Ranges[0].Start <= _read && _arrived.Ranges[0].End >= _read + 4)
        {
            Get(_read, size);
            var length = BinaryPrimitives.ReadUInt32BigEndian(size);
            if (length > maxMessage)
                return false;
            if (_arrived.Ranges[0].End < _read + 4 + length)
                return true;
            var message = new byte[length];
            Get(_read + 4, message);
            _messages.Enqueue(message);
            Count++;
            _read += 4 + length;
            _arrived.RemoveBelow(_read);
        }

        return true;
    }

    private void Get(ulong offset, Span<byte> bytes)
    {
        var at = (int)(offset % Capacity);
        var first = Math.Min(bytes.Length, Capacity - at);
        _ring.AsSpan(at, first).CopyTo(bytes);
        _ring.AsSpan(0, bytes.Length - first).CopyTo(bytes[first..]);
    }
}
