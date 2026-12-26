namespace EveConsole.Services.Skills;

/// <summary>One level to train: how many points it still takes and how long, and when it would be done if everything before it is trained first.</summary>
/// <param name="Points">Null attributes make the time unknown, never the points.</param>
public sealed record TrainingStep(SkillLevel Skill, long Points, TimeSpan? Time, DateTimeOffset? Done);

/// <summary>A way to share out the attribute points, and how long the training takes with it.</summary>
public sealed record RemapResult(AttributePoints Attributes, TimeSpan Time);

/// <summary>How long training takes, and what would make it shorter.</summary>
public static class SkillTraining
{
    /// <summary>What each level takes, in the order given. Levels the character has already are left out.</summary>
    /// <param name="start">When training them begins.</param>
    public static List<TrainingStep> Steps(SkillBook book, SkillPilot pilot, IEnumerable<SkillLevel> order, DateTimeOffset start)
    {
        var steps  = new List<TrainingStep>();
        var points = new Dictionary<int, long>();
        DateTimeOffset? at = start;
        var with   = pilot.Attributes + pilot.Implants;
        foreach (var want in order)
        {
            if (pilot.Of(want.SkillId).Trained >= want.Level) continue;
            var have = points.TryGetValue(want.SkillId, out var reached) ? reached : pilot.Of(want.SkillId).Points;
            var all  = book.PointsAt(want.SkillId, want.Level);
            var left = Math.Max(0, all - have);
            points[want.SkillId] = Math.Max(have, all);
            TimeSpan? time = with is { } attributes && book.Skills.TryGetValue(want.SkillId, out var skill)
                ? Time(left, SkillPilot.PointsPerMinute(skill, attributes), pilot.Clone) : null;
            at = at + time;
            steps.Add(new TrainingStep(want, left, time, at));
        }
        return steps;
    }

    private static TimeSpan Time(double points, double perMinute, CloneState clone) =>
        perMinute <= 0 ? TimeSpan.Zero : TimeSpan.FromMinutes(points / (clone == CloneState.Alpha ? perMinute / 2 : perMinute));

    /// <summary>All of them together, or null when any isn't known.</summary>
    public static TimeSpan? Total(IReadOnlyCollection<TrainingStep> steps) =>
        steps.Any(s => s.Time is null) ? null : steps.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Time!.Value);

    /// <summary>How long these steps take with other attributes: <paramref name="own"/> plus what <paramref name="implants"/> add.</summary>
    public static TimeSpan TimeWith(SkillBook book, SkillPilot pilot, IReadOnlyCollection<TrainingStep> steps, AttributePoints own, AttributePoints implants) =>
        TimeWith(Work(book, steps), own + implants, pilot.Clone);

    /// <summary>
    /// The remap these steps are trained quickest with, implants as they are. Every allowed way to share out the points is tried: there
    /// are under three thousand. Of equals the one nearest to how the points are now, so a remap that gains nothing is never proposed.
    /// </summary>
    public static RemapResult Best(SkillBook book, SkillPilot pilot, IReadOnlyCollection<TrainingStep> steps)
    {
        var work = Work(book, steps);
        var now  = pilot.Attributes ?? AttributePoints.Even(SkillPilot.BaseAttribute);
        RemapResult? best = null;
        var moved = 0;
        foreach (var extra in Remaps())
        {
            var own  = AttributePoints.Even(SkillPilot.BaseAttribute) + extra;
            var time = TimeWith(work, own + pilot.Implants, pilot.Clone);
            var moves = Moved(own, now);
            if (best is not null && (time > best.Time || (time == best.Time && moves >= moved))) continue;
            (best, moved) = (new RemapResult(own, time), moves);
        }
        return best!;
    }

    private static int Moved(AttributePoints a, AttributePoints b)
    {
        var by = a - b;
        return Math.Abs(by.Intelligence) + Math.Abs(by.Memory) + Math.Abs(by.Perception) + Math.Abs(by.Willpower) + Math.Abs(by.Charisma);
    }

    /// <summary>Every way to share out the points a remap moves.</summary>
    public static IEnumerable<AttributePoints> Remaps()
    {
        const int free = SkillPilot.FreePoints, max = SkillPilot.MaxExtra;
        for (var i = 0; i <= max; i++)
            for (var m = 0; m <= Math.Min(max, free - i); m++)
                for (var p = 0; p <= Math.Min(max, free - i - m); p++)
                    for (var w = 0; w <= Math.Min(max, free - i - m - p); w++)
                        if (free - i - m - p - w <= max) yield return new AttributePoints(i, m, p, w, free - i - m - p - w);
    }

    // The points by the two attributes they are trained with: a long plan has a handful of pairs.
    private static List<(PilotAttribute Primary, PilotAttribute Secondary, long Points)> Work(SkillBook book, IEnumerable<TrainingStep> steps) =>
        [.. steps.Where(s => book.Skills.ContainsKey(s.Skill.SkillId))
            .GroupBy(s => (book.Skills[s.Skill.SkillId].Primary, book.Skills[s.Skill.SkillId].Secondary))
            .Select(g => (g.Key.Primary, g.Key.Secondary, g.Sum(s => s.Points)))];

    private static TimeSpan TimeWith(List<(PilotAttribute Primary, PilotAttribute Secondary, long Points)> work, AttributePoints with, CloneState clone) =>
        work.Aggregate(TimeSpan.Zero, (sum, w) => sum + Time(w.Points, with.Of(w.Primary) + with.Of(w.Secondary) / 2.0, clone));
}
