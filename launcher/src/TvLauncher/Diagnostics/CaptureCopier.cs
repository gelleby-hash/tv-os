using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace TvLauncher.Diagnostics;

/// <summary>
/// Copies the screen with Windows.Graphics.Capture, in 16-bit float so an HDR desktop comes as it is composed. The
/// capture runs all the time: Windows delivers a picture each time the screen changes (at most every
/// <see cref="MinUpdateInterval"/> where Windows allows a limit), the newest is kept, and a copy measures it; with no
/// new picture since the last copy, nothing has changed and the last one is measured again. The pointer is left out,
/// and so is the yellow border Windows draws round a captured screen where Windows allows it (Windows 11).
/// </summary>
internal sealed unsafe class CaptureCopier : IScreenCopier
{
    public static readonly TimeSpan MinUpdateInterval = TimeSpan.FromMilliseconds(100);
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid IID_IGraphicsCaptureSession3 = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");
    private static readonly Guid IID_IGraphicsCaptureSession5 = new("67c0ea62-1f85-5061-925a-239be0ac09cb");
    private static readonly Guid IID_IGraphicsCaptureAccessStatics = new("743ed370-06ec-5040-a58a-901f0f757095");
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private readonly object _gate = new();
    private ScreenOutput? _output;
    private ScreenShrink? _shrink;
    private IDirect3DDevice? _device;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private Direct3D11CaptureFrame? _newest;
    private ScreenImage? _last;
    private volatile bool _closed;

    public string Description { get; private set; } = "graphics capture, no copy yet";

    internal int NewPictures { get; private set; }
    internal int SamePictures { get; private set; }
    /// <summary>Pictures Windows delivered, kept or not.</summary>
    internal int Delivered;
    /// <summary>How the border and the update limit went: "off", "on", or why not.</summary>
    internal string Border { get; private set; } = "not set";
    internal string UpdateLimit { get; private set; } = "not set";
    public int Restarts { get; private set; }
    private bool _started;

    public ScreenSample? Copy(IntPtr window, string? thumbnailPath)
    {
        var watch = Stopwatch.StartNew();
        var monitor = ScreenOutput.MonitorOf(window);
        if (_output?.Monitor != monitor || _closed)
            Start(monitor);
        if (Next() is not { } image)
            return null;
        var (average, brightest) = image.Brightness();
        if (thumbnailPath is not null)
            image.SaveThumbnail(thumbnailPath);
        return new ScreenSample(DateTime.UtcNow, average, brightest, watch.Elapsed.TotalMilliseconds);
    }

    // Null while a new capture has delivered no picture yet: the next copy tries again.
    private ScreenImage? Next()
    {
        Direct3D11CaptureFrame? frame;
        lock (_gate)
        {
            frame = _newest;
            _newest = null;
        }
        // The first picture of a new capture comes within a few frames.
        for (var waited = 0; frame is null && _last is null && waited < 25; waited++)
        {
            Thread.Sleep(10);
            lock (_gate)
            {
                frame = _newest;
                _newest = null;
            }
        }
        if (frame is null)
        {
            if (_last is null)
                return null;
            SamePictures++;
            return _last;
        }
        using (frame)
        {
            var texture = Texture(frame.Surface);
            try
            {
                _last = _shrink!.Shrink(texture, _output!.SdrWhite);
            }
            finally
            {
                Com.Release(ref texture);
            }
        }
        NewPictures++;
        return _last;
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool pool, object _)
    {
        try
        {
            var frame = pool.TryGetNextFrame();
            if (frame is null)
                return;
            Interlocked.Increment(ref Delivered);
            Direct3D11CaptureFrame? old;
            lock (_gate)
            {
                old = _newest;
                _newest = frame;
            }
            old?.Dispose();
        }
        catch (Exception)
        {
            // On Windows' thread: a picture missed is measured at the next one.
        }
    }

    private void Start(IntPtr monitor)
    {
        Stop();
        if (!GraphicsCaptureSession.IsSupported())
            throw new ScreenCopyException("this Windows has no graphics capture");
        _output = ScreenOutput.Find(monitor);
        _shrink = new ScreenShrink(_output.Adapter);
        _device = Direct3DDevice(_shrink.Device);
        var item = ItemFor(monitor);
        item.Closed += (_, _) => _closed = true;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.R16G16B16A16Float, 2, item.Size);
        _pool.FrameArrived += OnFrameArrived;
        _session = _pool.CreateCaptureSession(item);
        _session.IsCursorCaptureEnabled = false;
        var session = ((IWinRTObject)_session).NativeObject.ThisPtr;
        Border = TurnBorderOff(session);
        UpdateLimit = LimitUpdates(session);
        _last = null;
        _closed = false;
        if (_started)
            Restarts++;
        _started = true;
        _session.StartCapture();
        Description = $"graphics capture, {_output.Describe()}, R16G16B16A16_FLOAT, border {Border}, update limit {UpdateLimit}";
    }

    private static string TurnBorderOff(IntPtr session)
    {
        var session3 = Com.Query(session, IID_IGraphicsCaptureSession3);
        if (session3 == IntPtr.Zero)
            return "on (this Windows cannot turn it off)";
        try
        {
            var put = (delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Com.Slot(session3, 7);
            if (put(session3, 0) >= 0)
                return "off";
            var access = RequestBorderless();
            var hr = put(session3, 0);
            return hr >= 0 ? "off after asking (" + access + ")" : $"on (refused 0x{hr:X8}; asked: {access})";
        }
        finally
        {
            Com.Release(ref session3);
        }
    }

    private static string LimitUpdates(IntPtr session)
    {
        var session5 = Com.Query(session, IID_IGraphicsCaptureSession5);
        if (session5 == IntPtr.Zero)
            return "none (this Windows has none)";
        try
        {
            var hr = ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Com.Slot(session5, 7))(session5, MinUpdateInterval.Ticks);
            return hr >= 0 ? $"{MinUpdateInterval.TotalMilliseconds:0} ms" : $"none (refused 0x{hr:X8})";
        }
        finally
        {
            Com.Release(ref session5);
        }
    }

    // GraphicsCaptureAccess.RequestAccessAsync(Borderless), waited for up to 2 s: the app's access status, or why not.
    private static string RequestBorderless()
    {
        IntPtr statics = IntPtr.Zero, operation = IntPtr.Zero, info = IntPtr.Zero;
        try
        {
            if (Factory("Windows.Graphics.Capture.GraphicsCaptureAccess", IID_IGraphicsCaptureAccessStatics, out statics) is { } problem)
                return problem;
            IntPtr op;
            var hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)Com.Slot(statics, 6))(statics, 0, &op);
            if (hr < 0)
                return $"request failed 0x{hr:X8}";
            operation = op;
            info = Com.Query(operation, IID_IAsyncInfo);
            int status = 0;
            for (var waited = 0; waited < 200 && status == 0; waited++)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Com.Slot(info, 7))(info, &status);
                if (status == 0)
                    Thread.Sleep(10);
            }
            if (status != 1)
                return "request status " + status;
            int result;
            ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Com.Slot(operation, 8))(operation, &result);
            return result switch { 0 => "denied by system", 1 => "not declared by app", 2 => "denied by user", 3 => "user prompt required", 4 => "allowed", _ => "status " + result };
        }
        finally
        {
            Com.Release(ref info);
            Com.Release(ref operation);
            Com.Release(ref statics);
        }
    }

    private static GraphicsCaptureItem ItemFor(IntPtr monitor)
    {
        if (Factory("Windows.Graphics.Capture.GraphicsCaptureItem", IID_IGraphicsCaptureItemInterop, out var interop) is { } problem)
            throw new ScreenCopyException("capture item: " + problem);
        try
        {
            IntPtr item;
            var iid = IID_IGraphicsCaptureItem;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Com.Slot(interop, 4))(interop, monitor, &iid, &item), "CreateForMonitor");
            try
            {
                return GraphicsCaptureItem.FromAbi(item);
            }
            finally
            {
                Marshal.Release(item);
            }
        }
        finally
        {
            Com.Release(ref interop);
        }
    }

    private static IDirect3DDevice Direct3DDevice(IntPtr d3dDevice)
    {
        var dxgi = Com.Query(d3dDevice, IID_IDXGIDevice);
        if (dxgi == IntPtr.Zero)
            throw new ScreenCopyException("the Direct3D device has no IDXGIDevice");
        try
        {
            IntPtr inspectable;
            Com.Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, &inspectable), "CreateDirect3D11DeviceFromDXGIDevice");
            try
            {
                return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            }
            finally
            {
                Marshal.Release(inspectable);
            }
        }
        finally
        {
            Com.Release(ref dxgi);
        }
    }

    private static IntPtr Texture(IDirect3DSurface surface)
    {
        var access = Com.Query(((IWinRTObject)surface).NativeObject.ThisPtr, IID_IDirect3DDxgiInterfaceAccess);
        if (access == IntPtr.Zero)
            throw new ScreenCopyException("the captured picture has no Direct3D texture");
        try
        {
            IntPtr texture;
            var iid = IID_ID3D11Texture2D;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(access, 3))(access, &iid, &texture), "GetInterface (texture)");
            return texture;
        }
        finally
        {
            Com.Release(ref access);
        }
    }

    private static string? Factory(string className, Guid iid, out IntPtr factory)
    {
        factory = IntPtr.Zero;
        IntPtr name;
        if (WindowsCreateString(className, (uint)className.Length, &name) < 0)
            return "class name not made";
        try
        {
            IntPtr result;
            var hr = RoGetActivationFactory(name, &iid, &result);
            if (hr < 0)
                return $"no {className} (0x{hr:X8})";
            factory = result;
            return null;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    private void Stop()
    {
        try
        {
            _session?.Dispose();
            if (_pool is not null)
            {
                _pool.FrameArrived -= OnFrameArrived;
                _pool.Dispose();
            }
        }
        catch (Exception)
        {
            // A capture Windows already ended.
        }
        _session = null;
        _pool = null;
        lock (_gate)
        {
            _newest?.Dispose();
            _newest = null;
        }
        _device?.Dispose();
        _device = null;
        _shrink?.Dispose();
        _shrink = null;
        _output?.Dispose();
        _output = null;
    }

    public void Dispose() => Stop();

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, IntPtr* graphicsDevice);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint length, IntPtr* hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);
}
