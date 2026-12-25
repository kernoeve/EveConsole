using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>A corporation's name, and its ticker when it is one of the user's.</summary>
public sealed record SheetCorporation(string Name, string? Ticker);

/// <summary>What a character has trained and is training.</summary>
/// <param name="Queue">In order, finished entries included.</param>
/// <param name="Types">Every skill there is: its English name and its group.</param>
/// <param name="Groups">The skill groups' English names.</param>
public sealed record SheetSkills(
    List<StoredSkill> Skills, List<StoredSkillQueueEntry> Queue,
    Dictionary<int, (string Name, int GroupId)> Types, Dictionary<int, string> Groups);

/// <summary>A character's clones and what is in them.</summary>
/// <param name="TypeNames">The implants' English names, of the active clone's and the others'.</param>
/// <param name="Places">Where the clones are: a station by its English name, a structure as its owner named it.</param>
public sealed record SheetClones(
    CharacterCloneState? State, List<int> Implants, List<StoredJumpClone> JumpClones, List<StoredJumpCloneImplant> JumpCloneImplants,
    Dictionary<int, string> TypeNames, Dictionary<long, string> Places);

/// <summary>Everything the Characters tool shows of one character. Names of the game's own things are the English ones.</summary>
public sealed class CharacterSheet(IDbContextFactory<AppDbContext> dbFactory)
{
    private const int SkillCategoryId = 16;

    /// <summary>One of the user's corporations or an NPC one, or null for any other.</summary>
    public async Task<SheetCorporation?> CorporationAsync(int corporationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Corporations.AsNoTracking().Where(c => c.Id == corporationId)
                   .Select(c => new SheetCorporation(c.Name, c.Ticker)).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            ?? await db.SdeNpcCorporations.AsNoTracking().Where(n => n.CorporationId == corporationId)
                   .Select(n => new SheetCorporation(n.Name, null)).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Skills, with the queue's effect on them: a level the queue finished while the character was logged out is trained,
    /// though ESI reports the old level until they log in (<see cref="SkillLevels"/>).
    /// </summary>
    public async Task<SheetSkills> SkillsAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var groups = await db.SdeGroups.AsNoTracking()
            .Where(g => g.CategoryId == SkillCategoryId)
            .ToDictionaryAsync(g => g.GroupId, g => g.Name, ct).ConfigureAwait(false);
        var groupIds = groups.Keys.ToList();
        var types = await db.SdeTypes.AsNoTracking()
            .Where(t => groupIds.Contains(t.GroupId))
            .Select(t => new { t.TypeId, t.Name, t.GroupId })
            .ToDictionaryAsync(t => t.TypeId, t => (t.Name, t.GroupId), ct).ConfigureAwait(false);
        var queue = await db.EsiSkillQueue.AsNoTracking()
            .Where(q => q.CharacterId == characterId)
            .OrderBy(q => q.QueuePosition)
            .ToListAsync(ct).ConfigureAwait(false);
        var skills = await db.EsiSkills.AsNoTracking().Where(s => s.CharacterId == characterId).ToListAsync(ct).ConfigureAwait(false);
        return new SheetSkills([.. SkillLevels.Settle(skills, queue, AppClock.UtcNow)], queue, types, groups);
    }

    public async Task<StoredCharacterAttributes?> AttributesAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.EsiCharacterAttributes.AsNoTracking().FirstOrDefaultAsync(a => a.CharacterId == characterId, ct).ConfigureAwait(false);
    }

    public async Task<SheetClones> ClonesAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var state    = await db.EsiCloneStates.AsNoTracking().FirstOrDefaultAsync(c => c.CharacterId == characterId, ct).ConfigureAwait(false);
        var implants = await db.EsiImplants.AsNoTracking().Where(i => i.CharacterId == characterId).Select(i => i.TypeId).ToListAsync(ct).ConfigureAwait(false);
        var clones   = await db.EsiJumpClones.AsNoTracking().Where(j => j.CharacterId == characterId).ToListAsync(ct).ConfigureAwait(false);
        var cloneIds = clones.Select(j => j.JumpCloneId).ToList();
        var inClones = await db.EsiJumpCloneImplants.AsNoTracking().Where(i => cloneIds.Contains(i.JumpCloneId)).ToListAsync(ct).ConfigureAwait(false);
        return new SheetClones(state, implants, clones, inClones,
            await db.TypeNamesAsync(implants.Concat(inClones.Select(i => i.TypeId)), ct).ConfigureAwait(false),
            await db.PlaceNamesAsync(clones.Select(j => j.LocationId), ct).ConfigureAwait(false));
    }

    /// <summary>Medals, the newest first, and the titles of those whose corporation has told us its medals.</summary>
    public async Task<(List<CharacterMedal> Medals, Dictionary<(long CorporationId, int MedalId), string> Titles)> MedalsAsync(
        long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var medals = await db.EsiMedals.AsNoTracking().Where(m => m.CharacterId == characterId).ToListAsync(ct).ConfigureAwait(false);
        medals.Sort((a, b) => b.Date.CompareTo(a.Date));   // SQLite cannot order by a DateTimeOffset
        var corporations = medals.Select(m => (long)m.CorporationId).Distinct().ToList();
        var titles = await db.EsiCorpMedals.AsNoTracking().Where(m => corporations.Contains(m.CorporationId))
            .ToDictionaryAsync(m => (m.CorporationId, m.MedalId), m => m.Title, ct).ConfigureAwait(false);
        return (medals, titles);
    }

    /// <summary>The character's titles in their corporation, by name.</summary>
    public async Task<List<string>> TitlesAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var titles = await db.EsiTitles.AsNoTracking().Where(t => t.CharacterId == characterId).Select(t => t.Name).ToListAsync(ct).ConfigureAwait(false);
        titles.Sort(StringComparer.CurrentCulture);
        return titles;
    }

    /// <summary>NPC standings, with the names the game data has for factions and corporations. Some may be blank, and it has none for agents.</summary>
    public async Task<(List<StandingEntry> Standings, Dictionary<long, string> Factions, Dictionary<long, string> Corporations)> StandingsAsync(
        long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.EsiStandings.AsNoTracking()
            .Where(s => s.OwnerId == characterId && s.OwnerType == "character")
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = rows.Select(s => (int)s.FromId).Distinct().ToList();
        return (rows,
            await db.SdeFactions.AsNoTracking().Where(f => ids.Contains(f.FactionId))
                .ToDictionaryAsync(f => (long)f.FactionId, f => f.Name, ct).ConfigureAwait(false),
            await db.SdeNpcCorporations.AsNoTracking().Where(c => ids.Contains(c.CorporationId))
                .ToDictionaryAsync(c => (long)c.CorporationId, c => c.Name, ct).ConfigureAwait(false));
    }
}
