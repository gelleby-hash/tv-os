using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class BlackDetectorTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    private static ScreenSample Dark(double seconds) => new(T0.AddSeconds(seconds), 0, 0, 3);

    private static ScreenSample Picture(double seconds, double brightest = 0.8) => new(T0.AddSeconds(seconds), 0.3, brightest, 3);

    [Fact]
    public void Black_after_half_a_second_below_threshold()
    {
        var detector = new BlackDetector();

        Assert.Null(detector.Add(Picture(0)));
        Assert.Null(detector.Add(Dark(0.5)));
        var change = detector.Add(Dark(1.0));

        Assert.Equal(new BlackChange(true, T0.AddSeconds(0.5), null), change);
        Assert.Null(detector.Add(Dark(1.5)));
    }

    [Fact]
    public void Short_dip_is_not_black()
    {
        var detector = new BlackDetector();

        // A single dark copy between pictures, and two dark copies well under the hold apart.
        Assert.Null(detector.Add(Dark(0)));
        Assert.Null(detector.Add(Picture(0.5)));
        Assert.Null(detector.Add(Dark(1.0)));
        Assert.Null(detector.Add(Dark(1.3)));
        Assert.Null(detector.Add(Picture(1.5)));
    }

    [Fact]
    public void Two_dark_copies_an_interval_apart_are_black_despite_jitter()
    {
        foreach (var apart in new[] { 0.498, 0.5, 0.502 })
        {
            var detector = new BlackDetector();
            Assert.Null(detector.Add(Dark(0)));

            var change = detector.Add(Dark(apart));

            Assert.Equal(new BlackChange(true, T0, null), change);
        }
    }

    [Fact]
    public void Dark_scene_with_subtitle_is_picture()
    {
        var detector = new BlackDetector();
        // A dim grey subtitle line on black, as measured on the dev PC on a synthetic page (2026-11-29): about 0.14 at
        // grey 40 of 255.
        const double dimSubtitle = 0.14;
        Assert.True(BlackDetector.Threshold < dimSubtitle / 4, "the threshold leaves a margin under a dim subtitle");

        for (var i = 0; i < 10; i++)
            Assert.Null(detector.Add(new ScreenSample(T0.AddSeconds(i * 0.5), 0.01, dimSubtitle, 3)));
    }

    [Fact]
    public void Picture_back_reports_how_long()
    {
        var detector = new BlackDetector();
        detector.Add(Dark(0));
        detector.Add(Dark(0.5));
        detector.Add(Dark(1.0));
        detector.Add(Dark(2.0));

        var change = detector.Add(Picture(2.5, brightest: BlackDetector.Threshold));

        Assert.Equal(new BlackChange(false, T0.AddSeconds(2.5), TimeSpan.FromSeconds(2.5)), change);
        Assert.Null(detector.Add(Picture(3.0)));
    }
}
