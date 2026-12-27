using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Session;

// These messages travel encrypted between the two PCs. Documented in docs/protocol.md.

/// <summary>What the controller may use. The host decides and enforces it.</summary>
[Flags]
public enum Permissions : ushort
{
    None = 0,
    Screen = 1,
    Control = 2,
    Clipboard = 4,
    Files = 8,
    Chat = 16,
    Voice = 32,
    SystemSound = 64,
    Browse = 128,
    All = 255,

    /// <summary>Only a host that runs as a part of Windows can offer it.</summary>
    CtrlAltDel = 256,
}

public static class SessionModes
{
    /// <summary>The most that a mode can ever allow.</summary>
    public static Permissions Limit(this SessionMode mode) => mode switch
    {
        SessionMode.RemoteControl => Permissions.All | Permissions.CtrlAltDel,
        SessionMode.ViewOnly => Permissions.Screen | Permissions.Chat | Permissions.Voice | Permissions.SystemSound,
        SessionMode.FilesOnly => Permissions.Files | Permissions.Browse | Permissions.Chat,
        SessionMode.ChatOnly => Permissions.Chat | Permissions.Voice,
        _ => Permissions.None,
    };
}

public enum ViewQuality : byte { Auto = 1, Fast = 2, Sharp = 3 }

public enum PointerButton : byte { Left = 1, Right = 2, Middle = 3, Back = 4, Forward = 5 }

public enum CursorShape : byte
{
    Arrow = 1,
    Text = 2,
    Wait = 3,
    Cross = 4,
    SizeNwse = 5,
    SizeNesw = 6,
    SizeWe = 7,
    SizeNs = 8,
    SizeAll = 9,
    No = 10,
    Hand = 11,
    AppStarting = 12,
    Hidden = 13,
}

/// <summary>Position and size in real pixels. Monitors to the left of the first one have a negative X.</summary>
public sealed record MonitorInfo(int X, int Y, int Width, int Height, bool IsPrimary);

public abstract record SessionMessage
{
    public abstract byte[] Encode();

    /// <summary>Null for a kind that this version does not know.</summary>
    /// <exception cref="ProtocolException">The message is broken.</exception>
    public static SessionMessage? Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
            throw new ProtocolException("Empty message.");
        var r = new PayloadReader(bytes[1..]);
        SessionMessage? message = bytes[0] switch
        {
            Chat.Kind => new Chat(r.Text(int.MaxValue)),
            Allowed.Kind => new Allowed((Permissions)r.U16() & (Permissions.All | Permissions.CtrlAltDel)),
            Echo.Kind => new Echo(r.U32()),
            EchoReply.Kind => new EchoReply(r.U32()),
            Monitors.Kind => new Monitors(ReadMonitors(ref r)),
            View.Kind => new View(r.U8(), r.Code<ViewQuality>(), r.YesNo()),
            FramePart.Kind => new FramePart(r.U32(), r.YesNo(), r.Rest()),
            FrameShown.Kind => new FrameShown(r.U32()),
            ScreenState.Kind => new ScreenState(r.YesNo()),
            CursorChanged.Kind => new CursorChanged(r.Code<CursorShape>()),
            MouseMove.Kind => new MouseMove(r.U8(), r.U16(), r.U16()),
            MouseButton.Kind => new MouseButton(r.Code<PointerButton>(), r.YesNo()),
            MouseWheel.Kind => new MouseWheel((short)r.U16(), r.YesNo()),
            Key.Kind => new Key(r.U16(), r.U16(), r.YesNo(), r.YesNo()),
            ReleaseAll.Kind => new ReleaseAll(),
            CtrlAltDel.Kind => new CtrlAltDel(),
            ClipboardPart.Kind => new ClipboardPart(r.YesNo(), r.Rest()),
            FileOffer.Kind => new FileOffer(r.U32(), r.Size(), r.U32(), r.ShortText(), r.Text(FileOffer.MaxPath)),
            FileAnswer.Kind => new FileAnswer(r.U32(), r.YesNo()),
            FilePart.Kind => new FilePart(r.U32(), r.Rest()),
            FileEnd.Kind => new FileEnd(r.U32(), r.Bytes(FileEnd.HashSize)),
            FileResult.Kind => new FileResult(r.U32(), r.YesNo()),
            FileCancel.Kind => new FileCancel(r.U32(), r.YesNo()),
            FileProgress.Kind => new FileProgress(r.U32(), r.Size()),
            ListFolder.Kind => new ListFolder(r.U32(), r.Text(FileOffer.MaxPath)),
            FolderListing.Kind => FolderListing.Read(ref r),
            GetFile.Kind => new GetFile(r.U32(), r.Text(FileOffer.MaxPath)),
            GetFileRefused.Kind => new GetFileRefused(r.U32()),
            Voice.Kind => new Voice(r.Rest()),
            MicState.Kind => new MicState(r.YesNo()),
            WantSound.Kind => new WantSound(r.YesNo()),
            PcSound.Kind => new PcSound(r.Rest()),
            DirectOffer.Kind => DirectOffer.Read(ref r),
            DirectSwitch.Kind => new DirectSwitch(),
            _ => null,
        };
        if (message is not null)
            r.End();
        return message;
    }

    protected static byte[] U16(int value) => PayloadReader.U16(value);
    protected static byte[] U32(uint value) => PayloadReader.U32(value);
    protected static byte Bit(bool value) => (byte)(value ? 1 : 0);

    private static MonitorInfo[] ReadMonitors(ref PayloadReader r)
    {
        var monitors = new MonitorInfo[r.U8()];
        for (var i = 0; i < monitors.Length; i++)
        {
            monitors[i] = new MonitorInfo(r.I32(), r.I32(), r.U16(), r.U16(), r.YesNo());
            if (monitors[i].Width == 0 || monitors[i].Height == 0)
                throw new ProtocolException("A monitor without a size.");
        }

        return monitors.Length > 0 ? monitors : throw new ProtocolException("No monitors.");
    }
}

// Both directions

public sealed record Chat(string Text) : SessionMessage
{
    public const byte Kind = 1;
    public override byte[] Encode() => [Kind, .. System.Text.Encoding.UTF8.GetBytes(Text)];
}

/// <summary>To measure the time to the other PC and back.</summary>
public sealed record Echo(uint Number) : SessionMessage
{
    public const byte Kind = 3;
    public override byte[] Encode() => [Kind, .. U32(Number)];
}

public sealed record EchoReply(uint Number) : SessionMessage
{
    public const byte Kind = 4;
    public override byte[] Encode() => [Kind, .. U32(Number)];
}

// Host to controller

public sealed record Allowed(Permissions Permissions) : SessionMessage
{
    public const byte Kind = 2;
    public override byte[] Encode() => [Kind, .. U16((ushort)Permissions)];
}

public sealed record Monitors(MonitorInfo[] List) : SessionMessage
{
    public const byte Kind = 10;
    public override byte[] Encode() => [Kind, (byte)List.Length, .. List.SelectMany(m =>
        (byte[])[.. U32((uint)m.X), .. U32((uint)m.Y), .. U16(m.Width), .. U16(m.Height), Bit(m.IsPrimary)])];
}

/// <summary>A piece of an <see cref="Screen.EncodedFrame"/>. Frames are numbered from 1.</summary>
public sealed record FramePart(uint Frame, bool IsLast, byte[] Bytes) : SessionMessage
{
    public const byte Kind = 12;
    public const int MaxBytes = Security.SecureSession.MaxPlain - 6;
    public override byte[] Encode() => [Kind, .. U32(Frame), Bit(IsLast), .. Bytes];
}

/// <summary>False while Windows does not let the host see its screen: locked, or a security prompt.</summary>
public sealed record ScreenState(bool IsVisible) : SessionMessage
{
    public const byte Kind = 14;
    public override byte[] Encode() => [Kind, Bit(IsVisible)];
}

public sealed record CursorChanged(CursorShape Shape) : SessionMessage
{
    public const byte Kind = 15;
    public override byte[] Encode() => [Kind, (byte)Shape];
}

// Controller to host

/// <summary>Starts the picture, or changes the monitor or the quality.</summary>
public sealed record View(byte Monitor, ViewQuality Quality, bool CanShowVideo) : SessionMessage
{
    public const byte Kind = 11;
    public override byte[] Encode() => [Kind, Monitor, (byte)Quality, Bit(CanShowVideo)];
}

/// <summary>The host sends more only when the last frames have been shown.</summary>
public sealed record FrameShown(uint Frame) : SessionMessage
{
    public const byte Kind = 13;
    public override byte[] Encode() => [Kind, .. U32(Frame)];
}

/// <summary>Position in real pixels of that monitor.</summary>
public sealed record MouseMove(byte Monitor, int X, int Y) : SessionMessage
{
    public const byte Kind = 20;
    public override byte[] Encode() => [Kind, Monitor, .. U16(X), .. U16(Y)];
}

public sealed record MouseButton(PointerButton Button, bool IsDown) : SessionMessage
{
    public const byte Kind = 21;
    public override byte[] Encode() => [Kind, (byte)Button, Bit(IsDown)];
}

public sealed record MouseWheel(int Delta, bool IsHorizontal) : SessionMessage
{
    public const byte Kind = 22;
    public override byte[] Encode() => [Kind, .. U16(Delta), Bit(IsHorizontal)];
}

/// <summary>The place of the key on the keyboard. The host's own keyboard layout decides what it types.</summary>
public sealed record Key(int ScanCode, int VirtualKey, bool IsExtended, bool IsDown) : SessionMessage
{
    public const byte Kind = 23;
    public override byte[] Encode() => [Kind, .. U16(ScanCode), .. U16(VirtualKey), Bit(IsExtended), Bit(IsDown)];
}

/// <summary>The controller looks away: let go of every key and button.</summary>
public sealed record ReleaseAll : SessionMessage
{
    public const byte Kind = 24;
    public override byte[] Encode() => [Kind];
}

/// <summary>Windows accepts these keys only from a real keyboard or from a service, so they are a message of their own.</summary>
public sealed record CtrlAltDel : SessionMessage
{
    public const byte Kind = 25;
    public override byte[] Encode() => [Kind];
}
