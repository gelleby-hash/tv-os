using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TvLauncher.Config;
using TvLauncher.Remote;
using NativeInput = TvLauncher.Remote.SendInputKeyPresser.NativeMethods;

namespace TvLauncher.Apps;

/// <summary>Windows' side of a program app: finds or starts the program, finds its window, sends it one key.</summary>
public sealed class ProgramHost(Win32WindowSystem windows, Action<string> log) : IProgramHost
{
    public IProgramProcess? FindRunning(string exePath)
    {
        var wanted = Path.GetFullPath(exePath);
        int session;
        using (var self = Process.GetCurrentProcess())
            session = self.SessionId;
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(wanted));
        ProgramProcess? found = null;
        foreach (var process in candidates)
        {
            // Only a copy in this Windows session: one in another session is never adopted.
            if (found == null && process.SessionId == session && ImagePath(process.Id) is { } path
                && string.Equals(Path.GetFullPath(path), wanted, StringComparison.OrdinalIgnoreCase))
                found = new ProgramProcess(process);
            else
                process.Dispose();
        }
        return found;
    }

    public IProgramProcess Start(string exePath)
    {
        var info = new ProcessStartInfo(exePath)
        {
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? "",
            UseShellExecute = false,
        };
        var process = Process.Start(info) ?? throw new InvalidOperationException($"could not start {exePath}");
        return new ProgramProcess(process);
    }

    public int? ForegroundProcessId()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        return NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 ? null : (int)pid;
    }

    public string? Activate(IntPtr hwnd) => windows.TryActivate(hwnd);

    public void SendKey(KeyChord key)
    {
        var inputs = ChordInputs(key);
        var sent = NativeInput.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeInput.INPUT>());
        if (sent < inputs.Length)
            log($"program: SendInput pressed {sent} of {inputs.Length} events for {key} (error {Marshal.GetLastWin32Error()})");
    }

    /// <summary>The modifiers down (Ctrl, Alt, Shift), the key down and up, the modifiers up in reverse, all for one SendInput call.</summary>
    internal static NativeInput.INPUT[] ChordInputs(KeyChord key)
    {
        var modifiers = new List<int>();
        if (key.Ctrl) modifiers.Add(0x11);
        if (key.Alt) modifiers.Add(0x12);
        if (key.Shift) modifiers.Add(0x10);

        ushort Scan(int vk) => (ushort)NativeInput.MapVirtualKey((uint)vk, NativeInput.MAPVK_VK_TO_VSC);
        var inputs = new List<NativeInput.INPUT>();
        foreach (var m in modifiers) inputs.Add(NativeInput.Key(m, Scan(m), 0));
        inputs.Add(NativeInput.Key(key.Vk, Scan(key.Vk), 0));
        inputs.Add(NativeInput.Key(key.Vk, Scan(key.Vk), NativeInput.KEYEVENTF_KEYUP));
        for (var i = modifiers.Count - 1; i >= 0; i--)
            inputs.Add(NativeInput.Key(modifiers[i], Scan(modifiers[i]), NativeInput.KEYEVENTF_KEYUP));
        return inputs.ToArray();
    }

    private static string? ImagePath(int pid)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var text = new StringBuilder(1024);
            var size = (uint)text.Capacity;
            return NativeMethods.QueryFullProcessImageName(handle, 0, text, ref size) ? text.ToString() : null;
        }
        finally { NativeMethods.CloseHandle(handle); }
    }

    private sealed class ProgramProcess : IProgramProcess
    {
        // Never read: it keeps the Process, and with it the wait that raises Exited, alive.
        private readonly Process process;
        private readonly SafeHandle handle;
        private int raised;
        private Action? exited;

        public ProgramProcess(Process process)
        {
            this.process = process;
            handle = process.SafeHandle;
            Id = process.Id;
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => Raise();
        }

        public int Id { get; }

        // Waits on the handle with no wait time: Process.HasExited can raise Exited inline under its own lock.
        public bool HasExited => NativeMethods.WaitForSingleObject(handle, 0) == NativeMethods.WAIT_OBJECT_0;

        public int? ExitCode =>
            NativeMethods.GetExitCodeProcess(handle, out var code) && code != NativeMethods.STILL_ACTIVE ? unchecked((int)code) : null;

        public event Action Exited
        {
            add => exited += value;
            remove => exited -= value;
        }

        private void Raise()
        {
            if (Interlocked.Exchange(ref raised, 1) == 0) exited?.Invoke();
        }

        public IntPtr MainWindow()
        {
            var found = IntPtr.Zero;
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
                if (pid != (uint)Id || !NativeMethods.IsWindowVisible(hwnd)) return true;
                if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero) return true;
                if (!NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }
    }

    private static class NativeMethods
    {
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint WAIT_OBJECT_0 = 0;
        public const uint STILL_ACTIVE = 259;
        public const uint GW_OWNER = 4;

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder text, ref uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(SafeHandle handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(SafeHandle handle, out uint code);
    }
}
