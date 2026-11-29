using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TvLauncher.Apps;

namespace TvLauncher.Diagnostics;

/// <summary>
/// <c>--screen-test &lt;seconds&gt;</c>: measures the two ways of copying the screen on this PC, for choosing the Screen
/// part's copier, then exits. Runs before the single-instance check, so it works while a launcher runs. On the screen at
/// 0,0 (where the launcher's window opens) it runs, in turn, nothing (to have the processor time without copies), desktop
/// duplication and graphics capture, each for the given time at two copies a second, and writes per method: copies, how
/// long each took, the processor time of this process and of Windows' compositor (dwm), the brightness of the screen,
/// and one thumbnail. The file goes to the verbose folder; its path is printed (pipe the output, as
/// <c>&amp; TvLauncher.exe --screen-test 10 | Write-Output</c>, so the shell waits and shows it).
/// </summary>
internal static class ScreenTest
{
    public const string Flag = "--screen-test";
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(500);

    /// <summary>The seconds after <c>--screen-test</c> (10 if not a number), or null without the flag.</summary>
    public static int? Seconds(string[] args)
    {
        var at = Array.FindIndex(args, a => a.Equals(Flag, StringComparison.OrdinalIgnoreCase));
        if (at < 0)
            return null;
        return at + 1 < args.Length && int.TryParse(args[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 10;
    }

    /// <summary>Runs the test and returns the exit code: 0 when the file was written.</summary>
    public static int Run(int seconds)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TvLauncher", "verbose");
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(folder, $"screen-test-{stamp}.txt");
        var report = new StringBuilder();
        // Its own thread, as the Screen part's is: not the window thread, and free threaded for the capture.
        var thread = new Thread(() => Measure(report, seconds, Path.Combine(folder, "screens"), stamp)) { IsBackground = true, Name = "ScreenTest" };
        thread.Start();
        thread.Join();
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, report.ToString());
            Print(path);
            return 0;
        }
        catch (Exception ex)
        {
            Print("screen test: could not write " + path + ": " + ex.Message + Environment.NewLine + report);
            return 1;
        }
    }

    private static void Measure(StringBuilder report, int seconds, string screens, string stamp)
    {
        try
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"screen test {DateTime.Now:yyyy-MM-dd HH:mm:ss}, {seconds} s per method, a copy every {Every.TotalMilliseconds:0} ms");
            report.AppendLine(CultureInfo.InvariantCulture, $"windows {Environment.OSVersion.Version}, {Environment.ProcessorCount} logical processors");
            report.AppendLine("screens: " + DisplayProbe.Read());
            report.AppendLine();
            Phase(report, "nothing (baseline)", null, seconds, null);
            Phase(report, "desktop duplication", new DuplicationCopier(), seconds, Path.Combine(screens, $"screen-test-{stamp}-duplication.jpg"));
            Phase(report, "graphics capture", new CaptureCopier(), seconds, Path.Combine(screens, $"screen-test-{stamp}-capture.jpg"));
        }
        catch (Exception ex)
        {
            report.AppendLine("test stopped: " + ex);
        }
    }

    private static void Phase(StringBuilder report, string name, IScreenCopier? copier, int seconds, string? thumbnail)
    {
        report.AppendLine(name + ":");
        var copies = new List<ScreenSample>();
        string? failure = null;
        var noPicture = 0;
        var ownBefore = Process.GetCurrentProcess().TotalProcessorTime;
        var dwmBefore = DwmTime();
        var pcBefore = PcTimes();
        var clock = Stopwatch.StartNew();
        var end = TimeSpan.FromSeconds(seconds);
        for (var next = TimeSpan.Zero; clock.Elapsed < end; next += Every)
        {
            var wait = next - clock.Elapsed;
            if (wait > TimeSpan.Zero)
                Thread.Sleep(wait);
            if (copier is null || failure is not null)
                continue;
            try
            {
                var last = clock.Elapsed + Every >= end;
                if (copier.Copy(IntPtr.Zero, last ? thumbnail : null) is { } sample)
                    copies.Add(sample);
                else
                    noPicture++;
            }
            catch (Exception ex)
            {
                failure = ex.GetType().Name + ": " + ex.Message;
            }
        }
        var wall = clock.Elapsed;
        var own = Process.GetCurrentProcess().TotalProcessorTime - ownBefore;
        var (pcIdle, pcAll) = PcTimes();
        var pcBusy = pcAll - pcBefore.All == 0 ? 0 : 100.0 * (1 - (double)(pcIdle - pcBefore.Idle) / (pcAll - pcBefore.All));
        var dwm = DwmTime() is { } after && dwmBefore is { } before ? after - before : (TimeSpan?)null;
        report.AppendLine(Invariant($"  processor: this process {Percent(own, wall)} of one processor, dwm {(dwm is { } dwmUsed ? Percent(dwmUsed, wall) : "not readable")}, the whole PC {pcBusy:0.00} % busy"));
        if (copier is not null)
        {
            report.AppendLine("  method: " + copier.Description);
            report.AppendLine(Invariant($"  copies: {copies.Count} made") + (noPicture > 0 ? Invariant($", {noPicture} with no new picture yet") : "") + (failure is null ? ", none failed" : ", then failed: " + failure));
            if (copies.Count > 0)
            {
                var ms = copies.Select(c => c.CopyMs).ToList();
                var after1 = ms.Skip(1).DefaultIfEmpty(ms[0]).OrderBy(m => m).ToList();
                report.AppendLine(Invariant($"  copy ms: first {ms[0]:0.0} (with the setup); the rest median {after1[after1.Count / 2]:0.0}, mean {after1.Average():0.0}, longest {after1[^1]:0.0}"));
                var last = copies[^1];
                report.AppendLine(Invariant($"  brightness now: average {last.Average:0.0000}, brightest {last.Brightest:0.0000}; brightest over the copies {copies.Min(c => c.Brightest):0.0000} to {copies.Max(c => c.Brightest):0.0000}"));
                report.AppendLine("  each copy (ms, average, brightest): " + string.Join("; ", copies.Select(c => Invariant($"{c.CopyMs:0.0} {c.Average:0.000} {c.Brightest:0.000}"))));
            }
            switch (copier)
            {
                case DuplicationCopier d:
                    report.AppendLine(Invariant($"  pictures: {d.NewPictures} new, {d.SamePictures} unchanged, {d.ProtectedMasked} with protected content blacked out, {d.Restarts} restarts"));
                    break;
                case CaptureCopier c:
                    report.AppendLine(Invariant($"  pictures: {c.NewPictures} new, {c.SamePictures} unchanged, {c.Delivered} delivered by Windows, {c.Restarts} restarts"));
                    break;
            }
            if (thumbnail is not null && File.Exists(thumbnail))
                report.AppendLine("  thumbnail: " + thumbnail);
            try
            {
                copier.Dispose();
            }
            catch (Exception ex)
            {
                report.AppendLine("  dispose failed: " + ex.Message);
            }
        }
        report.AppendLine();
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static string Percent(TimeSpan used, TimeSpan wall) =>
        (used.TotalMilliseconds / wall.TotalMilliseconds * 100).ToString("0.00", CultureInfo.InvariantCulture) + " %";

    private static TimeSpan? DwmTime()
    {
        try
        {
            var total = TimeSpan.Zero;
            var found = false;
            foreach (var dwm in Process.GetProcessesByName("dwm"))
            {
                using (dwm)
                {
                    total += dwm.TotalProcessorTime;
                    found = true;
                }
            }
            return found ? total : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The whole PC's idle and total (kernel plus user) processor time, all processors, in 100 ns units.
    private static (long Idle, long All) PcTimes() =>
        GetSystemTimes(out var idle, out var kernel, out var user) ? (idle, kernel + user) : (0, 0);

    // A WinExe has no console of its own: the text goes to a redirected output as it is, else to the console of the
    // shell that started it.
    private static void Print(string text)
    {
        try
        {
            if (!Console.IsOutputRedirected)
                AttachConsole(-1);
            Console.WriteLine(text);
            Console.Out.Flush();
        }
        catch (Exception)
        {
            // Nowhere to print: the file is still in the verbose folder.
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
