using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Clones, implants and jump fatigue.
/// </summary>
public sealed class ClonesFeed(EsiClient esi)
{
    public async Task<PollingResult> FetchClonesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiClonesData>(charId,
            $"characters/{charId}/clones/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // Update clone state (single row per character)
        var cs = await db.EsiCloneStates.FindAsync([charId], ct);
        if (cs is null)
        {
            db.EsiCloneStates.Add(new CharacterCloneState
            {
                CharacterId           = charId,
                HomeLocationId        = r.Data!.HomeLocation?.LocationId,
                HomeLocationType      = r.Data.HomeLocation?.LocationType,
                LastCloneJumpDate     = r.Data.LastCloneJumpDate,
                LastStationChangeDate = r.Data.LastStationChangeDate,
                UpdatedAt             = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            cs.HomeLocationId        = r.Data!.HomeLocation?.LocationId;
            cs.HomeLocationType      = r.Data.HomeLocation?.LocationType;
            cs.LastCloneJumpDate     = r.Data.LastCloneJumpDate;
            cs.LastStationChangeDate = r.Data.LastStationChangeDate;
            cs.UpdatedAt             = DateTimeOffset.UtcNow;
        }

        // Replace jump clones (clone IDs change when clones are destroyed/created)
        var existingCloneIds = await db.EsiJumpClones
            .Where(c => c.CharacterId == charId)
            .Select(c => c.JumpCloneId)
            .ToListAsync(ct);

        // Remove clones that no longer exist
        var incomingCloneIds = r.Data!.JumpClones.Select(c => c.JumpCloneId).ToHashSet();
        var removedCloneIds = existingCloneIds.Where(id => !incomingCloneIds.Contains(id)).ToList();
        if (removedCloneIds.Count > 0)
        {
            await db.EsiJumpCloneImplants.Where(i => removedCloneIds.Contains(i.JumpCloneId)).ExecuteDeleteAsync(ct);
            await db.EsiJumpClones.Where(c => removedCloneIds.Contains(c.JumpCloneId)).ExecuteDeleteAsync(ct);
        }

        // Upsert remaining clones
        foreach (var clone in r.Data!.JumpClones)
        {
            var existing = await db.EsiJumpClones.FindAsync([clone.JumpCloneId], ct);
            if (existing is null)
            {
                db.EsiJumpClones.Add(new StoredJumpClone
                {
                    JumpCloneId  = clone.JumpCloneId,
                    CharacterId  = charId,
                    LocationId   = clone.LocationId,
                    LocationType = clone.LocationType,
                    Name         = clone.Name,
                });
            }
            else
            {
                existing.LocationId   = clone.LocationId;
                existing.LocationType = clone.LocationType;
                existing.Name         = clone.Name;
            }

            // Replace implants for this clone
            await db.EsiJumpCloneImplants
                .Where(i => i.JumpCloneId == clone.JumpCloneId)
                .ExecuteDeleteAsync(ct);

            db.EsiJumpCloneImplants.AddRange(clone.Implants.Select(typeId =>
                new StoredJumpCloneImplant { JumpCloneId = clone.JumpCloneId, TypeId = typeId }));
        }

        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchImplantsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<int>>(charId,
            $"characters/{charId}/implants/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiImplants.Where(i => i.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiImplants.AddRange(r.Data!.Select(typeId =>
            new StoredImplant { CharacterId = charId, TypeId = typeId }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchFatigueAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiFatigueData>(charId,
            $"characters/{charId}/fatigue/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var existing = await db.EsiCharacterFatigues.FindAsync([charId], ct);
        if (existing is null)
        {
            db.EsiCharacterFatigues.Add(new StoredCharacterFatigue
            {
                CharacterId              = charId,
                LastJumpDate             = r.Data!.LastJumpDate,
                JumpFatigueExpireDate    = r.Data.JumpFatigueExpireDate,
                LastUpdateDate           = r.Data.LastUpdateDate,
                UpdatedAt                = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.LastJumpDate          = r.Data!.LastJumpDate;
            existing.JumpFatigueExpireDate = r.Data.JumpFatigueExpireDate;
            existing.LastUpdateDate        = r.Data.LastUpdateDate;
            existing.UpdatedAt             = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
