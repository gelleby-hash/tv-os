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
/// or above it. Used from one thread.
/// </summary>
public sealed class BlackDetector
{
    /// <summary>
    /// About 4 of 255 at SDR brightness. Measured on the dev PC (2026-11-29, both copy methods, 1920 x 1080 SDR): a
    /// black page reads 0, a grey 5 of 255 page 0.020, a dim grey subtitle line on black (grey 40 of 255) 0.14, a dark
    /// night scene 0.15, a lone 8 pixel grey dot 0.25. A composed picture that is really black reads 0; anything a
    /// viewer could see reads well above this.
    /// </summary>
    public const double Threshold = 0.015;

    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(0.5);

    private DateTime? _darkSince;
    private bool _black;

    public BlackChange? Add(ScreenSample s)
    {
        if (s.Brightest < Threshold)
        {
            _darkSince ??= s.At;
            if (_black || s.At - _darkSince.Value < Hold)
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
