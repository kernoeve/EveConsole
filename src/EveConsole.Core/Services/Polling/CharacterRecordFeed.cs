using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// The slow-changing rest of a character: research, loyalty points, medals, standings, titles, roles and fittings.
/// </summary>
public sealed class CharacterRecordFeed(EsiClient esi)
{
    public async Task<PollingResult> FetchAgentResearchAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiAgentResearch>>(charId,
            $"characters/{charId}/agents_research/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiAgentResearch.Where(a => a.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiAgentResearch.AddRange(r.Data!.Select(a => new AgentResearch
        {
            CharacterId     = charId,
            AgentId         = a.AgentId,
            SkillTypeId     = a.SkillTypeId,
            StartedAt       = a.StartedAt,
            PointsPerDay    = a.PointsPerDay,
            RemainderPoints = a.RemainderPoints,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchLoyaltyPointsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiLoyaltyPoint>>(charId,
            $"characters/{charId}/loyalty/points/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiLoyaltyPoints.Where(l => l.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiLoyaltyPoints.AddRange(r.Data!.Select(l => new LoyaltyPoint
        {
            CharacterId   = charId,
            CorporationId = l.CorporationId,
            Points        = l.LoyaltyPoints,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchMedalsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiMedalData>>(charId,
            $"characters/{charId}/medals/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // Replace all medals for this character on each refresh
        await db.EsiMedals.Where(m => m.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiMedals.AddRange(r.Data!.Select(m => new CharacterMedal
        {
            CharacterId   = charId,
            MedalId       = m.MedalId,
            CorporationId = m.CorporationId,
            IssuerId      = m.IssuerId,
            Date          = m.Date,
            Reason        = m.Reason,
            Status        = m.Status,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchStandingsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiStandingData>>(charId,
            $"characters/{charId}/standings/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiStandings
            .Where(s => s.OwnerId == charId && s.OwnerType == "character")
            .ExecuteDeleteAsync(ct);

        db.EsiStandings.AddRange(r.Data!.Select(s => new StandingEntry
        {
            OwnerId   = charId,
            OwnerType = "character",
            FromId    = s.FromId,
            FromType  = s.FromType,
            Standing  = s.Standing,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchTitlesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiTitleData>>(charId,
            $"characters/{charId}/titles/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiTitles.Where(t => t.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiTitles.AddRange(r.Data!.Select(t => new CharacterTitle
        {
            CharacterId = charId,
            TitleId     = t.TitleId,
            Name        = t.Name,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchRolesAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiRolesData>(charId,
            $"characters/{charId}/roles/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var oldRoles = await db.EsiRoles.Where(rr => rr.CharacterId == charId)
            .Select(rr => rr.Role).ToListAsync(ct);
        await db.EsiRoles.Where(rr => rr.CharacterId == charId).ExecuteDeleteAsync(ct);

        var roles = new List<CharacterRole>();
        AddRoles(roles, charId, r.Data!.Roles,       "role");
        AddRoles(roles, charId, r.Data.RolesAtHq,    "role_at_hq");
        AddRoles(roles, charId, r.Data.RolesAtBase,  "role_at_base");
        AddRoles(roles, charId, r.Data.RolesAtOther, "role_at_other");

        db.EsiRoles.AddRange(roles);
        await db.SaveChangesAsync(ct);

        // When a character's roles change, re-derive corp endpoint access for every corp that
        // polls under this character's token — a lost role starts skipping, a gained one re-opens.
        var newRoles = roles.Select(rr => rr.Role).ToHashSet();
        if (!newRoles.SetEquals(oldRoles))
        {
            var denied = EsiEndpoints.ComputeDeniedCorpEndpoints(newRoles);
            await db.Corporations.Where(c => c.AuthCharacterId == charId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.DeniedEndpoints, denied), ct);
        }
        return PollingResult.From(r);
    }

    private static void AddRoles(List<CharacterRole> list, long charId, List<string>? roles, string roleType)
    {
        if (roles is null) return;
        list.AddRange(roles.Select(role => new CharacterRole
        {
            CharacterId = charId,
            Role        = role,
            RoleType    = roleType,
        }));
    }

    public async Task<PollingResult> FetchFittingsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiFittingData>>(charId,
            $"characters/{charId}/fittings/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // Remove fittings that are no longer present
        var incomingIds = r.Data!.Select(f => f.FittingId).ToHashSet();
        var removedIds  = await db.EsiFittings
            .Where(f => f.CharacterId == charId && !incomingIds.Contains(f.FittingId))
            .Select(f => f.FittingId)
            .ToListAsync(ct);

        if (removedIds.Count > 0)
        {
            await db.EsiFittingItems.Where(i => removedIds.Contains(i.FittingId)).ExecuteDeleteAsync(ct);
            await db.EsiFittings
                .Where(f => f.CharacterId == charId && removedIds.Contains(f.FittingId))
                .ExecuteDeleteAsync(ct);
        }

        // Upsert current fittings
        foreach (var f in r.Data!)
        {
            var existing = await db.EsiFittings
                .FindAsync([charId, f.FittingId], ct);

            if (existing is null)
            {
                db.EsiFittings.Add(new StoredFitting
                {
                    FittingId   = f.FittingId,
                    CharacterId = charId,
                    Name        = f.Name,
                    Description = f.Description,
                    ShipTypeId  = f.ShipTypeId,
                });
            }
            else
            {
                existing.Name        = f.Name;
                existing.Description = f.Description;
                existing.ShipTypeId  = f.ShipTypeId;
            }

            // Replace items for this fitting
            await db.EsiFittingItems.Where(i => i.FittingId == f.FittingId).ExecuteDeleteAsync(ct);
            db.EsiFittingItems.AddRange(f.Items.Select(item => new FittingItem
            {
                FittingId = f.FittingId,
                TypeId    = item.TypeId,
                Flag      = item.Flag,
                Quantity  = item.Quantity,
            }));
        }

        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
