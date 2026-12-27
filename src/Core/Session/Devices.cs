using DeskFerry.Core.Screen;

namespace DeskFerry.Core.Session;

// What the session needs from the operating system. src/Windows has the real ones.

/// <summary>Used by one thread only.</summary>
public interface IScreenSource : IDisposable
{
    /// <summary>The primary monitor comes first.</summary>
    MonitorInfo[] Monitors();

    /// <param name="always">Also if nothing changed since the last time.</param>
    CaptureResult Capture(MonitorInfo monitor, Picture into, bool drawCursor, bool always);

    CursorShape Cursor();
}

public enum CaptureResult
{
    /// <summary>The system does not let us see the screen right now.</summary>
    Hidden,

    /// <summary>Nothing changed. The picture was not touched.</summary>
    Same,

    /// <summary>The picture is new, but can look like the last one.</summary>
    New,
}

public interface IPictureCodec
{
    /// <param name="quality">1 to 100, as in JPEG.</param>
    byte[] Encode(Picture picture, ScreenRect rect, int quality);

    /// <summary>Returns the pixels as in <see cref="Picture"/>. The image comes from the other PC, so it can be broken.</summary>
    /// <exception cref="Protocol.ProtocolException">Not an image of this size.</exception>
    byte[] Decode(byte[] image, int width, int height);
}

/// <summary>Video for the parts of the screen that move. Sizes are even numbers. Pictures are NV12, see <see cref="Nv12"/>.</summary>
/// <remarks>Everything can throw <see cref="NotSupportedException"/>. Then the screen is sent as images.</remarks>
public interface IVideoCodec
{
    bool IsAvailable { get; }
    IVideoEncoder OpenEncoder(int width, int height, int bitsPerSecond);
    IVideoDecoder OpenDecoder(int width, int height);
}

/// <summary>Used by one thread at a time.</summary>
public interface IVideoEncoder : IDisposable
{
    int BitsPerSecond { set; }

    /// <summary>The first picture can be shown without others. Each other one needs all pictures before it.</summary>
    byte[] Encode(byte[] nv12, TimeSpan time);
}

/// <summary>Used by one thread at a time.</summary>
public interface IVideoDecoder : IDisposable
{
    /// <exception cref="Protocol.ProtocolException">Broken, or not of the size that was promised.</exception>
    byte[] Decode(byte[] frame);
}

public interface IInput
{
    /// <param name="input">MouseMove, MouseButton, MouseWheel or Key.</param>
    /// <param name="monitor">The monitor that a MouseMove belongs to.</param>
    void Do(SessionMessage input, MonitorInfo? monitor);

    /// <summary>Lets go of everything that <see cref="Do"/> pressed.</summary>
    void ReleaseAll();
}

public interface IClipboard
{
    /// <summary>New text was copied, by the user or by <see cref="Set"/>. Can come from any thread.</summary>
    event Action<string>? Copied;

    void Set(string text);
}
