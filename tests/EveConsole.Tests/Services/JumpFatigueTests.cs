using EveConsole.Services;

namespace EveConsole.Tests.Services;

public class JumpFatigueTests
{
    private static readonly JumpState Fresh = new(TimeSpan.Zero, TimeSpan.Zero);

    private static double[] Cooldowns(IEnumerable<TimedJump> jumps) => [.. jumps.Select(j => Math.Round(j.CooldownAfter.TotalMinutes, 1))];

    [Fact]
    public void A_carrier_over_5_ly_jumps() =>
        Assert.Equal([6, 6, 29.4], Cooldowns(JumpFatigue.Plan(Fresh, [5, 5, 5], 1)));

    [Fact]
    public void A_jump_freighter_over_10_ly_jumps() =>
        Assert.Equal([2, 2, 3.4], Cooldowns(JumpFatigue.Plan(Fresh, [10, 10, 10], 0.1)));

    [Fact]
    public void Each_wait_is_the_cooldown_before_it_and_they_add_up()
    {
        var jumps = JumpFatigue.Plan(Fresh, [5, 5, 5], 1);

        Assert.Equal([0, 6, 6], jumps.Select(j => j.Wait.TotalMinutes));
        Assert.Equal([0, 6, 12], jumps.Select(j => j.At.TotalMinutes));
        Assert.Equal(60, jumps[0].FatigueAfter.TotalMinutes);
    }

    [Fact]
    public void A_pilot_who_starts_tired_waits_first_and_it_runs_down_meanwhile()
    {
        // 50 minutes left, 10 to wait: 40 when the drive opens, over 1 ly.
        var jump = Assert.Single(JumpFatigue.Plan(new(TimeSpan.FromMinutes(50), TimeSpan.FromMinutes(10)), [1], 1));

        Assert.Equal(10, jump.Wait.TotalMinutes);
        Assert.Equal(80, jump.FatigueAfter.TotalMinutes);
        Assert.Equal(4, jump.CooldownAfter.TotalMinutes);
    }

    [Fact]
    public void Neither_goes_over_its_limit()
    {
        var (fatigue, cooldown) = JumpFatigue.After(TimeSpan.FromHours(5), 7, 1);

        Assert.Equal(JumpFatigue.MaxFatigue, fatigue);
        Assert.Equal(JumpFatigue.MaxCooldown, cooldown);
    }

    [Fact]
    public void A_black_ops_hull_counts_a_quarter_of_the_way()
    {
        var (fatigue, cooldown) = JumpFatigue.After(TimeSpan.Zero, 8, 0.25);

        Assert.Equal(30, fatigue.TotalMinutes);
        Assert.Equal(3, cooldown.TotalMinutes);
    }

    [Fact]
    public void What_the_game_last_told_is_what_is_left_of_it_now()
    {
        var now = DateTimeOffset.UnixEpoch;
        var pilot = new JumpPilot(1, "Ann", now.AddMinutes(40), now.AddMinutes(3), now, 5, 5);

        Assert.Equal(new JumpState(TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(3)), pilot.StateAt(now));
        Assert.Equal(new JumpState(TimeSpan.FromMinutes(30), TimeSpan.Zero), pilot.StateAt(now.AddMinutes(10)));
        Assert.Equal(Fresh, pilot.StateAt(now.AddHours(1)));
        Assert.Equal(Fresh, (pilot with { FatigueEnds = null, ReadyAt = null }).StateAt(now));
    }
}
