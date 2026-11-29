using System.IO;
using System.Runtime.InteropServices;

namespace TvLauncher.Diagnostics;

/// <summary>Chromium's own log for the app views: the switch that turns it on, and keeping each start's file.</summary>
public static class ChromiumLogs
{
    /// <summary>
    /// The level to pass to <see cref="WithLogging"/>: <paramref name="level"/> when the log is <paramref name="on"/> and
    /// <paramref name="consoleReady"/> (asked only then) says the launcher holds a console without a window, else null.
    /// With <c>--enable-logging</c> the WebView2 browser process attaches to its parent's console or opens a visible
    /// console window of its own, which stood in front of the launcher on the TV (2026-11-29).
    /// </summary>
    public static int? LevelToUse(bool on, int level, Func<bool> consoleReady) =>
        on && consoleReady() ? level : null;

    /// <summary>
    /// Gives the launcher a console with no window (Windows 11 24H2 and later), for the browser processes to attach to.
    /// False, with the reason, when this Windows has no such console or it could not be made; true when one was made
    /// or the launcher already had a console.
    /// </summary>
    public static bool ConsoleWithoutWindow(out string detail)
    {
        try
        {
            var options = new AllocConsoleOptions { Mode = AllocConsoleModeNoWindow };
            var hr = AllocConsoleWithOptions(ref options, out var result);
            detail = hr == 0 ? (result == AllocConsoleResultExisting ? "the launcher already had a console" : "console without a window made")
                : $"console without a window could not be made (0x{hr:X8})";
            return hr == 0;
        }
        catch (EntryPointNotFoundException)
        {
            detail = "this Windows has no console without a window (Windows 11 24H2 or later)";
            return false;
        }
    }

    private const int AllocConsoleModeNoWindow = 2;
    private const int AllocConsoleResultExisting = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct AllocConsoleOptions
    {
        public int Mode;
        public int UseShowWindow;
        public ushort ShowWindow;
    }

    [DllImport("kernel32.dll")]
    private static extern int AllocConsoleWithOptions(ref AllocConsoleOptions options, out int result);

    /// <summary><paramref name="browserArgs"/> with Chromium's logging at <paramref name="level"/>; unchanged when the level is null.</summary>
    public static string WithLogging(string browserArgs, int? level)
    {
        if (level is not { } v)
            return browserArgs;
        var flags = $"--enable-logging --v={v}";
        return browserArgs.Length == 0 ? flags : browserArgs + " " + flags;
    }

    /// <summary>
    /// Before any view starts: each profile's <c>chrome_debug.log</c> (Chromium overwrites it at each start) moves to
    /// <c>verbose\chromium\&lt;app id&gt;\chrome-yyyyMMdd-HHmmss.log</c>, named by the file's last write time. A file written at
    /// or after <paramref name="startedUtc"/> belongs to this start and stays. A file it cannot move is skipped.
    /// Returns how many were moved.
    /// </summary>
    public static int MoveLast(string localAppData, string verboseFolder, DateTime startedUtc)
    {
        var moved = 0;
        try
        {
            foreach (var live in VerboseCleanup.ChromiumLiveLogs(localAppData))
            {
                try
                {
                    var file = new FileInfo(live);
                    if (!file.Exists || file.LastWriteTimeUtc >= startedUtc)
                        continue;
                    var profile = Path.GetFileName(file.Directory!.Name == "EBWebView" ? file.Directory.Parent!.FullName : file.Directory.FullName);
                    var id = profile.StartsWith("WebView2-", StringComparison.Ordinal) ? profile["WebView2-".Length..] : profile;
                    var folder = Path.Combine(verboseFolder, "chromium", id);
                    Directory.CreateDirectory(folder);
                    var stamp = file.LastWriteTime.ToString("yyyyMMdd-HHmmss");
                    var target = Path.Combine(folder, $"chrome-{stamp}.log");
                    for (var n = 1; File.Exists(target); n++)
                        target = Path.Combine(folder, $"chrome-{stamp}-{n}.log");
                    File.Move(live, target);
                    moved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return moved;
    }
}
