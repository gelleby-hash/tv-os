using System.Diagnostics;
using System.IO;
using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class VerboseLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tvlauncher-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTime _time = new();

    public VerboseLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string NormalPath => Path.Combine(_dir, "launcher.log");

    private TimingLog Normal() => new(NormalPath, _time);

    private string[] NormalLines() => File.Exists(NormalPath) ? File.ReadAllLines(NormalPath) : [];

    [Fact]
    public void Write_lines_reach_the_file_in_order()
    {
        using var log = VerboseLog.Open(Path.Combine(_dir, "verbose"), Normal())!;
        log.Write("key", "one");
        log.Write("page", "two");
        log.Write("key", "three");
        log.Flush();

        var lines = File.ReadAllLines(log.FilePath).Select(l => l.Split('\t')).ToList();
        Assert.Equal(["key: one", "page: two", "key: three"], lines.Select(l => l[1]));
        Assert.All(lines, l =>
        {
            Assert.Equal(3, l.Length);
            Assert.Equal("-", l[2]);
        });
        Assert.Matches(@"^verbose-\d{8}-\d{6}\.log$", Path.GetFileName(log.FilePath));
    }

    [Fact]
    public void Write_does_not_block_when_the_disk_is_slow()
    {
        using var log = new VerboseLog(Path.Combine(_dir, "v.log"), _ => Thread.Sleep(2000), Normal(), _time);
        log.Write("x", "first");
        Thread.Sleep(50);

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
            log.Write("x", "line " + i);
        watch.Stop();

        Assert.True(watch.ElapsedMilliseconds < 100, "1000 writes took " + watch.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public void Full_queue_drops_and_reports_the_count()
    {
        var gate = new ManualResetEventSlim();
        var written = new List<string>();
        using var log = new VerboseLog(Path.Combine(_dir, "v.log"), text =>
        {
            gate.Wait();
            lock (written)
                written.Add(text);
        }, Normal(), _time, capacity: 100);

        for (var i = 0; i < 150; i++)
            log.Write("x", "line " + i);
        gate.Set();
        log.Flush();

        string all;
        lock (written)
            all = string.Concat(written);
        Assert.Equal(100, all.Split('\n').Count(l => l.Contains("\tx: line ")));
        Assert.Contains("verbose: 50 lines dropped", all);
    }

    [Fact]
    public void Unwritable_folder_gives_null_and_one_normal_log_line()
    {
        var blocker = Path.Combine(_dir, "file");
        File.WriteAllText(blocker, "x");

        var log = VerboseLog.Open(Path.Combine(blocker, "verbose"), Normal());

        Assert.Null(log);
        var lines = NormalLines();
        Assert.Single(lines);
        Assert.Contains("verbose:", lines[0]);
    }

    [Fact]
    public void Write_failure_mid_run_stops_after_one_normal_log_line()
    {
        var calls = 0;
        using var log = new VerboseLog(Path.Combine(_dir, "v.log"), _ =>
        {
            calls++;
            throw new IOException("disk full");
        }, Normal(), _time);

        log.Write("x", "one");
        log.Flush();
        log.Write("x", "two");
        log.Flush();
        log.Flush();

        Assert.Equal(1, calls);
        var lines = NormalLines();
        Assert.Single(lines);
        Assert.Contains("verbose: stopped", lines[0]);
        Assert.Contains("disk full", lines[0]);
    }
}
