using System.Runtime.InteropServices;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;
using static DeskFerry.Windows.MediaFoundation;

namespace DeskFerry.Windows;

/// <summary>H.264 with the encoder and decoder that are part of Windows. They use the processor, so they work on every PC.</summary>
public sealed class H264Codec : IVideoCodec
{
    public bool IsAvailable => _works.Value;

    private readonly Lazy<bool> _works = new(() =>
    {
        if (!MediaFoundation.IsAvailable)
            return false;
        try
        {
            Marshal.ReleaseComObject(Create(Encoder));
            Marshal.ReleaseComObject(Create(Decoder));
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    });

    public IVideoEncoder OpenEncoder(int width, int height, int bitsPerSecond) => Try(() => new H264Encoder(width, height, bitsPerSecond));

    public IVideoDecoder OpenDecoder(int width, int height) => Try(() => new H264Decoder(width, height));

    private static T Try<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException)
        {
            throw new NotSupportedException("Windows cannot do this video.", e);
        }
    }

    private sealed class H264Encoder : IVideoEncoder
    {
        private const int FramesPerSecond = 30;
        private const int CommonProfile = 77; // main
        private readonly IMFTransform _codec = Create(Encoder);
        private readonly IMFSample _input;
        private int _bitsPerSecond;

        public H264Encoder(int width, int height, int bitsPerSecond)
        {
            _bitsPerSecond = bitsPerSecond;
            Set(LowLatency, true); // one picture in, one out
            Set(RateControl, 0u); // constant
            Set(MeanBitRate, (uint)bitsPerSecond);
            Set(GroupSize, 100_000u); // nothing gets lost on the way, so whole pictures are only needed at the start

            var output = NewType(H264, width, height);
            ((IMFAttributes)output).SetUINT64(FrameRate, Pair(FramesPerSecond, 1));
            ((IMFAttributes)output).SetUINT32(AverageBitRate, bitsPerSecond);
            ((IMFAttributes)output).SetUINT32(Profile, CommonProfile);
            _codec.SetOutputType(0, output, 0);

            var input = NewType(Nv12, width, height);
            ((IMFAttributes)input).SetUINT64(FrameRate, Pair(FramesPerSecond, 1));
            _codec.SetInputType(0, input, 0);
            _codec.ProcessMessage(0x10000000, 0); // begin streaming
            _input = NewSample(width * height * 3 / 2);
        }

        public int BitsPerSecond
        {
            set
            {
                if (value != _bitsPerSecond)
                    Set(MeanBitRate, (uint)value);
                _bitsPerSecond = value;
            }
        }

        public byte[] Encode(byte[] nv12, TimeSpan time) => Try(() =>
        {
            Fill(_input, nv12);
            _input.SetSampleTime(time.Ticks);
            _input.SetSampleDuration(TimeSpan.TicksPerSecond / FramesPerSecond);
            Marshal.ThrowExceptionForHR(_codec.ProcessInput(0, _input, 0));
            return Take(_codec, () => { }) ?? throw new COMException("The encoder keeps the picture.");
        });

        public void Dispose()
        {
            Marshal.ReleaseComObject(_input);
            Marshal.ReleaseComObject(_codec);
        }

        private void Set(Guid key, object value) => ((ICodecAPI)_codec).SetValue(key, ref value);
    }

    private sealed class H264Decoder : IVideoDecoder
    {
        private readonly IMFTransform _codec = Create(Decoder);
        private readonly int _width;
        private readonly int _height;
        private int _stride;
        private int _columns;
        private int _rows;

        public H264Decoder(int width, int height)
        {
            (_width, _height) = (width, height);
            _codec.GetAttributes(out var attributes);
            attributes.SetUINT32(LowLatency, 1);
            _codec.SetInputType(0, NewType(H264, width, height), 0);
            ChooseFormat();
            _codec.ProcessMessage(0x10000000, 0);
        }

        public byte[] Decode(byte[] frame)
        {
            try
            {
                if (frame.Length == 0)
                    throw new ProtocolException("An empty video picture.");
                var sample = NewSample(frame.Length);
                Fill(sample, frame);
                var code = _codec.ProcessInput(0, sample, 0);
                Marshal.ReleaseComObject(sample);
                Marshal.ThrowExceptionForHR(code);
                return Cut(Take(_codec, ChooseFormat) ?? throw new ProtocolException("The video picture is not complete."));
            }
            catch (COMException)
            {
                throw new ProtocolException("Not a video picture.");
            }
        }

        public void Dispose() => Marshal.ReleaseComObject(_codec);

        private void ChooseFormat()
        {
            for (var index = 0; _codec.GetOutputAvailableType(0, index, out var type) >= 0; index++)
            {
                var values = (IMFAttributes)type;
                if (values.GetGUID(SubType, out var format) < 0 || format != Nv12)
                    continue;
                _codec.SetOutputType(0, type, 0);
                values.GetUINT64(FrameSize, out var size);
                (_columns, _rows) = ((int)(size >> 32), (int)size);
                _stride = _columns;
                if (values.GetUINT32(DefaultStride, out var stride) >= 0 && stride > 0)
                    _stride = stride;
                return;
            }

            throw new COMException("No format that we can show.");
        }

        /// <summary>The codec works with multiples of 16, so there can be a border at the right and at the bottom.</summary>
        private byte[] Cut(byte[] picture)
        {
            if (_columns < _width || _columns >= _width + 16 || _rows < _height || _rows >= _height + 16 || picture.Length < _stride * _rows * 3 / 2)
                throw new ProtocolException("A video picture with the wrong size.");
            if (_stride == _width && _rows == _height)
                return picture;
            var cut = new byte[_width * _height * 3 / 2];
            for (var row = 0; row < _height * 3 / 2; row++)
                picture.AsSpan((row < _height ? row : row - _height + _rows) * _stride, _width).CopyTo(cut.AsSpan(row * _width));
            return cut;
        }
    }
}
