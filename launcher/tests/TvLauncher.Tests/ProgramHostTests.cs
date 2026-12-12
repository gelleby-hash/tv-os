using TvLauncher.Apps;
using TvLauncher.Config;
using Xunit;

namespace TvLauncher.Tests;

public class ProgramHostTests
{
    private const uint Up = 0x0002;

    [Fact]
    public void ChordInputs_CtrlP_Order()
    {
        var inputs = ProgramHost.ChordInputs(new KeyChord(0x50, Ctrl: true));
        Assert.Equal(4, inputs.Length);
        Assert.Equal(new ushort[] { 0x11, 0x50, 0x50, 0x11 }, inputs.Select(i => i.u.ki.wVk).ToArray());
        Assert.Equal(new[] { false, false, true, true }, inputs.Select(i => (i.u.ki.dwFlags & Up) != 0).ToArray());
    }

    [Fact]
    public void ChordInputs_AllModifiers_Order()
    {
        var inputs = ProgramHost.ChordInputs(new KeyChord(0x50, Ctrl: true, Alt: true, Shift: true));
        Assert.Equal(new ushort[] { 0x11, 0x12, 0x10, 0x50, 0x50, 0x10, 0x12, 0x11 }, inputs.Select(i => i.u.ki.wVk).ToArray());
        Assert.Equal(new[] { false, false, false, false, true, true, true, true }, inputs.Select(i => (i.u.ki.dwFlags & Up) != 0).ToArray());
    }

    [Fact]
    public void FindRunning_NoSuchProgram_Null()
    {
        Assert.Null(new ProgramHost(new Win32WindowSystem(), _ => { }).FindRunning(@"C:\nowhere\none.exe"));
    }

    [Fact]
    public void Start_MissingFile_Throws()
    {
        Assert.ThrowsAny<Exception>(() => new ProgramHost(new Win32WindowSystem(), _ => { }).Start(@"C:\nowhere\none.exe"));
    }
}
