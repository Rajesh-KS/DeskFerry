using DeskFerry.Core.Screen;

namespace DeskFerry.Core.Session;

// What the session needs from the operating system. src/Windows has the real ones.

/// <summary>Used by one thread only.</summary>
public interface IScreenSource : IDisposable
{
    /// <summary>The primary monitor comes first.</summary>
    MonitorInfo[] Monitors();

    /// <summary>False if the system does not let us see the screen right now.</summary>
    bool Capture(MonitorInfo monitor, Picture into, bool drawCursor);

    CursorShape Cursor();
}

public interface IPictureCodec
{
    /// <param name="quality">1 to 100, as in JPEG.</param>
    byte[] Encode(Picture picture, ScreenRect rect, int quality);

    /// <summary>Returns the pixels as in <see cref="Picture"/>. The image comes from the other PC, so it can be broken.</summary>
    /// <exception cref="Protocol.ProtocolException">Not an image of this size.</exception>
    byte[] Decode(byte[] image, int width, int height);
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
