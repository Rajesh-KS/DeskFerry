namespace DeskFerry.Core.Screen;

/// <summary>A yes or no for every square of 64 x 64 pixels of a screen, row by row.</summary>
public sealed class TileSet
{
    private const int Tile = 64;
    private readonly bool[] _tiles;
    private readonly int _columns;
    private readonly int _width;
    private readonly int _height;

    public TileSet(int width, int height, Func<int, bool> isSet)
    {
        (_width, _height, _columns) = (width, height, (width + Tile - 1) / Tile);
        _tiles = new bool[_columns * ((height + Tile - 1) / Tile)];
        for (var i = 0; i < _tiles.Length; i++)
            _tiles[i] = isSet(i);
    }

    public int Count => _tiles.Length;
    public bool this[int index] => _tiles[index];
    public int Pixels => Indexes().Sum(i => RectOf(i) is var r ? r.Width * r.Height : 0);

    /// <summary>What changed. Both pictures must have the same size.</summary>
    public static TileSet Changed(Picture before, Picture after)
    {
        TileSet none = new(after.Width, after.Height, _ => false);
        Parallel.For(0, none.Count, i => none._tiles[i] = !IsSame(before, after, none.RectOf(i)));
        return none;
    }

    public ScreenRect RectOf(int index)
    {
        var (x, y) = (index % _columns * Tile, index / _columns * Tile);
        return new ScreenRect(x, y, Math.Min(Tile, _width - x), Math.Min(Tile, _height - y));
    }

    public IEnumerable<int> Indexes() => Enumerable.Range(0, Count).Where(i => _tiles[i]);

    public TileSet Where(Func<int, bool> condition) => new(_width, _height, i => _tiles[i] && condition(i));

    /// <summary>The smallest rectangle around all of them, or null if there is none.</summary>
    public ScreenRect? Box() => Indexes().Aggregate((ScreenRect?)null, (box, i) => box?.Around(RectOf(i)) ?? RectOf(i));

    /// <summary>The same tiles in few rectangles that do not overlap.</summary>
    public List<ScreenRect> Rectangles()
    {
        var found = new List<ScreenRect>();
        var open = new List<ScreenRect>(); // rectangles that end at the row of tiles above
        for (var row = 0; row < Count; row += _columns)
        {
            var next = new List<ScreenRect>();
            foreach (var run in RunsInRow(row))
            {
                var above = open.FindIndex(r => r.X == run.X && r.Width == run.Width);
                next.Add(above < 0 ? run : open[above].Around(run));
                if (above >= 0)
                    open.RemoveAt(above);
            }

            found.AddRange(open);
            open = next;
        }

        found.AddRange(open);
        return [.. found.OrderBy(r => r.Y).ThenBy(r => r.X)];
    }

    private List<ScreenRect> RunsInRow(int row)
    {
        var runs = new List<ScreenRect>();
        for (var i = row; i < row + _columns; i++)
        {
            if (!_tiles[i])
                continue;
            if (i > row && _tiles[i - 1])
                runs[^1] = runs[^1].Around(RectOf(i));
            else
                runs.Add(RectOf(i));
        }

        return runs;
    }

    private static bool IsSame(Picture a, Picture b, ScreenRect rect)
    {
        for (var row = rect.Y; row < rect.Y + rect.Height; row++)
        {
            var start = row * a.Stride + rect.X * 4;
            if (!a.Pixels.AsSpan(start, rect.Width * 4).SequenceEqual(b.Pixels.AsSpan(start, rect.Width * 4)))
                return false;
        }

        return true;
    }
}
