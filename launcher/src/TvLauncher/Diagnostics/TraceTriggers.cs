namespace TvLauncher.Diagnostics;

/// <summary>Why a Windows trace is saved: a black spell the screen part saw, the first key after a quiet spell while a
/// video plays, or a mark from the phone remote.</summary>
public enum TraceReason { Black, QuietKey, Mark }

/// <summary>What a trigger gets: the trace is saved, a start or save already runs, today's saves of that kind are used
/// up, or the Trace part is off.</summary>
public enum TraceDecision { Save, Busy, Limit, Off }

/// <summary>
/// Which triggers save the trace. Each kind has its own saves a day, <see cref="BlackPerDay"/> black spells,
/// <see cref="QuietKeysPerDay"/> quiet keys and <see cref="MarksPerDay"/> marks, so one kind never uses up another's,
/// and automatic saves never the owner's marks; a day is a local date. One at a time: while a start or save runs
/// (<see cref="Busy"/>) every trigger is busy, and a busy trigger uses up nothing. No clock, files or threads here:
/// <see cref="TraceRecorder"/> calls it under its lock.
/// </summary>
public sealed class TraceTriggers
{
    public const int BlackPerDay = 6;
    public const int QuietKeysPerDay = 6;
    public const int MarksPerDay = 10;

    private readonly bool _on;
    private readonly int[] _used = new int[3];
    private DateTime _day;

    public TraceTriggers(bool traceOn) => _on = traceOn;

    /// <summary>True while a start or a save runs: set by a <see cref="TraceDecision.Save"/>, cleared when it ends.</summary>
    public bool Busy { get; set; }

    /// <summary>The decision for a trigger at <paramref name="at"/>, local time. A save is counted when decided.</summary>
    public TraceDecision Decide(TraceReason reason, DateTime at)
    {
        if (!_on)
            return TraceDecision.Off;
        if (Busy)
            return TraceDecision.Busy;
        if (at.Date != _day)
        {
            _day = at.Date;
            Array.Clear(_used);
        }
        var perDay = reason switch
        {
            TraceReason.Black => BlackPerDay,
            TraceReason.QuietKey => QuietKeysPerDay,
            _ => MarksPerDay,
        };
        if (_used[(int)reason] >= perDay)
            return TraceDecision.Limit;
        _used[(int)reason]++;
        Busy = true;
        return TraceDecision.Save;
    }

    /// <summary>
    /// Why the quiet key trigger cannot work, or null when it can: it saves only while a video plays, and only the page
    /// report script says so, which the app views get only with Video, Pages or Screen on. Written once at the start.
    /// </summary>
    public static string? QuietKeyProblem(bool traceOnQuietKey, bool video, bool pages, bool screen) =>
        traceOnQuietKey && !video && !pages && !screen
            ? "quiet key cannot work: it needs to know a video plays, which the page report gives only with Video, Pages or Screen on, and all three are off"
            : null;

    /// <summary>
    /// A key-down at <paramref name="keyAt"/> is quiet when a video plays and no key came for at least
    /// <paramref name="quietSeconds"/> before it (or none at all). A key press often brings the picture back, and the
    /// trace still holds the minute before it.
    /// </summary>
    public static bool IsQuietKey(DateTime keyAt, DateTime? lastKeyAt, bool videoPlaying, int quietSeconds) =>
        videoPlaying && (lastKeyAt is not { } last || keyAt - last >= TimeSpan.FromSeconds(quietSeconds));

    /// <summary>The reason as the trace's file name and the trace script have it.</summary>
    public static string Name(TraceReason reason) => reason switch
    {
        TraceReason.Black => "black",
        TraceReason.QuietKey => "quiet-key",
        _ => "mark",
    };
}

/// <summary>
/// When a black spell's trace is saved: once the spell has lasted <see cref="After"/> from its first dark copy, so its
/// onset is inside the trace, and not at all if the picture comes back first. Used from one thread.
/// </summary>
public sealed class BlackSpellSave
{
    public static readonly TimeSpan After = TimeSpan.FromSeconds(2);

    private int _spell;
    private bool _black;

    /// <summary>
    /// At each change from the screen part, with the time now (UTC, as the change's): for black, the spell's number and
    /// how long to wait before the save; for picture back, null.
    /// </summary>
    public (int Spell, TimeSpan Wait)? Changed(BlackChange change, DateTime nowUtc)
    {
        _spell++;
        _black = change.Black;
        if (!change.Black)
            return null;
        var wait = change.Since + After - nowUtc;
        return (_spell, wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
    }

    /// <summary>
    /// At the end of the wait: <see cref="BlackDue.Save"/> when that spell is still black and the app in front plays a
    /// video (<paramref name="videoPlaying"/>, a tick within the last 2 s): black while the sound goes on is the fault.
    /// <see cref="BlackDue.NoVideo"/> when it is still black but nothing plays (a loading page or a fade), which spends
    /// none of the day's saves; <see cref="BlackDue.None"/> when the picture came back or another spell began.
    /// </summary>
    public BlackDue Due(int spell, bool videoPlaying) =>
        !_black || spell != _spell ? BlackDue.None : videoPlaying ? BlackDue.Save : BlackDue.NoVideo;
}

/// <summary>What <see cref="BlackSpellSave.Due"/> says at the end of a spell's wait.</summary>
public enum BlackDue { None, Save, NoVideo }
