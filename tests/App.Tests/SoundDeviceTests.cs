using System.Diagnostics;
using DeskFerry.Core.Tests;
using DeskFerry.Windows;
using Xunit;
using Xunit.Abstractions;

namespace DeskFerry.App.Tests;

/// <summary>Machines of GitHub have no sound card. There it checks only that a missing one is reported and nothing breaks.</summary>
[Collection("Screen")]
public class SoundDeviceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task A_tone_from_the_speaker_is_in_the_system_sound_or_the_missing_device_is_reported()
    {
        var devices = new WindowsSound();
        var (problems, heard, piece) = (new List<string>(), new List<short>(), 0);
        var left = new List<short>();
        void Problem(string text) { lock (problems) problems.Add(text); }
        void Fill(Span<short> samples)
        {
            while (left.Count < samples.Length)
                left.AddRange(SoundTests.Tone(piece++, channels: 2));
            left[..samples.Length].ToArray().CopyTo(samples);
            left.RemoveRange(0, samples.Length);
        }

        using (devices.OpenSystemSound(p => { lock (heard) heard.AddRange(p.Where((_, i) => i % 2 == 0)); }, Problem))
        using (devices.OpenSpeaker(2, Fill, Problem))
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(5) && Count(heard) < 96_000 && !(watch.Elapsed > TimeSpan.FromSeconds(1) && problems.Exists(p => p != "")))
                await Task.Delay(50);
        }

        output.WriteLine($"{heard.Count} samples, problems: {string.Join(" | ", problems)}");
        if (heard.Count > 24_000)
            Assert.InRange(SoundTests.Share(heard.Skip(heard.Count - 9600).ToArray(), 440), 0.9, 1.01);
        else
            Assert.True(problems.Exists(p => p.Contains("speakers or headphones")), "neither sound nor an explanation");
    }

    [Fact]
    public async Task The_microphone_opens_or_says_why_not()
    {
        var problems = new List<string>();
        var heard = 0;
        using (new WindowsSound().OpenMicrophone(p => Interlocked.Add(ref heard, p.Length), t => { lock (problems) problems.Add(t); }))
            await Task.Delay(1500);
        output.WriteLine($"{heard} samples, problems: {string.Join(" | ", problems)}");
        Assert.True(heard > 0 || problems.Exists(p => p != ""));
        Assert.Equal(0, heard % 960);
    }

    private static int Count(List<short> list)
    {
        lock (list)
            return list.Count;
    }
}
