namespace EveConsole.Services.Skills;

/// <summary>A skill at a level: what something needs, or one step of a plan.</summary>
public readonly record struct SkillLevel(int SkillId, int Level);

/// <summary>The five attributes, by the number the game's data gives each.</summary>
public enum PilotAttribute { Charisma = 164, Intelligence = 165, Memory = 166, Perception = 167, Willpower = 168 }

/// <param name="Name">In English.</param>
/// <param name="Group">The skill group's name, in English.</param>
/// <param name="Rank">How many times as long as the shortest skills it takes.</param>
public sealed record SkillInfo(int SkillId, string Name, string Group, double Rank, PilotAttribute Primary, PilotAttribute Secondary);

/// <summary>Every skill there is, and which of them each item needs. The game's data, the same for everyone.</summary>
/// <param name="needs">By item, the skills it needs itself, in the game's order. A skill is an item too: its needs are what it takes to start training it.</param>
public sealed class SkillBook(IReadOnlyDictionary<int, SkillInfo> skills, IReadOnlyDictionary<int, IReadOnlyList<SkillLevel>> needs)
{
    public const int MaxLevel = 5;

    /// <summary>Before the game's data has been read or imported.</summary>
    public static readonly SkillBook Empty = new(new Dictionary<int, SkillInfo>(), new Dictionary<int, IReadOnlyList<SkillLevel>>());

    public IReadOnlyDictionary<int, SkillInfo> Skills => skills;

    public IReadOnlyList<SkillLevel> NeedsOf(int typeId) => needs.TryGetValue(typeId, out var list) ? list : [];

    /// <summary>The points a skill of this rank has in all at a level: 250 for the first, and about 5.66 times as many for each one after.</summary>
    public static long PointsAt(double rank, int level) =>
        level <= 0 ? 0 : (long)Math.Ceiling(250 * rank * Math.Pow(32, (Math.Min(level, MaxLevel) - 1) / 2.0) - 1e-6);

    public long PointsAt(int skillId, int level) => PointsAt(skills.TryGetValue(skillId, out var skill) ? skill.Rank : 1, level);

    /// <summary>
    /// What has to be trained for <paramref name="wanted"/>, one level at a time, in an order the game would accept: whatever a skill
    /// needs comes before it, and nothing twice. Levels in <paramref name="have"/> are left out.
    /// </summary>
    /// <param name="have">The level each skill is at already; a skill not in it is at none.</param>
    public List<SkillLevel> InOrder(IEnumerable<SkillLevel> wanted, IReadOnlyDictionary<int, int> have)
    {
        var order  = new List<SkillLevel>();
        var levels = new Dictionary<int, int>(have);
        var within = new HashSet<int>();   // game data that went round in a circle would never end
        foreach (var want in wanted) Add(want);
        return order;

        void Add(SkillLevel want)
        {
            var level = Math.Clamp(want.Level, 0, MaxLevel);
            if (levels.GetValueOrDefault(want.SkillId) >= level) return;
            // Asked again for a skill already begun: its own needs were met then.
            if (levels.GetValueOrDefault(want.SkillId) == 0 && within.Add(want.SkillId))
            {
                foreach (var need in NeedsOf(want.SkillId)) Add(need);
                within.Remove(want.SkillId);
            }
            for (var next = levels.GetValueOrDefault(want.SkillId) + 1; next <= level; next++) order.Add(new SkillLevel(want.SkillId, next));
            levels[want.SkillId] = Math.Max(levels.GetValueOrDefault(want.SkillId), level);
        }
    }
}
