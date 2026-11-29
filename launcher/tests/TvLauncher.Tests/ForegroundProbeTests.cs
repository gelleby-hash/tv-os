using TvLauncher.Apps;

namespace TvLauncher.Tests;

public sealed class ForegroundProbeTests
{
    [Fact]
    public void Verbose_sink_gets_lines_after_60_s()
    {
        var log = new List<string>();
        var verbose = new List<string>();
        var output = new ProbeOutput("front probe", "front", log.Add, verbose.Add, () => TimeSpan.FromSeconds(61));
        output.CloseLog();
        output.Write("0.4 s, launcher");

        Assert.Equal(["front probe: stopped 61.0 s after the start, 0 change(s)"], log);
        Assert.Equal(["front: 0.4 s, launcher"], verbose);
    }

    [Fact]
    public void Normal_log_stops_at_40_lines_and_keeps_its_own_prefix()
    {
        var log = new List<string>();
        var output = new ProbeOutput("front probe", "front", log.Add, null, () => TimeSpan.FromSeconds(2));
        for (var i = 0; i < 45; i++)
            output.Write("window " + i);

        Assert.Equal(ProbeOutput.MaxLines + 1, log.Count);
        Assert.Equal("front probe: 2.0 s, window 0", log[0]);
        Assert.True(output.Finished);
    }
}
