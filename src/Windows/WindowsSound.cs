using System.Runtime.InteropServices;
using DeskFerry.Core.Audio;
using DeskFerry.Core.Session;

namespace DeskFerry.Windows;

/// <summary>Microphone and speakers of this PC. Windows converts to and from the format of the device.</summary>
public sealed class WindowsSound : ISoundDevices
{
    private const int Play = 0, Record = 1; // the direction of a device
    private const int Everything = 0, Talking = 2; // the role of a device

    public IDisposable OpenMicrophone(Action<short[]> heard, Action<string> problem) =>
        new Stream("microphone", () => new Recorder(Record, Talking, channels: 1, heard), problem, "No microphone was found.",
            "Windows does not let DeskFerry use the microphone. Allow it for desktop apps in the Windows settings under Privacy, Microphone.");

    public IDisposable OpenSystemSound(Action<short[]> heard, Action<string> problem) =>
        new Stream("system sound", () => new Recorder(Play, Everything, channels: 2, heard), problem, "This PC has no speakers or headphones, so its sound cannot be shared.");

    public IDisposable OpenSpeaker(int channels, SoundFiller fill, Action<string> problem) =>
        new Stream("speaker", () => new Player(channels == 1 ? Talking : Everything, channels, fill), problem, "No speakers or headphones were found.");

    /// <summary>Keeps a device running on its own thread, and changes to another one when the user does.</summary>
    private sealed class Stream : IDisposable
    {
        private readonly ManualResetEvent _stop = new(false);
        private readonly Thread _thread;

        public Stream(string name, Func<Device> open, Action<string> problem, string missing, string? denied = null)
        {
            _thread = new Thread(() =>
            {
                var told = "";
                while (!_stop.WaitOne(0))
                {
                    var text = "";
                    try
                    {
                        using var device = open();
                        Tell("");
                        while (!_stop.WaitOne(10) && device.Work())
                        {
                        }

                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        text = denied ?? missing;
                    }
                    catch (Exception e) when (e is COMException or ArgumentException or InvalidCastException or NotImplementedException)
                    {
                        text = e.HResult == NotFound ? missing : $"Windows cannot use the {name} (0x{e.HResult:X8}).";
                    }

                    Tell(text);
                    _stop.WaitOne(1000);
                }

                void Tell(string text)
                {
                    if (text != told)
                        problem(told = text);
                }
            }) { IsBackground = true, Name = $"DeskFerry {name}" };
            _thread.Start();
        }

        public void Dispose()
        {
            _stop.Set();
            _thread.Join(500);
        }
    }

    private const int NotFound = unchecked((int)0x80070490);

    private abstract class Device : IDisposable
    {
        private static readonly TimeSpan LookForAnother = TimeSpan.FromSeconds(2);
        private readonly IMMDeviceEnumerator _devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("bcde0395-e52f-467c-8e3d-c4579291692e"))!)!;
        private readonly int _direction, _role;
        private readonly string _id;
        private DateTime _lookedAt = DateTime.UtcNow;

        protected IAudioClient2 Client { get; }
        protected int Channels { get; }

        protected Device(int direction, int role, int channels, bool isLoopback)
        {
            (_direction, _role, Channels) = (direction, role, channels);
            Marshal.ThrowExceptionForHR(_devices.GetDefaultAudioEndpoint(direction, role, out var device));
            device.GetId(out _id);
            device.Activate(typeof(IAudioClient2).GUID, 1, 0, out var client);
            Marshal.ReleaseComObject(device);
            Client = (IAudioClient2)client;

            // As in a call: other sounds get quieter, and many drivers remove the echo of the speakers.
            if (role == Talking)
                Client.SetClientProperties(new AUDIO_PROPERTIES { Size = Marshal.SizeOf<AUDIO_PROPERTIES>(), Category = 3 });
            var format = new WAVEFORMAT
            {
                Tag = 1, Channels = (short)channels, SamplesPerSecond = SoundFormat.SamplesPerSecond, BitsPerSample = 16,
                BlockAlign = (short)(channels * 2), BytesPerSecond = SoundFormat.SamplesPerSecond * channels * 2,
            };
            const uint convert = 0x80000000 | 0x08000000, loopback = 0x00020000;
            Client.Initialize(0, isLoopback ? convert | loopback : convert, TimeSpan.FromMilliseconds(100).Ticks, 0, format, 0);
        }

        /// <summary>Called every 10 ms. False when the user has chosen another device in Windows.</summary>
        public bool Work()
        {
            Move();
            if (DateTime.UtcNow - _lookedAt < LookForAnother)
                return true;
            _lookedAt = DateTime.UtcNow;
            Marshal.ThrowExceptionForHR(_devices.GetDefaultAudioEndpoint(_direction, _role, out var device));
            device.GetId(out var id);
            Marshal.ReleaseComObject(device);
            return id == _id;
        }

        protected abstract void Move();

        protected T Service<T>()
        {
            Client.GetService(typeof(T).GUID, out var service);
            return (T)service;
        }

        public virtual void Dispose()
        {
            try
            {
                Client.Stop();
            }
            catch (COMException)
            {
                // the device is gone
            }

            Marshal.ReleaseComObject(Client);
            Marshal.ReleaseComObject(_devices);
        }
    }

    private sealed class Recorder : Device
    {
        private readonly IAudioCaptureClient _capture;
        private readonly Action<short[]> _heard;
        private short[] _piece;
        private int _used;

        public Recorder(int direction, int role, int channels, Action<short[]> heard) : base(direction, role, channels, isLoopback: direction == Play)
        {
            _heard = heard;
            _piece = new short[SoundFormat.PieceSamples * channels];
            _capture = Service<IAudioCaptureClient>();
            Client.Start();
        }

        protected override void Move()
        {
            while (true)
            {
                _capture.GetNextPacketSize(out var frames);
                if (frames == 0)
                    return;
                _capture.GetBuffer(out var at, out frames, out var flags, out _, out _);
                var isSilent = (flags & 2) != 0;
                for (var left = frames * Channels; left > 0;)
                {
                    var count = Math.Min(left, _piece.Length - _used);
                    if (!isSilent)
                        Marshal.Copy(at + (frames * Channels - left) * 2, _piece, _used, count);
                    left -= count;
                    if ((_used += count) < _piece.Length)
                        continue;
                    _heard(_piece);
                    (_piece, _used) = (new short[_piece.Length], 0);
                }

                _capture.ReleaseBuffer(frames);
            }
        }

        public override void Dispose()
        {
            Marshal.ReleaseComObject(_capture);
            base.Dispose();
        }
    }

    private sealed class Player : Device
    {
        private readonly IAudioRenderClient _render;
        private readonly SoundFiller _fill;
        private readonly short[] _samples;

        public Player(int role, int channels, SoundFiller fill) : base(Play, role, channels, isLoopback: false)
        {
            _fill = fill;
            _render = Service<IAudioRenderClient>();
            Client.GetBufferSize(out var frames);
            _samples = new short[frames * channels];
            Client.Start();
        }

        protected override void Move()
        {
            // Never more than 40 ms ahead, so that the voice is not late.
            Client.GetCurrentPadding(out var waiting);
            var frames = Math.Min(_samples.Length / Channels, 2 * SoundFormat.PieceSamples) - waiting;
            if (frames <= 0)
                return;
            var samples = _samples.AsSpan(0, frames * Channels);
            _fill(samples);
            _render.GetBuffer(frames, out var at);
            Marshal.Copy(_samples, 0, at, samples.Length);
            _render.ReleaseBuffer(frames, 0);
        }

        public override void Dispose()
        {
            Marshal.ReleaseComObject(_render);
            base.Dispose();
        }
    }
}
