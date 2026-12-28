namespace DeskFerry.Core.Tests;

internal static class Tones
{
    /// <summary>A tone. The same start time gives the same samples.</summary>
    public static short[] Tone(int piece, double frequency = 440, int channels = 1, double volume = 8000)
    {
        var samples = new short[960 * channels];
        for (var i = 0; i < 960; i++)
            for (var c = 0; c < channels; c++)
                samples[i * channels + c] = (short)(volume * Math.Sin(2 * Math.PI * frequency * (piece * 960 + i) / 48_000));
        return samples;
    }

    /// <summary>How strong this frequency is, compared with everything: 0 to 1.</summary>
    public static double Share(ReadOnlySpan<short> samples, double frequency)
    {
        double sine = 0, cosine = 0, all = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            sine += samples[i] * Math.Sin(2 * Math.PI * frequency * i / 48_000);
            cosine += samples[i] * Math.Cos(2 * Math.PI * frequency * i / 48_000);
            all += (double)samples[i] * samples[i];
        }

        return all == 0 ? 0 : 2 * (sine * sine + cosine * cosine) / (samples.Length * all);
    }
}
