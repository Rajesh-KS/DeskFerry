using System.Diagnostics;
using System.Threading.Channels;
using DeskFerry.Core.Session;

namespace DeskFerry.Core.Audio;

/// <summary>Voice in both directions and the sound of the host PC, for one session.</summary>
/// <remarks>The microphone is off at the start, and only the user of this PC can turn it on.</remarks>
public sealed class SessionSound : IDisposable
{
    /// <summary>200 ms. If the network is slower than that, old sound is worth nothing.</summary>
    private const int MostWaiting = 10;

    /// <summary>The speakers of the host also play the voice of the controller. He must not get it back.</summary>
    private static readonly TimeSpan VoiceEnds = TimeSpan.FromMilliseconds(300);

    private readonly ISoundDevices _devices;
    private readonly Func<SessionMessage, ValueTask<bool>> _send;
    private readonly Func<Permissions> _allowed;
    private readonly bool _isHost;
    private readonly Lock _lock = new();
    private readonly Channel<SessionMessage> _waiting = Channel.CreateBounded<SessionMessage>(
        new BoundedChannelOptions(MostWaiting) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly SoundBuffer _voice = new(SoundFormat.SamplesPerSecond / 1000);
    private readonly SoundBuffer _sound = new(SoundFormat.SamplesPerSecond / 1000 * 2);
    private readonly SoundDecoder _voiceDecoder = new(1);
    private readonly SoundDecoder _soundDecoder = new(2);
    private IDisposable? _microphone, _systemSound, _voiceSpeaker, _soundSpeaker;
    private string _microphoneProblem = "", _speakerProblem = "", _systemSoundProblem = "";
    private long _voiceAt;
    private bool _isOver;

    public SessionSound(ISoundDevices devices, Func<SessionMessage, ValueTask<bool>> send, Func<Permissions> allowed, bool isHost)
    {
        _devices = devices;
        _send = send;
        _allowed = allowed;
        _isHost = isHost;
        _ = Task.Run(SendAsync);
    }

    /// <summary>One of the properties below changed. Can come from any thread.</summary>
    public event Action? Changed;

    public bool IsMicrophoneOn { get; private set; }
    public bool IsTheirMicrophoneOn { get; private set; }

    /// <summary>Controller: the sound of the host is wanted. Host: the controller listens to this PC.</summary>
    public bool IsSoundOn { get; private set; }

    /// <summary>For the user, or empty.</summary>
    public string Problem => _microphoneProblem.Length > 0 ? _microphoneProblem : _speakerProblem.Length > 0 ? _speakerProblem : _systemSoundProblem;

    public async Task SetMicrophoneAsync(bool isOn)
    {
        lock (_lock)
        {
            isOn &= _allowed().HasFlag(Permissions.Voice) && !_isOver;
            if (isOn == IsMicrophoneOn)
                return;
            IsMicrophoneOn = isOn;
            Close(ref _microphone);
            _microphoneProblem = "";
            if (isOn)
            {
                var encoder = new SoundEncoder(1);
                _microphone = _devices.OpenMicrophone(piece => Queue(encoder.Encode(piece), p => new Voice(p)), text => Report(ref _microphoneProblem, text));
            }
        }

        Changed?.Invoke();
        await _send(new MicState(isOn));
    }

    /// <summary>Controller only.</summary>
    public async Task SetSoundAsync(bool isOn)
    {
        lock (_lock)
        {
            isOn &= _allowed().HasFlag(Permissions.SystemSound);
            if (_isHost || _isOver || isOn == IsSoundOn)
                return;
            IsSoundOn = isOn;
            if (!isOn)
                Close(ref _soundSpeaker);
        }

        Changed?.Invoke();
        await _send(new WantSound(isOn));
    }

    /// <summary>The permissions changed: turn off what is not allowed any more.</summary>
    public async Task CheckAsync()
    {
        if (!_allowed().HasFlag(Permissions.Voice))
        {
            await SetMicrophoneAsync(false);
            lock (_lock)
                Close(ref _voiceSpeaker);
        }

        if (!_allowed().HasFlag(Permissions.SystemSound))
        {
            if (_isHost)
                ShareSound(false);
            else
                await SetSoundAsync(false);
        }
    }

    /// <summary>Call this for one message at a time, in the order of arrival.</summary>
    /// <exception cref="Protocol.ProtocolException">The other PC sent something broken. End the session.</exception>
    public void Handle(SessionMessage message)
    {
        switch (message)
        {
            case Voice voice when _allowed().HasFlag(Permissions.Voice):
                _voice.Write(_voiceDecoder.Decode(voice.Packet));
                Interlocked.Exchange(ref _voiceAt, Stopwatch.GetTimestamp());
                lock (_lock)
                    if (!_isOver)
                        _voiceSpeaker ??= _devices.OpenSpeaker(1, _voice.Read, text => Report(ref _speakerProblem, text));
                break;
            case PcSound sound when !_isHost && IsSoundOn && _allowed().HasFlag(Permissions.SystemSound):
                _sound.Write(_soundDecoder.Decode(sound.Packet));
                lock (_lock)
                    if (!_isOver && IsSoundOn)
                        _soundSpeaker ??= _devices.OpenSpeaker(2, _sound.Read, text => Report(ref _speakerProblem, text));
                break;
            case MicState state:
                IsTheirMicrophoneOn = state.IsOn && _allowed().HasFlag(Permissions.Voice);
                Changed?.Invoke();
                break;
            case WantSound want when _isHost:
                ShareSound(want.IsOn && _allowed().HasFlag(Permissions.SystemSound));
                break;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _isOver = true;
            IsMicrophoneOn = IsSoundOn = false;
            Close(ref _microphone);
            Close(ref _systemSound);
            Close(ref _voiceSpeaker);
            Close(ref _soundSpeaker);
        }

        _waiting.Writer.TryComplete();
    }

    private void ShareSound(bool isOn)
    {
        lock (_lock)
        {
            if (_isOver || isOn == IsSoundOn)
                return;
            IsSoundOn = isOn;
            Close(ref _systemSound);
            _systemSoundProblem = "";
            if (isOn)
            {
                var encoder = new SoundEncoder(2);
                _systemSound = _devices.OpenSystemSound(piece =>
                {
                    if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _voiceAt)) > VoiceEnds)
                        Queue(encoder.Encode(piece), p => new PcSound(p));
                }, text => Report(ref _systemSoundProblem, text));
            }
        }

        Changed?.Invoke();
    }

    private void Queue(byte[]? packet, Func<byte[], SessionMessage> message)
    {
        if (packet is not null)
            _waiting.Writer.TryWrite(message(packet));
    }

    private async Task SendAsync()
    {
        await foreach (var message in _waiting.Reader.ReadAllAsync())
            if (!await _send(message))
                return;
    }

    private void Report(ref string problem, string text)
    {
        problem = text;
        Changed?.Invoke();
    }

    private static void Close(ref IDisposable? stream)
    {
        stream?.Dispose();
        stream = null;
    }
}
