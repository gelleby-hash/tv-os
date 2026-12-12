using System.Globalization;
using TvLauncher.Config;

namespace TvLauncher.Apps;

/// <summary>A running copy of a program app, as <see cref="ProgramApps"/> needs to see it.</summary>
public interface IProgramProcess
{
    int Id { get; }
    bool HasExited { get; }

    /// <summary>Null while running or when unknown.</summary>
    int? ExitCode { get; }

    /// <summary>A visible top-level window of the process with a non-zero size, or IntPtr.Zero.</summary>
    IntPtr MainWindow();

    /// <summary>Raised once, on any thread.</summary>
    event Action Exited;
}

/// <summary>What <see cref="ProgramApps"/> asks of Windows.</summary>
public interface IProgramHost
{
    /// <summary>A process whose image path equals <paramref name="exePath"/>, case-insensitive, or null.</summary>
    IProgramProcess? FindRunning(string exePath);

    /// <summary>Starts the program with its own folder as the working folder; throws on failure.</summary>
    IProgramProcess Start(string exePath);

    /// <summary>The process owning the foreground window, or null when there is none.</summary>
    int? ForegroundProcessId();

    /// <summary>As <see cref="Win32WindowSystem.TryActivate"/>: null when it worked, else the problem.</summary>
    string? Activate(IntPtr hwnd);

    void SendKey(KeyChord key);
}

/// <summary>
/// Opens a program app (an entry with <c>Program</c>, Plex HTPC) beside the launcher: finds the running copy by its
/// path or starts one, waits up to <see cref="WindowWait"/> for its window, brings that forward and then lets the
/// launcher step aside. The launcher stays as it is during the wait, so the desktop never shows. Home cancels a
/// waiting open, and from a program in front sends its pause key first, but only while the foreground window belongs
/// to that program, so no key ever lands in another window. The program's exit while the launcher has stepped aside
/// brings the launcher back; once home it is only logged. <c>stepAside</c> and <c>comeBack</c> are called on
/// whatever thread got there; reaching the UI thread is the caller's job.
/// </summary>
public sealed class ProgramApps(
    IProgramHost host,
    Action stepAside,
    Action comeBack,
    Action<string> log,
    TimeProvider? time = null)
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(20);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _lock = new();

    // Written under _lock, possibly on a thread-pool continuation; read without it on the UI thread.
    private volatile AppEntry? _aside;
    private volatile IntPtr _asideWindow;

    private Opening? _opening;
    private IProgramProcess? _asideProcess;

    // The copy whose exit is watched: one subscription per process, a new one only after it has exited.
    private IProgramProcess? _process;

    /// <summary>The program app the launcher has stepped aside for, else null.</summary>
    public AppEntry? Aside => _aside;

    /// <summary>Its window while <see cref="Aside"/> is set, else IntPtr.Zero.</summary>
    public IntPtr AsideWindow => _asideWindow;

    /// <summary>Never throws. A second call while one is waiting is ignored and logged.</summary>
    public async Task OpenAsync(AppEntry entry)
    {
        var opening = new Opening(entry);
        bool already;
        lock (_lock)
        {
            already = _opening is not null;
            if (!already)
                _opening = opening;
        }
        if (already)
        {
            opening.Stop.Dispose();
            log($"program {entry.Id}: already opening");
            return;
        }

        try
        {
            await OpenCoreAsync(opening);
        }
        catch (Exception e)
        {
            log($"program {entry.Id}: open failed: {e.Message}");
        }
        finally
        {
            lock (_lock)
            {
                if (_opening == opening)
                    _opening = null;
            }
            opening.Stop.Dispose();
        }
    }

    /// <summary>
    /// Called on Home before the launcher shows itself: cancels a waiting open; if stepped aside, sends the entry's
    /// pause key when the foreground window belongs to its process; clears <see cref="Aside"/>. True when the key was
    /// sent: SendInput only queues it, so the caller lets it reach the program before the launcher takes the front.
    /// </summary>
    public bool BeforeHome()
    {
        Opening? cancelled;
        AppEntry? aside;
        IProgramProcess? process;
        lock (_lock)
        {
            cancelled = _opening;
            _opening = null;
            aside = _aside;
            process = _asideProcess;
            ClearAside();
        }

        // Cancelled outside the lock: the waiting loop can carry on inline on this thread.
        if (cancelled is not null)
        {
            cancelled.Cancel();
            log($"program {cancelled.Entry.Id}: open cancelled by Home");
        }
        if (aside is null || process is null || aside.PauseKey is not { } key)
            return false;

        try
        {
            if (host.ForegroundProcessId() == process.Id)
            {
                host.SendKey(key);
                log($"pause {aside.Id}: sent {key}");
                return true;
            }
            else
            {
                log($"pause {aside.Id}: not in front, nothing sent");
            }
        }
        catch (Exception e)
        {
            // Home must still go home.
            log($"pause {aside.Id} failed: {e.Message}");
        }
        return false;
    }

    /// <summary>
    /// While <see cref="Aside"/> is set: whether the foreground window belongs to the program's process, whichever of its
    /// windows that is (a dialog, a recreated window). False otherwise. Safe on the UI thread.
    /// </summary>
    public bool ProgramInFront()
    {
        IProgramProcess? process;
        lock (_lock)
            process = _asideProcess;
        return process is not null && host.ForegroundProcessId() == process.Id;
    }

    /// <summary>
    /// While <see cref="Aside"/> is set: the program's main window as it is now, which may not be the one found at the
    /// open; IntPtr.Zero when it has none or the launcher has not stepped aside. Safe on the UI thread.
    /// </summary>
    public IntPtr CurrentWindow()
    {
        IProgramProcess? process;
        lock (_lock)
            process = _asideProcess;
        return process?.MainWindow() ?? IntPtr.Zero;
    }

    /// <summary>
    /// Cancels an open still waiting for its window, because another tile or Home was asked for meanwhile: the latest
    /// request wins. Never sends a key, and leaves <see cref="Aside"/> as it is.
    /// </summary>
    public void CancelOpen()
    {
        Opening? cancelled;
        lock (_lock)
        {
            cancelled = _opening;
            _opening = null;
        }
        // Cancelled outside the lock, as in BeforeHome.
        if (cancelled is null)
            return;
        cancelled.Cancel();
        log($"program {cancelled.Entry.Id}: open cancelled");
    }

    private async Task OpenCoreAsync(Opening opening)
    {
        var entry = opening.Entry;
        var process = Process(opening);
        if (process is null)
            return;

        var started = _time.GetTimestamp();
        IntPtr window;
        while (true)
        {
            if (opening.Stop.IsCancellationRequested)
                return; // Home or the exit already logged why
            if (process.HasExited)
            {
                ExitedWhileOpening(opening);
                return;
            }
            window = process.MainWindow();
            if (window != IntPtr.Zero)
                break;
            if (_time.GetElapsedTime(started) >= WindowWait)
            {
                log($"program {entry.Id}: no window after {WindowWait.TotalSeconds:0} s");
                return;
            }
            try
            {
                await Task.Delay(CheckEvery, _time, opening.Stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        log(string.Create(CultureInfo.InvariantCulture, $"program {entry.Id}: window after {_time.GetElapsedTime(started).TotalSeconds:0.0} s"));

        if (opening.Stop.IsCancellationRequested)
            return;
        // Activation also restores a minimised window. A refusal is logged and the launcher still steps aside:
        // staying home would make OK do nothing, and hiding the launcher leaves the program's window next in line.
        if (host.Activate(window) is { } problem)
            log($"program {entry.Id}: bringing its window forward: {problem}");

        bool exited;
        lock (_lock)
        {
            // Home or the exit handler during the activation still wins: the launcher stays home. A process that
            // has gone with its Exited event still to come is not stepped aside for either: that event would find
            // nothing to bring back.
            if (opening.Stop.IsCancellationRequested || _opening != opening)
                return;
            _opening = null;
            exited = process.HasExited;
            if (!exited)
            {
                _asideProcess = process;
                _asideWindow = window;
                _aside = entry;
            }
        }
        if (exited)
        {
            opening.Cancel();
            log($"program {entry.Id}: exited before its window showed");
            return;
        }
        stepAside();
    }

    // The copy to open: the watched one while it runs, else a running one found by its path, else a new one.
    private IProgramProcess? Process(Opening opening)
    {
        var entry = opening.Entry;
        IProgramProcess? process;
        lock (_lock)
        {
            process = _process is { HasExited: false } watched ? watched : null;
            opening.Process = process;
        }
        if (process is not null)
        {
            log($"program {entry.Id}: found running (pid {process.Id})");
            return process;
        }

        var exe = entry.Program ?? throw new InvalidOperationException("not a program app");
        process = host.FindRunning(exe);
        if (process is not null)
        {
            log($"program {entry.Id}: found running (pid {process.Id})");
        }
        else
        {
            try
            {
                process = host.Start(exe);
            }
            catch (Exception e)
            {
                log($"program {entry.Id}: could not start: {e.Message}");
                return null;
            }
            log($"program {entry.Id}: started (pid {process.Id})");
        }

        // Known before the exit is watched, so an exit raised at once is seen as one during the open.
        lock (_lock)
        {
            _process = process;
            opening.Process = process;
        }
        var watchedProcess = process;
        process.Exited += () => OnExited(entry, watchedProcess);
        return process;
    }

    private void ExitedWhileOpening(Opening opening)
    {
        bool ours;
        lock (_lock)
        {
            ours = _opening == opening;
            if (ours)
                _opening = null;
        }
        if (ours)
        {
            opening.Cancel();
            log($"program {opening.Entry.Id}: exited before its window showed");
        }
    }

    private void OnExited(AppEntry entry, IProgramProcess process)
    {
        // One lock section decides: the open waiting for this process ends, or the launcher comes back from it.
        // Deciding in two would let the open commit in between and leave the launcher aside for a dead process.
        Opening? opening = null;
        AppEntry? aside = null;
        lock (_lock)
        {
            if (_process == process)
                _process = null;
            if (_opening is { } waiting && waiting.Process == process)
            {
                opening = waiting;
                _opening = null;
            }
            else if (_asideProcess == process)
            {
                aside = _aside;
                ClearAside();
            }
        }

        if (opening is not null)
        {
            opening.Cancel();
            log($"program {opening.Entry.Id}: exited before its window showed");
            return;
        }
        var code = process.ExitCode is { } c ? c.ToString(CultureInfo.InvariantCulture) : "unknown";
        if (aside is null)
        {
            log($"program {entry.Id}: exited (code {code})");
            return;
        }
        log($"program {aside.Id}: exited (code {code}), back home");
        try
        {
            comeBack();
        }
        catch (Exception e)
        {
            // Raised on any thread: an exception here would end the launcher.
            log($"program {aside.Id}: coming back failed: {e.Message}");
        }
    }

    // Call under _lock.
    private void ClearAside()
    {
        _aside = null;
        _asideWindow = IntPtr.Zero;
        _asideProcess = null;
    }

    private sealed class Opening(AppEntry entry)
    {
        public AppEntry Entry { get; } = entry;
        public CancellationTokenSource Stop { get; } = new();
        public IProgramProcess? Process { get; set; }

        public void Cancel()
        {
            try
            {
                Stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The open has already finished.
            }
        }
    }
}
