using TvLauncher.Input;

namespace TvLauncher.Tests;

public sealed class MouseWatchTests
{
    [Fact]
    public void MouseWatch_summary_of_moves()
    {
        Assert.Equal("moves 37, last at 960,540", MouseWatch.Summarise(37, 960, 540));
        Assert.Null(MouseWatch.Summarise(0, 960, 540));
    }

    [Fact]
    public void MouseWatch_click_line()
    {
        Assert.Equal("click left at 1910,1070", MouseWatch.ClickLine(0x0201, 1910, 1070));
        Assert.Equal("click right at 1,2", MouseWatch.ClickLine(0x0204, 1, 2));
        Assert.Null(MouseWatch.ClickLine(0x0200, 1, 2));
    }
}
