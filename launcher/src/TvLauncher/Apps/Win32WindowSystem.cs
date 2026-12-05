using System.Runtime.InteropServices;

namespace TvLauncher.Apps;

/// <summary>Brings a window to the front through Win32.</summary>
public sealed class Win32WindowSystem
{
    private readonly Action<string>? _log;
    private readonly ProcessNames _names = new();

    /// <param name="log">Receives a line when bringing a window to the front fails, so it shows in the launcher log.</param>
    public Win32WindowSystem(Action<string>? log = null) => _log = log;

    /// <summary>Restores the window if minimised and brings it to the foreground.</summary>
    public void Activate(IntPtr hwnd)
    {
        if (TryActivate(hwnd) is { } problem)
            _log?.Invoke(problem);
    }

    /// <summary>As <see cref="Activate"/>, but returns the problem (null when both calls worked) instead of logging it.</summary>
    public string? TryActivate(IntPtr hwnd)
    {
        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

        // Windows only lets the process that sent the last input take the foreground. An empty mouse
        // input makes this process that sender (the PowerToys fix), without the menu side effects a
        // synthetic Alt press has in Edge and other apps.
        var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE };
        var sent = NativeMethods.SendInput(1, [input], Marshal.SizeOf<NativeMethods.INPUT>());
        var sendError = sent == 0 ? Marshal.GetLastWin32Error() : 0;
        var foreground = NativeMethods.SetForegroundWindow(hwnd);
        var foregroundError = foreground ? 0 : Marshal.GetLastWin32Error();
        return ActivateProblem(hwnd, sent, sendError, foreground, foregroundError);
    }

    /// <summary>True when the window is the one Windows has in the foreground.</summary>
    public bool InFront(IntPtr hwnd) => NativeMethods.GetForegroundWindow() == hwnd;

    /// <summary>
    /// True when the desktop taking input is the one this thread runs on. Windows' permission prompt (UAC) and its
    /// lock screen are on desktops of their own, which this program cannot open: false then, and whenever it cannot tell.
    /// </summary>
    public bool OnInputDesktop()
    {
        var input = NativeMethods.OpenInputDesktop(0, false, NativeMethods.DESKTOP_READOBJECTS);
        if (input == IntPtr.Zero)
            return false;
        try
        {
            return DesktopName(input) is { } name
                && name == DesktopName(NativeMethods.GetThreadDesktop(NativeMethods.GetCurrentThreadId()));
        }
        finally
        {
            NativeMethods.CloseDesktop(input);
        }
    }

    private static string? DesktopName(IntPtr desktop)
    {
        var name = new System.Text.StringBuilder(256);
        return NativeMethods.GetUserObjectInformation(desktop, NativeMethods.UOI_NAME, name, name.Capacity * sizeof(char), out _)
            ? name.ToString()
            : null;
    }

    /// <summary>For the log: which window is in front and which window of its thread has the keyboard.</summary>
    public string Keyboard(IntPtr ours)
    {
        var front = NativeMethods.GetForegroundWindow();
        string? program = null, frontClass = null, focusClass = null;
        if (front != IntPtr.Zero)
        {
            var thread = NativeMethods.GetWindowThreadProcessId(front, out var pid);
            program = _names.Name((int)pid);
            frontClass = ClassName(front);
            var info = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
            if (NativeMethods.GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero)
                focusClass = ClassName(info.hwndFocus);
        }
        return KeyboardLine(front != IntPtr.Zero && front == ours, program, frontClass, focusClass);
    }

    /// <summary>For the log: a window's program and class, whether it is visible, its place and size, and whether it is topmost.</summary>
    public static string Describe(IntPtr hwnd, IntPtr ours)
    {
        if (hwnd == IntPtr.Zero)
            return "nothing in front";
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        string program;
        try { program = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
        catch (Exception) { program = "pid " + pid; }
        var rect = NativeMethods.GetWindowRect(hwnd, out var r) ? r : (NativeMethods.RECT?)null;
        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        return DescribeLine(hwnd == ours, program, ClassName(hwnd), NativeMethods.IsWindowVisible(hwnd),
            rect is { } x ? (x.left, x.top, x.right - x.left, x.bottom - x.top) : null,
            (exStyle & NativeMethods.WS_EX_TOPMOST) != 0);
    }

    internal static string DescribeLine(bool launcher, string program, string className, bool visible,
        (int Left, int Top, int Width, int Height)? rect, bool topmost) =>
        (launcher ? "launcher" : $"{program} {className}")
        + (visible ? ", visible" : ", hidden")
        + (rect is { } r ? $", {r.Width}x{r.Height} at {r.Left},{r.Top}" : ", no size")
        + (topmost ? ", topmost" : "");

    internal static string KeyboardLine(bool launcherInFront, string? program, string? frontClass, string? focusClass) =>
        (launcherInFront ? "launcher in front" : program is null ? "in front: nothing" : $"in front: {program} {frontClass}")
        + $", keyboard on {focusClass ?? "(none)"}";

    private static string ClassName(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(256);
        return NativeMethods.GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "?";
    }

    /// <summary>True when no window of the calling thread has the keyboard focus. Call it on the UI thread.</summary>
    public bool KeyboardFocusLost() => NativeMethods.GetFocus() == IntPtr.Zero;

    /// <summary>The log line for a failed Activate, or null when both calls worked.</summary>
    internal static string? ActivateProblem(IntPtr hwnd, uint sent, int sendError, bool foreground, int foregroundError)
    {
        var problems = new List<string>();
        if (sent == 0)
            problems.Add($"SendInput sent nothing (error {sendError})");
        if (!foreground)
            problems.Add($"SetForegroundWindow refused (error {foregroundError})");
        return problems.Count == 0 ? null : $"Activate 0x{hwnd:X}: {string.Join("; ", problems)}";
    }

    private static class NativeMethods
    {
        public const int SW_RESTORE = 9;
        public const uint INPUT_MOUSE = 0;
        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_TOPMOST = 0x00000008;
        public const uint DESKTOP_READOBJECTS = 0x0001;
        public const int UOI_NAME = 2;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("user32.dll")]
        public static extern IntPtr GetThreadDesktop(uint threadId);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetUserObjectInformation(IntPtr handle, int index, System.Text.StringBuilder info, int length, out int needed);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        // MOUSEINPUT is the largest member of the native union, so this has the native size.
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetFocus();

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int left, top, right, bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize, flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);

        [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int size);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint count, INPUT[] inputs, int size);
    }
}

/// <summary>
/// Program names by process id, each looked up once: asking Windows for a process's name reads the whole process list,
/// too slow for every key line on the UI thread ahead of Home. A lookup that fails gives "pid N" and is tried again
/// next time. A pid Windows gives to a new process after the old one ended keeps the old name (rare in an evening);
/// the cache is emptied at <see cref="MostKept"/> names.
/// </summary>
internal sealed class ProcessNames(Func<int, string?>? lookup = null)
{
    public const int MostKept = 256;

    private readonly Func<int, string?> _lookup = lookup ?? Lookup;
    private readonly Dictionary<int, string> _names = [];

    public string Name(int pid)
    {
        lock (_names)
        {
            if (_names.TryGetValue(pid, out var known))
                return known;
        }
        if (_lookup(pid) is not { } name)
            return "pid " + pid;
        lock (_names)
        {
            if (_names.Count >= MostKept)
                _names.Clear();
            _names[pid] = name;
        }
        return name;
    }

    private static string? Lookup(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
