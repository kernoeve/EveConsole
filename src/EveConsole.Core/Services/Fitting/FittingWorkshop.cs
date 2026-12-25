using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Fitting;

/// <summary>What the fitting tool reads and keeps: the game's fitting data, pilots' skills, prices and the fits saved in the app.</summary>
public sealed class FittingWorkshop(IDbContextFactory<AppDbContext> dbFactory, EsiClient? esi = null)
{
    /// <summary>The game's fitting data and what can be fitted. Empty before the game data is imported.</summary>
    public async Task<(DogmaData Data, FittingCatalog Catalog)> LoadGameDataAsync(CancellationToken ct = default)
    {
        var data = await DogmaData.LoadAsync(dbFactory, ct).ConfigureAwait(false);
        return (data, await FittingCatalog.LoadAsync(data, dbFactory, ct).ConfigureAwait(false));
    }

    public Task<ExistingShipList> ExistingShipsAsync(CancellationToken ct) => ExistingShips.LoadAsync(dbFactory, esi, ct);

    public Task<FitPrices> PricesAsync(IEnumerable<int> typeIds, CancellationToken ct = default) => FitPricing.LoadAsync(dbFactory, typeIds, ct);

    /// <summary>A character's trained levels, by skill.</summary>
    public async Task<Dictionary<int, int>> SkillLevelsAsync(long characterId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await SkillLevels.LoadAsync(db, characterId, ct).ConfigureAwait(false);
    }

    // ── Fits saved in the app ─────────────────────────────────────────────────

    public async Task<List<SavedFit>> SavedAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SavedFits.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<SavedFit?> SavedAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SavedFits.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct).ConfigureAwait(false);
    }

    /// <summary>The saved fit of this name on this hull: the same name on the same hull is the same fit.</summary>
    public async Task<long?> SavedIdAsync(string name, int shipTypeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.SavedFits.AsNoTracking().Where(f => f.Name == name && f.ShipTypeId == shipTypeId)
            .Select(f => (long?)f.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Saves over fit <paramref name="id"/>, or as a new one when null or since deleted. Returns its id.</summary>
    public async Task<long> SaveAsync(long? id, string name, int shipTypeId, string eft, string state, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = id is { } existing ? await db.SavedFits.FirstOrDefaultAsync(f => f.Id == existing, ct).ConfigureAwait(false) : null;
        if (row is null) { row = new SavedFit(); db.SavedFits.Add(row); }
        row.Name       = name;
        row.ShipTypeId = shipTypeId;
        row.Eft        = eft;
        row.State      = state;
        row.UpdatedAt  = AppClock.UtcNow;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return row.Id;
    }

    /// <summary>Deletes a saved fit; its name, or null when it was gone already.</summary>
    public async Task<string?> DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var name = await db.SavedFits.Where(f => f.Id == id).Select(f => f.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        await db.SavedFits.Where(f => f.Id == id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        return name;
    }
}
