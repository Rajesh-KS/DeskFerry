using System.Runtime.InteropServices;

namespace DeskFerry.Windows;

/// <summary>The few parts of Media Foundation that the video needs. Methods named _03 and so on are not used; they keep the order.</summary>
internal static class MediaFoundation
{
    public const int NeedMoreInput = unchecked((int)0xC00D6D72), StreamChange = unchecked((int)0xC00D6D61);

    public static readonly Guid Encoder = new("6ca50344-051a-4ded-9779-a43305165e35"), Decoder = new("62ce7e72-4c71-4d20-b15d-452831a87d9d");
    public static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71"), Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid AverageBitRate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    public static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee"), RateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52"), GroupSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");

    private static readonly Lazy<bool> Started = new(() =>
    {
        try
        {
            return MFStartup(0x00020070, 1) >= 0;
        }
        catch (DllNotFoundException)
        {
            return false; // Windows N, or a server without it
        }
    });

    public static bool IsAvailable => Started.Value;

    public static IMFTransform Create(Guid codec) => (IMFTransform)Activator.CreateInstance(Type.GetTypeFromCLSID(codec, throwOnError: true)!)!;

    public static IMFMediaType NewType(Guid subType, int width, int height)
    {
        MFCreateMediaType(out var type);
        var values = (IMFAttributes)type;
        values.SetGUID(MajorType, Video);
        values.SetGUID(SubType, subType);
        values.SetUINT64(FrameSize, Pair(width, height));
        values.SetUINT64(PixelAspectRatio, Pair(1, 1));
        values.SetUINT32(InterlaceMode, 2); // whole pictures
        return type;
    }

    public static long Pair(int high, int low) => (long)high << 32 | (uint)low;

    public static IMFSample NewSample(int size)
    {
        MFCreateSample(out var sample);
        MFCreateMemoryBuffer(size, out var buffer);
        sample.AddBuffer(buffer);
        Marshal.ReleaseComObject(buffer);
        return sample;
    }

    public static void Fill(IMFSample sample, byte[] bytes)
    {
        sample.GetBufferByIndex(0, out var buffer);
        buffer.Lock(out var at, out _, out _);
        Marshal.Copy(bytes, 0, at, bytes.Length);
        buffer.Unlock();
        buffer.SetCurrentLength(bytes.Length);
        Marshal.ReleaseComObject(buffer);
    }

    public static byte[] Content(IMFSample sample)
    {
        sample.ConvertToContiguousBuffer(out var buffer);
        buffer.Lock(out var at, out _, out var length);
        var bytes = new byte[length];
        Marshal.Copy(at, bytes, 0, length);
        buffer.Unlock();
        Marshal.ReleaseComObject(buffer);
        return bytes;
    }

    /// <summary>The next result, or null if the codec wants more input first.</summary>
    public static byte[]? Take(IMFTransform codec, Action formatChanged)
    {
        while (true)
        {
            codec.GetOutputStreamInfo(0, out var info);
            var gives = (info.Flags & 0x100) != 0; // it brings its own samples
            var sample = gives ? null : NewSample(info.Size);
            var result = new OUTPUT_DATA_BUFFER { Sample = sample is null ? 0 : Marshal.GetComInterfaceForObject<IMFSample, IMFSample>(sample) };
            try
            {
                var code = codec.ProcessOutput(0, 1, ref result, out _);
                if (code == NeedMoreInput)
                    return null;
                if (code == StreamChange)
                {
                    formatChanged();
                    continue;
                }

                Marshal.ThrowExceptionForHR(code);
                if (sample is not null)
                    return Content(sample);
                var given = (IMFSample)Marshal.GetObjectForIUnknown(result.Sample);
                var bytes = Content(given);
                Marshal.ReleaseComObject(given);
                return bytes;
            }
            finally
            {
                if (result.Sample != 0)
                    Marshal.Release(result.Sample);
                if (result.Events != 0)
                    Marshal.Release(result.Events);
                if (sample is not null)
                    Marshal.ReleaseComObject(sample);
            }
        }
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFCreateMediaType(out IMFMediaType type);
    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFCreateSample(out IMFSample sample);
    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);
}

[StructLayout(LayoutKind.Sequential)]
internal struct OUTPUT_DATA_BUFFER { public int StreamId; public nint Sample; public int Status; public nint Events; }

[StructLayout(LayoutKind.Sequential)]
internal struct OUTPUT_STREAM_INFO { public int Flags, Size, Alignment; }

[ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFTransform
{
    void _03(); void _04(); void _05(); void _06();
    void GetOutputStreamInfo(int stream, out OUTPUT_STREAM_INFO info);
    void GetAttributes(out IMFAttributes attributes);
    void _09(); void _10(); void _11(); void _12(); void _13();
    [PreserveSig] int GetOutputAvailableType(int stream, int index, out IMFMediaType type);
    void SetInputType(int stream, IMFMediaType type, int flags);
    void SetOutputType(int stream, IMFMediaType type, int flags);
    void _17();
    void GetOutputCurrentType(int stream, out IMFMediaType type);
    void _19(); void _20(); void _21(); void _22();
    void ProcessMessage(int message, nint parameter);
    [PreserveSig] int ProcessInput(int stream, IMFSample sample, int flags);
    [PreserveSig] int ProcessOutput(int flags, int count, ref OUTPUT_DATA_BUFFER samples, out int status);
}

[ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFAttributes
{
    void _03(); void _04(); void _05(); void _06();
    [PreserveSig] int GetUINT32(in Guid key, out int value);
    [PreserveSig] int GetUINT64(in Guid key, out long value);
    void _09();
    [PreserveSig] int GetGUID(in Guid key, out Guid value);
    void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20();
    void SetUINT32(in Guid key, int value);
    void SetUINT64(in Guid key, long value);
    void _23();
    void SetGUID(in Guid key, in Guid value);
}

/// <summary>Its values are read and set as <see cref="IMFAttributes"/>.</summary>
[ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaType;

[ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSample
{
    void _03(); void _04(); void _05(); void _06(); void _07(); void _08(); void _09(); void _10(); void _11(); void _12();
    void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22();
    void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29(); void _30(); void _31(); void _32();
    void _33(); void _34(); void _35();
    void SetSampleTime(long time);
    void _37();
    void SetSampleDuration(long duration);
    void _39();
    void GetBufferByIndex(int index, out IMFMediaBuffer buffer);
    void ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
    void AddBuffer(IMFMediaBuffer buffer);
}

[ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaBuffer
{
    void Lock(out nint at, out int maxLength, out int length);
    void Unlock();
    void _05();
    void SetCurrentLength(int length);
}

[ComImport, Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICodecAPI
{
    void _03(); void _04(); void _05(); void _06(); void _07(); void _08();
    [PreserveSig] int SetValue(in Guid key, [In] ref object value);
}
