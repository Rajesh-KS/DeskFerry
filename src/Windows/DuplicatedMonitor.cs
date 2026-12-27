using System.Runtime.InteropServices;
using DeskFerry.Core.Screen;
using DeskFerry.Core.Session;
using static DeskFerry.Windows.Direct3D;

namespace DeskFerry.Windows;

/// <summary>
/// Gets the picture of one monitor from the graphics card. Windows also tells whether anything
/// changed, so a still screen costs almost nothing.
/// </summary>
internal sealed class DuplicatedMonitor : IDisposable
{
    private readonly List<object> _objects = [];
    private readonly ID3D11DeviceContext _context;
    private readonly ID3D11Texture2D _copy;
    private readonly IDXGIOutputDuplication _duplication;
    private bool _hasPicture;

    /// <exception cref="COMException">This monitor cannot be copied this way, for example because it is rotated.</exception>
    public DuplicatedMonitor(MonitorInfo monitor)
    {
        try
        {
            CreateDXGIFactory1(typeof(IDXGIFactory1).GUID, out var factory);
            _objects.Add(factory);
            var (adapter, output) = Find(factory, monitor);
            D3D11CreateDevice(adapter, 0, 0, 0, 0, 0, 7, out var device, out _, out _context);
            _objects.Add(device);
            _objects.Add(_context);
            Marshal.ThrowExceptionForHR(output.DuplicateOutput(device, out _duplication));
            _objects.Add(_duplication);
            _duplication.GetDesc(out var desc);
            if (desc.Width != monitor.Width || desc.Height != monitor.Height || desc.Format != Bgra)
                throw new COMException("Another size or format than expected.");
            device.CreateTexture2D(new TEXTURE2D_DESC
            {
                Width = desc.Width, Height = desc.Height, MipLevels = 1, ArraySize = 1, Format = Bgra, SampleCount = 1,
                Usage = 3, CpuAccess = 0x20000, // a copy that the processor can read
            }, 0, out _copy);
            _objects.Add(_copy);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>False if nothing changed since the last time. Then <paramref name="into"/> is not touched.</summary>
    /// <exception cref="COMException">Windows took the access away, for example for another resolution. Create a new one.</exception>
    public bool Capture(Picture into, bool alsoForMouse)
    {
        // The very first picture can need a moment.
        var code = _duplication.AcquireNextFrame(_hasPicture ? 0 : 500, out var info, out var resource);
        if (code == WaitTimeout && _hasPicture)
            return false;
        Marshal.ThrowExceptionForHR(code);
        try
        {
            var isNew = info.LastPresentTime != 0 || !_hasPicture;
            if (isNew)
                _context.CopyResource(_copy, (ID3D11Texture2D)resource!);
            _hasPicture = true;
            if (!isNew && !(alsoForMouse && info.LastMouseUpdateTime != 0))
                return false;
        }
        finally
        {
            if (resource is not null)
                Marshal.ReleaseComObject(resource);
            _duplication.ReleaseFrame();
        }

        _context.Map(_copy, 0, 1, 0, out var mapped);
        for (var row = 0; row < into.Height; row++)
            Marshal.Copy(mapped.At + (nint)row * mapped.RowPitch, into.Pixels, row * into.Stride, into.Stride);
        _context.Unmap(_copy, 0);
        return true;
    }

    public void Dispose()
    {
        foreach (var item in Enumerable.Reverse(_objects))
            Marshal.ReleaseComObject(item);
        _objects.Clear();
    }

    private (IDXGIAdapter1, IDXGIOutput1) Find(IDXGIFactory1 factory, MonitorInfo monitor)
    {
        for (var a = 0; factory.EnumAdapters1(a, out var adapter) >= 0; a++)
        {
            _objects.Add(adapter);
            for (var o = 0; adapter.EnumOutputs(o, out var output) >= 0; o++)
            {
                _objects.Add(output);
                output.GetDesc(out var desc);
                var at = desc.DesktopCoordinates;
                if (at.Left == monitor.X && at.Top == monitor.Y && at.Right - at.Left == monitor.Width && at.Bottom - at.Top == monitor.Height && desc.Rotation <= 1)
                    return (adapter, output);
            }
        }

        throw new COMException("No graphics card shows this monitor.");
    }
}
