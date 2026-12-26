using System.Globalization;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Skills;

/// <summary>Something that can be put in a skill plan: a skill, or an item for the skills it needs.</summary>
/// <param name="Name">In English.</param>
public sealed record SkillTarget(int TypeId, string Name, bool IsSkill);

/// <summary>The skills there are, and the user's characters as far as training goes.</summary>
public sealed class SkillService(IDbContextFactory<AppDbContext> dbFactory)
{
    private const int SkillCategory = 16, PrimaryAttribute = 180, SecondaryAttribute = 181, RankAttribute = 275;

    /// <summary>The attributes an item names its skills in, and the level of each, in the game's order.</summary>
    public static readonly (int Skill, int Level)[] NeedAttributes = [(182, 277), (183, 278), (184, 279), (1285, 1286), (1289, 1287), (1290, 1288)];

    /// <summary>What an implant adds to each attribute.</summary>
    private const int CharismaBonus = 175, IntelligenceBonus = 176, MemoryBonus = 177, PerceptionBonus = 178, WillpowerBonus = 179;

    private static readonly TimeSpan BookKept = TimeSpan.FromMinutes(10);
    private sealed record KeptBook(SkillBook Book, DateTimeOffset At);
    private volatile KeptBook? _book;

    /// <summary>Reads the game's skills again when next asked: for when new game data has been imported.</summary>
    public void Forget() => _book = null;

    /// <summary>The game's skills. Kept for a while, so game data imported meanwhile is found; empty before the first import.</summary>
    public async Task<SkillBook> BookAsync(CancellationToken ct = default)
    {
        if (_book is { } kept && kept.Book.Skills.Count > 0 && AppClock.UtcNow - kept.At < BookKept) return kept.Book;
        // Two asking at once read it twice, which does no harm.
        var book = await ReadBookAsync(ct).ConfigureAwait(false);
        _book = new KeptBook(book, AppClock.UtcNow);
        return book;
    }

    private async Task<SkillBook> ReadBookAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var skills = await (from t in db.SdeTypes.AsNoTracking()
                            join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                            where g.CategoryId == SkillCategory && t.Published
                            select new { t.TypeId, t.Name, Group = g.Name }).ToListAsync(ct).ConfigureAwait(false);
        List<int> read = [PrimaryAttribute, SecondaryAttribute, RankAttribute, .. NeedAttributes.SelectMany(n => new[] { n.Skill, n.Level })];
        var values = (await db.SdeTypeDogmaAttributes.AsNoTracking().Where(a => read.Contains(a.AttributeId))
                .Select(a => new { a.TypeId, a.AttributeId, a.Value }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(a => a.TypeId).ToDictionary(g => g.Key, g => g.ToDictionary(a => a.AttributeId, a => a.Value));

        var needs = new Dictionary<int, IReadOnlyList<SkillLevel>>();
        foreach (var (type, has) in values)
        {
            List<SkillLevel> list = [.. NeedAttributes.Where(n => has.GetValueOrDefault(n.Skill) > 0)
                .Select(n => new SkillLevel((int)has[n.Skill], has.TryGetValue(n.Level, out var level) ? (int)level : 1)).Where(n => n.Level > 0)];
            if (list.Count > 0) needs[type] = list;
        }
        return new SkillBook(skills.ToDictionary(s => s.TypeId, s =>
        {
            var has = values.GetValueOrDefault(s.TypeId);
            double Of(int attribute, double otherwise) => has is not null && has.TryGetValue(attribute, out var value) && value > 0 ? value : otherwise;
            return new SkillInfo(s.TypeId, s.Name, s.Group, Of(RankAttribute, 1),
                (PilotAttribute)(int)Of(PrimaryAttribute, (int)PilotAttribute.Intelligence), (PilotAttribute)(int)Of(SecondaryAttribute, (int)PilotAttribute.Memory));
        }), needs);
    }

    /// <summary>Every skill, and every item that needs one: what a plan can be made for.</summary>
    public async Task<List<SkillTarget>> TargetsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var first = NeedAttributes[0].Skill;
        return await (from t in db.SdeTypes.AsNoTracking()
                      join g in db.SdeGroups.AsNoTracking() on t.GroupId equals g.GroupId
                      where t.Published && (g.CategoryId == SkillCategory
                          || db.SdeTypeDogmaAttributes.Any(a => a.TypeId == t.TypeId && a.AttributeId == first && a.Value > 0))
                      select new SkillTarget(t.TypeId, t.Name, g.CategoryId == SkillCategory)).ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>All of the user's characters, by name.</summary>
    public Task<List<SkillPilot>> PilotsAsync(CancellationToken ct = default) => PilotsAsync(null, ct);

    /// <summary>One of the user's characters, or null when it is none.</summary>
    public async Task<SkillPilot?> PilotAsync(long characterId, CancellationToken ct = default) =>
        (await PilotsAsync(characterId, ct).ConfigureAwait(false)).FirstOrDefault();

    private async Task<List<SkillPilot>> PilotsAsync(long? only, CancellationToken ct)
    {
        var book = await BookAsync(ct).ConfigureAwait(false);
        var now  = AppClock.UtcNow;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var names      = await db.Characters.AsNoTracking().Where(c => only == null || c.Id == only).Select(c => new { c.Id, c.Name }).ToListAsync(ct).ConfigureAwait(false);
        var ids        = names.ConvertAll(c => c.Id);
        var skills     = await db.EsiSkills.AsNoTracking().Where(s => ids.Contains(s.CharacterId)).ToListAsync(ct).ConfigureAwait(false);
        var queue      = await db.EsiSkillQueue.AsNoTracking().Where(q => ids.Contains(q.CharacterId)).OrderBy(q => q.QueuePosition).ToListAsync(ct).ConfigureAwait(false);
        var attributes = await db.EsiCharacterAttributes.AsNoTracking().Where(a => ids.Contains(a.CharacterId)).ToDictionaryAsync(a => a.CharacterId, ct).ConfigureAwait(false);
        var bonuses    = await (from i in db.EsiImplants.AsNoTracking()
                                join a in db.SdeTypeDogmaAttributes.AsNoTracking() on i.TypeId equals a.TypeId
                                where ids.Contains(i.CharacterId) && a.AttributeId >= CharismaBonus && a.AttributeId <= WillpowerBonus
                                select new { i.CharacterId, a.AttributeId, a.Value }).ToListAsync(ct).ConfigureAwait(false);
        var settled    = SkillLevels.Settle(skills, queue, now).ToLookup(s => s.CharacterId);
        var set        = CloneStatesSet();
        var queues     = queue.Where(q => q.FinishDate is not { } done || done > now).ToLookup(q => q.CharacterId);

        return [.. names.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c =>
        {
            int Adds(int attribute) => (int)bonuses.Where(b => b.CharacterId == c.Id && b.AttributeId == attribute).Sum(b => b.Value);
            var implants = new AttributePoints(Adds(IntelligenceBonus), Adds(MemoryBonus), Adds(PerceptionBonus), Adds(WillpowerBonus), Adds(CharismaBonus));
            var has      = attributes.GetValueOrDefault(c.Id);
            AttributePoints? own = has is null ? null
                : SkillPilot.Own(new AttributePoints(has.Intelligence, has.Memory, has.Perception, has.Willpower, has.Charisma), implants);
            List<QueuedSkill> ahead = [.. queues[c.Id].Select(q => new QueuedSkill(q.SkillId, q.FinishedLevel, q.StartDate, q.FinishDate, q.TrainingStartSp, q.LevelEndSp))];
            var levels = settled[c.Id].ToDictionary(s => s.SkillId, s => new PilotSkill(s.TrainedSkillLevel, s.ActiveSkillLevel, s.SkillpointsInSkill));
            // ESI's points are those of the character's last visit; the level under way has gained since.
            foreach (var q in ahead.Where(q => q.Start <= now && q.Finish > q.Start))
            {
                var part = (now - q.Start!.Value) / (q.Finish!.Value - q.Start.Value);
                var had  = levels.GetValueOrDefault(q.SkillId);
                levels[q.SkillId] = had with { Points = Math.Max(had.Points, q.StartPoints + (long)(part * (q.EndPoints - q.StartPoints))) };
            }
            var found = SkillPilot.CloneOf(book, levels.Values, ahead, own + implants);
            return new SkillPilot
            {
                CharacterId = c.Id,
                Name        = c.Name,
                Skills      = levels,
                Queue       = ahead,
                Attributes  = own,
                Implants    = implants,
                Remaps      = has is null ? null : new RemapsLeft(has.BonusRemaps, NextYearly(has, now)),
                Clone       = set.TryGetValue(c.Id, out var said) ? said : found,
                CloneFound  = found,
            };
        })];
    }

    /// <summary>What the user said characters are, where the app can't tell or tells wrong. For this PC.</summary>
    public static Dictionary<long, CloneState> CloneStatesSet()
    {
        var set = new Dictionary<long, CloneState>();
        foreach (var part in (UiState.Get(UiState.SkillCloneStates) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (part.Split(':') is [var id, var state] && long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var character)
                && Enum.TryParse<CloneState>(state, out var clone)) set[character] = clone;
        return set;
    }

    /// <param name="state">Unknown to go by what the app finds again.</param>
    public static void SetCloneState(long characterId, CloneState state)
    {
        var set = CloneStatesSet();
        if (state == CloneState.Unknown) set.Remove(characterId); else set[characterId] = state;
        UiState.Set(UiState.SkillCloneStates, string.Join(',', set.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Key}:{s.Value}"))));
    }

    private static DateTimeOffset? NextYearly(StoredCharacterAttributes has, DateTimeOffset now)
    {
        var next = has.AccruingRemapCooldownDate ?? has.LastRemapDate?.AddDays(365);
        return next > now ? next : null;
    }
}
