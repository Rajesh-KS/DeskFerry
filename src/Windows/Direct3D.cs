using System.Runtime.InteropServices;

namespace DeskFerry.Windows;

/// <summary>The few parts of Direct3D 11 that copying the screen needs. Methods named _03 and so on are not used; they keep the order.</summary>
internal static class Direct3D
{
    public const int WaitTimeout = unchecked((int)0x887A0027), AccessLost = unchecked((int)0x887A0026), AccessDenied = unchecked((int)0x80070005);
    public const int Bgra = 87;

    [DllImport("dxgi.dll", PreserveSig = false)]
    public static extern void CreateDXGIFactory1(in Guid id, out IDXGIFactory1 factory);

    [DllImport("d3d11.dll", PreserveSig = false)]
    public static extern void D3D11CreateDevice(IDXGIAdapter1 adapter, int driverType, nint software, int flags, nint levels, int levelCount, int sdkVersion,
        out ID3D11Device device, out int level, out ID3D11DeviceContext context);
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct OUTPUT_DESC
{
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    public Native.RECT DesktopCoordinates;
    public int AttachedToDesktop, Rotation;
    public nint Monitor;
}

[StructLayout(LayoutKind.Sequential)]
internal struct OUTDUPL_DESC { public int Width, Height, RefreshNumerator, RefreshDenominator, Format, ScanlineOrdering, Scaling, Rotation, InSystemMemory; }

[StructLayout(LayoutKind.Sequential)]
internal struct OUTDUPL_FRAME_INFO
{
    public long LastPresentTime, LastMouseUpdateTime;
    public int AccumulatedFrames, RectsCoalesced, ProtectedContentMaskedOut, PointerX, PointerY, PointerVisible, TotalMetadataBufferSize, PointerShapeBufferSize;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TEXTURE2D_DESC { public int Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, Misc; }

[StructLayout(LayoutKind.Sequential)]
internal struct MAPPED { public nint At; public int RowPitch, DepthPitch; }

[ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDXGIFactory1
{
    void _03(); void _04(); void _05(); void _06(); void _07(); void _08(); void _09(); void _10(); void _11();
    [PreserveSig] int EnumAdapters1(int index, out IDXGIAdapter1 adapter);
}

[ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDXGIAdapter1
{
    void _03(); void _04(); void _05(); void _06();
    [PreserveSig] int EnumOutputs(int index, out IDXGIOutput1 output);
}

[ComImport, Guid("00cddea8-939b-4b83-a340-a685226666cc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDXGIOutput1
{
    void _03(); void _04(); void _05(); void _06();
    void GetDesc(out OUTPUT_DESC desc);
    void _08(); void _09(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18();
    void _19(); void _20(); void _21();
    [PreserveSig] int DuplicateOutput([MarshalAs(UnmanagedType.IUnknown)] object device, out IDXGIOutputDuplication duplication);
}

[ComImport, Guid("191cfac3-a341-470d-b26e-a864f428319c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDXGIOutputDuplication
{
    void _03(); void _04(); void _05(); void _06();
    [PreserveSig] void GetDesc(out OUTDUPL_DESC desc);
    [PreserveSig] int AcquireNextFrame(int milliseconds, out OUTDUPL_FRAME_INFO info, [MarshalAs(UnmanagedType.IUnknown)] out object? resource);
    void _09(); void _10(); void _11(); void _12(); void _13();
    [PreserveSig] int ReleaseFrame();
}

[ComImport, Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ID3D11Texture2D;

[ComImport, Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ID3D11Device
{
    void _03(); void _04();
    void CreateTexture2D(in TEXTURE2D_DESC desc, nint data, out ID3D11Texture2D texture);
}

[ComImport, Guid("c0bfa96c-e089-44fb-8eaf-26f8796190da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ID3D11DeviceContext
{
    void _03(); void _04(); void _05(); void _06(); void _07(); void _08(); void _09(); void _10(); void _11(); void _12(); void _13();
    void Map(ID3D11Texture2D texture, int part, int kind, int flags, out MAPPED mapped);
    [PreserveSig] void Unmap(ID3D11Texture2D texture, int part);
    void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26();
    void _27(); void _28(); void _29(); void _30(); void _31(); void _32(); void _33(); void _34(); void _35(); void _36(); void _37();
    void _38(); void _39(); void _40(); void _41(); void _42(); void _43(); void _44(); void _45(); void _46();
    [PreserveSig] void CopyResource(ID3D11Texture2D to, ID3D11Texture2D from);
}
