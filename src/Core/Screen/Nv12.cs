using System.Runtime.InteropServices;

namespace DeskFerry.Core.Screen;

/// <summary>
/// The pixels of video: a plane with the brightness of every pixel, then one with the colour of every
/// second pixel in every second row (blue, red). BT.709, 16 to 235.
/// </summary>
public static class Nv12
{
    public static int Size(int width, int height) => width * height * 3 / 2;

    /// <param name="rect">Even numbers only.</param>
    public static byte[] FromPicture(Picture picture, ScreenRect rect)
    {
        var nv12 = GC.AllocateUninitializedArray<byte>(Size(rect.Width, rect.Height));
        Parallel.For(0, rect.Height / 2, pair =>
        {
            var y = pair * 2;
            var first = Row(picture, rect, y);
            var second = Row(picture, rect, y + 1);
            var brightFirst = nv12.AsSpan(y * rect.Width, rect.Width);
            var brightSecond = nv12.AsSpan((y + 1) * rect.Width, rect.Width);
            var colour = nv12.AsSpan(rect.Height * rect.Width + pair * rect.Width, rect.Width);
            for (var x = 0; x < rect.Width; x += 2)
            {
                var (a, b, c, d) = (first[x], first[x + 1], second[x], second[x + 1]);
                brightFirst[x] = Bright(a);
                brightFirst[x + 1] = Bright(b);
                brightSecond[x] = Bright(c);
                brightSecond[x + 1] = Bright(d);
                var blue = (int)((a & 255) + (b & 255) + (c & 255) + (d & 255));
                var green = (int)((a >> 8 & 255) + (b >> 8 & 255) + (c >> 8 & 255) + (d >> 8 & 255));
                var red = (int)((a >> 16 & 255) + (b >> 16 & 255) + (c >> 16 & 255) + (d >> 16 & 255));
                colour[x] = (byte)((-6596 * red - 22189 * green + 28784 * blue + (128 << 18) + (1 << 17)) >> 18);
                colour[x + 1] = (byte)((28784 * red - 26145 * green - 2639 * blue + (128 << 18) + (1 << 17)) >> 18);
            }
        });
        return nv12;
    }

    /// <summary>Pixels as in <see cref="Picture"/>.</summary>
    public static byte[] ToPixels(byte[] nv12, int width, int height)
    {
        var pixels = GC.AllocateUninitializedArray<byte>(width * height * 4);
        Parallel.For(0, height, y =>
        {
            var bright = nv12.AsSpan(y * width, width);
            var colour = nv12.AsSpan(height * width + y / 2 * width, width);
            var row = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan(y * width * 4, width * 4));
            for (var x = 0; x < width; x += 2)
            {
                var (u, v) = (colour[x] - 128, colour[x + 1] - 128);
                var (addRed, addGreen, addBlue) = (117489 * v + 32768, -13975 * u - 34925 * v + 32768, 138438 * u + 32768);
                for (var i = x; i < x + 2; i++)
                {
                    var light = 76309 * (bright[i] - 16);
                    row[i] = (uint)(Byte(light + addBlue) | Byte(light + addGreen) << 8 | Byte(light + addRed) << 16);
                }
            }
        });
        return pixels;
    }

    private static ReadOnlySpan<uint> Row(Picture picture, ScreenRect rect, int y) =>
        MemoryMarshal.Cast<byte, uint>(picture.Pixels.AsSpan((rect.Y + y) * picture.Stride + rect.X * 4, rect.Width * 4));

    private static byte Bright(uint pixel) =>
        (byte)((11966 * (int)(pixel >> 16 & 255) + 40254 * (int)(pixel >> 8 & 255) + 4064 * (int)(pixel & 255) + (16 << 16) + 32768) >> 16);

    private static int Byte(int value) => Math.Clamp(value >> 16, 0, 255);
}
