using System.Globalization;
using TvLauncher.Apps;

namespace TvLauncher.Tests;

public sealed class PageScriptsTests
{
    [Fact]
    public void ItemMenu_TellsThePageAndDoesNothingElse()
    {
        // The arrows' script listens for it; a page without that script ignores it.
        Assert.Equal("window.dispatchEvent(new Event('tv-menu'))", PageScripts.ItemMenu);
    }

    [Fact]
    public void IsPlaying_NeverPausesOrPlays()
    {
        // Reading must never change the player: Disney+'s player wedges on a direct pause, and play starts a video.
        Assert.DoesNotContain("pause(", PageScripts.IsPlaying);
        Assert.DoesNotContain("play(", PageScripts.IsPlaying);
        Assert.Contains("shadowRoot", PageScripts.IsPlaying);
    }

    [Fact]
    public void DirectPause_OnlyPauses()
    {
        Assert.Contains("v.pause()", PageScripts.DirectPause);
        Assert.DoesNotContain("play(", PageScripts.DirectPause);
        Assert.Contains("shadowRoot", PageScripts.DirectPause);
    }

    [Fact]
    public void HideScrollbars_HasTheThreeRulesAndTouchesNoMedia()
    {
        var script = PageScripts.HideScrollbars;

        Assert.Contains("scrollbar-width: none", script);
        Assert.Contains("::-webkit-scrollbar", script);
        Assert.Contains("display: none; width: 0; height: 0", script);
        // No root element exists yet when this runs (pagescripts.test.cjs runs the script against such a document).
        Assert.Contains("document.documentElement", script);
        Assert.Contains("MutationObserver", script);
        Assert.Contains("try", script);
        Assert.DoesNotContain("pause(", script);
        Assert.DoesNotContain("play(", script);
        Assert.DoesNotContain("video", script);
    }

    [Fact]
    public void ArrowNav_TakesTheArrowsFirstAndLeavesThePlayerAlone()
    {
        var script = PageScripts.ArrowNav(null);

        // Its own listener runs first (capture, added before the page's scripts) and the page never sees the key.
        Assert.Contains("window.addEventListener('keydown'", script);
        Assert.Contains("}, true);", script);
        Assert.Contains("ev.stopImmediatePropagation()", script);
        Assert.Contains("ev.preventDefault()", script);
        // A player page of its own keeps its keys: Disney+'s /play/ (seen in its own links, 2026-10-30) and Netflix's
        // /watch/ (2026-11-21). arrownav.test.cjs runs the rest.
        Assert.Contains(@"/\/(play|watch)\//.test(location.pathname)", script);
        // So does a video filling the screen in a fixed layer (Prime Video, 2026-11-14): the script only measures it.
        Assert.Contains("querySelectorAll('video')", script);
        Assert.DoesNotContain("pause(", script);
        Assert.DoesNotContain("play(", script);
        Assert.DoesNotContain("currentTime", script);
        Assert.DoesNotContain("muted", script);
    }

    [Fact]
    public void ArrowNav_FocusAfterPlayer_GoesInAsAJsonString_OrNull()
    {
        // arrownav.test.cjs runs what the script does with it.
        Assert.Contains("const AFTER_PLAYER = null;", PageScripts.ArrowNav(null));
        var script = PageScripts.ArrowNav("[data-testid=\"x\"] </script>");
        Assert.Contains("const AFTER_PLAYER = \"[data-testid=\\u0022x\\u0022] \\u003C/script\\u003E\";", script);
        Assert.DoesNotContain("__AFTER_PLAYER__", script);
    }

    [Fact]
    public void ArrowNav_PlayerLayer_And_FocusFirst_GoInAsJsonStrings_OrNull()
    {
        // arrownav.test.cjs runs what the script does with them.
        var none = PageScripts.ArrowNav(null);
        Assert.Contains("const PLAYER_LAYER = null;", none);
        Assert.Contains("const FOCUS_FIRST = null;", none);
        Assert.Contains("const PLAYER_EXPAND = null;", none);
        Assert.Contains("const PLAYER_EXPAND = \"[data-testid=\\u0022e\\u0022]\";", PageScripts.ArrowNav(null, null, null, "[data-testid=\"e\"]"));
        Assert.DoesNotContain("__PLAYER_EXPAND__", none);
        // The player check and the player button take the app's PlayerLayer too (Plex's player is not fixed).
        Assert.Contains("const named = null;", PageScripts.InPlayer);
        Assert.Contains("const named = \"[class*=\\u0022P\\u0022]\";", PageScripts.InPlayerWith("[class*=\"P\"]"));
        Assert.Contains("const named = \"[class*=\\u0022P\\u0022]\";", PageScripts.PressPlayerButton("Close Player", "[class*=\"P\"]"));
        Assert.DoesNotContain("__PLAYER_LAYER__", PageScripts.PressPlayerButton("Close Player"));
        var script = PageScripts.ArrowNav(null, "[class*=\"p\"] </script>", "[data-testid=\"x\"]");
        Assert.Contains("const PLAYER_LAYER = \"[class*=\\u0022p\\u0022] \\u003C/script\\u003E\";", script);
        Assert.Contains("const FOCUS_FIRST = \"[data-testid=\\u0022x\\u0022]\";", script);
        Assert.DoesNotContain("__PLAYER_LAYER__", script);
        Assert.DoesNotContain("__FOCUS_FIRST__", script);
    }

    [Fact]
    public void ArrowNav_PlayerControls_GoesInAsAJsonString_OrNull()
    {
        // arrownav.test.cjs runs what the script does with it.
        var none = PageScripts.ArrowNav(null);
        Assert.Contains("const PLAYER_CONTROLS = null;", none);
        Assert.DoesNotContain("__PLAYER_CONTROLS__", none);
        var script = PageScripts.ArrowNav(null, null, null, null, "[class*=\"M\"] </script>");
        Assert.Contains("const PLAYER_CONTROLS = \"[class*=\\u0022M\\u0022] \\u003C/script\\u003E\";", script);
    }

    [Fact]
    public void PlayerScripts_OnlyMeasureTheVideo_AndTheLabelIsAJsonString()
    {
        var press = PageScripts.PressPlayerButton("Next \"Episode\" </script>");

        // pagescripts.test.cjs runs both against a fake page.
        Assert.Contains("const want = \"Next \\u0022Episode\\u0022 \\u003C/script\\u003E\";", press);
        foreach (var script in new[] { press, PageScripts.InPlayer })
        {
            Assert.DoesNotContain("__LAYER__", script);
            Assert.DoesNotContain("__LABEL__", script);
            Assert.Contains("getComputedStyle(p).position === 'fixed'", script);
            Assert.DoesNotContain("pause(", script);
            Assert.DoesNotContain("currentTime", script);
        }
    }

    [Fact]
    public void PressButton_LabelIsAJsonString_AndTheVideoIsNeverTouched()
    {
        var script = PageScripts.PressButton("Pause \"now\" </script>");

        // pagescripts.test.cjs runs it against a fake page.
        Assert.Contains("const want = \"Pause \\u0022now\\u0022 \\u003C/script\\u003E\";", script);
        Assert.DoesNotContain("__LABEL__", script);
        Assert.Contains("shadowRoot", script);
        Assert.Contains("hit.click()", script);
        Assert.DoesNotContain("pause(", script);
        Assert.DoesNotContain("video", script);
    }

    [Fact]
    public void ExitWhenEmpty_IdIsAJsonString_AndThePageIsClosedOnce()
    {
        var script = PageScripts.ExitWhenEmpty("app\"Root</script>");

        // pagescripts.test.cjs runs it against a fake page.
        Assert.Contains("const id = \"app\\u0022Root\\u003C/script\\u003E\";", script);
        Assert.DoesNotContain("__ID__", script);
        Assert.Contains("MutationObserver", script);
        Assert.Contains("postMessage({ tvExit: 'empty' })", script);
        Assert.DoesNotContain("window.close()", script);
        Assert.DoesNotContain("pause(", script);
        Assert.DoesNotContain("video", script);
    }

    [Fact]
    public void HidePlayReady_RefusesOnlyPlayReadyAndTouchesNoMedia()
    {
        var script = PageScripts.HidePlayReady;

        // pagescripts.test.cjs runs it against a fake navigator.
        Assert.Contains("navigator.requestMediaKeySystemAccess", script);
        Assert.Contains("/playready/i", script);
        Assert.Contains("'NotSupportedError'", script);
        Assert.Contains("original.call(navigator,", script);
        Assert.Contains("try", script);
        Assert.DoesNotContain("pause(", script);
        Assert.DoesNotContain("play(", script);
        Assert.DoesNotContain("video", script);
    }

    [Theory]
    [InlineData("com.microsoft.playready.recommendation.3000", "", true)]
    [InlineData("com.microsoft.playready.recommendation", "", false)]
    [InlineData("com.widevine.alpha", "HW_SECURE_ALL", true)]
    [InlineData("com.widevine.alpha", "HW_SECURE_DECODE", true)]
    [InlineData("com.widevine.alpha", "SW_SECURE_DECODE", false)]
    [InlineData("com.widevine.alpha", "", false)]
    public void AskedHardwareDrm_from_playready_3000_and_widevine_hw(string keySystem, string robustness, bool expected)
    {
        var report = new PageReport(null);
        var strings = robustness.Length == 0 ? "[]" : "[\"" + robustness + "\"]";

        report.Handle("{\"tvVerbose\":{\"kind\":\"drm\",\"keySystem\":\"" + keySystem + "\",\"robustness\":" + strings + "}}");

        Assert.Equal(expected, report.AskedHardwareDrm);
    }

    [Fact]
    public void VerboseReport_wraps_the_key_system_call_and_never_throws()
    {
        var script = PageScripts.VerboseReport;

        // verbosevideo.test.cjs runs it against a fake page.
        Assert.Contains("navigator.requestMediaKeySystemAccess", script);
        Assert.Contains("original.apply(this, arguments)", script);
        Assert.Contains("window.chrome", script);
        Assert.DoesNotContain("pause(", script);
        Assert.DoesNotContain("play(", script);
    }

    [Fact]
    public void Boost_InvariantCulture()
    {
        Assert.Contains("gain: 1.5", PageScripts.Boost(1.5));

        var before = CultureInfo.CurrentCulture;
        try
        {
            // A German Windows writes 1.5 as "1,5", which would make the script a syntax error.
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Contains("gain: 1.5", PageScripts.Boost(1.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Boost_RoutesThroughLimiter()
    {
        var script = PageScripts.Boost(4);

        Assert.Contains("createMediaElementSource", script);
        Assert.Contains("threshold.value = -3", script);
        Assert.Contains("play.apply(this, arguments)", script);
        Assert.Contains("gain: 4,", script);
        Assert.DoesNotContain("__GAIN__", script);
    }

    [Fact]
    public void SetBoostGain_Text()
    {
        Assert.Equal("window.__tvBoost ? window.__tvBoost.set(4) : null", PageScripts.SetBoostGain(4));

        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("window.__tvBoost ? window.__tvBoost.set(1.5) : null", PageScripts.SetBoostGain(1.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
