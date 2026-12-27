using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;
using Xunit;

namespace DeskFerry.Core.Tests;

public class SessionMessageTests
{
    private static readonly (SessionMessage Message, string Hex)[] Wire =
    [
        (new Chat("é"), "01C3A9"),
        (new Allowed(Permissions.Screen | Permissions.Chat | Permissions.Browse), "020091"),
        (new Echo(5), "0300000005"),
        (new EchoReply(5), "0400000005"),
        (new Monitors([new MonitorInfo(0, 0, 1920, 1080, true), new MonitorInfo(-1280, 40, 1280, 720, false)]),
            "0A02" + "0000000000000000" + "07800438" + "01" + "FFFFFB0000000028" + "050002D0" + "00"),
        (new View(1, ViewQuality.Sharp), "0B0103"),
        (new FramePart(9, true, [0xAA]), "0C0000000901AA"),
        (new FrameShown(9), "0D00000009"),
        (new ScreenState(false), "0E00"),
        (new CursorChanged(CursorShape.Hand), "0F0B"),
        (new MouseMove(1, 640, 65535), "14010280FFFF"),
        (new MouseButton(PointerButton.Right, true), "150201"),
        (new MouseWheel(-120, false), "16FF8800"),
        (new Key(0x1E, 0x41, false, true), "17001E00410001"),
        (new ReleaseAll(), "18"),
    ];

    [Fact]
    public void Every_message_has_the_documented_bytes()
    {
        foreach (var (message, hex) in Wire)
            Assert.Equal($"{message.GetType().Name} {hex}", $"{message.GetType().Name} {Convert.ToHexString(message.Encode())}");
    }

    [Fact]
    public void Every_message_is_read_back_from_its_bytes()
    {
        foreach (var (message, hex) in Wire)
        {
            var read = SessionMessage.Decode(Convert.FromHexString(hex));
            Assert.Equal(message.GetType(), read!.GetType());
            Assert.Equal(hex, Convert.ToHexString(read.Encode()));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("02")]
    [InlineData("0A01")] // one monitor promised, none there
    [InlineData("0A00")] // no monitor at all
    [InlineData("0A01" + "0000000000000000" + "00000438" + "01")] // no width
    [InlineData("0B0109")] // unknown quality
    [InlineData("0C000000")]
    [InlineData("0E02")]
    [InlineData("150901")]
    [InlineData("1800")]
    public void Refuses_a_malformed_message(string hex)
    {
        Assert.Throws<ProtocolException>(() => SessionMessage.Decode(Convert.FromHexString(hex)));
    }

    [Fact]
    public void Unknown_kinds_are_left_for_later_versions()
    {
        Assert.Null(SessionMessage.Decode([200, 1, 2, 3]));
    }

    [Theory]
    [InlineData(SessionMode.RemoteControl, Permissions.All)]
    [InlineData(SessionMode.ViewOnly, Permissions.Screen | Permissions.Chat | Permissions.Voice | Permissions.SystemSound)]
    [InlineData(SessionMode.FilesOnly, Permissions.Files | Permissions.Browse | Permissions.Chat)]
    [InlineData(SessionMode.ChatOnly, Permissions.Chat | Permissions.Voice)]
    public void Each_mode_has_a_limit(SessionMode mode, Permissions limit)
    {
        Assert.Equal(limit, mode.Limit());
    }
}
