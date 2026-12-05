using TvLauncher.Apps;

namespace TvLauncher.Tests;

public sealed class FrontKeeperTests
{
    private static readonly TimeSpan Check = FrontKeeper.CheckEvery;

    private static KeepStep Next(FrontKeeper keeper, bool inFront, bool shown = true, bool ourDesktop = true) =>
        keeper.Next(inFront, shown, ourDesktop);

    [Fact]
    public void InFront_NeverAsks()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(KeepStep.Fine, Next(keeper, inFront: true));
            time.Advance(Check);
        }
        Assert.Equal(0, keeper.Asks);
    }

    [Fact]
    public void Lost_AsksOnlyOnceTheLossHasLasted()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
        time.Advance(FrontKeeper.LostFor - TimeSpan.FromMilliseconds(1));
        Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(KeepStep.Ask, Next(keeper, inFront: false));
        Assert.Equal(1, keeper.Asks);
    }

    [Fact]
    public void BackAfterAsking_SaysSoOnce_WithHowLongAndHowManyAsks()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        Next(keeper, inFront: false);
        time.Advance(FrontKeeper.LostFor);
        Assert.Equal(KeepStep.Ask, Next(keeper, inFront: false));
        time.Advance(Check);
        Assert.Equal(KeepStep.Ask, Next(keeper, inFront: false));
        time.Advance(Check);

        Assert.Equal(KeepStep.Back, Next(keeper, inFront: true));
        Assert.Equal(2, keeper.Asks);
        Assert.Equal(FrontKeeper.LostFor + Check * 2, keeper.LostTime);
        Assert.Equal(KeepStep.Fine, Next(keeper, inFront: true));
    }

    [Fact]
    public void ShortLosses_AreLeftAlone_AndDoNotAddUp()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
            time.Advance(FrontKeeper.LostFor - Check);
            Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
            time.Advance(Check);
            Assert.Equal(KeepStep.Fine, Next(keeper, inFront: true));
            time.Advance(Check);
        }
        Assert.Equal(0, keeper.Asks);
    }

    [Fact]
    public void ANewLoss_StartsFromNothing()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        Next(keeper, inFront: false);
        time.Advance(FrontKeeper.LostFor);
        Next(keeper, inFront: false);
        time.Advance(Check);
        Assert.Equal(KeepStep.Back, Next(keeper, inFront: true));

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
        time.Advance(FrontKeeper.LostFor);
        Assert.Equal(KeepStep.Ask, Next(keeper, inFront: false));
        Assert.Equal(1, keeper.Asks);
    }

    // Windows refused every request while its own full-screen screen was up (mini PC log, 2026-12-04: 120 asks in
    // 60 s). Each ask sends an empty mouse input, so it must not go on every second for as long as that lasts.
    [Fact]
    public void Refused_AsksAtEachCheckAtFirst_ThenSlowly()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        Next(keeper, inFront: false);
        time.Advance(FrontKeeper.LostFor);
        var eagerAsks = 0;
        for (var t = TimeSpan.Zero; t < FrontKeeper.EagerFor; t += Check)
        {
            Assert.Equal(KeepStep.Ask, Next(keeper, inFront: false));
            eagerAsks++;
            time.Advance(Check);
        }
        Assert.Equal(eagerAsks, keeper.Asks);

        var slowAsks = 0;
        for (var t = TimeSpan.Zero; t < FrontKeeper.SlowEvery * 4; t += Check)
        {
            if (Next(keeper, inFront: false) == KeepStep.Ask)
                slowAsks++;
            time.Advance(Check);
        }
        Assert.Equal(4, slowAsks);
    }

    // The desktop button and Windows' location settings hide the window on purpose; Windows+D minimises it.
    [Fact]
    public void SteppedAside_NeverAsks_AndTheLossStartsAgainWhenShown()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false, shown: false));
            time.Advance(Check);
        }
        Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
        time.Advance(FrontKeeper.LostFor - Check);
        Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
        time.Advance(Check);
        Assert.Equal(KeepStep.Ask, Next(keeper, inFront: false));
    }

    // Windows' permission prompt and its lock screen are on a desktop of their own: left alone, never fought.
    [Fact]
    public void AnotherDesktop_NeverAsks_EvenInTheMiddleOfALoss()
    {
        var time = new ManualTime();
        var keeper = new FrontKeeper(time);

        Next(keeper, inFront: false);
        time.Advance(FrontKeeper.LostFor);
        Assert.Equal(KeepStep.Ask, Next(keeper, inFront: false));
        time.Advance(Check);
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false, ourDesktop: false));
            time.Advance(Check);
        }
        Assert.Equal(KeepStep.Fine, Next(keeper, inFront: false));
        Assert.Equal(0, keeper.Asks);
    }
}
