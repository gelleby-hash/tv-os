namespace TvLauncher.Apps;

/// <summary>
/// Where the display and front probes write. <c>launcher.log</c> gets the probe's lines as it always has, for the
/// first <see cref="MaxLines"/> changes and until <see cref="CloseLog"/> (the owner calls it after the watch time),
/// then one line saying it stopped. The verbose sink, when there is one, gets every line for the whole run.
/// </summary>
internal sealed class ProbeOutput
{
    public const int MaxLines = 40;

    private readonly string _name;
    private readonly string _verbosePrefix;
    private readonly Action<string> _log;
    private readonly Action<string>? _verbose;
    private readonly Func<TimeSpan> _sinceStart;
    private bool _logOpen = true;
    private int _lines;

    public ProbeOutput(string name, string verbosePrefix, Action<string> log, Action<string>? verbose, Func<TimeSpan> sinceStart)
    {
        _name = name;
        _verbosePrefix = verbosePrefix;
        _log = log;
        _verbose = verbose;
        _sinceStart = sinceStart;
    }

    public bool HasVerbose => _verbose != null;

    /// <summary>True when neither sink is taking lines any more, so the probe can stop.</summary>
    public bool Finished => !_logOpen && _verbose == null;

    /// <summary>The first line: where things stand at the start. Not counted.</summary>
    public void Now(string what)
    {
        if (_logOpen)
            _log($"{_name}: now {what}");
        _verbose?.Invoke($"{_verbosePrefix}: now {what}");
    }

    /// <summary>One change, with the time since the start.</summary>
    public void Write(string what)
    {
        if (_logOpen)
        {
            _lines++;
            _log($"{_name}: {_sinceStart().TotalSeconds:0.0} s, {what}");
            if (_lines >= MaxLines)
                CloseLog();
        }
        _verbose?.Invoke($"{_verbosePrefix}: {what}");
    }

    /// <summary>A line for the verbose sink only.</summary>
    public void VerboseOnly(string what) => _verbose?.Invoke($"{_verbosePrefix}: {what}");

    /// <summary>Stops writing to <c>launcher.log</c>, with one line saying when. The verbose sink is not touched.</summary>
    public void CloseLog()
    {
        if (!_logOpen)
            return;
        _logOpen = false;
        _log($"{_name}: stopped {_sinceStart().TotalSeconds:0.0} s after the start, {_lines} change(s)");
    }
}
