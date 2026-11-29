namespace TvLauncher.Diagnostics;

/// <summary>
/// A change of the screen between black and picture. Black: <paramref name="Since"/> is the first dark copy and
/// <paramref name="Lasted"/> is null. Picture back: <paramref name="Since"/> is the first bright copy and
/// <paramref name="Lasted"/> how long the screen was dark, from its first dark copy.
/// </summary>
public sealed record BlackChange(bool Black, DateTime Since, TimeSpan? Lasted);

/// <summary>
/// Tells black spells from copies of the screen: black when the brightest point stays below <see cref="Threshold"/>
/// for <see cref="Hold"/> or more, so a cut through black between scenes is not one; picture back at the first copy at
/// or above it. Copies come about every 500 ms but not exactly (the copy and the wait each vary by a few ms), so the
/// hold allows <see cref="Slack"/>: two dark copies one interval apart are black whether they are 498 or 502 ms apart.
/// Used from one thread.
/// </summary>
public sealed class BlackDetector
{
    /// <summary>
    /// About 4 of 255 at SDR brightness. Provisional: measured only on synthetic pages on the dev PC (2026-11-29, both
    /// copy methods, 1920 x 1080 SDR): a black page reads 0, a grey 5 of 255 page 0.020, a dim grey subtitle line on
    /// black (grey 40 of 255) 0.14, a dark drawn gradient 0.15, a lone 8 pixel grey dot 0.25. Real night scenes and
    /// end credits at 4K HDR are to be measured on the mini PC before this is settled.
    /// </summary>
    public const double Threshold = 0.015;

    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(0.5);

    /// <summary>A quarter of the 500 ms between copies, taken off <see cref="Hold"/> for the copies' timing jitter.</summary>
    public static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(125);

    private DateTime? _darkSince;
    private bool _black;

    public BlackChange? Add(ScreenSample s)
    {
        if (s.Brightest < Threshold)
        {
            _darkSince ??= s.At;
            if (_black || s.At - _darkSince.Value < Hold - Slack)
                return null;
            _black = true;
            return new BlackChange(true, _darkSince.Value, null);
        }
        var since = _darkSince;
        _darkSince = null;
        if (!_black)
            return null;
        _black = false;
        return new BlackChange(false, s.At, s.At - since!.Value);
    }
}
