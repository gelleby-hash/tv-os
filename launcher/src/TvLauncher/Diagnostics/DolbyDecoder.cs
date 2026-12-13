using System.Runtime.InteropServices;

namespace TvLauncher.Diagnostics;

/// <summary>
/// Whether Windows has an audio decoder that turns Dolby Digital Plus (EAC3) into sound. A clean install of Windows 11
/// 24H2 or later has none (only Dolby's IEC-61937 converter, which packs the sound for a receiver), and a program app
/// such as Plex HTPC that relies on Windows for it then plays those films silent. A feature update can also take a
/// decoder copied in by hand away again. Logged once at each start.
/// </summary>
public static class DolbyDecoder
{
    private static readonly Guid AudioDecoderCategory = new("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7");
    private static readonly Guid AudioMajorType = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid Eac3 = new("a7fb87af-2d02-42fb-a4d4-05cd93843bdd");
    private static readonly Guid Float = new("00000003-0000-0010-8000-00AA00389B71");
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    private const int MfVersion = 0x00020070, MfStartupLite = 1;
    private const int MftEnumFlagAll = 0x3F;

    /// <summary>The line for the log: found, none, or why the look failed. Never throws.</summary>
    public static string LogLine(Func<int> count)
    {
        try
        {
            var n = count();
            return n > 0
                ? $"audio: Dolby Digital Plus decoder found ({n})"
                : "audio: no Dolby Digital Plus decoder in Windows: films with EAC3 sound will play silent in program apps (setup/minipc-dolby-decoder.ps1)";
        }
        catch (Exception ex)
        {
            return "audio: could not look for a Dolby Digital Plus decoder: " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>How many audio decoders Windows lists that take EAC3 in and give float or integer PCM out.</summary>
    public static int Count()
    {
        Marshal.ThrowExceptionForHR(MFStartup(MfVersion, MfStartupLite));
        try
        {
            var found = CountTo(Float);
            return found > 0 ? found : CountTo(Pcm);
        }
        finally
        {
            MFShutdown();
        }
    }

    private static int CountTo(Guid output)
    {
        var input = new RegisterTypeInfo { Major = AudioMajorType, Sub = Eac3 };
        var outType = new RegisterTypeInfo { Major = AudioMajorType, Sub = output };
        Marshal.ThrowExceptionForHR(MFTEnumEx(AudioDecoderCategory, MftEnumFlagAll, ref input, ref outType, out var activates, out var n));
        try
        {
            for (var i = 0; i < n; i++)
                Marshal.Release(Marshal.ReadIntPtr(activates, i * IntPtr.Size));
            return n;
        }
        finally
        {
            Marshal.FreeCoTaskMem(activates);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RegisterTypeInfo
    {
        public Guid Major;
        public Guid Sub;
    }

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    private static extern int MFTEnumEx(Guid category, int flags, ref RegisterTypeInfo input, ref RegisterTypeInfo output,
        out IntPtr activates, out int count);
}
