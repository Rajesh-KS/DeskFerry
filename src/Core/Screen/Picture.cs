namespace DeskFerry.Core.Screen;

public readonly record struct ScreenRect(int X, int Y, int Width, int Height);

/// <summary>Pixels with 4 bytes each: blue, green, red, unused. Rows from top to bottom without gaps.</summary>
public sealed class Picture(int width, int height)
{
    public int Width => width;
    public int Height => height;
    public int Stride => width * 4;
    public byte[] Pixels { get; } = new byte[width * height * 4];
}
