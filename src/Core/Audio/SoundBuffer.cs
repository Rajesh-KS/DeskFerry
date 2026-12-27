namespace DeskFerry.Core.Audio;

/// <summary>
/// Sound arrives in bursts and is played evenly. A little is collected before it starts; if too much
/// is waiting, the oldest is skipped, so that nobody hears the past.
/// </summary>
/// <param name="samplesPerMillisecond">Of all channels together.</param>
public sealed class SoundBuffer(int samplesPerMillisecond)
{
    private const int Start = 60, Most = 400, AfterSkipping = 100; // milliseconds

    private readonly Queue<short[]> _pieces = [];
    private readonly Lock _lock = new();
    private int _used; // of the first piece
    private int _waiting;
    private bool _isPlaying;

    public void Write(short[] piece)
    {
        lock (_lock)
        {
            _pieces.Enqueue(piece);
            _waiting += piece.Length;
            if (_waiting > Most * samplesPerMillisecond)
                while (_waiting > AfterSkipping * samplesPerMillisecond && _pieces.Count > 1)
                    DropFirst();
        }
    }

    /// <summary>Fills everything, with silence if there is nothing else.</summary>
    public void Read(Span<short> samples)
    {
        lock (_lock)
        {
            _isPlaying |= _waiting >= Start * samplesPerMillisecond;
            while (_isPlaying && samples.Length > 0 && _pieces.TryPeek(out var piece))
            {
                var count = Math.Min(samples.Length, piece.Length - _used);
                piece.AsSpan(_used, count).CopyTo(samples);
                samples = samples[count..];
                _used += count;
                _waiting -= count;
                if (_used == piece.Length)
                {
                    _pieces.Dequeue();
                    _used = 0;
                }
            }

            if (samples.Length > 0)
                _isPlaying = false; // empty: collect again
        }

        samples.Clear();
    }

    private void DropFirst()
    {
        _waiting -= _pieces.Dequeue().Length - _used;
        _used = 0;
    }
}
