using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Worklist;

/// <summary>A corporation with standing projects, and how many.</summary>
public sealed record CorpProjects(long CorporationId, string? Name, int Count);

/// <summary>Who maintains each corporation's standing projects.</summary>
public class WorklistCorpAltService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<WorklistCorpAlt>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.WorklistCorpAlts.AsNoTracking()
            .OrderBy(a => a.CorporationName)
            .ToListAsync(ct);
    }

    public async Task<Dictionary<long, WorklistCorpAlt>> GetByCorpAsync(CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct);
        return all.ToDictionary(a => a.CorporationId);
    }

    /// <summary>The corporations that have standing projects, by name, and how many each. The name is null for one the
    /// app doesn't read.</summary>
    public async Task<List<CorpProjects>> CorpsWithProjectsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var counts = await db.CorpStandingProjects.AsNoTracking()
            .GroupBy(p => p.CorporationId)
            .Select(g => new { CorpId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var ids   = counts.Select(c => c.CorpId).ToList();
        var names = await db.Corporations.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .ToDictionaryAsync(c => (long)c.Id, c => c.Name, ct);
        return [.. counts.Select(c => new CorpProjects(c.CorpId, names.GetValueOrDefault(c.CorpId), c.Count)).OrderBy(c => c.Name ?? "")];
    }

    /// <summary>Adds, or moves an existing corporation to a different character.</summary>
    public async Task SaveAsync(WorklistCorpAlt alt, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var existing = alt.Id > 0
            ? await db.WorklistCorpAlts.FirstOrDefaultAsync(a => a.Id == alt.Id, ct)
            : await db.WorklistCorpAlts.FirstOrDefaultAsync(a => a.CorporationId == alt.CorporationId, ct);

        if (existing is null)
        {
            db.WorklistCorpAlts.Add(alt);
        }
        else
        {
            existing.CorporationId   = alt.CorporationId;
            existing.CorporationName = alt.CorporationName;
            existing.CharacterId     = alt.CharacterId;
            existing.CharacterName   = alt.CharacterName;
            existing.Note            = alt.Note;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Saves what the grid edits: who, and the note. One deleted meanwhile stays deleted.</summary>
    public async Task UpdateAsync(WorklistCorpAlt alt, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.WorklistCorpAlts
            .Where(x => x.Id == alt.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.CharacterId,   alt.CharacterId)
                .SetProperty(x => x.CharacterName, alt.CharacterName)
                .SetProperty(x => x.Note,          alt.Note), ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.WorklistCorpAlts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (row is null) return;
        db.WorklistCorpAlts.Remove(row);
        await db.SaveChangesAsync(ct);
    }
}
