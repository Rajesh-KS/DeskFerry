namespace DeskFerry.Core.Screen;

/// <summary>
/// Decides which part of the screen is sent as video. Single images are sharper and cost less while
/// little changes; video costs far less for a film or while something is scrolled.
/// </summary>
public sealed class VideoArea(int width, int height)
{
    /// <summary>The software codec of Windows cannot do more.</summary>
    public const int MaxWidth = 4096, MaxHeight = 2304;

    private const int MinSide = 64;
    private const int NeededFrames = 4;
    private const double BusyShare = 0.10; // of the screen
    private const double MovingShare = 0.05; // of the area
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);

    private readonly Queue<(TimeSpan At, ScreenRect Box)> _busy = [];
    private ScreenRect? _area;
    private TimeSpan _movedAt;

    /// <summary>Call it for every picture. Returns the area for video, or null.</summary>
    public ScreenRect? Update(TileSet changed, TimeSpan now)
    {
        if (_area is { } area)
        {
            if (changed.Where(i => area.Contains(changed.RectOf(i))).Pixels >= area.Pixels * MovingShare)
                _movedAt = now;
            else if (now - _movedAt >= Quiet)
                _area = null;
        }

        var outside = changed.Where(i => _area?.Contains(changed.RectOf(i)) != true);
        if (outside.Pixels >= width * height * BusyShare)
            _busy.Enqueue((now, outside.Box()!.Value));
        while (_busy.TryPeek(out var old) && now - old.At > Window)
            _busy.Dequeue();
        if (_busy.Count < NeededFrames)
            return _area;

        var box = _busy.Select(b => b.Box).Aggregate((a, b) => a.Around(b));
        box = _area?.Around(box) ?? box;
        _busy.Clear();
        if (IsPossible(box))
            (_area, _movedAt) = (box, now);
        return _area;
    }

    /// <summary>Colours are stored for two by two pixels, so odd sizes do not work.</summary>
    public static bool IsPossible(ScreenRect r) =>
        (r.X | r.Y | r.Width | r.Height) % 2 == 0 && r.Width is >= MinSide and <= MaxWidth && r.Height is >= MinSide and <= MaxHeight;
}
