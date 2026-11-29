using System.IO;
using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class TraceRecorderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "trace-recorder-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private readonly FakeTasks _tasks;
    // Polls (250 ms) fire at once and move the clock on, so a 60 s wait takes no real time.
    private readonly ManualTime _time = new() { AutoAdvanceUpTo = TimeSpan.FromSeconds(1) };

    public TraceRecorderTests() => _tasks = new FakeTasks(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private TraceRecorder Recorder(bool traceOn = true) => new(_tasks, _dir, traceOn, line => { lock (_log) _log.Add(line); }, _time);

    private string[] Log()
    {
        lock (_log)
            return [.. _log];
    }

    [Fact]
    public async Task Save_asks_the_save_task_with_the_reason_and_logs_the_file()
    {
        var recorder = Recorder();

        var result = await recorder.SaveAsync(TraceReason.QuietKey, "thumbnail 20261129-200000-quiet-key.jpg");

        Assert.Equal("saved", result);
        Assert.Equal([TraceRecorder.SaveTask], _tasks.Runs);
        Assert.Equal(["quiet-key"], _tasks.Requests);
        Assert.Equal(["saved trace-20261129-200000-quiet-key.etl (quiet-key); thumbnail 20261129-200000-quiet-key.jpg"], Log());
    }

    [Fact]
    public async Task Start_asks_the_start_task_and_logs_recording()
    {
        var recorder = Recorder();

        await recorder.StartAsync();

        Assert.Equal([TraceRecorder.StartTask], _tasks.Runs);
        Assert.Equal(["recording in memory"], Log());
        Assert.False(File.Exists(Path.Combine(_dir, TraceRecorder.RequestFile)));
    }

    [Fact]
    public async Task A_result_left_from_before_is_not_taken_for_this_one()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, TraceRecorder.ResultFile), "saved trace-old-black.etl");
        _tasks.Answer = _ => null;
        var recorder = Recorder();

        var result = await recorder.SaveAsync(TraceReason.Black);

        Assert.StartsWith("failed: no answer from TvLauncherTraceSave", result);
    }

    [Fact]
    public async Task No_answer_in_60_s_fails_and_the_next_save_can_go()
    {
        _tasks.Answer = _ => null;
        var recorder = Recorder();

        var first = await recorder.SaveAsync(TraceReason.Black);
        _tasks.Answer = FakeTasks.Saved;
        var second = await recorder.SaveAsync(TraceReason.Mark);

        Assert.Equal("failed: no answer from TvLauncherTraceSave in 60 s", first);
        Assert.True(_time.Elapsed >= TraceRecorder.ResultWait);
        Assert.Equal("saved", second);
        Assert.Equal("failed: no answer from TvLauncherTraceSave in 60 s (black)", Log()[0]);
    }

    [Fact]
    public async Task The_scripts_failure_is_passed_on()
    {
        _tasks.Answer = _ => "failed: wpr -stop exit 1";
        var recorder = Recorder();

        var result = await recorder.SaveAsync(TraceReason.Mark);

        Assert.Equal("failed: wpr -stop exit 1", result);
        Assert.Equal(["failed: wpr -stop exit 1 (mark)"], Log());
    }

    [Fact]
    public async Task Busy_while_a_save_runs()
    {
        var release = new TaskCompletionSource();
        _tasks.Hold = release.Task;
        var recorder = Recorder();

        var first = recorder.SaveAsync(TraceReason.Black);
        await _tasks.Started.Task;
        var second = await recorder.SaveAsync(TraceReason.Mark);
        release.SetResult();

        Assert.Equal("busy", second);
        Assert.Equal("saved", await first);
        Assert.Equal(["busy (mark)", "saved trace-20261129-200000-black.etl (black)"], Log());
        Assert.Single(_tasks.Runs);
    }

    [Fact]
    public async Task Off_saves_nothing_but_logs_the_trigger()
    {
        var recorder = Recorder(traceOn: false);

        await recorder.StartAsync();
        var result = await recorder.SaveAsync(TraceReason.QuietKey, "thumbnail x.jpg");

        Assert.Equal("off", result);
        Assert.Empty(_tasks.Runs);
        Assert.Equal(["off (quiet-key); thumbnail x.jpg"], Log());
    }

    [Fact]
    public async Task Limit_is_logged()
    {
        var recorder = Recorder();
        for (var i = 0; i < TraceTriggers.AutomaticPerDay; i++)
            Assert.Equal("saved", await recorder.SaveAsync(TraceReason.Black));

        var result = await recorder.SaveAsync(TraceReason.QuietKey);

        Assert.Equal("limit", result);
        Assert.Equal("limit (quiet-key)", Log()[^1]);
        Assert.Equal(TraceTriggers.AutomaticPerDay, _tasks.Runs.Count);
    }

    [Fact]
    public async Task Missing_task_logs_once_and_others_carry_on()
    {
        _tasks.Missing = true;
        var recorder = Recorder();

        await recorder.StartAsync();
        var black = await recorder.SaveAsync(TraceReason.Black);
        var mark = await recorder.SaveAsync(TraceReason.Mark);

        Assert.Equal("failed: no trace task", black);
        Assert.Equal("failed: no trace task", mark);
        // Asked once; after that the recorder knows there is no task and asks Windows no more.
        Assert.Equal([TraceRecorder.StartTask], _tasks.Runs);
        var log = Log();
        Assert.Single(log, l => l.Contains("no traces this run"));
        Assert.Equal("failed to start: no task TvLauncherTraceStart; no traces this run (set up with setup\\minipc-verbose-trace.ps1)", log[0]);
        Assert.Equal(["failed: no trace task (black)", "failed: no trace task (mark)"], log[1..]);
    }

    [Fact]
    public async Task A_refused_run_fails_that_save_only()
    {
        _tasks.Refuse = "schtasks /run exit 1: ERROR: Access is denied.";
        var recorder = Recorder();

        var first = await recorder.SaveAsync(TraceReason.Black);
        _tasks.Refuse = null;
        var second = await recorder.SaveAsync(TraceReason.Black);

        Assert.Equal("failed: schtasks /run exit 1: ERROR: Access is denied.", first);
        Assert.Equal("saved", second);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_made_fails_without_throwing()
    {
        // A file where the folder should be.
        File.WriteAllText(_dir, "");
        try
        {
            var recorder = Recorder();

            var result = await recorder.SaveAsync(TraceReason.Mark);

            Assert.StartsWith("failed: IOException", result);
            Assert.Empty(_tasks.Runs);
        }
        finally
        {
            File.Delete(_dir);
        }
    }

    [Fact]
    public async Task Schtasks_tells_a_missing_task()
    {
        // A name no PC has: schtasks only reports that it cannot find it.
        var name = "TvLauncherTest-" + Guid.NewGuid().ToString("N");

        var ex = await Assert.ThrowsAsync<TraceTaskException>(() => new SchtasksTraceTasks().RunAsync(name));

        Assert.True(ex.Missing);
        Assert.Equal("no task " + name, ex.Message);
    }

    /// <summary>Stands in for the scheduled tasks: reads the request and writes the answer as the trace script does.</summary>
    private sealed class FakeTasks(string folder) : ITraceTasks
    {
        public static string? Saved(string? reason) => reason is null ? "recording" : $"saved trace-20261129-200000-{reason}.etl";

        public List<string> Runs { get; } = [];
        public List<string> Requests { get; } = [];
        public Func<string?, string?> Answer { get; set; } = Saved;
        public bool Missing { get; set; }
        public string? Refuse { get; set; }
        public Task? Hold { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task RunAsync(string name)
        {
            lock (Runs)
                Runs.Add(name);
            if (Missing)
                throw new TraceTaskException("no task " + name, missing: true);
            if (Refuse is { } why)
                throw new TraceTaskException(why, missing: false);
            string? reason = null;
            var request = Path.Combine(folder, TraceRecorder.RequestFile);
            if (name == TraceRecorder.SaveTask && File.Exists(request))
            {
                reason = File.ReadAllText(request);
                File.Delete(request);
                Requests.Add(reason);
            }
            Started.TrySetResult();
            if (Hold is { } hold)
                await hold;
            if (Answer(reason) is { } answer)
                File.WriteAllText(Path.Combine(folder, TraceRecorder.ResultFile), answer);
        }
    }
}
