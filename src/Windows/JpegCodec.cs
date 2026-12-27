using System.Collections.Concurrent;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;

namespace DeskFerry.Windows;

/// <summary>JPEG with the codec that is part of Windows.</summary>
/// <remarks>
/// The classes of WPF create a hidden window for every thread that uses them, and a thread with a window
/// cannot follow to the desktop of the lock screen. So everything happens on one thread of our own.
/// </remarks>
public sealed class JpegCodec : IPictureCodec, IDisposable
{
    private readonly BlockingCollection<Action> _work = [];

    public JpegCodec() => new Thread(() =>
    {
        foreach (var work in _work.GetConsumingEnumerable())
            work();
    }) { IsBackground = true, Name = "JPEG" }.Start();

    public byte[] Encode(Picture picture, ScreenRect rect, int quality)
    {
        var stride = rect.Width * 4;
        var pixels = new byte[stride * rect.Height];
        for (var row = 0; row < rect.Height; row++)
            picture.Pixels.AsSpan((rect.Y + row) * picture.Stride + rect.X * 4, stride).CopyTo(pixels.AsSpan(row * stride));

        return OnOwnThread(() =>
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride)));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        });
    }

    public byte[] Decode(byte[] image, int width, int height) => OnOwnThread(() => DecodeHere(image, width, height));

    public void Dispose() => _work.CompleteAdding();

    private byte[] OnOwnThread(Func<byte[]> job)
    {
        byte[] result = [];
        ExceptionDispatchInfo? problem = null;
        using var done = new ManualResetEventSlim();
        _work.Add(() =>
        {
            try
            {
                result = job();
            }
            catch (Exception e)
            {
                problem = ExceptionDispatchInfo.Capture(e);
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait();
        problem?.Throw();
        return result;
    }

    private static byte[] DecodeHere(byte[] image, int width, int height)
    {
        try
        {
            // The size is checked before the pixels are unpacked.
            var decoder = new JpegBitmapDecoder(new MemoryStream(image),
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if (frame.PixelWidth != width || frame.PixelHeight != height)
                throw new ProtocolException("An image with the wrong size.");
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
            var pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }
        catch (Exception e) when (e is FileFormatException or NotSupportedException or ArgumentException or COMException
            or OverflowException or InvalidOperationException or IOException)
        {
            throw new ProtocolException("Not a JPEG image.");
        }
    }
}
