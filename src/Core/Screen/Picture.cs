namespace DeskFerry.Core.Screen;

public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public long Pixels => (long)Width * Height;

    public bool Contains(ScreenRect other) =>
        other.X >= X && other.Y >= Y && other.X + other.Width <= X + Width && other.Y + other.Height <= Y + Height;

    /// <summary>The smallest rectangle around both.</summary>
    public ScreenRect Around(ScreenRect other)
    {
        var (x, y) = (Math.Min(X, other.X), Math.Min(Y, other.Y));
        return new ScreenRect(x, y, Math.Max(X + Width, other.X + other.Width) - x, Math.Max(Y + Height, other.Y + other.Height) - y);
    }
}

/// <summary>Pixels with 4 bytes each: blue, green, red, unused. Rows from top to bottom without gaps.</summary>
public sealed class Picture(int width, int height)
{
    public int Width => width;
    public int Height => height;
    public int Stride => width * 4;
    public byte[] Pixels { get; } = new byte[width * height * 4];
}
