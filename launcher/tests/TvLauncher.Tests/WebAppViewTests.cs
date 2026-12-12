using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using TvLauncher.Apps;

namespace TvLauncher.Tests;

public sealed class WebAppViewTests
{
    [Fact]
    public void Mic_audio_note_has_no_payload()
    {
        var lines = new List<string>();
        var verbose = ViewVerbose.Create(lines.Add)!;

        verbose.MessageNote("out mic audio 375 bytes");

        Assert.Equal("messages out mic audio 375 bytes", Assert.Single(lines));
    }

    [Fact]
    public void A_dropped_line_never_runs_the_redaction()
    {
        var lines = new List<string>();
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var built = 0;
        var verbose = ViewVerbose.Create(lines.Add, now: () => now, redact: json => { built++; return json; })!;

        for (var i = 0; i < 30; i++)
            verbose.Message("in", "{}");

        Assert.Equal(20, built);
        Assert.Equal(20, lines.Count);
    }

    [Theory]
    [InlineData("WebSocket connection to 'wss://h.test/x?token=abc' failed", "token")]
    [InlineData("loaded blob:https://h.test/id?key=abc ok", "key=abc")]
    [InlineData("data:text/plain;base64,AAA#secret", "secret")]
    [InlineData("fetch /api/items?key=abc failed", "key=abc")]
    public void Console_text_loses_queries_of_any_scheme(string input, string leaked)
    {
        Assert.DoesNotContain(leaked, ViewVerbose.ConsoleText(input));
    }

    [Fact]
    public void Pages_off_means_no_page_lines_reach_the_limit()
    {
        var lines = new List<string>();
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var verbose = ViewVerbose.Create(lines.Add, pages: false, messages: true, now: () => now)!;

        for (var i = 0; i < 100; i++)
            verbose.Page("console warning: x");
        verbose.Message("in", "{}");

        Assert.False(verbose.WantsPages);
        Assert.Equal(["messages in {}"], lines);
    }

    [Fact]
    public void Neither_kind_wanted_is_null()
    {
        Assert.Null(ViewVerbose.Create(_ => { }, pages: false, messages: false));
    }

    [Fact]
    public void Verbose_null_adds_no_handlers()
    {
        Assert.Null(ViewVerbose.Create(null));
        Assert.NotNull(ViewVerbose.Create(_ => { }));
    }

    [Fact]
    public void Navigation_line_has_no_query_string()
    {
        var lines = new List<string>();
        var verbose = ViewVerbose.Create(lines.Add)!;

        verbose.Page(ViewVerbose.NavigationStarted("https://www.example.test/watch/1?token=secret#frag"));

        var line = Assert.Single(lines);
        Assert.Equal("page navigation started https://www.example.test/watch/1", line);
    }

    [Fact]
    public void Messages_are_tagged_and_redacted()
    {
        var lines = new List<string>();
        var verbose = ViewVerbose.Create(lines.Add)!;

        verbose.Message("in", """{"type":"x","lat":51.5,"url":"https://a.test/p?q=1"}""");

        var line = Assert.Single(lines);
        Assert.StartsWith("messages in ", line);
        Assert.DoesNotContain("51.5", line);
        Assert.DoesNotContain("q=1", line);
    }

    [Fact]
    public void Console_text_is_cut_and_addresses_lose_their_query()
    {
        var text = ViewVerbose.ConsoleText("failed https://a.test/x?id=7 " + new string('z', 400));

        Assert.DoesNotContain("id=7", text);
        Assert.Contains("https://a.test/x", text);
        Assert.True(text.Length <= 303);
    }

    [Fact]
    public void A_burst_is_limited_and_the_drop_is_reported_once()
    {
        var lines = new List<string>();
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var verbose = ViewVerbose.Create(lines.Add, now: () => now)!;

        for (var i = 0; i < 25; i++)
            verbose.Page("n " + i);
        now = now.AddSeconds(2);
        verbose.Page("later");

        Assert.Equal(22, lines.Count);
        Assert.Equal("page 5 lines dropped", lines[20]);
        Assert.Equal("page later", lines[21]);
    }

    private static string Msg(string kind, string fields = "") =>
        "{\"tvVerbose\":{\"kind\":\"" + kind + "\"" + fields + "}}";

    [Fact]
    public void A_fake_page_posting_100_reports_a_second_gives_20_lines_and_one_drop_line()
    {
        var lines = new List<string>();
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var verbose = ViewVerbose.Create(lines.Add, pages: true, messages: false, now: () => now)!;
        var report = new PageReport(verbose, () => now);

        for (var i = 0; i < 100; i++)
            Assert.True(report.Handle(Msg("visibility", ",\"hidden\":" + (i % 2 == 0 ? "true" : "false"))));
        now = now.AddSeconds(2);
        report.Handle(Msg("fullscreen", ",\"on\":true"));

        Assert.Equal(22, lines.Count);
        Assert.Equal("page 80 lines dropped", lines[20]);
        Assert.Equal("page fullscreen on", lines[21]);
    }

    [Fact]
    public void Video_lines_are_tagged_video_and_need_the_video_flag()
    {
        var lines = new List<string>();
        var on = ViewVerbose.Create(lines.Add, pages: false, messages: false, video: true)!;
        new PageReport(on).Handle(Msg("video", ",\"event\":\"play\",\"index\":0,\"time\":12.3,\"w\":1920,\"h\":1080"));
        Assert.Equal(["video play #0 1920x1080 at 12.3 s"], lines);

        lines.Clear();
        var off = ViewVerbose.Create(lines.Add, pages: true, messages: false)!;
        var report = new PageReport(off);
        report.Handle(Msg("video", ",\"event\":\"play\",\"index\":0"));
        report.Handle(Msg("drm", ",\"keySystem\":\"com.widevine.alpha\",\"robustness\":[\"HW_SECURE_ALL\"]"));
        Assert.Empty(lines);
        Assert.True(report.AskedHardwareDrm, "tracked even without the video lines");
    }

    [Fact]
    public void A_video_found_playing_after_its_play_event_was_missed_is_logged()
    {
        var lines = new List<string>();
        var on = ViewVerbose.Create(lines.Add, pages: false, messages: false, video: true)!;
        new PageReport(on).Handle(Msg("video", ",\"event\":\"found\",\"index\":0,\"time\":407.1,\"w\":1920,\"h\":1080"));
        Assert.Equal(["video found playing #0 1920x1080 at 407.1 s"], lines);
    }

    [Fact]
    public void Ticks_set_LastVideoTick_and_VideoPlaying_with_a_two_second_window()
    {
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var lines = new List<string>();
        var report = new PageReport(ViewVerbose.Create(lines.Add, pages: false, messages: false, video: true, now: () => now), () => now);
        Assert.Null(report.LastVideoTick);
        Assert.False(report.VideoPlaying);

        report.Handle(Msg("videoTick", ",\"index\":0,\"time\":5.5,\"paused\":false,\"ready\":4,\"w\":1920,\"h\":1080,\"shown\":300,\"dropped\":2,\"rate\":1,\"focus\":true"));

        const string tick = "tick #0 at 5.5 s, paused false, ready 4, 1920x1080, shown 300, dropped 2, rate 1, focus true";
        Assert.Equal(tick, report.LastVideoTick);
        Assert.Equal(["video " + tick], lines);
        Assert.True(report.VideoPlaying);
        now = now.AddSeconds(1.9);
        Assert.True(report.VideoPlaying);
        now = now.AddSeconds(0.2);
        Assert.False(report.VideoPlaying);

        report.Handle(Msg("videoTick", ",\"index\":0,\"paused\":true"));
        Assert.False(report.VideoPlaying, "a paused tick is not playing");
    }

    [Fact]
    public void A_tick_carries_the_sound_level_only_while_video_lines_are_on()
    {
        var reads = 0;
        string Sound() { reads++; return "0.25"; }
        const string fields = ",\"index\":0,\"time\":5.5,\"paused\":false,\"ready\":4,\"w\":1920,\"h\":1080,\"shown\":300,\"dropped\":2,\"rate\":1,\"focus\":true";

        var lines = new List<string>();
        var report = new PageReport(ViewVerbose.Create(lines.Add, pages: false, messages: false, video: true), sound: Sound);
        report.Handle(Msg("videoTick", fields));
        const string tick = "tick #0 at 5.5 s, paused false, ready 4, 1920x1080, shown 300, dropped 2, rate 1, focus true, sound 0.25";
        Assert.Equal(["video " + tick], lines);
        Assert.Equal(tick, report.LastVideoTick);
        Assert.Equal(1, reads);

        var quiet = new PageReport(ViewVerbose.Create(lines.Add, pages: true, messages: false), sound: Sound);
        quiet.Handle(Msg("videoTick", fields));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void A_tick_carries_the_buffered_ranges_before_the_sound_level()
    {
        const string fields = ",\"index\":0,\"time\":1074.4,\"paused\":false,\"ready\":4,\"w\":3840,\"h\":2160,\"shown\":300,\"dropped\":2,\"rate\":1,\"focus\":true";
        var lines = new List<string>();
        var report = new PageReport(ViewVerbose.Create(lines.Add, pages: false, messages: false, video: true), sound: () => "0.25");

        report.Handle(Msg("videoTick", fields + ",\"buffered\":[[1000.2,1075.2],[1085.6,1150.3]]"));
        report.Handle(Msg("videoTick", fields + ",\"buffered\":[]"));
        report.Handle(Msg("videoTick", fields + ",\"buffered\":[[1,2],\"x\",[3],[4,\"5\"],[6,7]]"));
        report.Handle(Msg("videoTick", fields + ",\"buffered\":\"nope\""));

        const string head = "video tick #0 at 1074.4 s, paused false, ready 4, 3840x2160, shown 300, dropped 2, rate 1, focus true";
        Assert.Equal([
            head + ", buffered 1000.2-1075.2 1085.6-1150.3, sound 0.25",
            head + ", buffered none, sound 0.25",
            head + ", buffered 1-2 6-7, sound 0.25",
            head + ", sound 0.25"
        ], lines);
    }

    [Fact]
    public void A_report_that_cannot_be_read_never_throws_and_other_messages_are_not_taken()
    {
        var report = new PageReport(null);
        Assert.False(report.Handle("""{"type":"stopped"}"""));
        Assert.True(report.Handle("""{"tvVerbose":"nope"}"""));
        Assert.True(report.Handle("""{"tvVerbose":{"kind":"drm","keySystem":5,"robustness":7}}"""));
        Assert.True(report.Handle("""{"tvVerbose":{"kind":"video","event":"<script>"}}"""));
        Assert.True(report.Handle("""{"tvVerbose": {"""));
    }

    [Fact]
    public void KeyEvent_SpaceDown_TypesASpace()
    {
        var down = Parse(WebAppView.KeyEvent(AppKey.Space, down: true));

        Assert.Equal("keyDown", down.GetProperty("type").GetString());
        Assert.Equal(" ", down.GetProperty("key").GetString());
        Assert.Equal("Space", down.GetProperty("code").GetString());
        Assert.Equal(" ", down.GetProperty("text").GetString());
        Assert.Equal(32, down.GetProperty("windowsVirtualKeyCode").GetInt32());
        Assert.Equal(32, down.GetProperty("nativeVirtualKeyCode").GetInt32());
    }

    [Fact]
    public void KeyEvent_SpaceUp_HasNoText()
    {
        var up = Parse(WebAppView.KeyEvent(AppKey.Space, down: false));

        Assert.Equal("keyUp", up.GetProperty("type").GetString());
        Assert.Equal(" ", up.GetProperty("key").GetString());
        Assert.Equal("Space", up.GetProperty("code").GetString());
        Assert.False(up.TryGetProperty("text", out _));
        Assert.Equal(32, up.GetProperty("windowsVirtualKeyCode").GetInt32());
    }

    [Theory]
    [InlineData(true, "keyDown")]
    [InlineData(false, "keyUp")]
    public void KeyEvent_Escape(bool down, string type)
    {
        var e = Parse(WebAppView.KeyEvent(AppKey.Escape, down));

        Assert.Equal(type, e.GetProperty("type").GetString());
        Assert.Equal("Escape", e.GetProperty("key").GetString());
        Assert.Equal("Escape", e.GetProperty("code").GetString());
        Assert.False(e.TryGetProperty("text", out _));
        Assert.Equal(27, e.GetProperty("windowsVirtualKeyCode").GetInt32());
        Assert.Equal(27, e.GetProperty("nativeVirtualKeyCode").GetInt32());
    }

    // The spike's key that opens YouTube's voice search (2026-10-31): a raw key
    // down, no key name or text.
    [Theory]
    [InlineData(true, "rawKeyDown")]
    [InlineData(false, "keyUp")]
    public void KeyEvent_Microphone(bool down, string type)
    {
        var e = Parse(WebAppView.KeyEvent(AppKey.Microphone, down));

        Assert.Equal(type, e.GetProperty("type").GetString());
        Assert.Equal(12290, e.GetProperty("windowsVirtualKeyCode").GetInt32());
        Assert.Equal(12290, e.GetProperty("nativeVirtualKeyCode").GetInt32());
        Assert.False(e.TryGetProperty("key", out _));
        Assert.False(e.TryGetProperty("code", out _));
        Assert.False(e.TryGetProperty("text", out _));
    }

    [Fact]
    public void PhoneMicAudioMessage_CarriesThePcmInBase64()
    {
        var m = Parse(WebAppView.PhoneMicAudioMessage(new byte[] { 0x01, 0x80, 0xFF, 0x7F }));

        Assert.Equal("audio", m.GetProperty("tvMic").GetString());
        Assert.Equal("AYD/fw==", m.GetProperty("pcm").GetString());
    }

    [Fact]
    public void PhoneMicEndMessage()
    {
        var m = Parse(WebAppView.PhoneMicEndMessage);

        Assert.Equal("end", m.GetProperty("tvMic").GetString());
    }

    [Theory]
    [InlineData("""{"tvMic":"stopped"}""", true)]
    [InlineData("""{"tvMic":"end"}""", false)]
    [InlineData("""{"tvMic":1}""", false)]
    [InlineData("""{"other":"stopped"}""", false)]
    [InlineData("\"stopped\"", false)]
    [InlineData("[]", false)]
    [InlineData("not json", false)]
    [InlineData("""{"tvMic":"\uDC00"}""", false)]
    public void IsPhoneMicStopped(string json, bool expected)
    {
        Assert.Equal(expected, WebAppView.IsPhoneMicStopped(json));
    }

    // PageScripts.ExitWhenEmpty posts this when the app empties its page; window.close() is refused for a page the
    // browser did not open ("Scripts may close only the windows that were opened by them", 2026-11-02).
    [Theory]
    [InlineData("""{"tvExit":"empty"}""", true)]
    [InlineData("""{"tvExit":"other"}""", false)]
    [InlineData("""{"tvExit":true}""", false)]
    [InlineData("""{"tvMic":"stopped"}""", false)]
    [InlineData(""""tvExit"""", false)]
    [InlineData("not json", false)]
    public void IsExitRequested(string json, bool expected)
    {
        Assert.Equal(expected, WebAppView.IsExitRequested(json));
    }

    [Fact]
    public void BrowserArguments_NotDev_NoDebuggingPort()
    {
        const string disney = "--enable-spatial-navigation --autoplay-policy=no-user-gesture-required";

        Assert.Equal(disney, WebAppView.BrowserArguments(disney, dev: false, devPort: 9301));
        Assert.Equal("", WebAppView.BrowserArguments("", dev: false, devPort: 9300));
    }

    [Fact]
    public void BrowserArguments_Dev_AddsThePort()
    {
        Assert.Equal(
            "--enable-spatial-navigation --remote-debugging-port=9301",
            WebAppView.BrowserArguments("--enable-spatial-navigation", dev: true, devPort: 9301));
        Assert.Equal("--remote-debugging-port=9300", WebAppView.BrowserArguments("", dev: true, devPort: 9300));
    }

    [Fact]
    public void UserDataFolder_PerApp()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.Equal(local + @"\TvLauncher\WebView2-disney", WebAppView.UserDataFolder("disney"));
    }

    [Fact]
    public void LoadFailure_NoServerResponse_Shows()
    {
        Assert.True(WebAppView.ShowsLoadFailure(false, CoreWebView2WebErrorStatus.ConnectionAborted, 0));
        Assert.True(WebAppView.ShowsLoadFailure(false, CoreWebView2WebErrorStatus.HostNameNotResolved, 0));
    }

    [Fact]
    public void LoadFailure_ServerAnswered_DoesNotShow()
    {
        Assert.False(WebAppView.ShowsLoadFailure(false, CoreWebView2WebErrorStatus.ConnectionAborted, 200));
        Assert.False(WebAppView.ShowsLoadFailure(false, CoreWebView2WebErrorStatus.Unknown, 503));
    }

    // Netflix aborts its own page load when a profile is chosen and loads the next one 0.2 to 0.3 s later (the box's
    // log, 2026-11-21), and the failure screen flashed up in between. An aborted connection waits 2 s, and shows only
    // when no other page started or loaded meanwhile; other failures show at once.
    [Fact]
    public void LoadFailure_ConnectionAborted_Waits2s_OthersShowAtOnce()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), WebAppView.LoadFailureWait(CoreWebView2WebErrorStatus.ConnectionAborted));
        Assert.Equal(TimeSpan.Zero, WebAppView.LoadFailureWait(CoreWebView2WebErrorStatus.HostNameNotResolved));
        Assert.Equal(TimeSpan.Zero, WebAppView.LoadFailureWait(CoreWebView2WebErrorStatus.Disconnected));
    }

    [Fact]
    public void LoadFailure_Cancelled_DoesNotShow()
    {
        Assert.False(WebAppView.ShowsLoadFailure(false, CoreWebView2WebErrorStatus.OperationCanceled, 0));
    }

    [Fact]
    public void LoadFailure_Success_DoesNotShow()
    {
        Assert.False(WebAppView.ShowsLoadFailure(true, CoreWebView2WebErrorStatus.Unknown, 0));
    }

    // Prime Video's Download button links to its Windows app (2026-11-15): WebView2 then asks "This site is trying to
    // open Prime Video", a prompt the launcher hid behind its "Couldn't open" message and which held the keyboard.
    [Theory]
    [InlineData("https://www.primevideo.com/detail/B0HB2WKC45", true)]
    [InlineData("http://example.com/", true)]
    [InlineData("about:blank", false)]
    [InlineData("web+primevideo://app.primevideo.com/detail?gti=x&action=download", false)]
    [InlineData("mailto:someone@example.com", false)]
    [InlineData("ms-settings:privacy-location", false)]
    [InlineData("not an address", false)]
    [InlineData("", false)]
    public void IsWebAddress(string uri, bool expected)
    {
        Assert.Equal(expected, WebAppView.IsWebAddress(uri));
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Theory]
    [InlineData("{\"tvPointer\":\"wake\",\"x\":961,\"y\":540}", 961, 540)]
    [InlineData("{\"tvPointer\":\"wake\",\"x\":0.5,\"y\":3}", 0.5, 3)]
    public void PointerWake_IsReadWithItsPlace(string json, double x, double y)
    {
        Assert.Equal((x, y), WebAppView.PointerWake(json));
    }

    [Theory]
    [InlineData("{\"tvPointer\":\"wake\"}")]
    [InlineData("{\"tvPointer\":\"wake\",\"x\":\"961\",\"y\":540}")]
    [InlineData("{\"tvPointer\":\"wake\",\"x\":-5,\"y\":540}")]
    [InlineData("{\"tvPointer\":\"wake\",\"x\":99999,\"y\":540}")]
    [InlineData("{\"tvPointer\":\"other\",\"x\":961,\"y\":540}")]
    [InlineData("{\"tvMic\":\"stopped\"}")]
    [InlineData("\"wake\"")]
    [InlineData("not json")]
    public void PointerWake_AnythingElseIsNone(string json)
    {
        Assert.Null(WebAppView.PointerWake(json));
    }
}
