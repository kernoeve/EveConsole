namespace EveConsole.Services.Skills;

/// <summary>Points in each attribute.</summary>
public readonly record struct AttributePoints(int Intelligence, int Memory, int Perception, int Willpower, int Charisma)
{
    public int Total => Intelligence + Memory + Perception + Willpower + Charisma;

    public int Of(PilotAttribute attribute) => attribute switch
    {
        PilotAttribute.Intelligence => Intelligence,
        PilotAttribute.Memory       => Memory,
        PilotAttribute.Perception   => Perception,
        PilotAttribute.Willpower    => Willpower,
        _                           => Charisma,
    };

    public static AttributePoints operator +(AttributePoints a, AttributePoints b) => new(
        a.Intelligence + b.Intelligence, a.Memory + b.Memory, a.Perception + b.Perception, a.Willpower + b.Willpower, a.Charisma + b.Charisma);

    public static AttributePoints operator -(AttributePoints a, AttributePoints b) => new(
        a.Intelligence - b.Intelligence, a.Memory - b.Memory, a.Perception - b.Perception, a.Willpower - b.Willpower, a.Charisma - b.Charisma);

    /// <summary>The same number in all five.</summary>
    public static AttributePoints Even(int each) => new(each, each, each, each, each);
}

/// <summary>Whether a character trains as an Alpha, and how that is known.</summary>
public enum CloneState { Unknown, Omega, Alpha }

/// <summary>One skill as a character has it.</summary>
/// <param name="Trained">The level trained.</param>
/// <param name="Active">The level that counts now: lower than the trained one while an Alpha.</param>
/// <param name="Points">In the skill, those of a level under way included.</param>
public readonly record struct PilotSkill(int Trained, int Active, long Points);

/// <summary>One level in a character's queue in the game that has not finished.</summary>
public sealed record QueuedSkill(int SkillId, int Level, DateTimeOffset? Start, DateTimeOffset? Finish, long StartPoints, long EndPoints);

/// <summary>How a character's points can be moved between attributes.</summary>
/// <param name="Bonus">Remaps that can be used at any time.</param>
/// <param name="NextYearly">When the yearly one can be used again; null when it can be now.</param>
public sealed record RemapsLeft(int Bonus, DateTimeOffset? NextYearly)
{
    public bool AvailableAt(DateTimeOffset now) => Bonus > 0 || NextYearly is null || NextYearly <= now;
}

/// <summary>A character as far as training goes.</summary>
public sealed class SkillPilot
{
    /// <summary>What a remap shares out: at least this much in each attribute, and at most <see cref="MaxExtra"/> of <see cref="FreePoints"/> on top.</summary>
    public const int BaseAttribute = 17, FreePoints = 14, MaxExtra = 10;
    private const int BaseTotal = 5 * BaseAttribute + FreePoints;

    public required long   CharacterId { get; init; }
    public required string Name        { get; init; }
    public required IReadOnlyDictionary<int, PilotSkill> Skills { get; init; }
    public IReadOnlyList<QueuedSkill> Queue { get; init; } = [];
    /// <summary>Without what implants add; null until they have been read.</summary>
    public AttributePoints? Attributes { get; init; }
    /// <summary>What the implants in the character's head add.</summary>
    public AttributePoints Implants { get; init; }
    public RemapsLeft? Remaps { get; init; }
    public CloneState Clone { get; init; }
    /// <summary>What the clone state was told to be from the character's data, whatever the user set.</summary>
    public CloneState CloneFound { get; init; }

    /// <summary>False until the character's skills have been read from the game: nothing can be said about them then.</summary>
    public bool IsKnown => Skills.Count > 0;

    public IReadOnlyDictionary<int, int> Trained => _trained ??= Skills.ToDictionary(s => s.Key, s => s.Value.Trained);
    private Dictionary<int, int>? _trained;

    public PilotSkill Of(int skillId) => Skills.GetValueOrDefault(skillId);

    /// <summary>The character once the queue in the game has run out, and when that is. The same character when nothing is in training.</summary>
    public (SkillPilot Pilot, DateTimeOffset At) AfterQueue(SkillBook book, DateTimeOffset now)
    {
        if (Queue.All(q => q.Finish is null)) return (this, now);
        var skills = Skills.ToDictionary();
        foreach (var q in Queue)
        {
            var had = skills.GetValueOrDefault(q.SkillId);
            if (had.Trained < q.Level)
                skills[q.SkillId] = new PilotSkill(q.Level, had.Active == had.Trained ? q.Level : had.Active, Math.Max(had.Points, book.PointsAt(q.SkillId, q.Level)));
        }
        return (new SkillPilot
        {
            CharacterId = CharacterId, Name = Name, Skills = skills, Attributes = Attributes, Implants = Implants, Remaps = Remaps, Clone = Clone, CloneFound = CloneFound,
        }, Queue.Max(q => q.Finish) ?? now);
    }

    /// <summary>
    /// The attributes without the implants. ⚠️ Whether ESI's numbers have the implants in them is told from their sum: a character has
    /// 99 points of their own, always, so a sum with room for the implants above that has them in it.
    /// </summary>
    public static AttributePoints Own(AttributePoints reported, AttributePoints implants) =>
        implants.Total > 0 && reported.Total >= BaseTotal + implants.Total ? reported - implants : reported;

    /// <summary>
    /// Whether the character is an Alpha: a trained level that doesn't count is a clone's limit, and only an Alpha has those. Else the
    /// queue tells, as an Alpha trains at half speed; with neither it isn't known.
    /// </summary>
    public static CloneState CloneOf(SkillBook book, IEnumerable<PilotSkill> skills, IEnumerable<QueuedSkill> queue, AttributePoints? attributes)
    {
        if (skills.Any(s => s.Active < s.Trained)) return CloneState.Alpha;
        if (attributes is not { } with) return CloneState.Unknown;
        foreach (var q in queue)
        {
            if (q.Start is not { } start || q.Finish is not { } finish || finish <= start || q.EndPoints <= q.StartPoints
                || !book.Skills.TryGetValue(q.SkillId, out var skill)) continue;
            var speed = (q.EndPoints - q.StartPoints) / (finish - start).TotalMinutes;
            return speed < 0.75 * PointsPerMinute(skill, with) ? CloneState.Alpha : CloneState.Omega;
        }
        return CloneState.Unknown;
    }

    /// <summary>An Omega's; an Alpha gets half.</summary>
    public static double PointsPerMinute(SkillInfo skill, AttributePoints attributes) => attributes.Of(skill.Primary) + attributes.Of(skill.Secondary) / 2.0;
}
