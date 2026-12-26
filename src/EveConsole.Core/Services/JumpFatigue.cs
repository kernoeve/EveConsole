namespace EveConsole.Services;

/// <summary>What a pilot still carries: fatigue left to run down, and the wait before the drive can be used again.</summary>
public readonly record struct JumpState(TimeSpan Fatigue, TimeSpan Wait);

/// <summary>One jump on the clock: how long to wait for it, when it is made counted from now, and what it leaves.</summary>
public sealed record TimedJump(TimeSpan Wait, TimeSpan At, TimeSpan FatigueAfter, TimeSpan CooldownAfter);

/// <summary>
/// Jump fatigue. A jump multiplies the fatigue a pilot has by one plus its distance, and keeps the drive shut for a tenth of what they
/// had before it; both have a floor set by the distance and a ceiling. Fatigue runs down in real time, also while waiting.
/// </summary>
public static class JumpFatigue
{
    public static readonly TimeSpan MaxFatigue  = TimeSpan.FromHours(5);
    public static readonly TimeSpan MaxCooldown = TimeSpan.FromMinutes(30);

    /// <summary>The fatigue and the cooldown a jump leaves. <paramref name="share"/> is how much of the distance the hull counts.</summary>
    public static (TimeSpan Fatigue, TimeSpan Cooldown) After(TimeSpan fatigue, double distanceLy, double share)
    {
        var factor = 1 + distanceLy * share;
        return (Min(MaxFatigue,  Max(fatigue * factor, TimeSpan.FromMinutes(10 * factor))),
                Min(MaxCooldown, Max(fatigue / 10,     TimeSpan.FromMinutes(factor))));
    }

    /// <summary>A route's jumps, each made the moment the drive is ready.</summary>
    public static List<TimedJump> Plan(JumpState start, IEnumerable<double> distancesLy, double share)
    {
        var jumps = new List<TimedJump>();
        var (fatigue, wait) = start;
        var at = TimeSpan.Zero;
        foreach (var ly in distancesLy)
        {
            at += wait;
            var (after, cooldown) = After(Max(TimeSpan.Zero, fatigue - wait), ly, share);
            jumps.Add(new TimedJump(wait, at, after, cooldown));
            (fatigue, wait) = (after, cooldown);
        }
        return jumps;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
