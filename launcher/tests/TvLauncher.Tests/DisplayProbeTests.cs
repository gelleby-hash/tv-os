using TvLauncher.Apps;

namespace TvLauncher.Tests;

public sealed class DisplayProbeTests
{
    [Fact]
    public void Line_OneHdrScreen_NamesSizeRateModeAndBits()
    {
        Assert.Equal("3840x2160 60.00 Hz HDR 10-bit",
            DisplayProbe.Line([new DisplayProbe.Screen(3840, 2160, 60.0, "HDR", 10)]));
    }

    [Fact]
    public void Line_TwoScreens_JoinedAndRateRounded()
    {
        Assert.Equal("1920x1080 239.96 Hz SDR 8-bit; 2560x1440 59.94 Hz WCG 10-bit",
            DisplayProbe.Line([
                new DisplayProbe.Screen(1920, 1080, 239.9572, "SDR", 8),
                new DisplayProbe.Screen(2560, 1440, 60000.0 / 1001, "WCG", 10),
            ]));
    }

    [Fact]
    public void Line_ModeNotRead_NoBits()
    {
        Assert.Equal("3840x2160 60.00 Hz colour not read (error 87)",
            DisplayProbe.Line([new DisplayProbe.Screen(3840, 2160, 60.0, "colour not read (error 87)", 0)]));
    }

    [Fact]
    public void Line_NoScreen()
    {
        Assert.Equal("no active display", DisplayProbe.Line([]));
    }

    [Theory]
    [InlineData(0, "off")]
    [InlineData(1, "on")]
    [InlineData(2, "dimmed")]
    [InlineData(7, "state 7")]
    public void PowerState_names_the_values(int value, string name)
    {
        Assert.Equal(name, DisplayProbe.PowerState(value));
    }

    [Fact]
    public void Verbose_sink_gets_lines_after_60_s()
    {
        var log = new List<string>();
        var verbose = new List<string>();
        var elapsed = TimeSpan.FromSeconds(1);
        var output = new ProbeOutput("display probe", log.Add, verbose.Add, () => elapsed);
        output.Write("screens a");
        elapsed = TimeSpan.FromSeconds(60);
        output.CloseLog();
        elapsed = TimeSpan.FromSeconds(75);
        output.Write("screens b");

        Assert.Equal(["display probe: 1.0 s, screens a", "display probe: stopped 60.0 s after the start, 1 change(s)"], log);
        Assert.Equal(["screens a", "screens b"], verbose);
        Assert.False(output.Finished);
    }

    [Fact]
    public void Normal_log_stops_at_60_s_and_40_lines()
    {
        var log = new List<string>();
        var output = new ProbeOutput("display probe", log.Add, null, () => TimeSpan.FromSeconds(2));
        for (var i = 0; i < 50; i++)
            output.Write("screens " + i);

        Assert.Equal(ProbeOutput.MaxLines + 1, log.Count);
        Assert.StartsWith("display probe: stopped", log[^1]);
        Assert.True(output.Finished);
    }

    [Fact]
    public void Verbose_probe_checks_every_100_ms_for_the_first_minute_then_every_second()
    {
        var verbose = new List<string>();
        var probe = new DisplayProbe(null, () => TimeSpan.FromSeconds(60), _ => { }, verbose.Add);
        try
        {
            Assert.Equal(TimeSpan.FromMilliseconds(100), probe.CheckInterval);
            probe.StopLog();
            Assert.Equal(TimeSpan.FromSeconds(1), probe.CheckInterval);
            Assert.True(probe.Watching);
        }
        finally
        {
            probe.Dispose();
        }
    }

    [Fact]
    public void Probe_without_verbose_stops_at_the_watch_time()
    {
        var probe = new DisplayProbe(null, () => TimeSpan.FromSeconds(60), _ => { });

        probe.StopLog();

        Assert.False(probe.Watching);
    }

    [Fact]
    public void Read_ThisPc_GivesALineWithoutThrowing()
    {
        Assert.False(string.IsNullOrWhiteSpace(DisplayProbe.Read()));
    }
}
