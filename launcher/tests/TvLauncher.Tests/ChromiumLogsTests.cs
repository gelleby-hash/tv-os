using System.IO;
using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class ChromiumLogsTests : IDisposable
{
    private static readonly DateTime Started = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "chromium-logs-" + Guid.NewGuid().ToString("N"));

    public ChromiumLogsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Make(string relative, DateTime lastWriteLocal)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "log");
        File.SetLastWriteTime(path, lastWriteLocal);
        return path;
    }

    [Fact]
    public void WithLogging_adds_logging_at_level()
    {
        Assert.Equal("--a --enable-logging --v=1", ChromiumLogs.WithLogging("--a", 1));
        Assert.Equal("--enable-logging --v=0", ChromiumLogs.WithLogging("", 0));
    }

    [Fact]
    public void WithLogging_without_level_is_unchanged()
    {
        Assert.Equal("--a", ChromiumLogs.WithLogging("--a", null));
        Assert.Equal("", ChromiumLogs.WithLogging("", null));
    }

    [Fact]
    public void LevelToUse_needs_the_console_without_a_window()
    {
        var asked = 0;
        Assert.Null(ChromiumLogs.LevelToUse(false, 1, () => { asked++; return true; }));
        Assert.Equal(0, asked);
        Assert.Equal(1, ChromiumLogs.LevelToUse(true, 1, () => { asked++; return true; }));
        Assert.Equal(1, asked);
        Assert.Null(ChromiumLogs.LevelToUse(true, 2, () => false));
    }

    [Fact]
    public void MoveLast_moves_each_profiles_log_with_its_time()
    {
        var time = new DateTime(2026, 11, 28, 9, 5, 7, DateTimeKind.Local);
        var inProfile = Make("TvLauncher/WebView2-youtube/chrome_debug.log", time);
        var inSub = Make("TvLauncher/WebView2-netflix/EBWebView/chrome_debug.log", time);
        var verbose = Path.Combine(_dir, "TvLauncher", "verbose");

        var moved = ChromiumLogs.MoveLast(_dir, verbose, Started);

        Assert.Equal(2, moved);
        Assert.False(File.Exists(inProfile));
        Assert.False(File.Exists(inSub));
        Assert.True(File.Exists(Path.Combine(verbose, "chromium", "youtube", "chrome-20261128-090507.log")));
        Assert.True(File.Exists(Path.Combine(verbose, "chromium", "netflix", "chrome-20261128-090507.log")));
    }

    [Fact]
    public void MoveLast_with_no_logs_is_zero()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "TvLauncher", "WebView2-youtube"));
        Assert.Equal(0, ChromiumLogs.MoveLast(_dir, Path.Combine(_dir, "TvLauncher", "verbose"), Started));
        Assert.Equal(0, ChromiumLogs.MoveLast(Path.Combine(_dir, "none"), Path.Combine(_dir, "v"), Started));
    }
}
