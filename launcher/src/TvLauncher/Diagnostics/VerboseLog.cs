using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;

namespace TvLauncher.Diagnostics;

/// <summary>
/// The verbose log: one file per start, lines shaped like launcher.log (time TAB event TAB "-", as only
/// launcher.log counts from Home). <see cref="Write"/> only queues a line and returns, from any thread; a
/// background writer appends the queue at least once a second. At <see cref="Capacity"/> queued lines new
/// ones are dropped and counted, and the writer later logs how many. If a write fails the writer stops for
/// good, says why once in launcher.log, and every later call does nothing.
/// </summary>
public sealed class VerboseLog : IDisposable
{
    public const int Capacity = 10000;

    private readonly Action<string> _append;
    private readonly TimingLog _normal;
    private readonly TimeProvider _time;
    private readonly int _capacity;
    private readonly ConcurrentQueue<string> _queue = new();
    private readonly object _writeLock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _failed;
    private volatile bool _stop;
    private int _held;
    private int _dropped;

    internal VerboseLog(string path, Action<string> append, TimingLog normal, TimeProvider time, int capacity = Capacity)
    {
        FilePath = path;
        _append = append;
        _normal = normal;
        _time = time;
        _capacity = capacity;
        _thread = new Thread(Run) { IsBackground = true, Name = "VerboseLog" };
        _thread.Start();
    }

    public string FilePath { get; }

    /// <summary>Opens a new file in <paramref name="folder"/>; null, with one line in launcher.log, if it cannot be made.</summary>
    public static VerboseLog? Open(string folder, TimingLog normal, TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        try
        {
            Directory.CreateDirectory(folder);
            var name = "verbose-" + time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".log";
            var path = Path.Combine(folder, name);
            File.AppendAllText(path, "");
            return new VerboseLog(path, text => File.AppendAllText(path, text), normal, time);
        }
        catch (Exception ex)
        {
            normal.Mark("verbose: could not open the log file: " + ex.GetType().Name + ": " + ex.Message);
            return null;
        }
    }

    public void Write(string part, string text)
    {
        if (_failed || _stop)
            return;
        if (Interlocked.Increment(ref _held) > _capacity)
        {
            Interlocked.Decrement(ref _held);
            Interlocked.Increment(ref _dropped);
            return;
        }
        _queue.Enqueue(Line(part + ": " + text));
        if (_held == 1000)
            _wake.Set();
    }

    /// <summary>Writes what is queued now, on the calling thread. Never throws.</summary>
    public void Flush() => Drain();

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private string Line(string evt) =>
        _time.GetLocalNow().ToString(TimingLog.TimeFormat, CultureInfo.InvariantCulture)
        + "\t" + OneLine(evt) + "\t-" + Environment.NewLine;

    private static string OneLine(string evt) =>
        string.Join(' ', evt.Split(['\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    private void Run()
    {
        while (!_stop)
        {
            _wake.WaitOne(1000);
            Drain();
        }
        Drain();
    }

    private void Drain()
    {
        try
        {
            lock (_writeLock)
            {
                if (_failed)
                    return;
                var batch = new StringBuilder();
                var taken = 0;
                while (_queue.TryDequeue(out var line))
                {
                    batch.Append(line);
                    taken++;
                }
                var dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped > 0)
                    batch.Append(Line("verbose: " + dropped.ToString(CultureInfo.InvariantCulture) + " lines dropped"));
                if (batch.Length == 0)
                    return;
                try
                {
                    _append(batch.ToString());
                }
                catch (Exception ex)
                {
                    _failed = true;
                    while (_queue.TryDequeue(out _))
                    {
                    }
                    _normal.Mark("verbose: stopped, could not write the log file: " + ex.GetType().Name + ": " + ex.Message);
                    return;
                }
                // Counted until written, so a stuck disk holds at most Capacity lines in memory.
                Interlocked.Add(ref _held, -taken);
            }
        }
        catch (Exception)
        {
            // Logging must never break the launcher.
        }
    }
}
