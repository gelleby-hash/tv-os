using System.Runtime.InteropServices;
using TvLauncher.Apps;

namespace TvLauncher.Diagnostics;

/// <summary>A screen copy that failed, with why.</summary>
public sealed class ScreenCopyException(string message) : Exception(message);

/// <summary>Calls by vtable slot for the few COM methods (DXGI, Direct3D 11, the capture interop) the screen copiers use.</summary>
internal static unsafe class Com
{
    public static void* Slot(IntPtr obj, int slot) => (*(void***)obj)[slot];

    /// <summary>The interface, or zero if the object has none.</summary>
    public static IntPtr Query(IntPtr obj, Guid iid) => Marshal.QueryInterface(obj, in iid, out var result) < 0 ? IntPtr.Zero : result;

    public static void Release(ref IntPtr obj)
    {
        if (obj != IntPtr.Zero)
            Marshal.Release(obj);
        obj = IntPtr.Zero;
    }

    public static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new ScreenCopyException($"{what} failed (0x{hr:X8})");
    }
}

/// <summary>
/// The DXGI output that shows a monitor, held with the adapter that drives it, and what a copy needs to know of it:
/// its size, whether Windows runs it in HDR, and its SDR white level.
/// </summary>
internal sealed unsafe class ScreenOutput : IDisposable
{
    // Used when an HDR screen's SDR white level cannot be read: Windows' level at its default setting is not
    // documented, so this only keeps the numbers in range (named in the description when used).
    private const double FallbackWhiteNits = 200;
    private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    private const int ColorSpaceHdr10 = 12; // DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020
    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IID_IDXGIOutput6 = new("068346e8-aaec-4b84-add7-137f513f77a1");

    private IntPtr _adapter, _output;

    private ScreenOutput(IntPtr monitor, IntPtr adapter, IntPtr output, in OUTPUT_DESC desc)
    {
        Monitor = monitor;
        _adapter = adapter;
        _output = output;
        fixed (char* name = desc.DeviceName)
            Name = new string(name);
        Left = desc.Left;
        Top = desc.Top;
        Width = desc.Right - desc.Left;
        Height = desc.Bottom - desc.Top;
        var output6 = Com.Query(output, IID_IDXGIOutput6);
        if (output6 != IntPtr.Zero)
        {
            OUTPUT_DESC1 desc1;
            if (((delegate* unmanaged[Stdcall]<IntPtr, OUTPUT_DESC1*, int>)Com.Slot(output6, 27))(output6, &desc1) >= 0)
                Hdr = desc1.ColorSpace == ColorSpaceHdr10;
            Com.Release(ref output6);
        }
        SdrWhiteNits = Hdr ? DisplayProbe.SdrWhiteNits(Name) : null;
        var adapterDesc = stackalloc byte[320];
        AdapterName = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Com.Slot(adapter, 10))(adapter, adapterDesc) >= 0
            ? new string((char*)adapterDesc).Trim()
            : "adapter not named";
    }

    public IntPtr Monitor { get; }
    /// <summary>IDXGIAdapter1.</summary>
    public IntPtr Adapter => _adapter;
    /// <summary>IDXGIOutput.</summary>
    public IntPtr Output => _output;
    public string Name { get; }
    public int Left { get; }
    public int Top { get; }
    public int Width { get; }
    public int Height { get; }
    public bool Hdr { get; }
    public double? SdrWhiteNits { get; }
    public string AdapterName { get; }

    /// <summary>The value SDR white has in a 16-bit float copy (scRGB, 1.0 is 80 nits): 1 on an SDR screen.</summary>
    public double SdrWhite => Hdr ? (SdrWhiteNits ?? FallbackWhiteNits) / 80 : 1;

    public string Describe() => $"{Name} {Width}x{Height} at {Left},{Top}, "
        + (Hdr ? SdrWhiteNits is { } nits ? $"HDR, SDR white {nits:0} nits" : $"HDR, SDR white not read (taken as {FallbackWhiteNits:0} nits)" : "SDR")
        + ", " + AdapterName;

    /// <summary>The monitor the window is on; with no window, the one at 0,0, where the launcher's window opens.</summary>
    public static IntPtr MonitorOf(IntPtr window) =>
        window == IntPtr.Zero ? MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY) : MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);

    public static ScreenOutput Find(IntPtr monitor)
    {
        IntPtr factory;
        Com.Check(CreateDXGIFactory1(IID_IDXGIFactory1, &factory), "CreateDXGIFactory1");
        try
        {
            for (uint a = 0; ; a++)
            {
                IntPtr adapter;
                var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Slot(factory, 12))(factory, a, &adapter);
                if (hr == DXGI_ERROR_NOT_FOUND)
                    break;
                Com.Check(hr, "EnumAdapters1");
                for (uint o = 0; ; o++)
                {
                    IntPtr output;
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Slot(adapter, 7))(adapter, o, &output);
                    if (hr == DXGI_ERROR_NOT_FOUND)
                        break;
                    Com.Check(hr, "EnumOutputs");
                    OUTPUT_DESC desc;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, OUTPUT_DESC*, int>)Com.Slot(output, 7))(output, &desc) >= 0 && desc.Monitor == monitor)
                        return new ScreenOutput(monitor, adapter, output, desc);
                    Com.Release(ref output);
                }
                Com.Release(ref adapter);
            }
        }
        finally
        {
            Com.Release(ref factory);
        }
        throw new ScreenCopyException("the launcher's screen is on no graphics output");
    }

    public void Dispose()
    {
        Com.Release(ref _output);
        Com.Release(ref _adapter);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop, Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OUTPUT_DESC1
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop, Rotation;
        public IntPtr Monitor;
        public uint BitsPerColor;
        public int ColorSpace;
        public fixed float Primaries[8];
        public float MinLuminance, MaxLuminance, MaxFullFrameLuminance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, IntPtr* factory);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
}

/// <summary>
/// A Direct3D 11 device on the screen's adapter that shrinks a full-size copy on the graphics card before any of it
/// is read: the copy goes into a texture with mipmaps, the card makes the smaller levels (each pixel the average of
/// four), and only the smallest level at least 320 x 180 is read back (480 x 270 at 3840 x 2160), so the processor
/// never touches the full picture.
/// </summary>
internal sealed unsafe class ScreenShrink : IDisposable
{
    public const uint FormatHalfFloat = 10; // DXGI_FORMAT_R16G16B16A16_FLOAT
    public const uint FormatBgra8 = 87; // DXGI_FORMAT_B8G8R8A8_UNORM

    private IntPtr _device, _context, _mip, _view, _staging;
    private uint _width, _height, _format, _smallWidth, _smallHeight;

    public ScreenShrink(IntPtr adapter)
    {
        IntPtr device, context;
        int level;
        // D3D_DRIVER_TYPE_UNKNOWN with an adapter; BGRA support, which the capture interop needs.
        Com.Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, null, 0, 7, &device, &level, &context), "D3D11CreateDevice");
        _device = device;
        _context = context;
    }

    /// <summary>ID3D11Device.</summary>
    public IntPtr Device => _device;

    /// <summary>The mipmap level read back (0 is full size).</summary>
    public int Level { get; private set; }

    public string Format => FormatName(_format);

    public static string FormatName(uint format) => format switch
    {
        FormatHalfFloat => "R16G16B16A16_FLOAT",
        FormatBgra8 => "B8G8R8A8_UNORM",
        _ => "format " + format,
    };

    /// <summary>The smallest mipmap level of a width x height picture that is still at least 320 x 180.</summary>
    public static int LevelFor(uint width, uint height)
    {
        var level = 0;
        while ((width >> (level + 1)) >= ScreenImage.ThumbnailWidth && (height >> (level + 1)) >= ScreenImage.ThumbnailHeight)
            level++;
        return level;
    }

    /// <summary>
    /// Shrinks <paramref name="texture"/> (an ID3D11Texture2D on this device's adapter) and reads it back.
    /// <paramref name="sdrWhite"/> as for <see cref="ScreenImage.FromHalfFloat"/>.
    /// </summary>
    public ScreenImage Shrink(IntPtr texture, double sdrWhite)
    {
        TEXTURE2D_DESC desc;
        ((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void>)Com.Slot(texture, 10))(texture, &desc);
        if (desc.Width != _width || desc.Height != _height || desc.Format != _format)
            Prepare(desc);
        var copy = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, void*, void>)Com.Slot(_context, 46);
        copy(_context, _mip, 0, 0, 0, 0, texture, 0, null);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.Slot(_context, 54))(_context, _view);
        copy(_context, _staging, 0, 0, 0, 0, _mip, (uint)Level, null);
        MAPPED_SUBRESOURCE mapped;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MAPPED_SUBRESOURCE*, int>)Com.Slot(_context, 14))(_context, _staging, 0, 1, 0, &mapped), "Map");
        try
        {
            var data = new ReadOnlySpan<byte>(mapped.Data, (int)(mapped.RowPitch * _smallHeight));
            return _format == FormatHalfFloat
                ? ScreenImage.FromHalfFloat(data, (int)_smallWidth, (int)_smallHeight, (int)mapped.RowPitch, sdrWhite)
                : ScreenImage.FromBgra8(data, (int)_smallWidth, (int)_smallHeight, (int)mapped.RowPitch);
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.Slot(_context, 15))(_context, _staging, 0);
        }
    }

    private void Prepare(in TEXTURE2D_DESC source)
    {
        if (source.Format is not (FormatHalfFloat or FormatBgra8))
            throw new ScreenCopyException("the copy came in " + FormatName(source.Format) + ", which is not read");
        DropTextures();
        _width = source.Width;
        _height = source.Height;
        _format = source.Format;
        Level = LevelFor(_width, _height);
        _smallWidth = Math.Max(1, _width >> Level);
        _smallHeight = Math.Max(1, _height >> Level);

        var create = (delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void*, IntPtr*, int>)Com.Slot(_device, 5);
        // Render target and shader resource with GENERATE_MIPS, default usage: what GenerateMips asks for.
        var mipDesc = new TEXTURE2D_DESC
        {
            Width = _width, Height = _height, MipLevels = (uint)Level + 1, ArraySize = 1, Format = _format,
            SampleCount = 1, Usage = 0, BindFlags = 0x20 | 0x8, MiscFlags = 0x1,
        };
        IntPtr mip, view, staging;
        Com.Check(create(_device, &mipDesc, null, &mip), "CreateTexture2D (mipmaps)");
        _mip = mip;
        Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, IntPtr*, int>)Com.Slot(_device, 7))(_device, _mip, null, &view), "CreateShaderResourceView");
        _view = view;
        var stagingDesc = new TEXTURE2D_DESC
        {
            Width = _smallWidth, Height = _smallHeight, MipLevels = 1, ArraySize = 1, Format = _format,
            SampleCount = 1, Usage = 3, CpuAccessFlags = 0x20000,
        };
        Com.Check(create(_device, &stagingDesc, null, &staging), "CreateTexture2D (read back)");
        _staging = staging;
    }

    private void DropTextures()
    {
        Com.Release(ref _staging);
        Com.Release(ref _view);
        Com.Release(ref _mip);
        _width = _height = _format = 0;
    }

    public void Dispose()
    {
        DropTextures();
        Com.Release(ref _context);
        Com.Release(ref _device);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MAPPED_SUBRESOURCE
    {
        public void* Data;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        int* featureLevels, uint featureLevelCount, uint sdkVersion, IntPtr* device, int* featureLevel, IntPtr* context);
}
