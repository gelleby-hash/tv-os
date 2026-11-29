using System.IO;
using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class ScreenWatchTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly IntPtr Launcher = new(0x1234);
    private const string Screens = @"C:\verbose\screens";

    private readonly FakeCopier _copier = new();
    private readonly List<string> _verbose = [];
    private readonly List<string> _log = [];
    private readonly ManualTime _time = new();
    private ScreenFront _front = new("youtube", "tick t=12.0 playing", ProtectedVideo: false);

    private ScreenWatch Watch() => new(_copier, Launcher, () => _front, _verbose.Add, _log.Add, Screens, _time);

    // One copy a half second apart, as the watch's thread takes them. NaN: the copier has no new picture yet.
    private void Run(ScreenWatch watch, params double[] brightest)
    {
        foreach (var b in brightest)
        {
            _copier.Brightest = b;
            watch.Tick();
            _copier.Now = _copier.Now.AddSeconds(0.5);
            _time.Advance(TimeSpan.FromSeconds(0.5));
        }
    }

    [Fact]
    public void Black_and_picture_back_are_logged_with_the_app_the_video_and_two_thumbnails()
    {
        using var watch = Watch();
        var changes = new List<BlackChange>();
        watch.Changed += changes.Add;

        Run(watch, 0.8, 0, 0, 0, 0, 0.8);

        var lines = _verbose.Where(l => !l.StartsWith("watching")).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Matches(@"^black; app youtube; last video: tick t=12\.0 playing; thumbnail \d{8}-\d{6}-black\.jpg$", lines[0]);
        Assert.Matches(@"^picture back after 2\.0 s; app youtube; last video: tick t=12\.0 playing; thumbnail \d{8}-\d{6}-back\.jpg$", lines[1]);
        Assert.Equal(2, _copier.Thumbnails.Count);
        Assert.All(_copier.Thumbnails, p => Assert.Equal(Screens, Path.GetDirectoryName(p)));
        Assert.EndsWith("-black.jpg", _copier.Thumbnails[0]);
        Assert.EndsWith("-back.jpg", _copier.Thumbnails[1]);
        Assert.Equal([true, false], changes.Select(c => c.Black));
        Assert.Empty(_log);
    }

    [Fact]
    public void ScreenWatch_copies_the_launchers_screen_only()
    {
        using var watch = Watch();

        Run(watch, 0.8, 0, 0, 0, 0.8);

        Assert.NotEmpty(_copier.Windows);
        Assert.All(_copier.Windows, w => Assert.Equal(Launcher, w));
    }

    [Fact]
    public void ScreenWatch_stops_after_a_failed_copy_with_one_line()
    {
        using var watch = Watch();
        Run(watch, 0.8);
        _copier.Fail = "AcquireNextFrame failed (0x887A0026)";

        Run(watch, 0.8, 0.8, 0.8);

        Assert.Equal(2, _copier.Windows.Count);
        Assert.Single(_verbose, l => l.StartsWith("stopped"));
        Assert.Contains("AcquireNextFrame failed (0x887A0026)", _verbose.Single(l => l.StartsWith("stopped")));
        Assert.Equal(["verbose: screen part stopped: AcquireNextFrame failed (0x887A0026)"], _log);
    }

    [Fact]
    public void Protected_video_is_marked()
    {
        _front = new ScreenFront("disney", null, ProtectedVideo: true);
        using var watch = Watch();

        Run(watch, 0, 0, 0);

        Assert.Single(_verbose, l => l.StartsWith("black (protected video, copy not trusted); app disney; last video: none"));
    }

    [Fact]
    public void A_summary_each_minute()
    {
        using var watch = Watch();

        Run(watch, Enumerable.Repeat(0.8, 121).ToArray());

        var summary = Assert.Single(_verbose, l => l.StartsWith("last minute"));
        Assert.Matches(@"^last minute: 120 copies, average brightness 0\.300, copy ms mean 3\.0, longest 3\.0$", summary);
    }

    [Fact]
    public void No_new_picture_never_stops_the_watch()
    {
        using var watch = Watch();

        Run(watch, double.NaN, double.NaN, double.NaN, double.NaN, 0.8, double.NaN, double.NaN, 0.8);

        Assert.DoesNotContain(_verbose, l => l.StartsWith("stopped"));
        Assert.Empty(_log);
        Assert.Single(_verbose, l => l.StartsWith("watching"));
        Assert.Equal(8, _copier.Windows.Count);
    }

    [Fact]
    public void A_black_screen_that_stops_presenting_still_reaches_black()
    {
        using var watch = Watch();

        Run(watch, 0.8, 0, double.NaN, double.NaN, double.NaN);

        Assert.Single(_verbose, l => l.StartsWith("black; app youtube"));
        Assert.DoesNotContain(_verbose, l => l.StartsWith("stopped"));
    }

    [Fact]
    public void A_restart_forgets_the_last_picture()
    {
        using var watch = Watch();
        Run(watch, 0.8, 0);
        _copier.Restarts = 1;

        Run(watch, double.NaN, double.NaN, double.NaN, double.NaN);

        Assert.DoesNotContain(_verbose, l => l.StartsWith("black"));
        Assert.Single(_verbose, l => l == "copy restarted (mode or HDR change)");
    }

    [Fact]
    public void After_a_restart_a_real_black_picture_reaches_black()
    {
        using var watch = Watch();
        Run(watch, 0.8);
        _copier.Restarts = 1;

        Run(watch, double.NaN, 0, 0, 0);

        Assert.Single(_verbose, l => l == "copy restarted (mode or HDR change)");
        Assert.Single(_verbose, l => l.StartsWith("black; app youtube"));
    }

    [Fact]
    public void A_failing_front_or_listener_never_stops_the_watch()
    {
        var watch = new ScreenWatch(_copier, Launcher, () => throw new InvalidOperationException("dispatcher gone"), _verbose.Add, _log.Add, Screens);
        watch.Changed += _ => throw new InvalidOperationException("listener");

        Run(watch, 0, 0, 0, 0.8, 0.8);

        Assert.Contains(_verbose, l => l.StartsWith("black; app unknown"));
        Assert.Contains(_verbose, l => l.StartsWith("picture back"));
        Assert.DoesNotContain(_verbose, l => l.StartsWith("stopped"));
        watch.Dispose();
        Assert.True(_copier.Disposed);
    }

    [Fact]
    public void A_thumbnail_asked_for_is_taken_with_the_next_copy_that_has_a_picture()
    {
        using var watch = Watch();
        Run(watch, 0.8);

        Assert.True(watch.SaveThumbnail(Path.Combine(Screens, "20261129-120000-mark.jpg")));
        Run(watch, double.NaN, 0.8, 0.8);

        Assert.Equal([Path.Combine(Screens, "20261129-120000-mark.jpg")], _copier.Thumbnails);
    }

    [Fact]
    public void No_thumbnail_once_the_watch_has_stopped()
    {
        using var watch = Watch();
        _copier.Fail = "gone";
        Run(watch, 0.8);

        Assert.False(watch.SaveThumbnail(Path.Combine(Screens, "x.jpg")));
    }

    private sealed class FakeCopier : IScreenCopier
    {
        public DateTime Now = T0;
        public double Brightest;
        public string? Fail;
        public bool Disposed;
        public readonly List<IntPtr> Windows = [];
        public readonly List<string> Thumbnails = [];

        public string Description => "fake copier";

        public int Restarts { get; set; }

        public ScreenSample? Copy(IntPtr window, string? thumbnailPath)
        {
            Windows.Add(window);
            if (Fail is not null)
                throw new ScreenCopyException(Fail);
            if (double.IsNaN(Brightest))
                return null;
            if (thumbnailPath is not null)
                Thumbnails.Add(thumbnailPath);
            return new ScreenSample(Now, 0.3, Brightest, 3);
        }

        public void Dispose() => Disposed = true;
    }
}
