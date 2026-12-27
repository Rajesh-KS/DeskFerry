using DeskFerry.Core;
using DeskFerry.Core.Protocol;
using Xunit;

namespace DeskFerry.Core.Tests;

public class MessageTests
{
    private static readonly DeviceId Id = new(482915067); // 0x1CC8B2FB

    // These bytes are the protocol. Other apps (Android) depend on them.
    private static readonly (Message Message, byte Type, string PayloadHex)[] Wire =
    [
        (new Hello(1, Id, Convert.FromHexString("0A0B")), 1, "00011CC8B2FB0A0B"),
        (new Challenge(new byte[32]), 2, new string('0', 64)),
        (new Proof(new byte[64]), 3, new string('0', 128)),
        (new Welcome(Id), 4, "1CC8B2FB"),
        (new Ping(), 5, ""),
        (new Pong(), 6, ""),
        (new Error(ErrorCode.Replaced), 7, "05"),
        (new StatusQuery(Id), 16, "1CC8B2FB"),
        (new StatusReply(Id, Availability.Online), 17, "1CC8B2FB01"),
        (new Connect(Id, SessionMode.ViewOnly, "PC é"), 32, "1CC8B2FB0201504320C3A9"),
        (new Connect(Id, SessionMode.ViewOnly, "", Access.Password), 32, "1CC8B2FB0202"),
        (new ConnectPending(7, Id), 33, "000000071CC8B2FB"),
        (new ConnectFailed(Id, ConnectFailure.Busy), 34, "1CC8B2FB02"),
        (new Incoming(7, Id, SessionMode.RemoteControl, "", Access.Password), 35, "000000071CC8B2FB0102"),
        (new Answer(7, AnswerKind.Yes), 36, "0000000701"),
        (new Answer(7, AnswerKind.Busy), 36, "0000000702"),
        (new SessionStarted(7, Id, SessionRole.Host), 37, "000000071CC8B2FB02"),
        (new EndSession(7), 38, "00000007"),
        (new SessionEnded(7, EndReason.ConnectionLost), 39, "0000000702"),
        (new Data(7, Convert.FromHexString("FF00")), 40, "00000007FF00"),
    ];

    [Fact]
    public void Every_message_has_the_documented_bytes()
    {
        foreach (var (message, type, payload) in Wire)
        {
            var frame = message.Encode();
            Assert.Equal($"{message.GetType().Name} {type} {payload}",
                $"{message.GetType().Name} {frame.Type} {Convert.ToHexString(frame.Payload)}");
        }
    }

    [Fact]
    public void Every_message_is_read_back_from_its_bytes()
    {
        foreach (var (message, type, payload) in Wire)
        {
            var read = Message.Decode(new Frame(type, Convert.FromHexString(payload)));
            Assert.Equal(message.GetType(), read.GetType());
            Assert.Equal(payload, Convert.ToHexString(read.Encode().Payload));
        }
    }

    [Theory]
    [InlineData(0, "")] // unknown types
    [InlineData(99, "")]
    [InlineData(1, "00")] // too short
    [InlineData(2, "00")]
    [InlineData(3, "00")]
    [InlineData(4, "1CC8B2")]
    [InlineData(4, "1CC8B2FB00")] // too long
    [InlineData(4, "00000001")] // not a nine-digit ID
    [InlineData(5, "00")]
    [InlineData(7, "00")] // unknown codes
    [InlineData(7, "FF")]
    [InlineData(17, "1CC8B2FB09")]
    [InlineData(32, "1CC8B2FB")] // no mode
    [InlineData(32, "1CC8B2FB05")]
    [InlineData(34, "1CC8B2FB00")]
    [InlineData(1, "00050000000100")] // not a nine-digit ID
    [InlineData(36, "0000000703")]
    [InlineData(37, "000000071CC8B2FB03")]
    [InlineData(39, "0000000700")]
    [InlineData(40, "000007")]
    public void Refuses_a_malformed_message(int type, string payload)
    {
        Assert.Throws<ProtocolException>(() => Message.Decode(new Frame((byte)type, Convert.FromHexString(payload))));
    }

    [Fact]
    public void A_long_name_is_cut_and_an_oversized_one_refused()
    {
        var name = new string('é', 40); // 80 bytes
        var sent = (Connect)Message.Decode(new Connect(Id, SessionMode.ViewOnly, name).Encode());
        Assert.Equal(new string('é', 32), sent.Name);
        Assert.Throws<ProtocolException>(() => Message.Decode(new Frame(32, [0x1C, 0xC8, 0xB2, 0xFB, 1, .. new byte[65]])));
    }
}
