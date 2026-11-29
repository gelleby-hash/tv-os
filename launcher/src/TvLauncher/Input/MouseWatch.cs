using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace TvLauncher.Input;

/// <summary>
/// Watches the pointer for the verbose log with a low-level mouse hook (WH_MOUSE_LL) on its own message-loop thread,
/// like <see cref="KeyboardHook"/>. A click is reported at once; moves are counted and summarised once a second.
/// The hook callback only counts and posts, and never swallows anything.
/// </summary>
public sealed class MouseWatch : IDisposable
{
    private readonly NativeMethods.LowLevelMouseProc _proc;
    private readonly Thread _thread;
    private readonly Timer _timer;
    private uint _threadId;
    private bool _disposed;
    private int _moves;
    private long _last;

    public MouseWatch()
    {
        _proc = HookCallback;
        Exception? failure = null;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = NativeMethods.GetCurrentThreadId();
            NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);
            var hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _proc, NativeMethods.GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
                failure = new Win32Exception(Marshal.GetLastWin32Error(), "Installing the mouse hook failed.");
            ready.Set();
            if (hook == IntPtr.Zero)
                return;
            while (NativeMethods.GetMessage(out _, IntPtr.Zero, 0, 0) > 0)
            {
            }
            NativeMethods.UnhookWindowsHookEx(hook);
        })
        {
            IsBackground = true,
            Name = "Pointer watch",
        };
        _thread.Start();
        ready.Wait();
        if (failure is not null)
            throw failure;
        _timer = new Timer(_ => Summary(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <summary>A line for the verbose log, raised on a thread-pool thread: a click at once, a summary of moves each second.</summary>
    public event Action<string>? Line;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Dispose();
        NativeMethods.PostThreadMessage(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join();
    }

    /// <summary>"moves N, last at X,Y", or null for a second with no moves.</summary>
    internal static string? Summarise(int moves, int x, int y) =>
        moves <= 0 ? null : string.Create(CultureInfo.InvariantCulture, $"moves {moves}, last at {x},{y}");

    /// <summary>"click left at X,Y" for a button-down message (left, right, middle), or null for any other message.</summary>
    internal static string? ClickLine(int message, int x, int y)
    {
        var button = message switch
        {
            NativeMethods.WM_LBUTTONDOWN => "left",
            NativeMethods.WM_RBUTTONDOWN => "right",
            NativeMethods.WM_MBUTTONDOWN => "middle",
            _ => null,
        };
        return button is null ? null : string.Create(CultureInfo.InvariantCulture, $"click {button} at {x},{y}");
    }

    private void Summary()
    {
        try
        {
            var moves = Interlocked.Exchange(ref _moves, 0);
            var last = Interlocked.Read(ref _last);
            if (Summarise(moves, (int)(last >> 32), (int)(last & 0xFFFFFFFF)) is { } line)
                Line?.Invoke(line);
        }
        catch
        {
            // A failing listener must not stop the summaries.
        }
    }

    private IntPtr HookCallback(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            var msg = (int)message;
            if (msg == NativeMethods.WM_MOUSEMOVE)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(data);
                Interlocked.Exchange(ref _last, ((long)info.x << 32) | (uint)info.y);
                Interlocked.Increment(ref _moves);
            }
            else if (msg is NativeMethods.WM_LBUTTONDOWN or NativeMethods.WM_RBUTTONDOWN or NativeMethods.WM_MBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(data);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        if (ClickLine(msg, info.x, info.y) is { } line)
                            Line?.Invoke(line);
                    }
                    catch
                    {
                        // A failing listener must not reach the pool.
                    }
                });
            }
        }
        return NativeMethods.CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private static class NativeMethods
    {
        public const int WH_MOUSE_LL = 14;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const uint WM_QUIT = 0x0012;
        public const uint PM_NOREMOVE = 0;

        public delegate IntPtr LowLevelMouseProc(int code, IntPtr message, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public int x, y;
            public uint mouseData, flags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam, lParam;
            public uint time;
            public int ptX, ptY;
            public uint lPrivate;
        }

        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int hookId, LowLevelMouseProc proc, IntPtr module, uint threadId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll", EntryPoint = "GetMessageW")]
        public static extern int GetMessage(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax);

        [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax, uint remove);

        [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string? moduleName);
    }
}
