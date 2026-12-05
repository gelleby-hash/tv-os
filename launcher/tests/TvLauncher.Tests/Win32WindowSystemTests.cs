using TvLauncher.Apps;

namespace TvLauncher.Tests;

public sealed class Win32WindowSystemTests
{
    // The tests run on the ordinary desktop. Windows' permission prompt and lock screen are on desktops of their own,
    // which cannot be made to appear here.
    [Fact]
    public void OnInputDesktop_IsTrueOnTheOrdinaryDesktop()
    {
        Assert.True(new Win32WindowSystem().OnInputDesktop());
    }

    [Fact]
    public void ActivateProblem_BothCallsWork_NothingToLog()
    {
        Assert.Null(Win32WindowSystem.ActivateProblem(new IntPtr(0x1234), sent: 1, sendError: 0, foreground: true, foregroundError: 0));
    }

    [Fact]
    public void ActivateProblem_SendInputFails_NamesItAndTheError()
    {
        var problem = Win32WindowSystem.ActivateProblem(new IntPtr(0x1234), sent: 0, sendError: 5, foreground: true, foregroundError: 0);

        Assert.NotNull(problem);
        Assert.Contains("SendInput", problem);
        Assert.Contains("error 5", problem);
        Assert.Contains("0x1234", problem);
    }

    [Fact]
    public void ActivateProblem_SetForegroundWindowRefused_NamesItAndTheError()
    {
        var problem = Win32WindowSystem.ActivateProblem(new IntPtr(0x1234), sent: 1, sendError: 0, foreground: false, foregroundError: 0);

        Assert.NotNull(problem);
        Assert.Contains("SetForegroundWindow", problem);
        Assert.Contains("error 0", problem);
        Assert.DoesNotContain("SendInput", problem);
    }

    [Fact]
    public void KeyboardLine_LauncherInFront_NamesTheWindowWithTheKeyboard()
    {
        Assert.Equal("launcher in front, keyboard on Chrome_WidgetWin_1",
            Win32WindowSystem.KeyboardLine(launcherInFront: true, "TvLauncher", "HwndWrapper[TvLauncher]", "Chrome_WidgetWin_1"));
    }

    [Fact]
    public void KeyboardLine_AnotherWindowInFront_NamesItsProgramAndClass()
    {
        Assert.Equal("in front: explorer Shell_TrayWnd, keyboard on (none)",
            Win32WindowSystem.KeyboardLine(launcherInFront: false, "explorer", "Shell_TrayWnd", null));
    }

    [Fact]
    public void KeyboardLine_NothingInFront()
    {
        Assert.Equal("in front: nothing, keyboard on (none)", Win32WindowSystem.KeyboardLine(launcherInFront: false, null, null, null));
    }

    [Fact]
    public void DescribeLine_AnotherWindow_NamesProgramClassSizeAndTopmost()
    {
        Assert.Equal("VolPanlu #32770, visible, 3840x2160 at 0,0, topmost",
            Win32WindowSystem.DescribeLine(launcher: false, "VolPanlu", "#32770", visible: true, (0, 0, 3840, 2160), topmost: true));
    }

    [Fact]
    public void DescribeLine_Launcher_HiddenAndNoSize()
    {
        Assert.Equal("launcher, hidden, no size",
            Win32WindowSystem.DescribeLine(launcher: true, "TvLauncher", "HwndWrapper[TvLauncher]", visible: false, null, topmost: false));
    }

    [Fact]
    public void Describe_NoWindow_SaysNothingInFront()
    {
        Assert.Equal("nothing in front", Win32WindowSystem.Describe(IntPtr.Zero, new IntPtr(0x1234)));
    }

    [Fact]
    public void ProcessNames_looks_each_pid_up_once()
    {
        var lookups = new List<int>();
        var names = new ProcessNames(pid => { lookups.Add(pid); return pid == 7 ? "TvLauncher" : "explorer"; });

        Assert.Equal("TvLauncher", names.Name(7));
        Assert.Equal("TvLauncher", names.Name(7));
        Assert.Equal("explorer", names.Name(8));
        Assert.Equal([7, 8], lookups);
    }

    [Fact]
    public void ProcessNames_a_failed_lookup_is_the_pid_and_is_tried_again()
    {
        var lookups = 0;
        var names = new ProcessNames(_ => { lookups++; return null; });

        Assert.Equal("pid 9", names.Name(9));
        Assert.Equal("pid 9", names.Name(9));
        Assert.Equal(2, lookups);
    }

    [Fact]
    public void ProcessNames_this_process_by_its_real_name()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        Assert.Equal(me.ProcessName, new ProcessNames().Name(me.Id));
    }
}
