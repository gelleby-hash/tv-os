using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class RepeatFolderTests
{
    private static readonly DateTime Start = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void RepeatFolder_folds_a_held_key()
    {
        var folder = new RepeatFolder();
        var lines = new List<string>();
        for (var n = 0; n < 30; n++)
            if (folder.Add("Right", Start.AddMilliseconds(30 * n)) is { } line)
                lines.Add(line);

        Assert.Equal(["Right"], lines);
        Assert.Null(folder.Flush(Start.AddMilliseconds(29 * 30 + 100)));
        Assert.Equal("Right x 29", folder.Flush(Start.AddMilliseconds(29 * 30 + 600)));
        Assert.Null(folder.Flush(Start.AddSeconds(5)));
    }

    [Fact]
    public void RepeatFolder_two_keys_are_two_lines()
    {
        var folder = new RepeatFolder();

        Assert.Equal("Right", folder.Add("Right", Start));
        Assert.Null(folder.Add("Right", Start.AddMilliseconds(30)));
        Assert.Equal("Left", folder.Add("Left", Start.AddMilliseconds(60)));
        Assert.Equal("Right x 1", folder.Finished);
        Assert.Equal("Right", folder.Add("Right", Start.AddMilliseconds(90)));
        Assert.Null(folder.Finished);
    }

    [Fact]
    public void RepeatFolder_a_pause_starts_a_new_line()
    {
        var folder = new RepeatFolder();

        Assert.Equal("Right", folder.Add("Right", Start));
        Assert.Equal("Right", folder.Add("Right", Start.AddSeconds(2)));
        Assert.Null(folder.Finished);
    }

    [Fact]
    public void RepeatFolder_end_gives_a_run_still_repeating_at_the_close()
    {
        var folder = new RepeatFolder();
        folder.Add("Down", Start);
        folder.Add("Down", Start.AddMilliseconds(30));
        folder.Add("Down", Start.AddMilliseconds(60));

        // Too soon for Flush; the launcher is closing, so the count is written now or never.
        Assert.Null(folder.Flush(Start.AddMilliseconds(100)));
        Assert.Equal("Down x 2", folder.End());
        Assert.Null(folder.End());
    }

    [Fact]
    public void RepeatFolder_end_with_no_repeats_is_null()
    {
        var folder = new RepeatFolder();
        Assert.Null(folder.End());
        folder.Add("Up", Start);
        Assert.Null(folder.End());
    }
}
