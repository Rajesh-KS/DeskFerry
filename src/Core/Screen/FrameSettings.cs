namespace DeskFerry.Core.Screen;

/// <param name="Image">The quality for what just changed, 1 to 100 as in JPEG.</param>
/// <param name="Still">What does not change any more is sent again in this quality.</param>
/// <param name="VideoBits">Bits per second for video on a full HD screen. 0 means no video.</param>
public sealed record FrameSettings(int Image, int Still, int FramesPerSecond, int VideoBits)
{
    public static readonly FrameSettings Fast = new(45, 75, 30, 3_000_000);
    public static readonly FrameSettings Sharp = new(92, 92, 10, 0);
}

/// <summary>Makes the picture as good as the connection and both PCs allow, without falling behind.</summary>
public sealed class AutoQuality
{
    private static readonly FrameSettings[] Levels =
    [
        new(35, 85, 8, 600_000),
        new(50, 88, 12, 1_200_000),
        new(62, 92, 15, 2_500_000),
        new(75, 92, 20, 5_000_000),
        new(82, 92, 25, 8_000_000),
        new(88, 92, 30, 14_000_000),
    ];

    private static readonly TimeSpan TooSlow = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Good = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(3), LongWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Remember = TimeSpan.FromMinutes(1);

    private int _level = 3;
    private int _slowFrames;
    private TimeSpan _shortest = TimeSpan.MaxValue, _shortestBefore = TimeSpan.MaxValue;
    private TimeSpan _rememberedAt;
    private TimeSpan _wait = ShortWait;
    private TimeSpan? _goodSince, _wentDownAt;

    public FrameSettings Settings => Levels[_level];

    /// <summary>A careful guess of what gets through.</summary>
    public double BytesPerSecond { get; private set; } = 1_000_000;

    /// <summary>A tiny message went there and came back. Call this before the first frame and then every second or so.</summary>
    public void Ping(TimeSpan took, TimeSpan now)
    {
        // The shortest time of the last one to two minutes is the way itself. Everything above it is waiting.
        if (now - _rememberedAt >= Remember)
            (_shortestBefore, _shortest, _rememberedAt) = (_shortest, took, now);
        _shortest = took < _shortest ? took : _shortest;
    }

    /// <summary>The other PC has shown a frame.</summary>
    /// <param name="took">From the start of sending until the confirmation.</param>
    public void Shown(TimeSpan took, int bytes, TimeSpan now)
    {
        var way = _shortest < _shortestBefore ? _shortest : _shortestBefore;
        var extra = took > way ? took - way : TimeSpan.Zero;
        var isSlow = extra > TooSlow;
        if (!isSlow && bytes < Settings.VideoBits / 8 / Settings.FramesPerSecond / 2)
        {
            _slowFrames = 0;
            return; // too small to prove anything
        }

        BytesPerSecond += 0.2 * (bytes / Math.Max(extra.TotalSeconds, 0.01) - BytesPerSecond);
        if (isSlow)
        {
            _goodSince = null;
            if (++_slowFrames < 2 || _level == 0)
                return;
            (_level, _slowFrames) = (_level - 1, 0);
            _wait = _wait * 2 < LongWait ? _wait * 2 : LongWait; // do not try again and again
            _wentDownAt = now;
            return;
        }

        _slowFrames = 0;
        if (now - _wentDownAt >= Remember)
            _wait = ShortWait;
        if (extra > Good)
            _goodSince = null;
        else if (now - (_goodSince ??= now) >= _wait && _level < Levels.Length - 1)
            (_level, _goodSince) = (_level + 1, now);
    }
}
