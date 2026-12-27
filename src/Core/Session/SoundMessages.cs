namespace DeskFerry.Core.Session;

/// <summary>20 ms of a voice: one Opus packet, one channel.</summary>
public sealed record Voice(byte[] Packet) : SessionMessage
{
    public const byte Kind = 60;
    public override byte[] Encode() => [Kind, .. Packet];
}

/// <summary>Only information for the other side. Nobody can turn on the microphone of another PC.</summary>
public sealed record MicState(bool IsOn) : SessionMessage
{
    public const byte Kind = 61;
    public override byte[] Encode() => [Kind, Bit(IsOn)];
}

/// <summary>The controller wants to hear the host PC, or not any more.</summary>
public sealed record WantSound(bool IsOn) : SessionMessage
{
    public const byte Kind = 62;
    public override byte[] Encode() => [Kind, Bit(IsOn)];
}

/// <summary>20 ms of what the host PC plays: one Opus packet, two channels.</summary>
public sealed record PcSound(byte[] Packet) : SessionMessage
{
    public const byte Kind = 63;
    public override byte[] Encode() => [Kind, .. Packet];
}
