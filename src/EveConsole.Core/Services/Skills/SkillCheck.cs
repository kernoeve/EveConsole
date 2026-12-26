namespace EveConsole.Services.Skills;

/// <summary>A skill something needs that a character can't bring to it.</summary>
/// <param name="IsTrained">Trained high enough, but not counting while the character is an Alpha.</param>
public sealed record SkillLack(int SkillId, int Needed, int Has, bool IsTrained);

/// <summary>What a character can't use of a list of items, and what it would take.</summary>
/// <param name="ByType">Only the items that lack something.</param>
/// <param name="ToTrain">Everything to be trained for all of them, whatever those skills need themselves included, in an order the game accepts.</param>
public sealed record SkillCheckResult(IReadOnlyDictionary<int, IReadOnlyList<SkillLack>> ByType, IReadOnlyList<SkillLevel> ToTrain)
{
    public bool CanUseAll => ByType.Count == 0;
}

public static class SkillCheck
{
    /// <summary>What the character lacks for one item: only what the item itself asks for, as the game shows it.</summary>
    public static List<SkillLack> Of(SkillBook book, SkillPilot pilot, int typeId) =>
        [.. book.NeedsOf(typeId)
            .Where(n => pilot.Of(n.SkillId).Active < n.Level)
            .Select(n => new SkillLack(n.SkillId, n.Level, pilot.Of(n.SkillId) is var has && has.Trained >= n.Level ? has.Active : has.Trained,
                                       pilot.Of(n.SkillId).Trained >= n.Level))];

    public static SkillCheckResult Of(SkillBook book, SkillPilot pilot, IEnumerable<int> typeIds)
    {
        var types  = typeIds.Distinct().ToList();
        var lacks  = types.Select(t => (Type: t, Lacks: Of(book, pilot, t))).Where(t => t.Lacks.Count > 0).ToList();
        return new SkillCheckResult(lacks.ToDictionary(t => t.Type, t => (IReadOnlyList<SkillLack>)t.Lacks),
                                    book.InOrder(types.SelectMany(book.NeedsOf), pilot.Trained));
    }
}
