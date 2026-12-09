using DotPadBridge.Core.Timing;

namespace DotPadBridge.Core.Tests;

/// <summary>Port of jy-a11y tests/test-dotpad-timer.mjs plus monotonic/sleep cases.</summary>
public class TimerTests
{
    [Theory]
    [InlineData("00:01", "00:01", 60_000)]
    [InlineData("1:00", "01:00", 3_600_000)]
    [InlineData("0130", "01:30", 5_400_000)]
    [InlineData("30", "00:30", 1_800_000)]
    [InlineData(" 99:59 ", "99:59", 359_940_000)]
    public void Parses_hours_minutes_in_compact_and_colon_forms(string input, string text, long ms)
    {
        var d = DurationParser.Parse(input);
        Assert.Equal(text, d.Text);
        Assert.Equal(ms, d.Milliseconds);
    }

    [Theory]
    [InlineData("00:00")]
    [InlineData("0")]
    [InlineData("1:60")]
    [InlineData("100:00")]
    [InlineData("12345")]
    [InlineData("1:5")]
    [InlineData("ab")]
    [InlineData("")]
    public void Rejects_malformed_zero_and_out_of_range(string input)
    {
        Assert.Throws<FormatException>(() => DurationParser.Parse(input));
    }

    [Fact]
    public void Does_not_autostart_and_reports_each_milestone_once_when_crossed()
    {
        var clock = new FakeClock();
        var timer = new PresentationTimer(clock);
        Assert.True(timer.State.NeverStarted);
        Assert.Null(timer.Tick());
        timer.Start(100_000);
        var seen = new List<int>();
        for (int i = 0; i < 120; i++)
        {
            clock.Advance(1000);
            if (timer.Tick() is { } m)
            {
                seen.Add(m);
            }
        }

        Assert.Equal([25, 50, 75, 100], seen);
        Assert.True(timer.State.Completed);
    }

    [Fact]
    public void A_late_tick_after_sleep_reports_only_the_highest_crossed_milestone()
    {
        var clock = new FakeClock();
        var timer = new PresentationTimer(clock);
        timer.Start(60_000);
        clock.Advance(10_000);
        Assert.Null(timer.Tick());
        clock.Advance(40_000); // e.g. the PC slept: 83 % now, 25/50/75 all passed
        Assert.Equal(75, timer.Tick());
        clock.Advance(1000);
        Assert.Null(timer.Tick()); // no catch-up burst for 25 or 50
        clock.Advance(20_000);
        Assert.Equal(100, timer.Tick());
    }

    [Fact]
    public void Pause_excludes_paused_time_across_gaps_and_resume_continues()
    {
        var clock = new FakeClock();
        var timer = new PresentationTimer(clock);
        timer.Start(100_000);
        clock.Advance(10_000);
        Assert.True(timer.Pause().Paused);
        clock.Advance(500_000);
        Assert.Equal(10_000, timer.State.ElapsedMs);
        Assert.True(timer.Resume());
        clock.Advance(5000);
        Assert.True(timer.Pause().Paused);
        clock.Advance(99_000);
        Assert.True(timer.Resume());
        clock.Advance(5000);
        timer.Tick();
        Assert.Equal(20_000, timer.State.ElapsedMs);
    }

    [Fact]
    public void Pause_settles_milestones_without_refiring_and_completion_cannot_stay_paused()
    {
        var clock = new FakeClock();
        var timer = new PresentationTimer(clock);
        timer.Start(10_000);
        clock.Advance(3000);
        var (paused, milestone) = timer.Pause();
        Assert.True(paused);
        Assert.Equal(25, milestone);
        timer.Resume();
        clock.Advance(100);
        Assert.Null(timer.Tick());
        clock.Advance(20_000);
        var (pausedAtEnd, last) = timer.Pause(); // completes while settling
        Assert.False(pausedAtEnd);
        Assert.Equal(100, last);
        Assert.False(timer.State.Paused);
        Assert.True(timer.State.Completed);
    }

    [Fact]
    public void Restart_and_reset_return_to_fresh_runs()
    {
        var clock = new FakeClock();
        var timer = new PresentationTimer(clock);
        timer.Start(10_000);
        clock.Advance(6000);
        timer.Tick();
        timer.Start(10_000);
        Assert.Equal(0, timer.State.ElapsedMs);
        Assert.Equal(0, timer.State.Milestone);
        timer.Reset();
        Assert.True(timer.State.NeverStarted);
        Assert.False(timer.Resume());
    }

    [Fact]
    public void Wall_clock_changes_do_not_matter_because_only_the_monotonic_clock_is_used()
    {
        var clock = new FakeClock();
        var timer = new PresentationTimer(clock);
        timer.Start(60_000);
        clock.Local = clock.Local.AddHours(-5); // user changes the system clock
        clock.Advance(15_000);
        Assert.Equal(25, timer.Tick());
    }

    [Fact]
    public void Next_milestone_eta_is_reported_in_run_time()
    {
        var clock = new FakeClock();
        var timer = new PresentationTimer(clock);
        timer.Start(60_000);
        clock.Advance(5000);
        Assert.Equal(10_000, timer.UntilNextMilestoneMs());
    }
}
