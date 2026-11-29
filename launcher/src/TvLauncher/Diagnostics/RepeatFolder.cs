namespace TvLauncher.Diagnostics;

/// <summary>
/// Folds a held key's repeats into one line for the verbose log: the first press is a line, the repeats within
/// <see cref="Gap"/> of each other are counted, and the count is written as "key x N" when another key arrives
/// (<see cref="Finished"/>), the repeats stop (<see cref="Flush"/>) or the launcher closes (<see cref="End"/>). Used
/// from one thread.
/// </summary>
public sealed class RepeatFolder
{
    public static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(500);

    private string? _key;
    private DateTime _last;
    private int _repeats;

    /// <summary>The "key x N" line of the run the last <see cref="Add"/> ended, or null. Written before the line Add returned.</summary>
    public string? Finished { get; private set; }

    /// <summary>The line to write for this key, or null while the same key repeats within <see cref="Gap"/>.</summary>
    public string? Add(string key, DateTime at)
    {
        Finished = null;
        if (_key == key && at - _last <= Gap)
        {
            _repeats++;
            _last = at;
            return null;
        }
        Finished = Take();
        _key = key;
        _last = at;
        return key;
    }

    /// <summary>"key x N" for a run of repeats that stopped at least <see cref="Gap"/> ago, or null.</summary>
    public string? Flush(DateTime at) => _key is not null && at - _last >= Gap ? Take() : null;

    /// <summary>"key x N" for the run going on now however recent its last repeat, or null: at the close, when there is no later Flush.</summary>
    public string? End() => Take();

    private string? Take()
    {
        var line = _repeats > 0 ? $"{_key} x {_repeats}" : null;
        _key = null;
        _repeats = 0;
        return line;
    }
}
