using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TvLauncher.Apps;

/// <summary>
/// Logs the screens' mode and HDR state for a while after the start, to tell whether a black flash at a boot is the
/// signal to the TV changing (owner, 2026-11-21: the screen flickers to black close to start-up; the page logged
/// <c>hdr off</c> then <c>hdr on</c> 0.1 to 0.2 s apart on 2026-11-15 and 2026-11-20, but the page only sees a change
/// once it has loaded). Every <see cref="CheckEvery"/> it reads each active screen from Windows' display configuration
/// (size, refresh rate, SDR / WCG / HDR and bits per channel) and logs the screens whenever that changes, and it logs
/// every display change Windows sends the window (<c>WM_DISPLAYCHANGE</c>). A change before the launcher started is
/// not seen.
/// </summary>
public sealed class DisplayProbe : IDisposable
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(100);
    /// <summary>
    /// How often the verbose probe checks after the watch time, for the rest of the run: the display configuration is
    /// read on the UI thread, and <c>WM_DISPLAYCHANGE</c> and the power notices still catch a change at once.
    /// </summary>
    public static readonly TimeSpan CheckEveryLater = TimeSpan.FromSeconds(1);
    public const int MaxLines = ProbeOutput.MaxLines;

    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int WM_DEVICECHANGE = 0x0219;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 5;
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    private static readonly Guid MonitorPowerOn = new("02731015-4510-4526-99e6-e5a17ebd1aea");
    private static readonly Guid MonitorInterface = new("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7");

    private readonly HwndSource? _source;
    private readonly ProbeOutput _out;
    private readonly DispatcherTimer _check;
    private readonly List<IntPtr> _powerRegistrations = [];
    private IntPtr _deviceRegistration;
    private string _last;
    private bool _watching = true;

    /// <summary>A screen as the probe logs it. <paramref name="Color"/> is SDR, WCG or HDR, or why it was not read.</summary>
    public sealed record Screen(int Width, int Height, double Hz, string Color, int Bits);

    /// <summary>
    /// Call on the UI thread. <paramref name="verbose"/>, when given, gets every line for the whole run, and the
    /// probe then also asks Windows to report the screen's power state and monitors arriving and leaving.
    /// <see cref="StopLog"/> stops only <paramref name="log"/> in that case.
    /// </summary>
    public DisplayProbe(HwndSource? source, Func<TimeSpan> sinceStart, Action<string> log, Action<string>? verbose = null)
    {
        _source = source;
        _out = new ProbeOutput("display probe", log, verbose, sinceStart);
        _last = Read();
        _out.Now(_last);
        _source?.AddHook(OnMessage);
        if (verbose != null)
        {
            // A failure here must not stop the launcher's start (the probe is made before the home page).
            try
            {
                RegisterWindowsNotices();
            }
            catch (Exception e)
            {
                _out.VerboseOnly($"windows notices not registered: {e.GetType().Name}: {e.Message}");
            }
        }
        _check = new DispatcherTimer { Interval = CheckEvery };
        _check.Tick += (_, _) => Check();
        _check.Start();
    }

    /// <summary>The probe's description of the screens: each as "3840x2160 60.00 Hz HDR 10-bit", joined by "; ".</summary>
    public static string Line(IReadOnlyList<Screen> screens) =>
        screens.Count == 0
            ? "no active display"
            : string.Join("; ", screens.Select(s =>
                FormattableString.Invariant($"{s.Width}x{s.Height} {s.Hz:0.00} Hz {s.Color}") + (s.Bits > 0 ? $" {s.Bits}-bit" : "")));

    private void Check()
    {
        if (!_watching)
            return;
        var now = Read();
        if (now == _last)
            return;
        _last = now;
        Write("screens " + now);
    }

    /// <summary>What Windows' own screen power state value means: 0 off, 1 on, 2 dimmed.</summary>
    internal static string PowerState(int value) => value switch { 0 => "off", 1 => "on", 2 => "dimmed", _ => "state " + value };

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!_watching)
            return IntPtr.Zero;
        try
        {
            if (msg == WM_DISPLAYCHANGE)
            {
                var size = lParam.ToInt64();
                Write($"display change {size & 0xFFFF}x{(size >> 16) & 0xFFFF}, {wParam.ToInt64()} bits per pixel");
                Check();
            }
            else if (msg == WM_POWERBROADCAST && wParam.ToInt64() == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
            {
                var setting = Marshal.PtrToStructure<NativeMethods.POWERBROADCAST_SETTING>(lParam);
                if ((setting.PowerSetting == ConsoleDisplayState || setting.PowerSetting == MonitorPowerOn) && setting.DataLength >= 4)
                    _out.VerboseOnly("windows says the screen is " + PowerState(Marshal.ReadInt32(lParam, Marshal.SizeOf<NativeMethods.POWERBROADCAST_SETTING>())));
            }
            else if (msg == WM_DEVICECHANGE && wParam.ToInt64() is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE
                && lParam != IntPtr.Zero && Marshal.ReadInt32(lParam, 4) == DBT_DEVTYP_DEVICEINTERFACE
                && new Guid(ReadClassGuid(lParam)) == MonitorInterface)
            {
                _out.VerboseOnly("monitor " + (wParam.ToInt64() == DBT_DEVICEARRIVAL ? "arrived" : "removed"));
            }
        }
        catch (Exception e)
        {
            _out.VerboseOnly($"windows notice not read: {e.GetType().Name}");
        }
        return IntPtr.Zero;
    }

    private static byte[] ReadClassGuid(IntPtr broadcast)
    {
        var bytes = new byte[16];
        Marshal.Copy(broadcast + 12, bytes, 0, 16);
        return bytes;
    }

    // Verbose only. A registration that fails is one line saying why; the probe goes on without that notice.
    private void RegisterWindowsNotices()
    {
        if (_source is not { } source)
            return;
        foreach (var guid in new[] { ConsoleDisplayState, MonitorPowerOn })
        {
            var id = guid;
            var handle = NativeMethods.RegisterPowerSettingNotification(source.Handle, ref id, NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
            if (handle == IntPtr.Zero)
                _out.VerboseOnly($"power notice {guid} not registered (error {Marshal.GetLastWin32Error()})");
            else
                _powerRegistrations.Add(handle);
        }
        var size = Marshal.SizeOf<NativeMethods.DEV_BROADCAST_DEVICEINTERFACE>();
        var filter = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new NativeMethods.DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = size,
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_classguid = MonitorInterface,
            }, filter, false);
            _deviceRegistration = NativeMethods.RegisterDeviceNotification(source.Handle, filter, NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
            if (_deviceRegistration == IntPtr.Zero)
                _out.VerboseOnly($"monitor notice not registered (error {Marshal.GetLastWin32Error()})");
        }
        finally
        {
            Marshal.FreeHGlobal(filter);
        }
    }

    private void Write(string what)
    {
        _out.Write(what);
        if (_out.Finished)
            Dispose();
    }

    /// <summary>
    /// Stops writing to <c>launcher.log</c>, with one line saying when. The owner calls it after the watch time. With a
    /// verbose sink the probe goes on for the whole run, checking every <see cref="CheckEveryLater"/>; without one it
    /// stops, as it always has.
    /// </summary>
    public void StopLog()
    {
        if (_watching)
            _check.Interval = CheckEveryLater;
        _out.CloseLog();
        if (_out.Finished)
            Dispose();
    }

    /// <summary>Stops watching altogether, with one line saying when to <c>launcher.log</c> if it is still open.</summary>
    public void Dispose()
    {
        if (!_watching)
            return;
        _watching = false;
        _check.Stop();
        _source?.RemoveHook(OnMessage);
        foreach (var handle in _powerRegistrations)
            NativeMethods.UnregisterPowerSettingNotification(handle);
        _powerRegistrations.Clear();
        if (_deviceRegistration != IntPtr.Zero)
            NativeMethods.UnregisterDeviceNotification(_deviceRegistration);
        _deviceRegistration = IntPtr.Zero;
        _out.CloseLog();
        _out.VerboseOnly("stopped");
    }

    internal TimeSpan CheckInterval => _check.Interval;

    internal bool Watching => _watching;

    /// <summary>The active screens now, as <see cref="Line"/> writes them, or why they could not be read.</summary>
    public static string Read()
    {
        var error = NativeMethods.GetDisplayConfigBufferSizes(NativeMethods.QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount);
        if (error != 0)
            return $"not read (GetDisplayConfigBufferSizes error {error})";
        var paths = new NativeMethods.PATH_INFO[pathCount];
        var modes = new NativeMethods.MODE_INFO[modeCount];
        error = NativeMethods.QueryDisplayConfig(NativeMethods.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (error != 0)
            return $"not read (QueryDisplayConfig error {error})";

        var screens = new List<Screen>();
        for (var i = 0; i < pathCount; i++)
        {
            var path = paths[i];
            int width = 0, height = 0;
            var index = path.sourceInfo.modeInfoIdx;
            if (index < modeCount && modes[index].infoType == NativeMethods.MODE_INFO_TYPE_SOURCE)
                (width, height) = ((int)modes[index].width, (int)modes[index].height);
            var rate = path.targetInfo.refreshRate;
            var hz = rate.Denominator == 0 ? 0 : (double)rate.Numerator / rate.Denominator;

            var color = new NativeMethods.ADVANCED_COLOR_INFO_2
            {
                header = new NativeMethods.DEVICE_INFO_HEADER
                {
                    type = NativeMethods.GET_ADVANCED_COLOR_INFO_2,
                    size = (uint)Marshal.SizeOf<NativeMethods.ADVANCED_COLOR_INFO_2>(),
                    adapterId = path.targetInfo.adapterId,
                    id = path.targetInfo.id,
                },
            };
            var colorError = NativeMethods.DisplayConfigGetDeviceInfo(ref color);
            screens.Add(colorError == 0
                ? new Screen(width, height, hz, color.activeColorMode switch { 0 => "SDR", 1 => "WCG", 2 => "HDR", var m => "mode " + m }, (int)color.bitsPerColorChannel)
                : new Screen(width, height, hz, $"colour not read (error {colorError})", 0));
        }
        return Line(screens);
    }

    /// <summary>
    /// Windows' SDR white level, in nits, for the screen named <paramref name="gdiName"/> (as <c>\\.\DISPLAY1</c>):
    /// how bright SDR white is drawn on an HDR desktop (the "SDR content brightness" setting). Null if not read.
    /// </summary>
    public static double? SdrWhiteNits(string gdiName)
    {
        if (NativeMethods.GetDisplayConfigBufferSizes(NativeMethods.QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0)
            return null;
        var paths = new NativeMethods.PATH_INFO[pathCount];
        var modes = new NativeMethods.MODE_INFO[modeCount];
        if (NativeMethods.QueryDisplayConfig(NativeMethods.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
            return null;
        for (var i = 0; i < pathCount; i++)
        {
            var name = new NativeMethods.SOURCE_DEVICE_NAME
            {
                header = new NativeMethods.DEVICE_INFO_HEADER
                {
                    type = NativeMethods.GET_SOURCE_NAME,
                    size = (uint)Marshal.SizeOf<NativeMethods.SOURCE_DEVICE_NAME>(),
                    adapterId = paths[i].sourceInfo.adapterId,
                    id = paths[i].sourceInfo.id,
                },
            };
            if (NativeMethods.DisplayConfigGetDeviceInfo(ref name) != 0 || !string.Equals(name.viewGdiDeviceName, gdiName, StringComparison.OrdinalIgnoreCase))
                continue;
            var white = new NativeMethods.SDR_WHITE_LEVEL
            {
                header = new NativeMethods.DEVICE_INFO_HEADER
                {
                    type = NativeMethods.GET_SDR_WHITE_LEVEL,
                    size = (uint)Marshal.SizeOf<NativeMethods.SDR_WHITE_LEVEL>(),
                    adapterId = paths[i].targetInfo.adapterId,
                    id = paths[i].targetInfo.id,
                },
            };
            // The level is in thousandths of 80 nits (1000 is 80 nits).
            return NativeMethods.DisplayConfigGetDeviceInfo(ref white) == 0 && white.level > 0 ? white.level / 1000.0 * 80 : null;
        }
        return null;
    }

    private static class NativeMethods
    {
        public const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
        public const uint MODE_INFO_TYPE_SOURCE = 1;
        public const uint GET_SOURCE_NAME = 1;
        public const uint GET_SDR_WHITE_LEVEL = 11;
        public const uint GET_ADVANCED_COLOR_INFO_2 = 15;

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RATIONAL
        {
            public uint Numerator, Denominator;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_SOURCE_INFO
        {
            public LUID adapterId;
            public uint id, modeInfoIdx, statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_TARGET_INFO
        {
            public LUID adapterId;
            public uint id, modeInfoIdx, outputTechnology, rotation, scaling;
            public RATIONAL refreshRate;
            public uint scanLineOrdering;
            public int targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PATH_INFO
        {
            public PATH_SOURCE_INFO sourceInfo;
            public PATH_TARGET_INFO targetInfo;
            public uint flags;
        }

        // The union after adapterId is 48 bytes; only a source mode's width and height are read.
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        public struct MODE_INFO
        {
            [FieldOffset(0)] public uint infoType;
            [FieldOffset(4)] public uint id;
            [FieldOffset(8)] public LUID adapterId;
            [FieldOffset(16)] public uint width;
            [FieldOffset(20)] public uint height;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DEVICE_INFO_HEADER
        {
            public uint type, size;
            public LUID adapterId;
            public uint id;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ADVANCED_COLOR_INFO_2
        {
            public DEVICE_INFO_HEADER header;
            public uint value, colorEncoding, bitsPerColorChannel, activeColorMode;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SOURCE_DEVICE_NAME
        {
            public DEVICE_INFO_HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SDR_WHITE_LEVEL
        {
            public DEVICE_INFO_HEADER header;
            public uint level;
        }

        public const uint DEVICE_NOTIFY_WINDOW_HANDLE = 0;

        [StructLayout(LayoutKind.Sequential)]
        public struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public uint DataLength;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            public short dbcc_name;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid powerSetting, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr RegisterDeviceNotification(IntPtr recipient, IntPtr filter, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterDeviceNotification(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        public static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] PATH_INFO[] pathArray,
            ref uint numModeInfoArrayElements, [Out] MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR_INFO_2 requestPacket);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_DEVICE_NAME requestPacket);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(ref SDR_WHITE_LEVEL requestPacket);
    }
}
