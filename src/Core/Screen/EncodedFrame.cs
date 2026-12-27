using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Screen;

public enum PartKind : byte
{
    /// <summary>A JPEG image.</summary>
    Image = 1,

    /// <summary>The first picture of a new H.264 video.</summary>
    VideoStart = 2,

    /// <summary>The next picture of the same video in the same place.</summary>
    Video = 3,
}

public sealed record FrameRegion(ScreenRect Rect, PartKind Kind, byte[] Data);

/// <summary>The changed parts of one monitor. Documented in docs/protocol.md.</summary>
public sealed record EncodedFrame(byte Monitor, int Width, int Height, IReadOnlyList<FrameRegion> Parts)
{
    /// <summary>No real monitor is bigger. It keeps a broken or hostile PC from filling our memory.</summary>
    private const long MaxPixels = 16_384 * 8_192;

    public byte[] Write()
    {
        var bytes = new List<byte> { Monitor };
        bytes.AddRange(PayloadReader.U16(Width));
        bytes.AddRange(PayloadReader.U16(Height));
        bytes.AddRange(PayloadReader.U16(Parts.Count));
        foreach (var (rect, kind, data) in Parts)
        {
            bytes.Add((byte)kind);
            bytes.AddRange(PayloadReader.U16(rect.X));
            bytes.AddRange(PayloadReader.U16(rect.Y));
            bytes.AddRange(PayloadReader.U16(rect.Width));
            bytes.AddRange(PayloadReader.U16(rect.Height));
            bytes.AddRange(PayloadReader.U32((uint)data.Length));
            bytes.AddRange(data);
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

        var parts = new FrameRegion[r.U16()];
        var pixels = 0L;
        for (var i = 0; i < parts.Length; i++)
        {
            var kind = r.Code<PartKind>();
            var rect = new ScreenRect(r.U16(), r.U16(), r.U16(), r.U16());
            if (rect.Width == 0 || rect.Height == 0 || rect.X + rect.Width > width || rect.Y + rect.Height > height)
                throw new ProtocolException("A part outside the screen.");
            if ((pixels += rect.Width * rect.Height) > width * height)
                throw new ProtocolException("The parts overlap.");
            if (kind != PartKind.Image && !VideoArea.IsPossible(rect))
                throw new ProtocolException("Not a possible size for video.");
            var length = r.U32();
            parts[i] = new FrameRegion(rect, kind, length <= bytes.Length ? r.Bytes((int)length) : throw new ProtocolException("A part is too long."));
        }

        r.End();
        return new EncodedFrame(monitor, width, height, parts);
    }
}
