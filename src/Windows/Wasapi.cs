using System.Runtime.InteropServices;

namespace DeskFerry.Windows;

// The few parts of the Windows audio API that are needed. Methods named _03 and so on are not used; they keep the order.

[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal struct WAVEFORMAT { public short Tag, Channels; public int SamplesPerSecond, BytesPerSecond; public short BlockAlign, BitsPerSample, Extra; }

[StructLayout(LayoutKind.Sequential)]
internal struct AUDIO_PROPERTIES { public int Size, IsOffload, Category, Options; }

[ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    void _03();
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
}

[ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(in Guid id, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object client);
    void _04();
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("726778cd-f60a-4eda-82de-e47610cd78aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient2
{
    void Initialize(int shareMode, uint flags, long duration, long period, in WAVEFORMAT format, nint session);
    void GetBufferSize(out int frames);
    void _05();
    void GetCurrentPadding(out int frames);
    void _07(); void _08(); void _09();
    void Start();
    void Stop();
    void _12(); void _13();
    void GetService(in Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    void _15();
    void SetClientProperties(in AUDIO_PROPERTIES properties);
}

[ComImport, Guid("f294acfc-3146-4483-a7bf-addca7c260e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClient
{
    void GetBuffer(int frames, out nint at);
    void ReleaseBuffer(int frames, int flags);
}

[ComImport, Guid("c8adbd64-e71e-48a0-a4de-185c395cd317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    void GetBuffer(out nint at, out int frames, out int flags, out long position, out long time);
    void ReleaseBuffer(int frames);
    void GetNextPacketSize(out int frames);
}
