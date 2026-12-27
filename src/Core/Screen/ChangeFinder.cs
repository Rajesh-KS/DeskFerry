namespace DeskFerry.Core.Screen;

/// <summary>Finds what changed on the screen, so that only that has to be sent.</summary>
public static class ChangeFinder
{
    private const int Tile = 64;

    /// <summary>Both pictures must have the same size. The rectangles do not overlap.</summary>
    public static List<ScreenRect> Find(Picture before, Picture after)
    {
        var found = new List<ScreenRect>();
        var open = new List<ScreenRect>(); // rectangles that end at the row of tiles above
        for (var y = 0; y < after.Height; y += Tile)
        {
            var height = Math.Min(Tile, after.Height - y);
            var runs = RunsInRow(before, after, y, height);
            var next = new List<ScreenRect>();
            foreach (var run in runs)
            {
                var above = open.FindIndex(r => r.X == run.X && r.Width == run.Width);
                next.Add(above < 0 ? run : open[above] with { Height = open[above].Height + height });
                if (above >= 0)
                    open.RemoveAt(above);
            }

            found.AddRange(open);
            open = next;
        }

        found.AddRange(open);
        return [.. found.OrderBy(r => r.Y).ThenBy(r => r.X)];
    }

    private static List<ScreenRect> RunsInRow(Picture before, Picture after, int y, int height)
    {
        var runs = new List<ScreenRect>();
        for (var x = 0; x < after.Width; x += Tile)
        {
            var width = Math.Min(Tile, after.Width - x);
            if (IsSame(before, after, x, y, width, height))
                continue;
            if (runs.Count > 0 && runs[^1].X + runs[^1].Width == x)
                runs[^1] = runs[^1] with { Width = runs[^1].Width + width };
            else
                runs.Add(new ScreenRect(x, y, width, height));
        }

        return runs;
    }

    private static bool IsSame(Picture a, Picture b, int x, int y, int width, int height)
    {
        for (var row = y; row < y + height; row++)
        {
            var start = row * a.Stride + x * 4;
            if (!a.Pixels.AsSpan(start, width * 4).SequenceEqual(b.Pixels.AsSpan(start, width * 4)))
                return false;
        }

        return true;
    }
}
