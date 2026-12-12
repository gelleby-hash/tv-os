using System.Runtime.InteropServices;

namespace TvLauncher.Apps;

/// <summary>
/// The browser's windows inside an app view, and whether they answer. A WebView2 puts its browser's own window, from
/// another process, inside the view's window, so removing the view waits on that browser: a hung one froze the
/// launcher until Windows closed it (dev PC, 2026-12-12). A restart asks first.
/// </summary>
internal static class BrowserWindows
{
    /// <summary>How long one browser thread gets to answer.</summary>
    public static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// One window inside <paramref name="parent"/> for each thread of another process that owns any there. Nothing
    /// for a view with no window yet (asking Windows with no parent would list every top-level window).
    /// </summary>
    public static IReadOnlyList<IntPtr> OfOtherProcesses(IntPtr parent)
    {
        var found = new List<IntPtr>();
        if (parent == IntPtr.Zero)
            return found;
        var own = (uint)Environment.ProcessId;
        var threads = new HashSet<uint>();
        EnumChildWindows(parent, (window, _) =>
        {
            var thread = GetWindowThreadProcessId(window, out var process);
            if (process != own && threads.Add(thread))
                found.Add(window);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Whether the window's thread handles a message within <see cref="AnswerWait"/>; a window gone meanwhile counts as answering.</summary>
    public static bool Answers(IntPtr window) =>
        SendMessageTimeout(window, WmNull, IntPtr.Zero, IntPtr.Zero, SmtoAbortIfHung, (uint)AnswerWait.TotalMilliseconds, out _) != IntPtr.Zero
        || !IsWindow(window);

    private const uint WmNull = 0;
    private const uint SmtoAbortIfHung = 0x0002;

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);
}
