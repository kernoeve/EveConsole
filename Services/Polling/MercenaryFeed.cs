using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Mercenary dens and the operations they offer.
/// </summary>
public sealed class MercenaryFeed(EsiClient esi)
{
    /// <summary>
    /// The character's mercenary dens and each one's detail: state, infomorphs, development and
    /// anarchy. ESI keeps them an hour, and the route allows 30 calls a character per 15 minutes,
    /// so one pass an hour of a list and a detail a den.
    ///
    /// <para>The first refused detail ends the pass: the rest would be refused too. A den keeps
    /// what was read of it before; one gone from the list goes. Each reading keeps the infomorphs
    /// of the one before it, which is how fast they build.</para>
    /// </summary>
    public async Task<PollingResult> FetchMercenaryDensAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiMercenaryDenListing>(charId,
            $"https://esi.evetech.net/characters/{charId}/structures/mercenary-dens", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var listed = r.Data?.MercenaryDens ?? [];
        var now    = DateTimeOffset.UtcNow;
        var read   = new List<EsiMercenaryDenDetail>();
        foreach (var den in listed)
        {
            var d = await esi.ExecuteAuthAsync<EsiMercenaryDenDetail>(charId,
                $"https://esi.evetech.net/characters/{charId}/structures/mercenary-dens/{den.Id}", ct);
            if (!d.IsSuccess || d.Data is null) break;
            read.Add(d.Data);
        }

        var stored = await db.EsiMercenaryDens.Where(x => x.CharacterId == charId).ToListAsync(ct);
        var ids    = listed.Select(x => x.Id).ToHashSet();
        db.EsiMercenaryDens.RemoveRange(stored.Where(x => !ids.Contains(x.DenId)));
        foreach (var den in listed.Where(x => stored.All(s => s.DenId != x.Id)))
            db.EsiMercenaryDens.Add(new CharMercenaryDen { CharacterId = charId, DenId = den.Id, PlanetId = den.PlanetId });
        await db.SaveChangesAsync(ct);

        var rows = await db.EsiMercenaryDens.Where(x => x.CharacterId == charId).ToListAsync(ct);
        foreach (var d in read)
        {
            if (rows.FirstOrDefault(x => x.DenId == d.Id) is not { } row) continue;
            if (row.PulledAt is { } before)
            {
                row.PrevInfomorphs = row.Infomorphs;
                row.PrevPulledAt   = before;
            }
            row.TypeId               = d.TypeId;
            row.PlanetId             = d.Skyhook.PlanetId;
            row.SkyhookId            = d.Skyhook.Id;
            row.SkyhookCorporationId = d.Skyhook.CorporationId;
            row.State                = d.State;
            row.Infomorphs           = d.Infomorphs.Amount;
            row.DevelopmentAmount    = d.Evolution.Development.Amount;
            row.DevelopmentLevel     = EvolutionLevel(d.Evolution.Development.Level);
            row.AnarchyAmount        = d.Evolution.Anarchy.Amount;
            row.AnarchyLevel         = EvolutionLevel(d.Evolution.Anarchy.Level);
            row.ReinforcedUntil      = d.ReinforcementTimer?.End;
            row.PulledAt             = now;
        }
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    /// <summary>ESI's "Level0"–"Level4" as 0–4; -1 for anything else ("Unspecified").</summary>
    internal static int EvolutionLevel(string? level) =>
        level is { Length: 6 } && level.StartsWith("Level", StringComparison.Ordinal) && char.IsDigit(level[5])
            ? level[5] - '0' : -1;

    /// <summary>
    /// The mercenary tactical operations open to the character, and each one's detail. An
    /// operation keeps the time it was first seen; one gone from the list goes.
    /// </summary>
    public async Task<PollingResult> FetchMercenaryOperationsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiMtoListing>(charId,
            $"https://esi.evetech.net/characters/{charId}/mercenary-tactical-operations", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var listed = r.Data?.Operations ?? [];
        var stored = await db.EsiMercenaryOperations.Where(x => x.CharacterId == charId).ToListAsync(ct);
        var ids    = listed.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        db.EsiMercenaryOperations.RemoveRange(stored.Where(x => !ids.Contains(x.OperationId)));

        var now = DateTimeOffset.UtcNow;
        foreach (var op in listed)
        {
            var row = stored.FirstOrDefault(x => x.OperationId == op.Id);
            // A finished or lapsed operation does not change: read once.
            if (row is { State: "Completed" or "Expired" or "Removed" }) continue;
            var d = await esi.ExecuteAuthAsync<EsiMtoDetail>(charId,
                $"https://esi.evetech.net/characters/{charId}/mercenary-tactical-operations/{Uri.EscapeDataString(op.Id)}", ct);
            if (!d.IsSuccess || d.Data is not { } detail) break;
            if (row is null)
            {
                row = new CharMercenaryOperation { CharacterId = charId, OperationId = op.Id, SeenAt = now };
                db.EsiMercenaryOperations.Add(row);
            }
            row.DenId         = detail.MercenaryDenId;
            row.DungeonTypeId = detail.DungeonTypeId;
            row.State         = detail.State;
            row.Expires       = detail.Expires;
        }
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
