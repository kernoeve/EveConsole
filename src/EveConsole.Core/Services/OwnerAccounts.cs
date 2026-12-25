using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>
/// The characters and corporations themselves, sign-ins included: adding, updating and removing them. Whoever lists them is
/// told (<see cref="DataArea.Owners"/>). To only list or name them, see <see cref="OwnerDirectory"/>.
/// </summary>
public sealed class OwnerAccounts(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<(List<Character> Characters, List<Corporation> Corporations)> AllAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return (await db.Characters.AsNoTracking().ToListAsync(ct).ConfigureAwait(false),
                await db.Corporations.AsNoTracking().ToListAsync(ct).ConfigureAwait(false));
    }

    public async Task<Character?> FindCharacterAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
    }

    public async Task<Corporation?> FindCorporationAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.Corporations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct).ConfigureAwait(false);
    }

    /// <summary>Brings these up to what the database holds now: another client may have changed them.</summary>
    public async Task ReloadAsync(IEnumerable<Character> characters, IEnumerable<Corporation> corporations, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        foreach (var c in characters)   await db.Entry(c).ReloadAsync(ct).ConfigureAwait(false);
        foreach (var c in corporations) await db.Entry(c).ReloadAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Saves a character that has just signed in, new or known: who it is and its sign-in, nothing else of a known one.</summary>
    public async Task SaveSignInAsync(Character character, CancellationToken ct = default)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            if (!await db.Characters.AnyAsync(c => c.Id == character.Id, ct).ConfigureAwait(false)) db.Characters.Add(character);
            else
            {
                var row = db.Attach(character);
                row.Property(c => c.Name).IsModified                 = true;
                row.Property(c => c.CorporationId).IsModified        = true;
                row.Property(c => c.AllianceId).IsModified           = true;
                row.Property(c => c.SecurityStatus).IsModified       = true;
                row.Property(c => c.RefreshToken).IsModified         = true;
                row.Property(c => c.GrantedScopes).IsModified        = true;
                row.Property(c => c.TokenError).IsModified           = true;
                row.Property(c => c.AccessTokenExpiresAt).IsModified = true;
                row.Property(c => c.LastUpdated).IsModified          = true;
            }
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        DataChanges.Announce(DataArea.Owners);
    }

    /// <summary>
    /// The same for a corporation, and marks what the character who signed in for it has no role to read, so the poller skips
    /// that rather than being refused. Roles not known yet are filled in by the role poll, which works this out again.
    /// </summary>
    public async Task SaveSignInAsync(Corporation corporation, CancellationToken ct = default)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            var roles = await db.EsiRoles.AsNoTracking().Where(r => r.CharacterId == corporation.AuthCharacterId)
                .Select(r => r.Role).ToListAsync(ct).ConfigureAwait(false);
            if (roles.Count > 0)
                corporation.DeniedEndpoints = Polling.EsiEndpoints.ComputeDeniedCorpEndpoints(roles);

            if (!await db.Corporations.AnyAsync(c => c.Id == corporation.Id, ct).ConfigureAwait(false)) db.Corporations.Add(corporation);
            else
            {
                var row = db.Attach(corporation);
                row.Property(c => c.Name).IsModified                 = true;
                row.Property(c => c.Ticker).IsModified               = true;
                row.Property(c => c.AuthCharacterId).IsModified      = true;
                row.Property(c => c.RefreshToken).IsModified         = true;
                row.Property(c => c.GrantedScopes).IsModified        = true;
                row.Property(c => c.TokenError).IsModified           = true;
                row.Property(c => c.AccessTokenExpiresAt).IsModified = true;
                row.Property(c => c.LastUpdated).IsModified          = true;
                row.Property(c => c.DeniedEndpoints).IsModified      = roles.Count > 0;
            }
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        DataChanges.Announce(DataArea.Owners);
    }

    /// <summary>Saves a character's skill points, and when they were read.</summary>
    public async Task SaveSkillPointsAsync(Character character, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Characters.Where(c => c.Id == character.Id).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.TotalSp, character.TotalSp)
            .SetProperty(c => c.UnallocatedSp, character.UnallocatedSp)
            .SetProperty(c => c.LastUpdated, character.LastUpdated), ct).ConfigureAwait(false);
    }

    public async Task SetPersonalAsync(int corporationId, bool personal, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Corporations.Where(c => c.Id == corporationId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.IsPersonal, personal), ct).ConfigureAwait(false);
    }

    public async Task SetStructureAlertsAsync(int corporationId, bool alerts, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Corporations.Where(c => c.Id == corporationId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.StructureAlerts, alerts), ct).ConfigureAwait(false);
    }

    /// <summary>Removes a character. Corporations it signed in for keep their own sign-in and stay.</summary>
    public async Task RemoveCharacterAsync(long id, CancellationToken ct = default)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
            await db.Characters.Where(c => c.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.Owners);
    }

    public async Task RemoveCorporationAsync(int id, CancellationToken ct = default)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
            await db.Corporations.Where(c => c.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        DataChanges.Announce(DataArea.Owners);
    }
}
