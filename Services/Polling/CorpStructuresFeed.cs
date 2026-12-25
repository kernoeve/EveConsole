using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// A corporation's own structures, starbases and skyhooks.
/// </summary>
public sealed class CorpStructuresFeed(EsiClient esi, StructureLookup structures)
{
    public async Task<PollingResult> FetchCorpStructuresAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiCorpStructureEntry>(
            corpId, $"corporations/{corpId}/structures/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // One transaction for the structures and their services, so a reader never sees the one
        // replaced and the other not yet — nor the corp with no structures at all in between.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiCorpStructureServices.Where(s => s.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpStructureServices.AddRange(r.Data!
            .SelectMany(s => (s.Services ?? [])
                .DistinctBy(v => v.Name)
                .Select(v => new CorpStructureService
                {
                    CorporationId = corpId,
                    StructureId   = s.StructureId,
                    Name          = v.Name,
                    State         = v.State,
                })));

        await db.EsiCorpStructures.Where(s => s.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpStructures.AddRange(r.Data!.Select(s => new CorpStructure
        {
            CorporationId      = corpId,
            StructureId        = s.StructureId,
            // The name ESI sends with the list. Kept, so a rename is picked up on the next poll;
            // the jump bridges read their destination from it ("A » B - label").
            Name               = s.Name ?? "",
            TypeId             = s.TypeId,
            SystemId           = s.SystemId,
            ProfileId          = s.ProfileId,
            State              = s.State,
            StateTimerStart    = s.StateTimerStart,
            StateTimerEnd      = s.StateTimerEnd,
            UnanchorsAt        = s.UnanchorsAt,
            FuelExpires        = s.FuelExpires,
            NextReinforceApply = s.NextReinforceApply,
            NextReinforceHour  = s.NextReinforceHour,
            ReinforceHour      = s.ReinforceHour,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // A structure gone from the list takes its fuel readings with it. Towers' bays are the
        // starbase poll's to clear.
        var standing = r.Data!.Select(s => s.StructureId).ToList();
        var towers   = await db.EsiCorpStarbases.Where(b => b.CorporationId == corpId)
                           .Select(b => b.StarbaseId).ToListAsync(ct);
        await db.EsiCorpFuelBays
            .Where(b => b.CorporationId == corpId
                     && !standing.Contains(b.LocationId) && !towers.Contains(b.LocationId))
            .ExecuteDeleteAsync(ct);

        var corp = await db.Corporations.FindAsync([(int)corpId], ct);
        if (corp?.AuthCharacterId > 0)
        {
            var structureIds = r.Data!.Select(s => s.StructureId).ToList();
            await structures.ResolveNewAsync(corp.AuthCharacterId, structureIds, db, ct);
        }

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpStarbasesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiCorpStarbaseEntry>(
            corpId, $"corporations/{corpId}/starbases/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpStarbases.Where(s => s.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpStarbases.AddRange(r.Data!.Select(s => new CorpStarbase
        {
            CorporationId   = corpId,
            StarbaseId      = s.StarbaseId,
            TypeId          = s.TypeId,
            SystemId        = s.SystemId,
            MoonId          = s.MoonId,
            State           = s.State,
            UnanchorAt      = s.UnanchorAt,
            ReinforcedUntil = s.ReinforcedUntil,
            OnlinedSince    = s.OnlinedSince,
        }));
        await db.SaveChangesAsync(ct);

        await FetchStarbaseDetailsAsync(corpId, r.Data!, db, ct);
        return PollingResult.From(r);
    }

    /// <summary>
    /// Each tower's settings and fuel, one call a tower.
    ///
    /// <para>The detail wants a Director where the list wants less, so the list can succeed and
    /// every detail fail. The first refusal ends the round — the rest would be refused too, and
    /// each one spends the error budget everything else shares. What was read before stays, and the
    /// round's result stays the list's: a missing role here must not mark the starbase list denied.</para>
    /// </summary>
    private async Task FetchStarbaseDetailsAsync(
        long corpId, List<EsiCorpStarbaseEntry> towers, AppDbContext db, CancellationToken ct)
    {
        var now      = DateTimeOffset.UtcNow;
        var details  = new List<CorpStarbaseDetail>();
        var fuel     = new List<(long, int, long)>();
        var readIds  = new List<long>();

        foreach (var t in towers)
        {
            var d = await esi.ExecuteCorpAuthAsync<EsiCorpStarbaseDetail>(
                corpId, $"corporations/{corpId}/starbases/{t.StarbaseId}/?system_id={t.SystemId}", ct);
            if (!d.IsSuccess || d.Data is not { } s) break;

            readIds.Add(t.StarbaseId);
            details.Add(new CorpStarbaseDetail
            {
                CorporationId            = corpId,
                StarbaseId               = t.StarbaseId,
                AllowAllianceMembers     = s.AllowAllianceMembers,
                AllowCorporationMembers  = s.AllowCorporationMembers,
                Anchor                   = s.Anchor,
                Unanchor                 = s.Unanchor,
                Online                   = s.Online,
                Offline                  = s.Offline,
                FuelBayTake              = s.FuelBayTake,
                FuelBayView              = s.FuelBayView,
                AttackIfAtWar            = s.AttackIfAtWar,
                AttackIfSecurityDropping = s.AttackIfSecurityDropping,
                AttackSecurityThreshold  = s.AttackSecurityThreshold,
                AttackStandingThreshold  = s.AttackStandingThreshold,
                UseAllianceStandings     = s.UseAllianceStandings,
                PulledAt                 = now,
            });
            fuel.AddRange((s.Fuels ?? []).Select(f => (t.StarbaseId, f.TypeId, (long)f.Quantity)));
        }

        // Towers no longer anchored lose their settings and their bays.
        var anchored = towers.Select(t => t.StarbaseId).ToHashSet();
        var gone = (await db.EsiCorpStarbaseDetails.Where(d => d.CorporationId == corpId)
                .Select(d => d.StarbaseId).ToListAsync(ct))
            .Where(id => !anchored.Contains(id)).ToList();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (gone.Count > 0)
        {
            await db.EsiCorpStarbaseDetails
                .Where(d => d.CorporationId == corpId && gone.Contains(d.StarbaseId)).ExecuteDeleteAsync(ct);
            await db.EsiCorpFuelBays
                .Where(b => b.CorporationId == corpId && gone.Contains(b.LocationId)).ExecuteDeleteAsync(ct);
        }
        if (readIds.Count > 0)
        {
            await db.EsiCorpStarbaseDetails
                .Where(d => d.CorporationId == corpId && readIds.Contains(d.StarbaseId)).ExecuteDeleteAsync(ct);
            db.EsiCorpStarbaseDetails.AddRange(details);
            await db.SaveChangesAsync(ct);
            await CorpFuelBays.RecordAsync(db, corpId, readIds, fuel, now, ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// The corporation's skyhooks and each one's detail: state, whether it is producing, its
    /// reagents, its reinforcement timer and theft window, and its workforce (lowered by a
    /// mercenary den attached to it). Both want a Station_Manager.
    ///
    /// <para>The first refused detail ends the pass, as with towers. A skyhook keeps the last
    /// detail read; one gone from the list goes, with its reagents.</para>
    /// </summary>
    public async Task<PollingResult> FetchCorpSkyhooksAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<EsiSkyhookListing>(
            corpId, $"https://esi.evetech.net/corporations/{corpId}/structures/skyhooks", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var listed = r.Data?.Skyhooks ?? [];
        var read   = new List<EsiSkyhookDetail>();
        foreach (var s in listed)
        {
            var d = await esi.ExecuteCorpAuthAsync<EsiSkyhookDetail>(
                corpId, $"https://esi.evetech.net/corporations/{corpId}/structures/skyhooks/{s.Id}", ct);
            if (!d.IsSuccess || d.Data is null) break;
            read.Add(d.Data);
        }

        var now    = DateTimeOffset.UtcNow;
        var ids    = listed.Select(s => s.Id).ToList();
        var stored = await db.EsiCorpSkyhooks.Where(s => s.CorporationId == corpId).ToListAsync(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.EsiCorpSkyhookReagents
            .Where(x => x.CorporationId == corpId && !ids.Contains(x.SkyhookId)).ExecuteDeleteAsync(ct);
        db.EsiCorpSkyhooks.RemoveRange(stored.Where(s => !ids.Contains(s.SkyhookId)));
        foreach (var s in listed.Where(x => stored.All(st => st.SkyhookId != x.Id)))
        {
            var row = new CorpSkyhook { CorporationId = corpId, SkyhookId = s.Id, PlanetId = s.PlanetId };
            db.EsiCorpSkyhooks.Add(row);
            stored.Add(row);
        }
        foreach (var d in read)
        {
            var row = stored.First(s => s.SkyhookId == d.Id);
            row.PlanetId           = d.PlanetId;
            row.State              = d.State;
            row.IsActive           = d.IsActive;
            row.EffectiveWorkforce = d.EffectiveWorkforce;
            row.ReinforcedUntil    = d.ReinforcementTimer?.End;
            row.TheftStart         = d.TheftVulnerability?.Start;
            row.TheftEnd           = d.TheftVulnerability?.End;
            row.PulledAt           = now;
        }
        await db.SaveChangesAsync(ct);

        var readIds = read.Select(d => d.Id).ToList();
        if (readIds.Count > 0)
        {
            await db.EsiCorpSkyhookReagents
                .Where(x => x.CorporationId == corpId && readIds.Contains(x.SkyhookId)).ExecuteDeleteAsync(ct);
            db.EsiCorpSkyhookReagents.AddRange(read.SelectMany(d => (d.Reagents ?? [])
                .GroupBy(g => g.TypeId).Select(g => g.First())
                .Select(g => new CorpSkyhookReagent
                {
                    CorporationId  = corpId,
                    SkyhookId      = d.Id,
                    TypeId         = g.TypeId,
                    SecuredStock   = g.SecuredStock,
                    UnsecuredStock = g.UnsecuredStock,
                    LastCycle      = g.LastCycle,
                })));
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return PollingResult.From(r);
    }
}
