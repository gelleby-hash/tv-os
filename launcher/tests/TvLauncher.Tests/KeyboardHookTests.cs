using TvLauncher.Input;

namespace TvLauncher.Tests;

public sealed class KeyboardHookTests
{
    private const int VkBrowserHome = 0xAC;
    private const int VkBrowserBack = 0xA6;
    private const int VkBrowserSearch = 170;
    private const int VkApps = 93;
    private const int VkHome = 0x24;

    private static readonly int[] HomeKeys = [VkBrowserHome];
    private static readonly int[] ExtraKeys = [VkBrowserSearch, VkApps];

    private const int VkMediaNextTrack = 176;

    private static bool Swallow(int vkCode, bool appInFront = false, bool launcherInFront = true, int[]? homeKeys = null, bool appTakesNext = false, bool programInFront = false) =>
        KeyboardHook.ShouldSwallow(homeKeys ?? HomeKeys, VkBrowserBack, VkApps, VkBrowserSearch, ExtraKeys, appInFront, launcherInFront, vkCode, appTakesNext, programInFront);

    [Fact]
    public void KeyEvent_reports_every_event_when_ReportAll()
    {
        Assert.Null(KeyboardHook.KeyEventFor(false, 39, true, 0, false));
        Assert.Equal((39, true, false, false), KeyboardHook.KeyEventFor(true, 39, true, 0, false));
        Assert.Equal((172, false, true, true), KeyboardHook.KeyEventFor(true, 172, false, 0x10, true));
    }

    [Fact]
    public void ShouldSwallow_ConfiguredHomeKey_Always()
    {
        // The decision does not depend on down, up, repeat or debounce: every event of the key is swallowed.
        // It does not depend on an app being in front, and not on Windows flagging the event as injected: the
        // remote's Home and Back are consumer keys, which Windows flags as injected even though they are real.
        foreach (var appInFront in new[] { false, true })
        {
            Assert.True(Swallow(VkBrowserHome, appInFront));
            Assert.True(Swallow(VkHome, appInFront, homeKeys: [VkHome]));
        }
    }

    [Fact]
    public void ShouldSwallow_EveryKeyInTheHomeList()
    {
        int[] homeKeys = [VkBrowserHome, VkHome];

        Assert.True(Swallow(VkBrowserHome, homeKeys: homeKeys));
        Assert.True(Swallow(VkHome, homeKeys: homeKeys));
        Assert.False(Swallow(0x41, homeKeys: homeKeys));
    }

    [Fact]
    public void ShouldSwallow_BackOnlyWhileAppInFront()
    {
        // On the home screen Back reaches the page, which closes an overlay with it.
        Assert.False(Swallow(VkBrowserBack, appInFront: false));
        Assert.True(Swallow(VkBrowserBack, appInFront: true));
    }

    [Fact]
    public void ShouldSwallow_MenuWhileAppInFront_EvenWhenNotAnExtraKey()
    {
        // The 3-lines key opens the item menu in the app in front (2026-11-15), so it never reaches the app as a key.
        Assert.True(KeyboardHook.ShouldSwallow(HomeKeys, VkBrowserBack, VkApps, VkBrowserSearch, [], true, true, VkApps, false, false));
        Assert.False(KeyboardHook.ShouldSwallow(HomeKeys, VkBrowserBack, VkApps, VkBrowserSearch, [], false, true, VkApps, false, false));
    }

    [Fact]
    public void ShouldSwallow_PointerKeyWhileLauncherInFront_EvenWhenNotAnExtraKey()
    {
        // The Search key frees and parks the remote's air mouse (2026-11-15), on the home screen and in an app alike.
        foreach (var appInFront in new[] { false, true })
            Assert.True(KeyboardHook.ShouldSwallow(HomeKeys, VkBrowserBack, VkApps, VkBrowserSearch, [], appInFront, true, VkBrowserSearch, false, false));
        Assert.False(KeyboardHook.ShouldSwallow(HomeKeys, VkBrowserBack, VkApps, VkBrowserSearch, [], false, false, VkBrowserSearch, false, false));
    }

    [Fact]
    public void ShouldSwallow_NextKeyOnlyWhileAnAppThatTakesItIsInFront()
    {
        // Prime Video presses its Next Episode button for it (2026-11-15); YouTube gets the key itself, and skips.
        Assert.True(Swallow(VkMediaNextTrack, appInFront: true, appTakesNext: true));
        Assert.False(Swallow(VkMediaNextTrack, appInFront: true, appTakesNext: false));
        Assert.False(Swallow(VkMediaNextTrack, appInFront: false, appTakesNext: true));
    }

    [Fact]
    public void ShouldSwallow_ExtraKeys_WhileLauncherInFront()
    {
        // The remote's Search (170) and 3-lines (93) buttons would open Start and a context menu; Windows flags
        // them as injected, which is not asked. On the home screen and inside an app alike.
        foreach (var appInFront in new[] { false, true })
        {
            Assert.True(Swallow(VkBrowserSearch, appInFront));
            Assert.True(Swallow(VkApps, appInFront));
        }
    }

    [Fact]
    public void ShouldSwallow_ExtraKeys_PassOnDesktop()
    {
        // The desktop button stepped the launcher aside: the desktop and VLC keep their keys.
        Assert.False(Swallow(VkBrowserSearch, launcherInFront: false));
        Assert.False(Swallow(VkApps, launcherInFront: false));
    }

    [Fact]
    public void ShouldSwallow_ExtraKeysWhileProgramInFront()
    {
        // A program app (Plex HTPC) has the screen and the launcher is hidden: Search must not open Windows search over it.
        Assert.True(Swallow(VkBrowserSearch, launcherInFront: false, programInFront: true));
        Assert.True(Swallow(VkApps, launcherInFront: false, programInFront: true));
    }

    [Fact]
    public void ShouldSwallow_PointerKeyWhileProgramInFront()
    {
        Assert.True(KeyboardHook.ShouldSwallow(HomeKeys, VkBrowserBack, VkApps, VkBrowserSearch, [], false, false, VkBrowserSearch, false, true));
    }

    [Fact]
    public void ShouldSwallow_ArrowsAndOkPassToProgram()
    {
        // Plex HTPC is driven by the remote's arrows and OK: the hook must never keep them from it.
        foreach (var vk in new[] { 0x25, 0x27, 0x26, 0x28, 0x0D })
            Assert.False(Swallow(vk, appInFront: false, launcherInFront: false, programInFront: true));
    }

    [Fact]
    public void ShouldSwallow_BackPassesToProgram()
    {
        Assert.False(Swallow(VkBrowserBack, appInFront: false, launcherInFront: false, programInFront: true));
    }

    [Fact]
    public void ShouldSwallow_DesktopButton_ExtrasStillPass()
    {
        Assert.False(Swallow(VkBrowserSearch, launcherInFront: false, programInFront: false));
        Assert.False(Swallow(VkApps, launcherInFront: false, programInFront: false));
    }

    [Fact]
    public void ShouldSwallow_OtherKeys_PassThrough()
    {
        foreach (var appInFront in new[] { false, true })
        {
            Assert.False(Swallow(VkHome, appInFront));
            Assert.False(Swallow(0x41, appInFront));
        }
    }

    [Fact]
    public void TakeReport_KeyDownsUntilNoneLeft()
    {
        var left = 2;

        Assert.True(KeyboardHook.TakeReport(ref left, keyDown: true));
        Assert.True(KeyboardHook.TakeReport(ref left, keyDown: true));
        Assert.False(KeyboardHook.TakeReport(ref left, keyDown: true));
        Assert.Equal(0, left);
    }

    [Fact]
    public void TakeReport_KeyUpIsNotReportedAndCostsNothing()
    {
        var left = 1;

        Assert.False(KeyboardHook.TakeReport(ref left, keyDown: false));
        Assert.Equal(1, left);
    }
}
