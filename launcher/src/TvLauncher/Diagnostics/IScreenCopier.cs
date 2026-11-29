namespace TvLauncher.Diagnostics;

/// <summary>
/// One copy of the composed screen, measured on a small copy of it: brightness 0 to 1 as an SDR screen shows it
/// (SDR white is 1, HDR highlights above it also read 1; see <see cref="ScreenImage"/>), and how long the copy took.
/// <paramref name="At"/> is UTC.
/// </summary>
public sealed record ScreenSample(DateTime At, double Average, double Brightest, double CopyMs);

/// <summary>
/// Copies the composed picture of the screen a window is on, as Windows' compositor made it (not what leaves on the
/// cable). Used from one thread at a time. A failure throws, with the reason in its message.
/// </summary>
public interface IScreenCopier : IDisposable
{
    /// <summary>How it copies, once a copy has been taken (method, size, format, HDR), for the verbose log.</summary>
    string Description { get; }

    /// <summary>
    /// Copies the screen <paramref name="window"/> is on (with no window, the screen at 0,0, where the launcher's window
    /// opens), and writes a 320 x 180 JPEG of it to <paramref name="thumbnailPath"/> when one is given.
    /// </summary>
    ScreenSample? Copy(IntPtr window, string? thumbnailPath);

    /// <summary>
    /// How many times the copy was started again after its first start (Windows ended it at a mode or HDR change, or the
    /// launcher moved screen). A copy after a restart may have no picture yet: what was copied before no longer counts.
    /// </summary>
    int Restarts { get; }
}
