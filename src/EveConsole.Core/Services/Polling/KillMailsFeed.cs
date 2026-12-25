using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Which kill mails there are. The mails themselves are read by the kill mail service.
/// </summary>
public sealed class KillMailsFeed(EsiClient esi)
{
    public async Task<PollingResult> FetchKillMailsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        // What we already hold, read before paging — see the corporation variant. ⚠️ Nothing here
        // deletes: these two calls exist to DISCOVER killmails, and a killmail already stored is
        // simply not re-added. Stopping the walk early therefore cannot lose history; it only
        // declines to re-download it.
        var existingIds = await db.EsiKillMailRefs
            .Where(k => k.OwnerId == charId && k.OwnerType == "character")
            .Select(k => k.KillMailId)
            .ToHashSetAsync(ct);

        var r = await esi.ExecuteAllPagesAsync<EsiKillMailRef>(charId,
            $"characters/{charId}/killmails/recent/", ct,
            stopAfterPage: page => page.All(k => existingIds.Contains(k.KillMailId)));
        if (!r.IsSuccess) return PollingResult.From(r);

        var newRefs = r.Data!
            .Where(k => !existingIds.Contains(k.KillMailId))
            .Select(k => new KillMailRef
            {
                OwnerId      = charId,
                OwnerType    = "character",
                KillMailId   = k.KillMailId,
                KillMailHash = k.KillMailHash,
            });

        db.EsiKillMailRefs.AddRange(newRefs);
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpKillMailsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // ⚠️ Read what we already hold BEFORE paging, not after. ESI re-offers the corporation's
        // whole killmail history on every poll, newest first, and this ran every five minutes: it
        // downloaded every page, then threw away all but the handful it had not seen. For a
        // corporation with a long history that was the entire rate limit for the route, spent on
        // data already in the database — a steady 429 every cycle, for one corporation, for days.
        var existingIds = await db.EsiKillMailRefs
            .Where(k => k.OwnerId == corpId && k.OwnerType == "corporation")
            .Select(k => k.KillMailId)
            .ToHashSetAsync(ct);

        // Newest first, so a page with nothing new means every page after it is older and older
        // still — all of it already stored. Steady state is one page.
        var r = await esi.ExecuteCorpAllPagesAsync<EsiKillMailRef>(
            corpId, $"corporations/{corpId}/killmails/recent/", ct,
            stopAfterPage: page => page.All(k => existingIds.Contains(k.KillMailId)));
        if (!r.IsSuccess) return PollingResult.From(r);

        db.EsiKillMailRefs.AddRange(r.Data!
            .Where(k => !existingIds.Contains(k.KillMailId))
            .Select(k => new KillMailRef
            {
                OwnerId      = corpId,
                OwnerType    = "corporation",
                KillMailId   = k.KillMailId,
                KillMailHash = k.KillMailHash,
            }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }
}
