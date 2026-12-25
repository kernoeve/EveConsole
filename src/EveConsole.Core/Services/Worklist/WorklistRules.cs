using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>An inventory level group, as the pickers offer it.</summary>
public sealed record LevelGroup(int Id, string Name);

/// <summary>
/// What the Worklist is told in its Config tabs: the inventory rules, where each group's stock should live, what each
/// character keeps, and which characters and stations industry uses. The generators read the same tables themselves.
/// </summary>
public sealed class WorklistRules(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>The inventory level groups, by name.</summary>
    public async Task<List<LevelGroup>> GroupsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await db.InvLevelGroups.AsNoTracking().OrderBy(g => g.Name)
            .Select(g => new LevelGroup(g.Id, g.Name)).ToListAsync().ConfigureAwait(false);
    }

    // ── Inventory rules ───────────────────────────────────────────────────

    public async Task<List<WorklistInvRule>> InvRulesAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await db.WorklistInvRules.AsNoTracking().ToListAsync().ConfigureAwait(false);
    }

    public async Task AddInvRuleAsync(WorklistInvRule rule)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        db.WorklistInvRules.Add(rule);
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>Saves what the grid edits; a rule deleted meanwhile stays deleted.</summary>
    public async Task SaveInvRuleAsync(WorklistInvRule rule)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.WorklistInvRules
            .Where(x => x.Id == rule.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.GroupId,           rule.GroupId)
                .SetProperty(x => x.Action,            rule.Action)
                .SetProperty(x => x.ThresholdPercent,  rule.ThresholdPercent)
                .SetProperty(x => x.FillTargetPercent, rule.FillTargetPercent)
                .SetProperty(x => x.LocationId,        rule.LocationId)
                .SetProperty(x => x.LocationName,      rule.LocationName)
                .SetProperty(x => x.IsFinalProduct,    rule.IsFinalProduct)).ConfigureAwait(false);
    }

    public async Task DeleteInvRuleAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.WorklistInvRules.Where(x => x.Id == id).ExecuteDeleteAsync().ConfigureAwait(false);
    }

    // ── Station levels ────────────────────────────────────────────────────

    public async Task<List<WorklistStationLevel>> StationLevelsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await db.WorklistStationLevels.AsNoTracking().ToListAsync().ConfigureAwait(false);
    }

    /// <summary>Adds a level, or changes the one its group has at that station: the two together are what a level is.</summary>
    public async Task SetStationLevelAsync(int groupId, long locationId, string locationName, bool acceptsSurplus)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);

        var existing = await db.WorklistStationLevels
            .FirstOrDefaultAsync(x => x.GroupId == groupId && x.LocationId == locationId).ConfigureAwait(false);

        if (existing is not null)
        {
            existing.AcceptsSurplus = acceptsSurplus;
            existing.LocationName   = locationName;
        }
        else
        {
            db.WorklistStationLevels.Add(new WorklistStationLevel
            {
                GroupId        = groupId,
                LocationId     = locationId,
                LocationName   = locationName,
                AcceptsSurplus = acceptsSurplus,
            });
        }

        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    /// <summary>Saves an edited level. False, and nothing saved, when its group already has another at that station.</summary>
    public async Task<bool> SaveStationLevelAsync(WorklistStationLevel level)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);

        if (await db.WorklistStationLevels.AsNoTracking().AnyAsync(x =>
                x.Id != level.Id && x.GroupId == level.GroupId && x.LocationId == level.LocationId).ConfigureAwait(false))
            return false;

        await db.WorklistStationLevels
            .Where(x => x.Id == level.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.GroupId,        level.GroupId)
                .SetProperty(x => x.LocationId,     level.LocationId)
                .SetProperty(x => x.LocationName,   level.LocationName)
                .SetProperty(x => x.AcceptsSurplus, level.AcceptsSurplus)).ConfigureAwait(false);
        return true;
    }

    public async Task DeleteStationLevelAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.WorklistStationLevels.Where(x => x.Id == id).ExecuteDeleteAsync().ConfigureAwait(false);
    }

    // ── Character levels ──────────────────────────────────────────────────

    public async Task<List<WorklistCharacterLevel>> CharacterLevelsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await db.WorklistCharacterLevels.AsNoTracking().ToListAsync().ConfigureAwait(false);
    }

    /// <summary>Adds a level, or turns on the one the character has for that group and station.</summary>
    public async Task SetCharacterLevelAsync(int groupId, long locationId, string locationName, long characterId, string characterName)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        var existing = await db.WorklistCharacterLevels.FirstOrDefaultAsync(x =>
            x.GroupId == groupId && x.LocationId == locationId && x.CharacterId == characterId).ConfigureAwait(false);
        if (existing is not null)
        {
            existing.Enabled       = true;
            existing.LocationName  = locationName;
            existing.CharacterName = characterName;
        }
        else
        {
            db.WorklistCharacterLevels.Add(new WorklistCharacterLevel
            {
                GroupId       = groupId,
                LocationId    = locationId,
                LocationName  = locationName,
                CharacterId   = characterId,
                CharacterName = characterName,
            });
        }
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    public async Task EnableCharacterLevelAsync(int id, bool enabled)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.WorklistCharacterLevels.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, enabled)).ConfigureAwait(false);
    }

    public async Task DeleteCharacterLevelAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.WorklistCharacterLevels.Where(x => x.Id == id).ExecuteDeleteAsync().ConfigureAwait(false);
    }

    // ── Industry ──────────────────────────────────────────────────────────

    /// <summary>The stations whose stock industry may use besides those of its scope.</summary>
    public async Task<List<WorklistIndyScopeStation>> ScopeStationsAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        return await db.WorklistIndyScopeStations.AsNoTracking().ToListAsync().ConfigureAwait(false);
    }

    /// <summary>Nothing happens when it is there already.</summary>
    public async Task AddScopeStationAsync(long locationId, string locationName)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        if (await db.WorklistIndyScopeStations.AnyAsync(x => x.LocationId == locationId).ConfigureAwait(false)) return;
        db.WorklistIndyScopeStations.Add(new WorklistIndyScopeStation { LocationId = locationId, LocationName = locationName });
        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    public async Task DeleteScopeStationAsync(int id)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        await db.WorklistIndyScopeStations.Where(x => x.Id == id).ExecuteDeleteAsync().ConfigureAwait(false);
    }

    /// <summary>Saves what a character does for industry.</summary>
    public async Task SaveIndustryCharacterAsync(WorklistIndyChar character)
    {
        await using var db = await dbFactory.CreateDbContextAsync().ConfigureAwait(false);
        // ⚠️ Every box on the Industry tab's grid must be listed here. ExecuteUpdate writes exactly the
        // properties named and nothing else, so a new column added to the grid's row and left
        // out below saves silently and reverts on the next load — which is what the Skill
        // queue box did on the day it was added.
        await db.WorklistIndyChars
            .Where(x => x.Id == character.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Manufacturing, character.Manufacturing)
                .SetProperty(x => x.Reactions,     character.Reactions)
                .SetProperty(x => x.Science,       character.Science)
                .SetProperty(x => x.SkillQueue,    character.SkillQueue)
                .SetProperty(x => x.PlanetaryIndustry, character.PlanetaryIndustry)).ConfigureAwait(false);
    }
}
