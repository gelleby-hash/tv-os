namespace TvLauncher.Apps;

/// <summary>What the launcher does on a check of <see cref="FrontKeeper"/>.</summary>
public enum KeepStep
{
    /// <summary>Nothing to do.</summary>
    Fine,
    /// <summary>Another window has had the front for <see cref="FrontKeeper.LostFor"/>: ask for it back.</summary>
    Ask,
    /// <summary>In front again after asking: <see cref="FrontKeeper.LostTime"/> and <see cref="FrontKeeper.Asks"/> say how it went.</summary>
    Back,
}

/// <summary>
/// Decides, check by check for as long as the launcher runs, whether it asks for the front back (<c>KeepFront</c> in
/// the config, for the box). On the mini PC a hidden window of the sound card's volume panel took the front and the
/// remote's keys two hours into an evening (log, 2026-12-03 23:28). A window that has the front for less than
/// <see cref="LostFor"/> is left alone. While the launcher has stepped aside for a program app (Plex HTPC), the front
/// it keeps is that program's window, by the same rules. Nothing is asked while the launcher has stepped aside
/// otherwise (hidden by the desktop button or Windows' location settings, or minimised) or while Windows shows a
/// desktop of its own (its permission
/// prompt, the lock screen). Windows can refuse for as long as one of its own full-screen screens is up (log,
/// 2026-12-04: 120 requests refused in 60 s), so after <see cref="EagerFor"/> it asks only every
/// <see cref="SlowEvery"/>: each request sends an empty mouse input.
/// </summary>
public sealed class FrontKeeper(TimeProvider? time = null)
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan LostFor = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan EagerFor = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan SlowEvery = TimeSpan.FromSeconds(15);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long? _lostSince;
    private long _firstAsk, _lastAsk;

    /// <summary>How many times <see cref="Next"/> said to ask during the loss going on, or the one just ended.</summary>
    public int Asks { get; private set; }

    /// <summary>How long the loss that just ended with <see cref="KeepStep.Back"/> lasted.</summary>
    public TimeSpan LostTime { get; private set; }

    /// <param name="inFront">The launcher's window is the foreground window.</param>
    /// <param name="shown">The launcher's window is shown and not minimised.</param>
    /// <param name="ourDesktop">The desktop taking input is the one the launcher runs on.</param>
    public KeepStep Next(bool inFront, bool shown, bool ourDesktop)
    {
        if (!shown || !ourDesktop)
        {
            _lostSince = null;
            return KeepStep.Fine;
        }
        if (inFront)
        {
            if (_lostSince is not { } since)
                return KeepStep.Fine;
            _lostSince = null;
            if (Asks == 0)
                return KeepStep.Fine;
            LostTime = _time.GetElapsedTime(since);
            return KeepStep.Back;
        }
        var now = _time.GetTimestamp();
        if (_lostSince is null)
        {
            _lostSince = now;
            Asks = 0;
        }
        if (_time.GetElapsedTime(_lostSince.Value, now) < LostFor)
            return KeepStep.Fine;
        if (Asks > 0 && _time.GetElapsedTime(_firstAsk, now) >= EagerFor && _time.GetElapsedTime(_lastAsk, now) < SlowEvery)
            return KeepStep.Fine;
        if (Asks == 0)
            _firstAsk = now;
        _lastAsk = now;
        Asks++;
        return KeepStep.Ask;
    }
}
