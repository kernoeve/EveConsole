using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Skills;

/// <summary>A plan as listed.</summary>
public sealed record SkillPlanListed(long Id, long CharacterId, string Name, int Revision);

/// <summary>The skill plans of the user's characters. In the database, so every PC on a shared one has the same.</summary>
public sealed class SkillPlanStore(IDbContextFactory<AppDbContext> dbFactory)
{
    /// <summary>A character's plans, by name.</summary>
    public async Task<List<SkillPlanListed>> ListAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = await db.SkillPlans.AsNoTracking().Where(p => p.CharacterId == characterId)
            .Select(p => new SkillPlanListed(p.Id, p.CharacterId, p.Name, p.Revision)).ToListAsync(ct).ConfigureAwait(false);
        return [.. rows.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Null when the plan has been deleted.</summary>
    public async Task<(SkillPlanListed Plan, List<SkillLevel> Levels)?> OpenAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var plan = await db.SkillPlans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false);
        if (plan is null) return null;
        var levels = await db.SkillPlanLevels.AsNoTracking().Where(l => l.PlanId == id).OrderBy(l => l.Position)
            .Select(l => new SkillLevel(l.SkillId, l.Level)).ToListAsync(ct).ConfigureAwait(false);
        return (new SkillPlanListed(plan.Id, plan.CharacterId, plan.Name, plan.Revision), levels);
    }

    public async Task<SkillPlanListed> CreateAsync(long characterId, string name, IReadOnlyList<SkillLevel> levels, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var all = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var plan = new SkillPlan { CharacterId = characterId, Name = name, Revision = 1, UpdatedAt = AppClock.UtcNow };
        db.SkillPlans.Add(plan);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        db.SkillPlanLevels.AddRange(Rows(plan.Id, levels));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await all.CommitAsync(ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.SkillPlans);
        return new SkillPlanListed(plan.Id, characterId, name, plan.Revision);
    }

    /// <summary>
    /// Puts these levels in the plan in place of what it had. Null when it is no longer at <paramref name="revision"/>, because another PC
    /// changed or deleted it meanwhile: nothing is written then.
    /// </summary>
    public async Task<SkillPlanListed?> SaveAsync(long id, int revision, IReadOnlyList<SkillLevel> levels, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var all = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var now = AppClock.UtcNow;
        // The test and the step in one statement: of two PCs saving at once only one finds the revision.
        if (await db.SkillPlans.Where(p => p.Id == id && p.Revision == revision)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Revision, revision + 1).SetProperty(p => p.UpdatedAt, now), ct).ConfigureAwait(false) == 0) return null;
        await db.SkillPlanLevels.Where(l => l.PlanId == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        db.SkillPlanLevels.AddRange(Rows(id, levels));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var plan = await db.SkillPlans.AsNoTracking().FirstAsync(p => p.Id == id, ct).ConfigureAwait(false);
        await all.CommitAsync(ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.SkillPlans);
        return new SkillPlanListed(plan.Id, plan.CharacterId, plan.Name, plan.Revision);
    }

    public async Task RenameAsync(long id, string name, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.SkillPlans.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, name), ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.SkillPlans);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var all = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await db.SkillPlanLevels.Where(l => l.PlanId == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.SkillPlans.Where(p => p.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await all.CommitAsync(ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.SkillPlans);
    }

    private static IEnumerable<SkillPlanLevel> Rows(long planId, IReadOnlyList<SkillLevel> levels) =>
        levels.Select((l, i) => new SkillPlanLevel { PlanId = planId, Position = i, SkillId = l.SkillId, Level = l.Level });
}
