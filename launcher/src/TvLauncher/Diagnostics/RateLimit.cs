namespace TvLauncher.Diagnostics;

/// <summary>
/// At most <see cref="PerSecond"/> lines in any one second, counting from the first line let through; the rest are
/// counted so the caller can say how many were left out. Not thread safe: the caller locks.
/// </summary>
public sealed class RateLimit
{
    public const int PerSecond = 20;

    private DateTime _windowStart;
    private int _inWindow;
    private int _dropped;

    public bool Allow(DateTime at)
    {
        if (_inWindow == 0 || at - _windowStart >= TimeSpan.FromSeconds(1) || at < _windowStart)
        {
            _windowStart = at;
            _inWindow = 0;
        }
        if (_inWindow >= PerSecond)
        {
            _dropped++;
            return false;
        }
        _inWindow++;
        return true;
    }

    /// <summary>How many lines were refused since the last call; resets to zero.</summary>
    public int TakeDropped()
    {
        var dropped = _dropped;
        _dropped = 0;
        return dropped;
    }
}
