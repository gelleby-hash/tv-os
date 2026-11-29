using System.Diagnostics;
using System.IO;

namespace TvLauncher.Diagnostics;

/// <summary>How the launcher starts a scheduled task. A fake in the tests.</summary>
public interface ITraceTasks
{
    /// <summary>
    /// Starts the task and returns once Windows has taken the request, not when the task ends. Throws
    /// <see cref="TraceTaskException"/> when it cannot be started.
    /// </summary>
    Task RunAsync(string name);
}

/// <summary>A task that could not be started; <see cref="Missing"/> when there is no such task.</summary>
public sealed class TraceTaskException(string message, bool missing) : Exception(message)
{
    public bool Missing { get; } = missing;
}

/// <summary>
/// The verbose log's Trace part. Windows Performance Recorder needs administrator rights and the launcher has none, so
/// two scheduled tasks running with highest privileges do the recording (setup\minipc-verbose-trace.ps1 makes them,
/// trace\verbose-trace.ps1 is what they run): <see cref="StartTask"/> starts a recording kept in memory, and
/// <see cref="SaveTask"/> saves it and starts it again, or only ends it when asked to cancel. The launcher writes the
/// reason to <see cref="RequestFile"/> in its own verbose traces folder before a save (the tasks only read it), and
/// each task answers in
/// <see cref="ResultFile"/> in <see cref="OutputFolder"/>, beside the saved traces, which the launcher waits for up to
/// <see cref="ResultWait"/>. Only administrators can write in that folder (the setup script sets it so; the launcher
/// may read and delete its files), so the elevated script cannot be steered by files the launcher writes. It does run
/// with the user's environment block, which it does not trust, and as "Mini pc" is an administrator, UAC is not a
/// security boundary on the box anyway. One at a time (a trigger meanwhile is busy), within the day's limits
/// (<see cref="TraceTriggers"/>). Each trigger gets one line through the log action, and so does a failed start; with no
/// task at all the first failure says so and Windows is not asked again this run. Never throws, and never works on the
/// calling thread.
/// </summary>
public sealed class TraceRecorder
{
    public const string StartTask = "TvLauncherTraceStart";
    public const string SaveTask = "TvLauncherTraceSave";
    public const string RequestFile = "request.txt";
    /// <summary>The request that ends the recording without saving it or starting it again.</summary>
    public const string CancelRequest = "cancel";
    public const string ResultFile = "last-result.txt";

    /// <summary>Where the tasks save the traces and their answers: C:\ProgramData\TvLauncherTraces, a folder of its own.</summary>
    public static readonly string OutputFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TvLauncherTraces");
    public static readonly TimeSpan ResultWait = TimeSpan.FromSeconds(60);

    private const string NoTask = "failed: no trace task";
    private const int LongestAnswer = 200;
    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(250);

    private readonly ITraceTasks _tasks;
    private readonly string _requests;
    private readonly string _output;
    private readonly bool _on;
    private readonly Action<string> _log;
    private readonly TimeProvider _time;
    private readonly TraceTriggers _triggers;
    private readonly object _lock = new();
    private bool _noTask;

    /// <summary><paramref name="log"/> gets the part's lines without the part's name, from any thread.</summary>
    public TraceRecorder(ITraceTasks tasks, string requestFolder, string outputFolder, bool traceOn, Action<string> log, TimeProvider? time = null)
    {
        _tasks = tasks;
        _requests = requestFolder;
        _output = outputFolder;
        _on = traceOn;
        _log = log;
        _time = time ?? TimeProvider.System;
        _triggers = new TraceTriggers(traceOn);
    }

    /// <summary>
    /// The trace at the launcher's start. With verbose logging off: nothing at all, no recorder, no task run, nothing
    /// written (owner, 2026-11-29). With it on: the recorder, which starts the recording with Trace on, and with Trace
    /// off cancels one an earlier run left going (<see cref="CancelAsync"/>). <c>Begun</c> ends when that has been asked.
    /// </summary>
    public static (TraceRecorder? Recorder, Task Begun) AtStart(ITraceTasks tasks, string requestFolder, string outputFolder,
        bool verboseOn, bool traceOn, Action<string> log, TimeProvider? time = null)
    {
        if (!verboseOn)
            return (null, Task.CompletedTask);
        var recorder = new TraceRecorder(tasks, requestFolder, outputFolder, traceOn, log, time);
        return (recorder, traceOn ? recorder.StartAsync() : recorder.CancelAsync());
    }

    /// <summary>Starts the recording (at the launcher's start). Nothing with the part off, or while a save runs.</summary>
    public Task StartAsync() => Task.Run(async () =>
    {
        lock (_lock)
        {
            if (!_on || _noTask || _triggers.Busy)
                return;
            _triggers.Busy = true;
        }
        try
        {
            var answer = await RunAsync(StartTask, null);
            Log(answer == "recording" ? "recording in memory" : "failed to start: " + Cut(answer.StartsWith("failed: ") ? answer[8..] : answer));
        }
        finally
        {
            Done();
        }
    });

    /// <summary>
    /// Saves the trace for <paramref name="reason"/>: "saved", "busy", "limit", "off" or "failed: why". The line logged
    /// ends with <paramref name="note"/> when one is given (the thumbnail).
    /// </summary>
    public Task<string> SaveAsync(TraceReason reason, string? note = null) => Task.Run(async () =>
    {
        var name = TraceTriggers.Name(reason);
        var tail = $" ({name})" + (note is null ? "" : "; " + note);
        bool noTask;
        var decision = TraceDecision.Off;
        lock (_lock)
        {
            noTask = _on && _noTask;
            if (!noTask)
                decision = _triggers.Decide(reason, _time.GetLocalNow().DateTime);
        }
        if (noTask)
        {
            Log(NoTask + tail);
            return NoTask;
        }
        switch (decision)
        {
            case TraceDecision.Busy:
                Log("busy" + tail);
                return "busy";
            case TraceDecision.Limit:
                Log("limit" + tail);
                return "limit";
            case TraceDecision.Off:
                Log("off" + tail);
                return "off";
        }
        try
        {
            var answer = await RunAsync(SaveTask, reason);
            if (answer.StartsWith("saved "))
            {
                Log("saved " + Cut(answer[6..]) + tail);
                return "saved";
            }
            if (!answer.StartsWith("failed: "))
                answer = "failed: unexpected answer " + Cut(answer);
            Log(Cut(answer) + tail);
            return Cut(answer);
        }
        finally
        {
            Done();
        }
    });

    /// <summary>
    /// Ends the recording without saving it or starting it again: at the launcher's stop when Trace was on, and at the
    /// start when verbose logging is on and Trace is off, since a recording an earlier run started goes on until it is
    /// cancelled. Asks the save task
    /// with the request <see cref="CancelRequest"/> and returns once Windows has taken it, without waiting for the
    /// answer. Nothing when the administrators' folder is missing (the tasks were never set up) or the tasks are known
    /// to be missing; a task found missing now is not logged, as there is then nothing to cancel.
    /// </summary>
    public Task CancelAsync() => Task.Run(async () =>
    {
        lock (_lock)
        {
            if (_noTask)
                return;
        }
        try
        {
            if (!Directory.Exists(_output))
                return;
            Directory.CreateDirectory(_requests);
            File.WriteAllText(Path.Combine(_requests, RequestFile), CancelRequest);
            await _tasks.RunAsync(SaveTask);
            Log("asked to cancel the recording");
        }
        catch (TraceTaskException ex) when (ex.Missing)
        {
            lock (_lock)
                _noTask = true;
        }
        catch (Exception ex)
        {
            Log("cancel failed: " + ex.GetType().Name + ": " + Cut(ex.Message));
        }
    });

    // The task's answer, or "failed: why" when there is none. With no such task, says so once and asks no more.
    private async Task<string> RunAsync(string task, TraceReason? reason)
    {
        try
        {
            // The setup script makes it; without it the task has nowhere to answer.
            if (!Directory.Exists(_output))
                return $"failed: no folder {_output} (set up with setup\\minipc-verbose-trace.ps1)";
            var result = Path.Combine(_output, ResultFile);
            // An answer left from before is not this one's.
            File.Delete(result);
            if (reason is { } r)
            {
                Directory.CreateDirectory(_requests);
                File.WriteAllText(Path.Combine(_requests, RequestFile), TraceTriggers.Name(r));
            }
            await _tasks.RunAsync(task);
            var started = _time.GetTimestamp();
            while (true)
            {
                if (Answer(result) is { } answer && (reason is not { } asked || IsFor(answer, asked)))
                    return answer;
                if (_time.GetElapsedTime(started) >= ResultWait)
                    return $"failed: no answer from {task} in {ResultWait.TotalSeconds:0} s";
                await Task.Delay(PollEvery, _time);
            }
        }
        catch (TraceTaskException ex) when (ex.Missing)
        {
            lock (_lock)
                _noTask = true;
            return $"failed: {ex.Message}; no traces this run (set up with setup\\minipc-verbose-trace.ps1)";
        }
        catch (TraceTaskException ex)
        {
            return "failed: " + ex.Message;
        }
        catch (Exception ex)
        {
            return "failed: " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    // The answer once the task has written it: null while there is none, or it is empty or still being written.
    private static string? Answer(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd().Trim();
            return text.Length == 0 ? null : text;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // False for a save's answer naming another reason's trace: a late answer from an earlier save, written after this
    // save cleared the old one. Anything else is this save's answer.
    private static bool IsFor(string answer, TraceReason reason)
    {
        if (!answer.StartsWith("saved "))
            return true;
        var file = answer[6..].Split(';')[0].Trim();
        return file.EndsWith("-" + TraceTriggers.Name(reason) + ".etl", StringComparison.Ordinal);
    }

    // One short line of the answer, however long or odd what is in the file.
    private static string Cut(string text)
    {
        var line = string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
        return line.Length > LongestAnswer ? line[..LongestAnswer] + "..." : line;
    }

    private void Done()
    {
        lock (_lock)
            _triggers.Busy = false;
    }

    private void Log(string line)
    {
        try
        {
            _log(line);
        }
        catch (Exception)
        {
            // Logging must never break the launcher.
        }
    }
}

/// <summary>Starts the tasks with schtasks, which a process that is not elevated may do for its own user's tasks.</summary>
internal sealed class SchtasksTraceTasks : ITraceTasks
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(15);

    public async Task RunAsync(string name)
    {
        var (code, output) = await SchtasksAsync("/run", "/tn", name);
        if (code == 0)
            return;
        // schtasks gives exit 1 for a missing task and for a refused one alike; asking for the task tells them apart.
        var (queried, _) = await SchtasksAsync("/query", "/tn", name);
        if (queried != 0)
            throw new TraceTaskException("no task " + name, missing: true);
        var first = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        throw new TraceTaskException($"schtasks /run exit {code}: {first}", missing: false);
    }

    private static async Task<(int Code, string Output)> SchtasksAsync(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new TraceTaskException("schtasks did not start", missing: false);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(Longest);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill();
            }
            catch (Exception)
            {
                // Gone by itself meanwhile.
            }
            throw new TraceTaskException($"schtasks gave no answer in {Longest.TotalSeconds:0} s", missing: false);
        }
        return (process.ExitCode, await error + await output);
    }
}
