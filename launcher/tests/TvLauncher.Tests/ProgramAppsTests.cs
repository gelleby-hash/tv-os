using System.IO;
using System.ComponentModel;
using TvLauncher.Apps;
using TvLauncher.Config;

namespace TvLauncher.Tests;

public sealed class ProgramAppsTests
{
    private const string Exe = @"C:\Program Files\Plex\Plex HTPC\Plex HTPC.exe";
    private static readonly IntPtr Window = new(0x1234);

    // Each 100 ms window check fires at once and moves the clock on, so the wait runs in no real time and the
    // clock reads exactly the checks made. A fake process can act at a given clock reading through OnCheck.
    private readonly ManualTime _time = new() { AutoAdvanceUpTo = ProgramApps.CheckEvery };
    private readonly FakeProgramHost _host;
    private readonly List<string> _logs = new();
    private int _stepAsides, _comeBacks;

    public ProgramAppsTests() => _host = new FakeProgramHost(_time);

    private ProgramApps Apps() => new(
        _host,
        () => Interlocked.Increment(ref _stepAsides),
        () => Interlocked.Increment(ref _comeBacks),
        line =>
        {
            lock (_logs)
                _logs.Add(line);
        },
        _time);

    private string[] Logs()
    {
        lock (_logs)
            return _logs.ToArray();
    }

    private static AppEntry PlexHtpc(bool pauseKey = true)
    {
        var path = Path.GetTempFileName();
        try
        {
            var key = pauseKey ? ", \"PauseKey\": \"Ctrl+P\"" : "";
            File.WriteAllText(path, "{ \"Apps\": [ { \"Id\": \"plexhtpc\", \"Name\": \"Plex HTPC\", \"Icon\": \"icons/plex.svg\", "
                + "\"Program\": \"C:\\\\Program Files\\\\Plex\\\\Plex HTPC\\\\Plex HTPC.exe\"" + key
                + " } ], \"HomeKeyVk\": 172, \"SpotlightFolders\": [] }");
            return LauncherConfig.Load(path).Apps.Single().Default;
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Task Within(Task task) => task.WaitAsync(TimeSpan.FromSeconds(5));

    // A completed open of a running program, its window in front.
    private async Task<(ProgramApps apps, FakeProcess process)> OpenedAsync(AppEntry? entry = null)
    {
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window };
        _host.Running = process;
        await Within(apps.OpenAsync(entry ?? PlexHtpc()));
        Assert.Equal(1, _stepAsides);
        return (apps, process);
    }

    [Fact]
    public async Task Open_NotRunning_StartsWaitsActivatesStepsAside()
    {
        var apps = Apps();
        var entry = PlexHtpc();
        var process = new FakeProcess(4321, _time) { Window = Window, WindowAt = TimeSpan.FromSeconds(1.2) };
        _host.Started = process;
        _host.OnActivate = () => Assert.Equal(0, _stepAsides);

        await Within(apps.OpenAsync(entry));

        Assert.Equal([$"find {Exe}", $"start {Exe}", "activate 0x1234"], _host.Calls());
        Assert.Equal(1, _stepAsides);
        Assert.Same(entry, apps.Aside);
        Assert.Equal(Window, apps.AsideWindow);
        Assert.Contains("program plexhtpc: started (pid 4321)", Logs());
        Assert.Contains("program plexhtpc: window after 1.2 s", Logs());
    }

    [Fact]
    public async Task Open_Running_DoesNotStart()
    {
        var apps = Apps();
        _host.Running = new FakeProcess(4321, _time) { Window = Window };

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal([$"find {Exe}", "activate 0x1234"], _host.Calls());
        Assert.Equal(1, _stepAsides);
        Assert.Equal(TimeSpan.Zero, _time.Elapsed);
        Assert.Contains("program plexhtpc: found running (pid 4321)", Logs());
        Assert.Contains("program plexhtpc: window after 0.0 s", Logs());
    }

    [Fact]
    public async Task Open_RunningMinimised_ActivatesAndStepsAside()
    {
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window, Minimised = true };
        _host.Running = process;

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal([$"find {Exe}", "activate 0x1234"], _host.Calls());
        Assert.False(process.Minimised);
        Assert.Equal(1, _stepAsides);
        Assert.Equal(Window, apps.AsideWindow);
    }

    [Fact]
    public async Task Open_NoWindowIn20s_StaysHome()
    {
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window, WindowAt = TimeSpan.FromSeconds(21) };
        _host.Started = process;

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(ProgramApps.WindowWait, _time.Elapsed);
        Assert.Equal(0, _stepAsides);
        Assert.Null(apps.Aside);
        Assert.Equal(IntPtr.Zero, apps.AsideWindow);
        Assert.Contains("program plexhtpc: no window after 20 s", Logs());

        var checks = process.Checks;
        _time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.Equal(checks, process.Checks);
        Assert.DoesNotContain(_host.Calls(), c => c.StartsWith("activate"));
        Assert.Equal(0, _stepAsides);
        Assert.Null(apps.Aside);
    }

    [Fact]
    public async Task Open_ExitsBeforeWindow_StaysHome()
    {
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window, WindowAt = TimeSpan.FromSeconds(1) };
        process.OnCheck = at =>
        {
            if (at == TimeSpan.FromSeconds(0.5))
                process.Exit(1);
        };
        _host.Started = process;

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(6, process.Checks); // 0.0 to 0.5 s, none after the exit
        Assert.Equal(TimeSpan.FromSeconds(0.5), _time.Elapsed);
        Assert.Equal(0, _stepAsides);
        Assert.Null(apps.Aside);
        Assert.Contains("program plexhtpc: exited before its window showed", Logs());
        Assert.DoesNotContain(_host.Calls(), c => c.StartsWith("activate"));
    }

    [Fact]
    public async Task Open_StartThrows_StaysHomeAndLogs()
    {
        var apps = Apps();
        _host.StartFails = new Win32Exception("The system cannot find the file specified");

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(0, _stepAsides);
        Assert.Null(apps.Aside);
        Assert.Contains("program plexhtpc: could not start: The system cannot find the file specified", Logs());
    }

    [Fact]
    public async Task Open_Twice_SecondIgnored()
    {
        var time = new ManualTime(); // no auto advance: the first open waits at its first check
        var host = new FakeProgramHost(time) { Started = new FakeProcess(4321, time) { Window = Window, WindowAt = TimeSpan.FromSeconds(1) } };
        var logs = new List<string>();
        var apps = new ProgramApps(host, () => { }, () => { }, line => { lock (logs) logs.Add(line); }, time);

        var first = apps.OpenAsync(PlexHtpc());
        var second = apps.OpenAsync(PlexHtpc());
        await Within(second);

        Assert.False(first.IsCompleted);
        Assert.Single(host.Calls(), c => c.StartsWith("start"));
        lock (logs)
            Assert.Contains("program plexhtpc: already opening", logs);
    }

    [Fact]
    public async Task BeforeHome_WhileWaiting_CancelsOpen()
    {
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window, WindowAt = TimeSpan.FromSeconds(1) };
        var sent = true;
        process.OnCheck = at =>
        {
            if (at == TimeSpan.FromSeconds(0.5))
                sent = apps.BeforeHome();
        };
        _host.Started = process;
        _host.ForegroundPid = process.Id;

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(6, process.Checks);
        Assert.DoesNotContain(_host.Calls(), c => c.StartsWith("activate"));
        Assert.Empty(_host.Keys);
        Assert.False(sent);
        Assert.Equal(0, _stepAsides);
        Assert.Null(apps.Aside);
        Assert.Contains("program plexhtpc: open cancelled by Home", Logs());

        // Its window showing later changes nothing.
        _time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.Equal(6, process.Checks);
        Assert.Equal(0, _stepAsides);
    }

    [Fact]
    public async Task CancelOpen_WhileWaiting_StopsIt()
    {
        // Another tile picked during the wait: the open ends with nothing brought forward and no key.
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window, WindowAt = TimeSpan.FromSeconds(1) };
        process.OnCheck = at =>
        {
            if (at == TimeSpan.FromSeconds(0.5))
                apps.CancelOpen();
        };
        _host.Started = process;
        _host.ForegroundPid = process.Id;

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(6, process.Checks);
        Assert.DoesNotContain(_host.Calls(), c => c.StartsWith("activate") || c.StartsWith("key"));
        Assert.Empty(_host.Keys);
        Assert.Equal(0, _stepAsides);
        Assert.Null(apps.Aside);
        Assert.Contains("program plexhtpc: open cancelled", Logs());

        // Its window showing later changes nothing.
        _time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.Equal(6, process.Checks);
        Assert.Equal(0, _stepAsides);
    }

    [Fact]
    public async Task CancelOpen_WhileAside_ChangesNothing()
    {
        var entry = PlexHtpc();
        var (apps, process) = await OpenedAsync(entry);
        _host.ForegroundPid = process.Id;
        _host.ClearCalls();

        apps.CancelOpen();

        Assert.Same(entry, apps.Aside);
        Assert.Equal(Window, apps.AsideWindow);
        Assert.Empty(_host.Keys);
        Assert.Empty(_host.Calls());
        Assert.Equal(0, _comeBacks);
        Assert.DoesNotContain(Logs(), l => l.Contains("cancelled"));
    }

    [Fact]
    public async Task BeforeHome_ProgramInFront_SendsPauseKey()
    {
        var (apps, process) = await OpenedAsync();
        _host.ForegroundPid = process.Id;

        Assert.True(apps.BeforeHome());

        Assert.Single(_host.Keys);
        Assert.Equal(new KeyChord(0x50, Ctrl: true), _host.Keys[0]);
        Assert.Null(apps.Aside);
        Assert.Equal(IntPtr.Zero, apps.AsideWindow);
        Assert.Contains("pause plexhtpc: sent Ctrl+P", Logs());
    }

    [Fact]
    public async Task BeforeHome_ForegroundOtherProcess_SendsNothing()
    {
        var (apps, process) = await OpenedAsync();
        _host.ForegroundPid = process.Id + 1;

        Assert.False(apps.BeforeHome());

        Assert.Empty(_host.Keys);
        Assert.Null(apps.Aside);
        Assert.Contains("pause plexhtpc: not in front, nothing sent", Logs());
    }

    [Fact]
    public async Task BeforeHome_NoForeground_SendsNothing()
    {
        var (apps, _) = await OpenedAsync();
        _host.ForegroundPid = null;

        Assert.False(apps.BeforeHome());

        Assert.Empty(_host.Keys);
        Assert.Contains("pause plexhtpc: not in front, nothing sent", Logs());
    }

    [Fact]
    public async Task BeforeHome_NoPauseKey_SendsNothing()
    {
        var (apps, process) = await OpenedAsync(PlexHtpc(pauseKey: false));
        _host.ForegroundPid = process.Id;

        Assert.False(apps.BeforeHome());

        Assert.Empty(_host.Keys);
        Assert.Null(apps.Aside);
    }

    [Fact]
    public void BeforeHome_AtHome_DoesNothing()
    {
        var apps = Apps();

        Assert.False(apps.BeforeHome());

        Assert.Empty(_host.Calls());
        Assert.Empty(_host.Keys);
        Assert.Empty(Logs());
    }

    [Fact]
    public async Task BeforeHome_SendKeyThrows_StillClearsAside()
    {
        var (apps, process) = await OpenedAsync();
        _host.ForegroundPid = process.Id;
        _host.SendKeyFails = new Win32Exception("Access is denied");

        Assert.False(apps.BeforeHome());

        Assert.Null(apps.Aside);
        Assert.Contains("pause plexhtpc failed: Access is denied", Logs());
    }

    [Fact]
    public void ProgramInFront_AtHome_False()
    {
        var apps = Apps();
        _host.ForegroundPid = 4321;

        Assert.False(apps.ProgramInFront());
    }

    [Fact]
    public async Task ProgramInFront_AnyWindowOfItsProcess_True()
    {
        // A dialog or a recreated window of the program counts: the foreground is matched by process, not by window.
        var (apps, process) = await OpenedAsync();
        _host.ForegroundPid = process.Id;

        Assert.True(apps.ProgramInFront());
    }

    [Fact]
    public async Task ProgramInFront_OtherProcessInFront_False()
    {
        var (apps, process) = await OpenedAsync();
        _host.ForegroundPid = process.Id + 1;
        Assert.False(apps.ProgramInFront());

        _host.ForegroundPid = null;
        Assert.False(apps.ProgramInFront());
    }

    [Fact]
    public async Task ProgramInFront_AfterHome_False()
    {
        var (apps, process) = await OpenedAsync();
        _host.ForegroundPid = process.Id;
        apps.BeforeHome();

        Assert.False(apps.ProgramInFront());
    }

    [Fact]
    public void CurrentWindow_AtHome_Zero()
    {
        Assert.Equal(IntPtr.Zero, Apps().CurrentWindow());
    }

    [Fact]
    public async Task CurrentWindow_Aside_ReadsTheProgramsWindowNow()
    {
        var (apps, process) = await OpenedAsync();
        Assert.Equal(Window, apps.CurrentWindow());

        // Its window recreated: the new one, not the one found at the open.
        process.Window = new IntPtr(0x5678);
        Assert.Equal(new IntPtr(0x5678), apps.CurrentWindow());

        process.Window = IntPtr.Zero;
        Assert.Equal(IntPtr.Zero, apps.CurrentWindow());
    }

    [Fact]
    public async Task CurrentWindow_AfterExit_Zero()
    {
        var (apps, process) = await OpenedAsync();

        process.Exit(0);

        Assert.Equal(IntPtr.Zero, apps.CurrentWindow());
        Assert.False(apps.ProgramInFront());
    }

    [Fact]
    public async Task Exit_WhileAside_ComesBack()
    {
        var (apps, process) = await OpenedAsync();

        process.Exit(0);

        Assert.Equal(1, _comeBacks);
        Assert.Null(apps.Aside);
        Assert.Equal(IntPtr.Zero, apps.AsideWindow);
        Assert.Contains("program plexhtpc: exited (code 0), back home", Logs());
    }

    [Fact]
    public async Task Exit_AfterHome_OnlyLogs()
    {
        var (apps, process) = await OpenedAsync();
        apps.BeforeHome();

        process.Exit(0);

        Assert.Equal(0, _comeBacks);
        Assert.Contains("program plexhtpc: exited (code 0)", Logs());

        _host.Running = null;
        var next = new FakeProcess(5555, _time) { Window = Window };
        _host.Started = next;
        _host.ClearCalls();
        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal([$"find {Exe}", $"start {Exe}", "activate 0x1234"], _host.Calls());
        Assert.Contains("program plexhtpc: started (pid 5555)", Logs());
        Assert.Equal(2, _stepAsides);
    }

    [Fact]
    public async Task Reopen_SameProcess_WatchesItsExitOnce()
    {
        var (apps, process) = await OpenedAsync();
        apps.BeforeHome();

        await Within(apps.OpenAsync(PlexHtpc()));
        apps.BeforeHome();
        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(1, process.ExitWatchers);
        Assert.Single(_host.Calls(), c => c.StartsWith("find"));
        Assert.Equal(3, _stepAsides);

        process.Exit(0);
        Assert.Equal(1, _comeBacks);
    }

    [Fact]
    public async Task Open_AfterHomeCancelledAStart_UsesTheCopyStarting()
    {
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window, WindowAt = TimeSpan.FromSeconds(3) };
        process.OnCheck = at =>
        {
            if (at == TimeSpan.FromSeconds(0.5))
                apps.BeforeHome();
        };
        _host.Started = process;
        await Within(apps.OpenAsync(PlexHtpc()));
        process.OnCheck = null;

        // Still no window and not yet found by its path: the copy already starting is the one waited for.
        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Single(_host.Calls(), c => c.StartsWith("start"));
        Assert.Single(_host.Calls(), c => c.StartsWith("find"));
        Assert.Equal(1, _stepAsides);
        Assert.Equal(1, process.ExitWatchers);
    }

    [Fact]
    public async Task Open_ExitedByTheCommit_EventLate_StaysHome()
    {
        // The window was found, then the process went before the open committed; its Exited event comes later.
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window };
        _host.Running = process;
        _host.OnActivate = () => process.MarkExited(0);

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(0, _stepAsides);
        Assert.Null(apps.Aside);
        Assert.Equal(IntPtr.Zero, apps.AsideWindow);
        Assert.Contains("program plexhtpc: exited before its window showed", Logs());

        process.RaiseExited();
        Assert.Equal(0, _comeBacks);
        Assert.Null(apps.Aside);
    }

    [Fact]
    public async Task Open_ExitRaisedDuringActivation_StaysHome()
    {
        var apps = Apps();
        var process = new FakeProcess(4321, _time) { Window = Window };
        _host.Running = process;
        _host.OnActivate = () => process.Exit(0);

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(0, _stepAsides);
        Assert.Equal(0, _comeBacks);
        Assert.Null(apps.Aside);
        Assert.Contains("program plexhtpc: exited before its window showed", Logs());
    }

    [Fact]
    public async Task Open_ActivateRefused_LogsAndStillStepsAside()
    {
        var apps = Apps();
        _host.Running = new FakeProcess(4321, _time) { Window = Window };
        _host.ActivateProblem = "SetForegroundWindow refused";

        await Within(apps.OpenAsync(PlexHtpc()));

        Assert.Equal(1, _stepAsides);
        Assert.Contains("program plexhtpc: bringing its window forward: SetForegroundWindow refused", Logs());
    }

    private sealed class FakeProgramHost(ManualTime time) : IProgramHost
    {
        private readonly List<string> _calls = new();

        public FakeProcess? Running { get; set; }
        public FakeProcess? Started { get; set; }
        public Exception? StartFails { get; set; }
        public Exception? SendKeyFails { get; set; }
        public int? ForegroundPid { get; set; }
        public string? ActivateProblem { get; set; }
        public Action? OnActivate { get; set; }
        public List<KeyChord> Keys { get; } = new();

        public string[] Calls()
        {
            lock (_calls)
                return _calls.ToArray();
        }

        public void ClearCalls()
        {
            lock (_calls)
                _calls.Clear();
        }

        private void Record(string call)
        {
            lock (_calls)
                _calls.Add(call);
        }

        public IProgramProcess? FindRunning(string exePath)
        {
            Record($"find {exePath}");
            return Running;
        }

        public IProgramProcess Start(string exePath)
        {
            Record($"start {exePath}");
            if (StartFails is not null)
                throw StartFails;
            return Started ?? new FakeProcess(9999, time);
        }

        public int? ForegroundProcessId() => ForegroundPid;

        public string? Activate(IntPtr hwnd)
        {
            Record($"activate 0x{hwnd:x}");
            OnActivate?.Invoke();
            foreach (var p in new[] { Running, Started })
                if (p is not null && p.Window == hwnd)
                    p.Minimised = false;
            return ActivateProblem;
        }

        public void SendKey(KeyChord key)
        {
            if (SendKeyFails is not null)
                throw SendKeyFails;
            lock (Keys)
                Keys.Add(key);
        }
    }

    private sealed class FakeProcess(int id, ManualTime time) : IProgramProcess
    {
        private int _checks;

        public int Id => id;
        public bool HasExited { get; private set; }
        public int? ExitCode { get; private set; }

        /// <summary>The window MainWindow returns once the clock reaches <see cref="WindowAt"/>.</summary>
        public IntPtr Window { get; set; }
        public TimeSpan WindowAt { get; init; } = TimeSpan.Zero;
        public bool Minimised { get; set; }

        /// <summary>Runs at each window check with the clock's reading, before the answer.</summary>
        public Action<TimeSpan>? OnCheck { get; set; }

        public int Checks => Volatile.Read(ref _checks);
        public int ExitWatchers => _exited?.GetInvocationList().Length ?? 0;

        private Action? _exited;

        public event Action Exited
        {
            add => _exited += value;
            remove => _exited -= value;
        }

        public IntPtr MainWindow()
        {
            Interlocked.Increment(ref _checks);
            var at = time.Elapsed;
            OnCheck?.Invoke(at);
            return at >= WindowAt ? Window : IntPtr.Zero;
        }

        public void Exit(int code)
        {
            MarkExited(code);
            RaiseExited();
        }

        /// <summary>Gone, as HasExited says, with its Exited event still to come.</summary>
        public void MarkExited(int code)
        {
            ExitCode = code;
            HasExited = true;
        }

        public void RaiseExited() => _exited?.Invoke();
    }
}
