namespace TvLauncher.Apps;

/// <summary>
/// How an app's browser process ended after its view was closed for a restart: it exited by itself, was ended by
/// force after <see cref="BrowserEnd.ForceAfter"/>, did not answer and was ended by force before its view was removed,
/// or could not be ended.
/// </summary>
public enum ViewEndKind { Exited, Forced, Hung, Failed }

/// <summary>How the end went and how long it took from the close; <c>Error</c> says why a forced end failed.</summary>
public sealed record ViewEnd(ViewEndKind Kind, TimeSpan Took, string? Error = null);

/// <summary>
/// Waits for an app's browser process to exit after its view was closed, and ends it by force once
/// <see cref="ForceAfter"/> has passed (owner, 2026-12-12: close and wait, force quit after 60 s).
/// </summary>
public static class BrowserEnd
{
    public static readonly TimeSpan ForceAfter = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Closes a view for a restart. Removing a view's window waits for the browser's own window inside it, so a hung
    /// browser froze the launcher until Windows closed it (dev PC, 2026-12-12). So <paramref name="answers"/> is asked
    /// first (false, or a throw, when the browser does not answer in time). A browser that answers: the view is
    /// dropped and its exit waited for as <see cref="AwaitAsync"/>. One that does not: it is ended by force at once
    /// and the view dropped after (owner, 2026-12-12: check first, then force); if it cannot be ended the view is
    /// kept, since dropping it would freeze the launcher. Never throws.
    /// </summary>
    public static async Task<ViewEnd> CloseAsync(Func<Task<bool>> answers, Func<Task> drop, Task exited, Func<Task> force,
        TimeProvider time, TimeSpan? forceAfter = null)
    {
        var start = time.GetTimestamp();
        bool answered;
        try
        {
            answered = await answers();
        }
        catch
        {
            answered = false;
        }
        try
        {
            if (answered)
            {
                await drop();
                var end = await AwaitAsync(exited, force, time, forceAfter);
                return end with { Took = time.GetElapsedTime(start) };
            }
        }
        catch (Exception ex)
        {
            return new ViewEnd(ViewEndKind.Failed, time.GetElapsedTime(start), ex.Message);
        }
        try
        {
            await force();
        }
        catch (Exception ex)
        {
            return new ViewEnd(ViewEndKind.Failed, time.GetElapsedTime(start), ex.Message);
        }
        try
        {
            await drop();
            return new ViewEnd(ViewEndKind.Hung, time.GetElapsedTime(start));
        }
        catch (Exception ex)
        {
            return new ViewEnd(ViewEndKind.Failed, time.GetElapsedTime(start), ex.Message);
        }
    }

    /// <summary>
    /// <paramref name="exited"/> completes when the process has gone; <paramref name="force"/> ends it and completes once
    /// it has gone, or throws when it could not. Never throws.
    /// </summary>
    public static async Task<ViewEnd> AwaitAsync(Task exited, Func<Task> force, TimeProvider time, TimeSpan? forceAfter = null)
    {
        var start = time.GetTimestamp();
        try
        {
            await exited.WaitAsync(forceAfter ?? ForceAfter, time);
            return new ViewEnd(ViewEndKind.Exited, time.GetElapsedTime(start));
        }
        catch (TimeoutException)
        {
        }
        try
        {
            await force();
            return new ViewEnd(ViewEndKind.Forced, time.GetElapsedTime(start));
        }
        catch (Exception ex)
        {
            return new ViewEnd(ViewEndKind.Failed, time.GetElapsedTime(start), ex.Message);
        }
    }
}
