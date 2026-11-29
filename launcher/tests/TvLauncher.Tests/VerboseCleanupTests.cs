using System.IO;
using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class VerboseCleanupTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "verbose-cleanup-" + Guid.NewGuid().ToString("N"));

    public VerboseCleanupTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Make(string relative, int bytes, DateTime lastWriteUtc)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    [Fact]
    public void Deletes_files_older_than_keep_days()
    {
        var old = Make("sub/old.log", 10, Now.AddDays(-8));
        var result = VerboseCleanup.Run(_dir, [], 7, 1_000_000, Now, null);
        Assert.False(File.Exists(old));
        Assert.Equal((1, 10L), result);
    }

    [Fact]
    public void Keeps_files_newer_than_keep_days()
    {
        var recent = Make("recent.log", 10, Now.AddDays(-6));
        var result = VerboseCleanup.Run(_dir, [], 7, 1_000_000, Now, null);
        Assert.True(File.Exists(recent));
        Assert.Equal((0, 0L), result);
    }

    [Fact]
    public void Deletes_oldest_first_until_under_the_cap()
    {
        var a = Make("a.log", 100, Now.AddDays(-3));
        var b = Make("b.log", 100, Now.AddDays(-2));
        var c = Make("c.log", 100, Now.AddDays(-1));
        var result = VerboseCleanup.Run(_dir, [], 7, 250, Now, null);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b));
        Assert.True(File.Exists(c));
        Assert.Equal((1, 100L), result);
    }

    [Fact]
    public void Never_deletes_keep()
    {
        var keep = Make("keep.log", 100, Now.AddDays(-30));
        var other = Make("other.log", 100, Now.AddDays(-1));
        VerboseCleanup.Run(_dir, [], 7, 50, Now, keep);
        Assert.True(File.Exists(keep));
        Assert.False(File.Exists(other));
    }

    [Fact]
    public void Skips_a_locked_file_and_carries_on()
    {
        var locked = Make("locked.log", 10, Now.AddDays(-9));
        var old = Make("old.log", 10, Now.AddDays(-9));
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = VerboseCleanup.Run(_dir, [], 7, 1_000_000, Now, null);
            Assert.Equal((1, 10L), result);
        }
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void Deletes_old_extra_files()
    {
        var oldExtra = Make("profile/chrome_debug.log", 10, Now.AddDays(-9));
        var newExtra = Make("profile2/chrome_debug.log", 10, Now.AddDays(-1));
        var result = VerboseCleanup.Run(Path.Combine(_dir, "verbose"), [oldExtra, newExtra, Path.Combine(_dir, "none.log")], 7, 1_000_000, Now, null);
        Assert.False(File.Exists(oldExtra));
        Assert.True(File.Exists(newExtra));
        Assert.Equal((1, 10L), result);
    }

    [Fact]
    public void Missing_folder_is_zero()
    {
        var result = VerboseCleanup.Run(Path.Combine(_dir, "nothing"), [], 7, 1_000_000, Now, null);
        Assert.Equal((0, 0L), result);
    }

    [Fact]
    public void Traces_folder_is_cleaned_by_age_and_its_own_cap()
    {
        var log = Make("verbose/verbose-a.log", 150, Now.AddDays(-1));
        var oldTrace = Make("traces/trace-old-black.etl", 10, Now.AddDays(-8));
        var olderTrace = Make("traces/trace-1-mark.etl", 60, Now.AddDays(-3));
        var newTrace = Make("traces/trace-2-mark.etl", 60, Now.AddDays(-2));

        // The verbose folder may hold 1000 bytes and fits with its 150; the traces folder has its own cap, 100 bytes,
        // and does not fit with 120.
        var result = VerboseCleanup.RunWithTraces(Path.Combine(_dir, "verbose"), [], Path.Combine(_dir, "traces"), 7, 1000, 100, Now, null);

        Assert.True(File.Exists(log));
        Assert.False(File.Exists(oldTrace));
        Assert.False(File.Exists(olderTrace));
        Assert.True(File.Exists(newTrace));
        Assert.Equal((2, 70L), result);
    }

    [Fact]
    public void The_traces_cap_is_20000_MB_whatever_MaxMegabytes_says()
    {
        Assert.Equal(20000L * 1024 * 1024, VerboseCleanup.TracesMaxBytes);
    }

    [Fact]
    public void Never_deletes_wpr_working_files_in_the_traces_tmp_folder()
    {
        // wpr's files while it records: old and over the cap, still left alone, and not counted against the cap.
        var working = Make("traces/tmp/wpr-working.etl", 500, Now.AddDays(-30));
        var nested = Make("traces/tmp/sub/more.etl", 500, Now.AddDays(-30));
        var trace = Make("traces/trace-1-mark.etl", 60, Now.AddDays(-1));

        var result = VerboseCleanup.RunWithTraces(Path.Combine(_dir, "verbose"), [], Path.Combine(_dir, "traces"), 7, 100, 100, Now, null);

        Assert.True(File.Exists(working));
        Assert.True(File.Exists(nested));
        Assert.True(File.Exists(trace));
        Assert.Equal((0, 0L), result);
    }

    [Fact]
    public void A_missing_traces_folder_leaves_the_verbose_cleanup_as_it_is()
    {
        var old = Make("verbose/old.log", 10, Now.AddDays(-8));

        var result = VerboseCleanup.RunWithTraces(Path.Combine(_dir, "verbose"), [], Path.Combine(_dir, "no-traces"), 7, 1_000_000, 1_000_000, Now, null);

        Assert.False(File.Exists(old));
        Assert.Equal((1, 10L), result);
    }

    [Fact]
    public void Chromium_live_logs_name_each_profile()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "TvLauncher", "WebView2-youtube"));
        Directory.CreateDirectory(Path.Combine(_dir, "TvLauncher", "other"));
        var logs = VerboseCleanup.ChromiumLiveLogs(_dir);
        Assert.Equal([
            Path.Combine(_dir, "TvLauncher", "WebView2-youtube", "chrome_debug.log"),
            Path.Combine(_dir, "TvLauncher", "WebView2-youtube", "EBWebView", "chrome_debug.log")], logs);
    }
}
