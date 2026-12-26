namespace EveConsole.Services.Skills;

/// <summary>
/// Changes to a skill plan. A plan is a list of single levels, each at most once, and whatever a level needs is before it: every change
/// here takes such a list and gives one back. What the plan leaves out because it was trained already is not in the list at all.
/// </summary>
public static class SkillPlanEdits
{
    /// <summary>Adds what is wanted and everything it needs that is neither trained nor in the plan, at the end.</summary>
    /// <param name="trained">The character's levels.</param>
    public static List<SkillLevel> Add(SkillBook book, IReadOnlyList<SkillLevel> plan, IEnumerable<SkillLevel> wanted, IReadOnlyDictionary<int, int> trained)
    {
        var inPlan = plan.ToHashSet();
        return Arrange(book, [.. plan, .. book.InOrder(wanted, trained).Where(s => !inPlan.Contains(s))]);
    }

    /// <summary>Another plan's levels after this one's; those in both stay where this one has them.</summary>
    public static List<SkillLevel> Merge(SkillBook book, IReadOnlyList<SkillLevel> plan, IReadOnlyList<SkillLevel> other) =>
        Arrange(book, [.. plan.Union(other)]);

    /// <summary>Takes a level out, and with it every level in the plan that can't be trained without it.</summary>
    public static List<SkillLevel> Remove(SkillBook book, IReadOnlyList<SkillLevel> plan, SkillLevel gone) =>
        [.. plan.Where(s => s != gone && !Needs(book, s, gone))];

    /// <summary>One place earlier; the same list when the level before is one it needs.</summary>
    public static List<SkillLevel> Up(SkillBook book, IReadOnlyList<SkillLevel> plan, SkillLevel level)
    {
        var list = plan.ToList();
        var at   = list.IndexOf(level);
        if (at > 0 && !Needs(book, level, list[at - 1])) (list[at - 1], list[at]) = (list[at], list[at - 1]);
        return list;
    }

    /// <summary>One place later; the same list when the level after needs it.</summary>
    public static List<SkillLevel> Down(SkillBook book, IReadOnlyList<SkillLevel> plan, SkillLevel level)
    {
        var list = plan.ToList();
        var at   = list.IndexOf(level);
        if (at >= 0 && at < list.Count - 1 && !Needs(book, list[at + 1], level)) (list[at + 1], list[at]) = (list[at], list[at + 1]);
        return list;
    }

    /// <summary>Before everything else but what it needs, which comes along.</summary>
    public static List<SkillLevel> ToTop(SkillBook book, IReadOnlyList<SkillLevel> plan, SkillLevel level) =>
        [.. plan.Where(s => s == level || Needs(book, level, s)), .. plan.Where(s => s != level && !Needs(book, level, s))];

    /// <summary>After everything else but what needs it, which comes along.</summary>
    public static List<SkillLevel> ToEnd(SkillBook book, IReadOnlyList<SkillLevel> plan, SkillLevel level) =>
        [.. plan.Where(s => s != level && !Needs(book, s, level)), .. plan.Where(s => s == level || Needs(book, s, level))];

    /// <summary>The same levels with each one's needs before it, changed no more than that takes. A plan of another PC, or made with older game data, may need it.</summary>
    public static List<SkillLevel> Arrange(SkillBook book, IReadOnlyList<SkillLevel> plan)
    {
        var done = new HashSet<SkillLevel>();
        var list = new List<SkillLevel>();
        foreach (var level in plan) Put(level);
        return list;

        void Put(SkillLevel level)
        {
            if (!done.Add(level)) return;
            // In the order they stand in: of two needs the earlier one stays the earlier.
            foreach (var need in plan.Where(s => s != level && Needs(book, level, s))) Put(need);
            list.Add(level);
        }
    }

    /// <summary>Whether a level can't be trained before another: a higher level of the same skill, or of a skill that needs it, however far down.</summary>
    public static bool Needs(SkillBook book, SkillLevel level, SkillLevel other) =>
        level.SkillId == other.SkillId ? level.Level > other.Level : Reaches(book, level.SkillId, other, []);

    private static bool Reaches(SkillBook book, int skillId, SkillLevel other, HashSet<int> seen) =>
        seen.Add(skillId) && book.NeedsOf(skillId).Any(n => n.SkillId == other.SkillId ? n.Level >= other.Level : Reaches(book, n.SkillId, other, seen));
}
