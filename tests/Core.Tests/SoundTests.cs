using System.Collections.Concurrent;
using DeskFerry.Core.Audio;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;
using Xunit;

namespace DeskFerry.Core.Tests;

public class SoundTests
{
    /// <summary>A tone. The same start time gives the same samples.</summary>
    internal static short[] Tone(int piece, double frequency = 440, int channels = 1, double volume = 8000)
    {
        var samples = new short[960 * channels];
        for (var i = 0; i < 960; i++)
            for (var c = 0; c < channels; c++)
                samples[i * channels + c] = (short)(volume * Math.Sin(2 * Math.PI * frequency * (piece * 960 + i) / 48_000));
        return samples;
    }

    /// <summary>How strong this frequency is, compared with everything: 0 to 1.</summary>
    internal static double Share(ReadOnlySpan<short> samples, double frequency)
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

    [Theory]
    [InlineData(1, 60)]
    [InlineData(2, 200)]
    public void A_tone_survives_and_gets_small(int channels, int mostBytes)
    {
        var (encoder, decoder) = (new SoundEncoder(channels), new SoundDecoder(channels));
        var (heard, bytes) = (new List<short>(), 0);
        for (var i = 0; i < 50; i++)
        {
            var packet = encoder.Encode(Tone(i, channels: channels))!;
            bytes += packet.Length;
            heard.AddRange(decoder.Decode(packet).Where((_, at) => at % channels == 0));
        }

        Assert.InRange(Share(heard.Skip(9600).ToArray(), 440), 0.95, 1.01);
        Assert.InRange(bytes / 50, 5, mostBytes + 100);
    }

    [Fact]
    public void Silence_is_not_sent_but_the_end_of_a_word_is()
    {
        var encoder = new SoundEncoder(1);
        Assert.NotNull(encoder.Encode(Tone(0)));
        var sent = Enumerable.Range(0, 100).Count(_ => encoder.Encode(new short[960]) is not null);
        Assert.Equal(15, sent);
        Assert.NotNull(encoder.Encode(Tone(1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00")] // 10 ms
    [InlineData("FFFFFFFF")]
    [InlineData("0301")] // promises several pieces
    public void A_broken_packet_is_refused(string hex)
    {
        Assert.Throws<ProtocolException>(() => new SoundDecoder(1).Decode(Convert.FromHexString(hex)));
    }

    [Fact]
    public void Random_bytes_never_do_more_than_being_refused()
    {
        var random = new Random(7);
        var decoder = new SoundDecoder(2);
        for (var i = 0; i < 3000; i++)
        {
            var packet = new byte[random.Next(0, 300)];
            random.NextBytes(packet);
            try
            {
                decoder.Decode(packet);
            }
            catch (ProtocolException)
            {
                // fine
            }
        }
    }
}

public class SoundBufferTests
{
    private static short[] Piece(short value) => Enumerable.Repeat(value, 960).ToArray();

    private static short[] Read(SoundBuffer buffer, int count = 960)
    {
        var samples = Enumerable.Repeat((short)-1, count).ToArray();
        buffer.Read(samples);
        return samples;
    }

    [Fact]
    public void It_starts_only_when_a_little_is_there_and_keeps_the_order()
    {
        var buffer = new SoundBuffer(48);
        buffer.Write(Piece(1));
        buffer.Write(Piece(2));
        Assert.True(Read(buffer).All(s => s == 0));
        buffer.Write(Piece(3));
        var samples = Read(buffer, 2880);
        Assert.Equal((1, 2, 3), (samples[0], samples[960], samples[2879]));
        Assert.True(Read(buffer).All(s => s == 0));
        buffer.Write(Piece(4));
        Assert.True(Read(buffer).All(s => s == 0)); // it was empty, so it collects again
    }

    [Fact]
    public void Too_much_waiting_sound_is_skipped()
    {
        var buffer = new SoundBuffer(48);
        for (short i = 1; i <= 100; i++)
            buffer.Write(Piece(i));
        var first = Read(buffer)[0];
        Assert.InRange(first, 80, 96); // at most 400 ms old
        Assert.Equal(first + 1, Read(buffer)[0]);
    }
}

public class SessionSoundTests
{
    /// <summary>Host and controller with pretended devices; messages arrive at once.</summary>
    private sealed class Pair
    {
        public FakeSound HostDevices { get; } = new();
        public FakeSound ControllerDevices { get; } = new();
        public SessionSound Host { get; }
        public SessionSound Controller { get; }
        public Permissions Allowed { get; set; } = Permissions.All;
        public ConcurrentQueue<SessionMessage> FromHost { get; } = [];
        public ConcurrentQueue<SessionMessage> FromController { get; } = [];

        public Pair()
        {
            Host = new SessionSound(HostDevices, m => Pass(m, FromHost, () => Controller!), () => Allowed, isHost: true);
            Controller = new SessionSound(ControllerDevices, m => Pass(m, FromController, () => Host), () => Allowed, isHost: false);
        }

        private static ValueTask<bool> Pass(SessionMessage message, ConcurrentQueue<SessionMessage> log, Func<SessionSound> to)
        {
            log.Enqueue(message);
            to().Handle(SessionMessage.Decode(message.Encode())!);
            return ValueTask.FromResult(true);
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var end = DateTime.UtcNow.AddSeconds(5); !condition(); await Task.Delay(5))
            if (DateTime.UtcNow > end)
                throw new TimeoutException();
    }

    [Fact]
    public async Task A_voice_is_heard_on_the_other_side()
    {
        var pair = new Pair();
        Assert.Null(pair.ControllerDevices.Microphone); // off until the user turns it on
        await pair.Controller.SetMicrophoneAsync(true);
        Assert.True(pair.Host.IsTheirMicrophoneOn);
        Assert.Null(pair.HostDevices.Microphone); // the other one stays off

        for (var i = 0; i < 15; i++)
        {
            pair.ControllerDevices.Microphone!(SoundTests.Tone(i));
            await Until(() => pair.FromController.OfType<Voice>().Count() == i + 1);
        }

        var heard = new short[9600];
        pair.HostDevices.Speakers[1](heard);
        Assert.InRange(SoundTests.Share(heard.AsSpan(2400), 440), 0.9, 1.01);

        await pair.Controller.SetMicrophoneAsync(false);
        Assert.Null(pair.ControllerDevices.Microphone);
        Assert.False(pair.Host.IsTheirMicrophoneOn);
    }

    [Fact]
    public async Task The_sound_of_the_host_comes_only_when_the_controller_asks()
    {
        var pair = new Pair();
        Assert.Null(pair.HostDevices.System);
        await pair.Controller.SetSoundAsync(true);
        Assert.True(pair.Host.IsSoundOn);
        for (var i = 0; i < 15; i++)
        {
            pair.HostDevices.System!(SoundTests.Tone(i, 600, channels: 2));
            await Until(() => pair.FromHost.OfType<PcSound>().Count() == i + 1);
        }

        var heard = new short[9600];
        pair.ControllerDevices.Speakers[2](heard);
        Assert.InRange(SoundTests.Share(heard.Where((_, i) => i % 2 == 0).Skip(1200).ToArray(), 600), 0.9, 1.01);

        await pair.Controller.SetSoundAsync(false);
        Assert.Null(pair.HostDevices.System);
        Assert.Empty(pair.ControllerDevices.Speakers);
    }

    [Fact]
    public async Task The_controller_does_not_hear_himself()
    {
        var pair = new Pair();
        await pair.Controller.SetSoundAsync(true);
        await pair.Controller.SetMicrophoneAsync(true);
        pair.ControllerDevices.Microphone!(SoundTests.Tone(0));
        await Until(() => pair.HostDevices.Speakers.ContainsKey(1));
        pair.HostDevices.System!(SoundTests.Tone(0, channels: 2)); // this would be his own voice
        await Task.Delay(400);
        Assert.Empty(pair.FromHost.OfType<PcSound>());
        pair.HostDevices.System!(SoundTests.Tone(1, channels: 2));
        await Until(() => pair.FromHost.OfType<PcSound>().Any());
    }

    [Fact]
    public async Task Without_permission_nothing_is_recorded_or_played()
    {
        var pair = new Pair { Allowed = Permissions.Screen | Permissions.Chat };
        await pair.Controller.SetMicrophoneAsync(true);
        await pair.Host.SetMicrophoneAsync(true);
        Assert.False(pair.Controller.IsMicrophoneOn || pair.Host.IsMicrophoneOn);
        // A changed app could send anyway.
        pair.Host.Handle(new WantSound(true));
        pair.Host.Handle(new MicState(true));
        pair.Host.Handle(new Voice(new SoundEncoder(1).Encode(SoundTests.Tone(0))!));
        Assert.Null(pair.HostDevices.System);
        Assert.False(pair.Host.IsTheirMicrophoneOn);
        Assert.Empty(pair.HostDevices.Speakers);
    }

    [Fact]
    public async Task Taking_the_permission_back_stops_everything()
    {
        var pair = new Pair();
        await pair.Controller.SetSoundAsync(true);
        await pair.Controller.SetMicrophoneAsync(true);
        await pair.Host.SetMicrophoneAsync(true);
        pair.Allowed = Permissions.Screen;
        await pair.Host.CheckAsync();
        await pair.Controller.CheckAsync();
        Assert.Null(pair.HostDevices.Microphone);
        Assert.Null(pair.HostDevices.System);
        Assert.Null(pair.ControllerDevices.Microphone);
        Assert.False(pair.Controller.IsSoundOn);
    }

    [Fact]
    public async Task A_host_never_gets_sound_from_the_controller()
    {
        var pair = new Pair();
        pair.Host.Handle(new PcSound(new SoundEncoder(2).Encode(SoundTests.Tone(0, channels: 2))!));
        Assert.Empty(pair.HostDevices.Speakers);
        pair.Controller.Handle(new WantSound(true)); // and nobody can switch on a controller
        Assert.Null(pair.ControllerDevices.System);
        await pair.Host.SetSoundAsync(true);
        Assert.False(pair.Host.IsSoundOn);
    }

    [Fact]
    public async Task On_a_blocked_network_old_sound_is_dropped()
    {
        var gate = new TaskCompletionSource<bool>();
        var sent = 0;
        var devices = new FakeSound();
        var side = new SessionSound(devices, m =>
        {
            if (m is not Voice)
                return ValueTask.FromResult(true);
            Interlocked.Increment(ref sent);
            return new ValueTask<bool>(gate.Task);
        }, () => Permissions.All, isHost: false);
        await side.SetMicrophoneAsync(true);
        for (var i = 0; i < 100; i++)
            devices.Microphone!(SoundTests.Tone(i));
        await Task.Delay(100);
        gate.SetResult(true);
        await Task.Delay(100);
        Assert.InRange(sent, 10, 12);
    }

    [Fact]
    public async Task After_the_session_everything_is_closed()
    {
        var pair = new Pair();
        await pair.Controller.SetSoundAsync(true);
        await pair.Host.SetMicrophoneAsync(true);
        pair.HostDevices.MicrophoneProblem!("No microphone was found.");
        Assert.Equal("No microphone was found.", pair.Host.Problem);
        pair.Host.Dispose();
        pair.Host.Handle(new WantSound(true));
        await pair.Host.SetMicrophoneAsync(true);
        Assert.Null(pair.HostDevices.Microphone);
        Assert.Null(pair.HostDevices.System);
        Assert.Empty(pair.HostDevices.Speakers);
    }
}
