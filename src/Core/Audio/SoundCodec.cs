using Concentus;
using Concentus.Enums;
using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Audio;

public static class SoundFormat
{
    public const int SamplesPerSecond = 48_000;

    /// <summary>20 ms for each channel.</summary>
    public const int PieceSamples = 960;

    /// <summary>The biggest packet that Opus knows for 20 ms.</summary>
    public const int MaxPacket = 1275;

    // Otherwise the library looks for an opus.dll next to the program and in the search path, and runs what it finds.
    static SoundFormat() => OpusCodecFactory.AttemptToUseNativeLibrary = false;

    internal static IOpusEncoder NewEncoder(int channels, OpusApplication application) => OpusCodecFactory.CreateEncoder(SamplesPerSecond, channels, application);
    internal static IOpusDecoder NewDecoder(int channels) => OpusCodecFactory.CreateDecoder(SamplesPerSecond, channels);
}

/// <summary>Opus for a voice (one channel) or for the sound of a PC (two channels). Used by one thread at a time.</summary>
public sealed class SoundEncoder
{
    /// <summary>About -54 dB. A microphone has more noise than that; a muted one or a silent PC does not.</summary>
    private const int Silence = 64;
    private const int KeepSending = 15; // pieces, so that the end of a word is not cut off

    private readonly IOpusEncoder _opus;
    private readonly byte[] _packet = new byte[SoundFormat.MaxPacket];
    private int _silentPieces;

    public SoundEncoder(int channels)
    {
        _opus = SoundFormat.NewEncoder(channels, channels == 1 ? OpusApplication.OPUS_APPLICATION_VOIP : OpusApplication.OPUS_APPLICATION_AUDIO);
        _opus.Bitrate = channels == 1 ? 32_000 : 112_000;
        _opus.Complexity = 5;
        _opus.UseVBR = true;
    }

    /// <summary>One packet, or null while there is nothing to hear.</summary>
    public byte[]? Encode(short[] piece)
    {
        _silentPieces = piece.Any(s => s is > Silence or < -Silence) ? 0 : _silentPieces + 1;
        if (_silentPieces > KeepSending)
            return null;
        var length = _opus.Encode(piece, SoundFormat.PieceSamples, _packet, _packet.Length);
        return _packet[..length];
    }
}

/// <summary>Used by one thread at a time.</summary>
public sealed class SoundDecoder(int channels)
{
    private readonly IOpusDecoder _opus = SoundFormat.NewDecoder(channels);

    /// <exception cref="ProtocolException">Not a packet with 20 ms of sound.</exception>
    public short[] Decode(byte[] packet)
    {
        var samples = new short[SoundFormat.PieceSamples * channels];
        try
        {
            if (packet.Length is > 0 and <= SoundFormat.MaxPacket && _opus.Decode(packet, samples, SoundFormat.PieceSamples) == SoundFormat.PieceSamples)
                return samples;
        }
        catch (Exception e) when (e is OpusException or ArgumentException or IndexOutOfRangeException)
        {
            // the same as a wrong length
        }

        throw new ProtocolException("Not a sound packet.");
    }
}
