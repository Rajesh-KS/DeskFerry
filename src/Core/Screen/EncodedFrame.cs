using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Screen;

/// <summary>The changed parts of one monitor, each as a JPEG image. Documented in docs/protocol.md.</summary>
public sealed record EncodedFrame(byte Monitor, int Width, int Height, IReadOnlyList<(ScreenRect Rect, byte[] Image)> Parts)
{
    /// <summary>No real monitor is bigger. It keeps a broken or hostile PC from filling our memory.</summary>
    private const long MaxPixels = 16_384 * 8_192;

    public byte[] Write()
    {
        var bytes = new List<byte> { Monitor };
        bytes.AddRange(PayloadReader.U16(Width));
        bytes.AddRange(PayloadReader.U16(Height));
        bytes.AddRange(PayloadReader.U16(Parts.Count));
        foreach (var (rect, image) in Parts)
        {
            bytes.AddRange(PayloadReader.U16(rect.X));
            bytes.AddRange(PayloadReader.U16(rect.Y));
            bytes.AddRange(PayloadReader.U16(rect.Width));
            bytes.AddRange(PayloadReader.U16(rect.Height));
            bytes.AddRange(PayloadReader.U32((uint)image.Length));
            bytes.AddRange(image);
        }

        return [.. bytes];
    }

    /// <exception cref="ProtocolException">The frame is broken.</exception>
    public static EncodedFrame Read(byte[] bytes)
    {
        var r = new PayloadReader(bytes);
        var (monitor, width, height) = (r.U8(), r.U16(), r.U16());
        if (width == 0 || height == 0 || (long)width * height > MaxPixels)
            throw new ProtocolException("Not a possible screen size.");

        var parts = new (ScreenRect, byte[])[r.U16()];
        var pixels = 0L;
        for (var i = 0; i < parts.Length; i++)
        {
            var rect = new ScreenRect(r.U16(), r.U16(), r.U16(), r.U16());
            if (rect.Width == 0 || rect.Height == 0 || rect.X + rect.Width > width || rect.Y + rect.Height > height)
                throw new ProtocolException("A part outside the screen.");
            if ((pixels += rect.Width * rect.Height) > width * height)
                throw new ProtocolException("The parts overlap.");
            var length = r.U32();
            parts[i] = (rect, length <= bytes.Length ? r.Bytes((int)length) : throw new ProtocolException("A part is too long."));
        }

        r.End();
        return new EncodedFrame(monitor, width, height, parts);
    }
}
