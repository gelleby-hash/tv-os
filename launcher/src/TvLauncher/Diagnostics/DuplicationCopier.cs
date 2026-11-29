using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TvLauncher.Diagnostics;

/// <summary>
/// Copies the screen with DXGI desktop duplication (<c>IDXGIOutput5.DuplicateOutput1</c>), asking for 16-bit float
/// first so an HDR desktop comes as it is composed (scRGB) rather than turned into SDR by Windows. Each copy takes the
/// latest desktop picture; when nothing on the screen has changed since the last copy Windows has no new picture to
/// give, and the last one is measured again. Windows ends a duplication when the screen's mode changes (HDR on or off,
/// a new resolution): it is then made again, up to <see cref="RestartTries"/> times, before the copy fails. A new
/// duplication may have no picture to give while the screen stays still: the copy then returns null ("no new picture
/// yet") after <see cref="FirstWaits"/> short waits, and the next copy tries again.
/// </summary>
internal sealed unsafe class DuplicationCopier : IScreenCopier
{
    private const int RestartTries = 5;
    private const uint FirstWaitMs = 50;
    private const int FirstWaits = 5;
    private static readonly TimeSpan RestartWait = TimeSpan.FromMilliseconds(200);
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private static readonly Guid IID_IDXGIOutput5 = new("80A07424-AB52-42EB-833C-0C42FD282D98");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2: DuplicateOutput1 refuses a thread that is not.
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    private ScreenOutput? _output;
    private ScreenShrink? _shrink;
    private IntPtr _duplication;
    private ScreenImage? _last;

    public string Description { get; private set; } = "desktop duplication, no copy yet";

    /// <summary>Copies that took a new picture, and those that measured the last one again (nothing had changed).</summary>
    internal int NewPictures { get; private set; }
    internal int SamePictures { get; private set; }

    /// <summary>Pictures in which Windows says it blacked out protected content.</summary>
    internal int ProtectedMasked { get; private set; }

    public int Restarts { get; private set; }
    private bool _started;

    public ScreenSample? Copy(IntPtr window, string? thumbnailPath)
    {
        var watch = Stopwatch.StartNew();
        var monitor = ScreenOutput.MonitorOf(window);
        if (_output?.Monitor != monitor)
            Start(monitor);
        if (Next() is not { } image)
            return null;
        var (average, brightest) = image.Brightness();
        if (thumbnailPath is not null)
            image.SaveThumbnail(thumbnailPath);
        return new ScreenSample(DateTime.UtcNow, average, brightest, watch.Elapsed.TotalMilliseconds);
    }

    private ScreenImage? Next()
    {
        var firstWaits = 0;
        var restarted = false;
        while (true)
        {
            FRAME_INFO info;
            IntPtr resource;
            // No wait once there is a picture: a playing video has a new one ready, a still screen none at all.
            var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, FRAME_INFO*, IntPtr*, int>)Com.Slot(_duplication, 8))(_duplication, _last is null ? FirstWaitMs : 0, &info, &resource);
            if (hr == DXGI_ERROR_WAIT_TIMEOUT)
            {
                if (_last is not null)
                {
                    SamePictures++;
                    return _last;
                }
                if (++firstWaits < FirstWaits)
                    continue;
                return null;
            }
            if (hr == DXGI_ERROR_ACCESS_LOST && !restarted)
            {
                restarted = true;
                Restart();
                continue;
            }
            Com.Check(hr, "AcquireNextFrame");
            var texture = IntPtr.Zero;
            try
            {
                // No present: only the pointer moved, the picture is as it was. A new duplication's first picture can
                // come like this, all black (seen on the dev PC, 2026-11-29), so it is never measured.
                if (info.LastPresentTime == 0)
                {
                    if (_last is not null)
                    {
                        SamePictures++;
                        return _last;
                    }
                    if (++firstWaits < FirstWaits)
                        continue;
                    return null;
                }
                texture = Com.Query(resource, IID_ID3D11Texture2D);
                if (texture == IntPtr.Zero)
                    throw new ScreenCopyException("the duplicated picture is not a texture");
                if (info.ProtectedContentMaskedOut != 0)
                    ProtectedMasked++;
                _last = _shrink!.Shrink(texture, _output!.SdrWhite);
                NewPictures++;
                return _last;
            }
            finally
            {
                Com.Release(ref texture);
                Com.Release(ref resource);
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(_duplication, 14))(_duplication);
            }
        }
    }

    // Windows ended the duplication (the screen's mode changed): a new one, tried a few times while the change settles.
    private void Restart()
    {
        var monitor = _output!.Monitor;
        for (var tries = 1; ; tries++)
        {
            Thread.Sleep(RestartWait);
            try
            {
                Start(monitor);
                return;
            }
            catch (ScreenCopyException) when (tries < RestartTries)
            {
            }
        }
    }

    private void Start(IntPtr monitor)
    {
        Stop();
        SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        _output = ScreenOutput.Find(monitor);
        _shrink = new ScreenShrink(_output.Adapter);
        var output5 = Com.Query(_output.Output, IID_IDXGIOutput5);
        if (output5 == IntPtr.Zero)
            throw new ScreenCopyException("this Windows has no IDXGIOutput5 (DuplicateOutput1)");
        try
        {
            var formats = stackalloc uint[] { ScreenShrink.FormatHalfFloat, ScreenShrink.FormatBgra8 };
            IntPtr duplication;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint*, IntPtr*, int>)Com.Slot(output5, 26))(output5, _shrink.Device, 0, 2, formats, &duplication), "DuplicateOutput1");
            _duplication = duplication;
        }
        finally
        {
            Com.Release(ref output5);
        }
        OUTDUPL_DESC desc;
        ((delegate* unmanaged[Stdcall]<IntPtr, OUTDUPL_DESC*, void>)Com.Slot(_duplication, 7))(_duplication, &desc);
        // A new duplication may come in another format: the last picture is not reused across it.
        _last = null;
        if (_started)
            Restarts++;
        _started = true;
        Description = $"desktop duplication, {_output.Describe()}, {ScreenShrink.FormatName(desc.Format)}"
            + (desc.DesktopImageInSystemMemory != 0 ? ", picture in system memory" : "")
            + $", read at {desc.Width >> ScreenShrink.LevelFor(desc.Width, desc.Height)}x{desc.Height >> ScreenShrink.LevelFor(desc.Width, desc.Height)}";
    }

    private void Stop()
    {
        Com.Release(ref _duplication);
        _shrink?.Dispose();
        _shrink = null;
        _output?.Dispose();
        _output = null;
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct FRAME_INFO
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize, PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OUTDUPL_DESC
    {
        public uint Width, Height, RefreshNumerator, RefreshDenominator, Format, ScanlineOrdering, Scaling;
        public int Rotation, DesktopImageInSystemMemory;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
