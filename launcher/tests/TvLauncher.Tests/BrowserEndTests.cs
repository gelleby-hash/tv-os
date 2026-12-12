using TvLauncher.Apps;

namespace TvLauncher.Tests;

public sealed class BrowserEndTests
{
    // The 60 s waits for Advance: no timer fires by itself.
    private readonly ManualTime _time = new();
    private int _forced;

    private Task Force()
    {
        _forced++;
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Exits_BeforeTheLimit_IsExited_WithTheTimeTaken()
    {
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var end = BrowserEnd.AwaitAsync(exited.Task, Force, _time);

        _time.Advance(TimeSpan.FromSeconds(3.2));
        exited.SetResult();
        var result = await end;

        Assert.Equal(ViewEndKind.Exited, result.Kind);
        Assert.Equal(TimeSpan.FromSeconds(3.2), result.Took);
        Assert.Equal(0, _forced);
    }

    [Fact]
    public async Task AlreadyExited_IsExitedAtOnce()
    {
        var result = await BrowserEnd.AwaitAsync(Task.CompletedTask, Force, _time);

        Assert.Equal(ViewEndKind.Exited, result.Kind);
        Assert.Equal(TimeSpan.Zero, result.Took);
        Assert.Equal(0, _forced);
    }

    [Fact]
    public async Task StillRunningAt60s_IsForced()
    {
        var exited = new TaskCompletionSource();
        var end = BrowserEnd.AwaitAsync(exited.Task, Force, _time);

        _time.Advance(TimeSpan.FromSeconds(59));
        await Task.Delay(50);
        Assert.False(end.IsCompleted);
        Assert.Equal(0, _forced);

        _time.Advance(TimeSpan.FromSeconds(1));
        var result = await end.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ViewEndKind.Forced, result.Kind);
        Assert.Equal(1, _forced);
        Assert.Equal(TimeSpan.FromSeconds(60), result.Took);
    }

    [Fact]
    public async Task ForceThrows_IsFailed_WithItsMessage()
    {
        var end = BrowserEnd.AwaitAsync(new TaskCompletionSource().Task, () => throw new InvalidOperationException("denied"), _time);

        _time.Advance(TimeSpan.FromSeconds(60));
        var result = await end.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ViewEndKind.Failed, result.Kind);
        Assert.Equal("denied", result.Error);
    }

    [Fact]
    public void ForceAfter_Is60Seconds() => Assert.Equal(TimeSpan.FromSeconds(60), BrowserEnd.ForceAfter);
}
