using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// A corporation's people: members, when they were last seen, roles and titles; and its medals and standings.
/// </summary>
public sealed class CorporationFeed(EsiClient esi)
{
    public async Task<PollingResult> FetchCorpStandingsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiStandingData>(
            corpId, $"corporations/{corpId}/standings/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiStandings
            .Where(s => s.OwnerId == corpId && s.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiStandings.AddRange(r.Data!.Select(s => new StandingEntry
        {
            OwnerId   = corpId,
            OwnerType = "corporation",
            FromId    = s.FromId,
            FromType  = s.FromType,
            Standing  = s.Standing,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpMembersAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<List<long>>(
            corpId, $"corporations/{corpId}/members/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpMembers.Where(m => m.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMembers.AddRange(r.Data!.Select(charId => new CorpMember
        {
            CorporationId = corpId,
            CharacterId   = charId,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    /// <summary>
    /// Corp member tracking. Stores the current values, and — because ESI only ever reports
    /// the LAST logon rather than a history — also appends a row to EsiCorpMemberSessions
    /// whenever a member's logon timestamp differs from the one already recorded. That is
    /// the only way to build the dated login history that per-month reporting needs; it is
    /// necessarily forward-only and cannot reconstruct months that predate it, and a member
    /// who logs in and out again between two polls is missed entirely.
    /// </summary>
    public async Task<PollingResult> FetchCorpMemberTrackingAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<List<EsiMemberTrackingEntry>>(
            corpId, $"corporations/{corpId}/membertracking/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var now      = DateTimeOffset.UtcNow;
        var existing = await db.EsiCorpMemberTracking
            .Where(t => t.CorporationId == corpId)
            .ToDictionaryAsync(t => t.CharacterId, ct);

        // Logons already recorded, so a re-poll cannot insert the same one twice.
        var knownLogons = (await db.EsiCorpMemberSessions
                .Where(s => s.CorporationId == corpId)
                .Select(s => new { s.CharacterId, s.LogonDate })
                .ToListAsync(ct))
            .Select(s => (s.CharacterId, s.LogonDate))
            .ToHashSet();

        foreach (var m in r.Data!)
        {
            if (!existing.TryGetValue(m.CharacterId, out var row))
            {
                row = new CorpMemberTracking { CorporationId = corpId, CharacterId = m.CharacterId };
                db.EsiCorpMemberTracking.Add(row);
                existing[m.CharacterId] = row;
            }

            row.StartDate  = m.StartDate;
            row.LogonDate  = m.LogonDate;
            row.LogoffDate = m.LogoffDate;
            row.LocationId = m.LocationId;
            row.ShipTypeId = m.ShipTypeId;
            row.BaseId     = m.BaseId;
            row.UpdatedAt  = now;

            if (m.LogonDate is { } logon && knownLogons.Add((m.CharacterId, logon)))
                db.EsiCorpMemberSessions.Add(new CorpMemberSession
                {
                    CorporationId = corpId,
                    CharacterId   = m.CharacterId,
                    LogonDate     = logon,
                    LogoffDate    = m.LogoffDate,
                    LocationId    = m.LocationId,
                    ShipTypeId    = m.ShipTypeId,
                    RecordedAt    = now,
                });
        }

        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpRolesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<List<EsiCorpRoleEntry>>(
            corpId, $"corporations/{corpId}/roles/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpMemberRoles.Where(rr => rr.CorporationId == corpId).ExecuteDeleteAsync(ct);

        var rows = new List<CorpMemberRole>();
        foreach (var entry in r.Data!)
        {
            void Add(List<string>? roles, string roleType)
            {
                if (roles is null) return;
                rows.AddRange(roles.Select(role => new CorpMemberRole
                {
                    CorporationId = corpId,
                    CharacterId   = entry.CharacterId,
                    Role          = role,
                    RoleType      = roleType,
                }));
            }
            Add(entry.Roles,          "role");
            Add(entry.RolesAtHq,      "role_at_hq");
            Add(entry.RolesAtBase,    "role_at_base");
            Add(entry.RolesAtOther,   "role_at_other");
        }

        db.EsiCorpMemberRoles.AddRange(rows);
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpTitlesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<List<EsiCorpTitleEntry>>(
            corpId, $"corporations/{corpId}/titles/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpTitles.Where(t => t.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpTitles.AddRange(r.Data!.Select(t => new CorpTitle
        {
            CorporationId = corpId,
            TitleId       = t.TitleId,
            Name          = t.Name,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpMedalsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAllPagesAsync<EsiCorpMedalEntry>(
            corpId, $"corporations/{corpId}/medals/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpMedals.Where(m => m.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMedals.AddRange(r.Data!.Select(m => new CorpMedal
        {
            CorporationId = corpId,
            MedalId       = m.MedalId,
            Title         = m.Title,
            Description   = m.Description,
            CreatorId     = m.CreatorId,
            CreatedAt     = m.CreatedAt,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
