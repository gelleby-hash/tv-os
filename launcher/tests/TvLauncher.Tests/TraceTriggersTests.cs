using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class TraceTriggersTests
{
    private static readonly DateTime Day = new(2026, 11, 29, 20, 0, 0, DateTimeKind.Local);

    // Each save ends before the next trigger, as the recorder clears Busy when a save is done.
    private static List<TraceDecision> Run(TraceTriggers triggers, TraceReason reason, int times, DateTime at)
    {
        var decisions = new List<TraceDecision>();
        for (var i = 0; i < times; i++)
        {
            decisions.Add(triggers.Decide(reason, at.AddMinutes(i)));
            triggers.Busy = false;
        }
        return decisions;
    }

    [Fact]
    public void Automatic_saves_stop_at_6_a_day()
    {
        var triggers = new TraceTriggers(traceOn: true);

        var black = Run(triggers, TraceReason.Black, 4, Day);
        var quiet = Run(triggers, TraceReason.QuietKey, 4, Day.AddHours(1));

        Assert.All(black, d => Assert.Equal(TraceDecision.Save, d));
        Assert.Equal([TraceDecision.Save, TraceDecision.Save, TraceDecision.Limit, TraceDecision.Limit], quiet);
    }

    [Fact]
    public void Marks_have_their_own_10()
    {
        var triggers = new TraceTriggers(traceOn: true);
        Run(triggers, TraceReason.Black, 6, Day);

        var marks = Run(triggers, TraceReason.Mark, 11, Day.AddHours(1));

        Assert.Equal(10, marks.Count(d => d == TraceDecision.Save));
        Assert.Equal(TraceDecision.Limit, marks[^1]);
        Assert.Equal(TraceDecision.Limit, triggers.Decide(TraceReason.Black, Day.AddHours(2)));
    }

    [Fact]
    public void New_day_resets()
    {
        var triggers = new TraceTriggers(traceOn: true);
        Run(triggers, TraceReason.Black, 6, Day);
        Run(triggers, TraceReason.Mark, 10, Day);
        Assert.Equal(TraceDecision.Limit, triggers.Decide(TraceReason.QuietKey, Day.AddHours(3).AddMinutes(59)));

        var nextDay = Day.Date.AddDays(1).AddMinutes(1);

        Assert.Equal(TraceDecision.Save, triggers.Decide(TraceReason.QuietKey, nextDay));
        triggers.Busy = false;
        Assert.Equal(TraceDecision.Save, triggers.Decide(TraceReason.Mark, nextDay));
    }

    [Fact]
    public void Busy_while_saving()
    {
        var triggers = new TraceTriggers(traceOn: true);

        Assert.Equal(TraceDecision.Save, triggers.Decide(TraceReason.Black, Day));
        Assert.Equal(TraceDecision.Busy, triggers.Decide(TraceReason.Mark, Day.AddSeconds(5)));
        Assert.Equal(TraceDecision.Busy, triggers.Decide(TraceReason.QuietKey, Day.AddSeconds(6)));
        triggers.Busy = false;
        Assert.Equal(TraceDecision.Save, triggers.Decide(TraceReason.Mark, Day.AddSeconds(30)));
    }

    [Fact]
    public void A_busy_trigger_does_not_use_up_the_day()
    {
        var triggers = new TraceTriggers(traceOn: true);
        triggers.Decide(TraceReason.Black, Day);
        for (var i = 0; i < 10; i++)
            triggers.Decide(TraceReason.Black, Day.AddSeconds(i));
        triggers.Busy = false;

        Assert.Equal(5, Run(triggers, TraceReason.Black, 6, Day.AddHours(1)).Count(d => d == TraceDecision.Save));
    }

    [Fact]
    public void Trace_off_is_off_for_every_reason()
    {
        var triggers = new TraceTriggers(traceOn: false);

        Assert.Equal(TraceDecision.Off, triggers.Decide(TraceReason.Black, Day));
        Assert.Equal(TraceDecision.Off, triggers.Decide(TraceReason.QuietKey, Day));
        Assert.Equal(TraceDecision.Off, triggers.Decide(TraceReason.Mark, Day));
        Assert.False(triggers.Busy);
    }

    [Fact]
    public void Quiet_key_needs_60_s_and_a_playing_video()
    {
        var key = Day;

        Assert.True(TraceTriggers.IsQuietKey(key, key.AddSeconds(-60), videoPlaying: true, quietSeconds: 60));
        Assert.True(TraceTriggers.IsQuietKey(key, key.AddMinutes(-10), videoPlaying: true, quietSeconds: 60));
        Assert.False(TraceTriggers.IsQuietKey(key, key.AddSeconds(-59.9), videoPlaying: true, quietSeconds: 60));
        Assert.False(TraceTriggers.IsQuietKey(key, key.AddMinutes(-10), videoPlaying: false, quietSeconds: 60));
        Assert.True(TraceTriggers.IsQuietKey(key, key.AddSeconds(-30), videoPlaying: true, quietSeconds: 30));
    }

    [Fact]
    public void Second_key_inside_the_minute_is_not_quiet()
    {
        DateTime? last = Day.AddMinutes(-5);
        var first = Day;
        var second = Day.AddSeconds(20);

        var firstQuiet = TraceTriggers.IsQuietKey(first, last, videoPlaying: true, quietSeconds: 60);
        last = first;
        var secondQuiet = TraceTriggers.IsQuietKey(second, last, videoPlaying: true, quietSeconds: 60);

        Assert.True(firstQuiet);
        Assert.False(secondQuiet);
    }

    [Fact]
    public void Reason_names_are_the_ones_the_trace_script_accepts()
    {
        Assert.Equal("black", TraceTriggers.Name(TraceReason.Black));
        Assert.Equal("quiet-key", TraceTriggers.Name(TraceReason.QuietKey));
        Assert.Equal("mark", TraceTriggers.Name(TraceReason.Mark));
    }

    private static BlackChange Black(DateTime since) => new(true, since, null);

    private static BlackChange Back(DateTime at, DateTime since) => new(false, at, at - since);

    [Fact]
    public void Black_save_waits_until_2_s_of_black()
    {
        var save = new BlackSpellSave();
        var since = new DateTime(2026, 11, 29, 20, 0, 0, DateTimeKind.Utc);

        // The screen part reports black half a second into the spell.
        var due = save.Changed(Black(since), since.AddSeconds(0.5));

        Assert.NotNull(due);
        Assert.Equal(TimeSpan.FromSeconds(1.5), due.Value.Wait);
        Assert.True(save.Due(due.Value.Spell));
    }

    [Fact]
    public void Black_reported_late_saves_at_once()
    {
        var save = new BlackSpellSave();
        var since = new DateTime(2026, 11, 29, 20, 0, 0, DateTimeKind.Utc);

        var due = save.Changed(Black(since), since.AddSeconds(3));

        Assert.Equal(TimeSpan.Zero, due!.Value.Wait);
    }

    [Fact]
    public void Picture_back_before_2_s_saves_nothing()
    {
        var save = new BlackSpellSave();
        var since = new DateTime(2026, 11, 29, 20, 0, 0, DateTimeKind.Utc);
        var due = save.Changed(Black(since), since.AddSeconds(0.5))!.Value;

        Assert.Null(save.Changed(Back(since.AddSeconds(1.5), since), since.AddSeconds(1.5)));

        Assert.False(save.Due(due.Spell));
    }

    [Fact]
    public void A_new_spell_is_saved_for_itself_only()
    {
        var save = new BlackSpellSave();
        var first = new DateTime(2026, 11, 29, 20, 0, 0, DateTimeKind.Utc);
        var old = save.Changed(Black(first), first.AddSeconds(0.5))!.Value;
        save.Changed(Back(first.AddSeconds(1), first), first.AddSeconds(1));
        var second = first.AddSeconds(1.2);

        var current = save.Changed(Black(second), second.AddSeconds(0.5))!.Value;

        Assert.False(save.Due(old.Spell));
        Assert.True(save.Due(current.Spell));
    }
}
