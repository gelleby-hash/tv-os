using System.Globalization;
using System.Runtime.InteropServices;

namespace TvLauncher.Diagnostics;

/// <summary>
/// The peak level Windows meters on its default playback device, 0 (silence) to 1 (full scale), from Core Audio's
/// IAudioMeterInformation. Logged with each verbose video tick, so a video that says it plays while nothing reaches
/// the speakers shows as sound 0. The device is looked up on every read, so a change of default device is followed.
/// </summary>
public static class SoundMeter
{
    private const int ERender = 0, EConsole = 0;   // Chromium plays to the console role's default device
    private const int ClsCtxAll = 0x17;
    private const int ENotFound = unchecked((int)0x80070490);

    /// <summary>The level as text with three decimals; "none" with no playback device, "-" when it cannot be read. Never throws.</summary>
    public static string Read()
    {
        object? enumerator = null, device = null, meter = null;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!);
            var hr = ((IMMDeviceEnumerator)enumerator!).GetDefaultAudioEndpoint(ERender, EConsole, out var found);
            if (hr == ENotFound)
                return "none";
            Marshal.ThrowExceptionForHR(hr);
            device = found;
            var iid = typeof(IAudioMeterInformation).GUID;
            Marshal.ThrowExceptionForHR(((IMMDevice)device).Activate(ref iid, ClsCtxAll, IntPtr.Zero, out meter));
            Marshal.ThrowExceptionForHR(((IAudioMeterInformation)meter).GetPeakValue(out var peak));
            return peak.ToString("0.000", CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return "-";
        }
        finally
        {
            foreach (var o in new[] { meter, device, enumerator })
                if (o is not null && Marshal.IsComObject(o))
                    Marshal.ReleaseComObject(o);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object face);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
