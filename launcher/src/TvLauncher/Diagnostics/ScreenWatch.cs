using System.Globalization;
using System.IO;

namespace TvLauncher.Diagnostics;

/// <summary>What is in front when the screen changes: the app ("home" on the home screen), the video part's last tick,
/// and whether that app asked for hardware-protected playback (a copy of such video is black whatever the TV shows).</summary>
public sealed record ScreenFront(string App, string? LastVideoTick, bool ProtectedVideo);

/// <summary>
/// The verbose log's Screen part: twice a second, on its own thread, a copy of the composed screen the launcher is on,
/// measured for black (<see cref="BlackDetector"/>). Each change is a line, <c>black</c> or <c>picture back after N.N s</c>,
/// with the app in front and the video part's last tick, and a thumbnail in the screens folder; a summary line each
/// minute. A copy with no new picture yet (a new copier on a still screen) is not a failure: until a picture comes the
/// last copy's values stand for the screen, so a screen that goes black and stops changing still reaches black, but not
/// across a restart of the copy (a mode or HDR change), after which only a new picture counts. A copy
/// that fails stops the part for good, with one line in each log. Nothing here throws into the launcher, and the
/// window's thread never waits for a copy.
/// </summary>
public sealed class ScreenWatch : IDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan SummaryEvery = TimeSpan.FromMinutes(1);

    private readonly IScreenCopier _copier;
    private readonly IntPtr _window;
    private readonly Func<ScreenFront> _front;
    private readonly Action<string> _verbose;
    private readonly Action<string> _log;
    private readonly string _screens;
    private readonly TimeProvider _time;
    private readonly BlackDetector _detector = new();
    private readonly ManualResetEventSlim _stop = new();
    private Thread? _thread;
    private volatile bool _stopped;
    private bool _described;
    private ScreenSample? _lastSample;
    private long _lastSampleStamp;
    private int _restarts;
    private string? _thumbnail;
    private DateTime? _minuteFrom;
    private int _copies;
    private double _brightness, _copyMs, _longest;

    /// <summary>
    /// <paramref name="front"/> is called on the watch's thread at each change; <paramref name="verbose"/> gets the
    /// part's lines and <paramref name="log"/> the one launcher.log line if it stops.
    /// </summary>
    public ScreenWatch(IScreenCopier copier, IntPtr window, Func<ScreenFront> front, Action<string> verbose, Action<string> log,
        string screensFolder, TimeProvider? time = null)
    {
        _copier = copier;
        _window = window;
        _front = front;
        _verbose = verbose;
        _log = log;
        _screens = screensFolder;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised on the watch's thread at each change between black and picture.</summary>
    public event Action<BlackChange>? Changed;

    /// <summary>Starts the copies on a background thread, which also disposes the copier when the watch stops.</summary>
    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "ScreenWatch" };
        _thread.Start();
    }

    /// <summary>
    /// Asks for a thumbnail at <paramref name="path"/> from the next copy that has a picture (the trace's triggers), on
    /// the watch's own thread, as its copier is used from one thread only. False once the part has stopped.
    /// </summary>
    public bool SaveThumbnail(string path)
    {
        if (_stopped || _stop.IsSet)
            return false;
        Volatile.Write(ref _thumbnail, path);
        return true;
    }

    private void Run()
    {
        try
        {
            var next = _time.GetTimestamp();
            while (Tick())
            {
                next += (long)(Every.TotalSeconds * _time.TimestampFrequency);
                var wait = _time.GetElapsedTime(_time.GetTimestamp(), next);
                // Behind (a slow copy): the next copy goes at once, and the count starts again from now.
                if (wait <= TimeSpan.Zero)
                    next = _time.GetTimestamp();
                if (_stop.Wait(wait > TimeSpan.Zero ? wait : TimeSpan.Zero))
                    break;
            }
        }
        catch (Exception ex)
        {
            Stop("the watch failed: " + ex.GetType().Name + ": " + ex.Message);
        }
        DisposeCopier();
    }

    /// <summary>One copy and what follows from it. False once the part has stopped.</summary>
    internal bool Tick()
    {
        if (_stopped || _stop.IsSet)
            return false;
        var asked = Interlocked.Exchange(ref _thumbnail, null);
        var sample = Copy(asked);
        if (_stopped)
            return false;
        // No new picture to save: asked again with the next copy, unless a newer one was asked for meanwhile.
        if (sample is null && asked is not null)
            Interlocked.CompareExchange(ref _thumbnail, asked, null);
        if (_copier.Restarts != _restarts)
        {
            // A new copy after a mode or HDR change: the picture from before it says nothing about the screen now.
            _restarts = _copier.Restarts;
            _lastSample = null;
            _verbose("copy restarted (mode or HDR change)");
        }
        if (sample is not null)
        {
            if (!_described)
            {
                _described = true;
                _verbose("watching: " + _copier.Description);
            }
            _lastSample = sample;
            _lastSampleStamp = _time.GetTimestamp();
            Count(sample);
        }
        else if (_lastSample is { } last)
        {
            // No new picture: the screen as last copied, now.
            sample = last with { At = last.At + _time.GetElapsedTime(_lastSampleStamp) };
        }
        else
        {
            return true;
        }
        if (_detector.Add(sample) is { } change)
            Report(change);
        return !_stopped;
    }

    // Null for no new picture yet, and when the copy failed (the part is then stopped).
    private ScreenSample? Copy(string? thumbnail)
    {
        try
        {
            return _copier.Copy(_window, thumbnail);
        }
        catch (Exception ex)
        {
            Stop(ex is ScreenCopyException ? ex.Message : ex.GetType().Name + ": " + ex.Message);
        }
        return null;
    }

    private void Report(BlackChange change)
    {
        var name = _time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + (change.Black ? "-black.jpg" : "-back.jpg");
        ScreenFront front;
        try
        {
            front = _front();
        }
        catch (Exception)
        {
            front = new ScreenFront("unknown", null, false);
        }
        var what = change.Black
            ? "black" + (front.ProtectedVideo ? " (protected video, copy not trusted)" : "")
            : string.Create(CultureInfo.InvariantCulture, $"picture back after {change.Lasted!.Value.TotalSeconds:0.0} s");
        // The thumbnail is another copy, taken now: the picture the line is about.
        var thumbnail = Copy(Path.Combine(_screens, name)) is null ? "" : "; thumbnail " + name;
        _verbose($"{what}; app {front.App}; last video: {front.LastVideoTick ?? "none"}{thumbnail}");
        try
        {
            Changed?.Invoke(change);
        }
        catch (Exception ex)
        {
            _verbose("a listener failed: " + ex.GetType().Name);
        }
    }

    private void Count(ScreenSample sample)
    {
        _minuteFrom ??= sample.At;
        if (sample.At - _minuteFrom.Value >= SummaryEvery)
        {
            _verbose(string.Create(CultureInfo.InvariantCulture,
                $"last minute: {_copies} copies, average brightness {_brightness / _copies:0.000}, copy ms mean {_copyMs / _copies:0.0}, longest {_longest:0.0}"));
            _minuteFrom = sample.At;
            _copies = 0;
            _brightness = _copyMs = _longest = 0;
        }
        _copies++;
        _brightness += sample.Average;
        _copyMs += sample.CopyMs;
        _longest = Math.Max(_longest, sample.CopyMs);
    }

    private void Stop(string why)
    {
        if (_stopped)
            return;
        _stopped = true;
        _verbose("stopped: " + why);
        _log("verbose: screen part stopped: " + why);
    }

    private void DisposeCopier()
    {
        try
        {
            _copier.Dispose();
        }
        catch (Exception)
        {
            // Leaving: nothing more to do with it.
        }
    }

    /// <summary>
    /// Stops the copies without waiting for the thread (it may be waiting on the window's thread for <c>front</c>);
    /// the thread disposes the copier as it ends. Without a thread the copier is disposed here.
    /// </summary>
    public void Dispose()
    {
        _stop.Set();
        if (_thread is null)
            DisposeCopier();
    }
}
