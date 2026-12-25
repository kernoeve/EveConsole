using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Who is online, where they are and what they fly: the fast lane.
/// </summary>
public sealed class SessionFeed(EsiClient esi, PollingState state)
{
    // Current online / location / ship per character, stored in CharacterStatuses.
    // Unlike the other endpoints these overwrite rather than accumulate — only the
    // present state matters. Location and ship are skipped while a character is
    // offline, which is what keeps the call volume reasonable at a five-second cadence.

    private static async Task<CharacterStatus> GetOrCreateStatusAsync(
        AppDbContext db, long charId, CancellationToken ct)
    {
        var status = await db.CharacterStatuses.FindAsync([charId], ct);
        if (status is null)
        {
            status = new CharacterStatus { CharacterId = charId };
            db.CharacterStatuses.Add(status);
        }
        return status;
    }

    /// <summary>
    /// How stale a "checked at" stamp may get before it is written for its own sake.
    ///
    /// <para>⚠️ These three endpoints poll every few seconds and the answer is the same almost
    /// every time — a character sits in one system, in one ship, logged in. The row was written
    /// anyway, because the stamp was set to UtcNow unconditionally and EF then saw a modified
    /// entity every pass. With five characters online that is roughly 1.3 writes a second and
    /// 110,000 a day, each one taking the exclusive write lock to record that nothing happened.
    /// </para>
    ///
    /// <para>The stamp cannot simply stop being written: consumers tell live data from stale by
    /// it, so a character parked for an hour would read as an hour out of date. Writing it only
    /// when it has drifted this far keeps freshness accurate to within the window, and errs
    /// toward looking staler than it is rather than fresher.</para>
    /// </summary>
    private static readonly TimeSpan StampWriteEvery = TimeSpan.FromMinutes(5);

    /// <summary>True when the stamp is old enough to be worth a write on its own. Null counts as
    /// due, which is what makes a newly created status row save immediately.</summary>
    private static bool StampDue(DateTimeOffset? checkedAt) =>
        checkedAt is null || DateTimeOffset.UtcNow - checkedAt.Value >= StampWriteEvery;

    public async Task<PollingResult> FetchOnlineAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<EsiCharacterOnline>(charId,
            $"characters/{charId}/online/", ct);
        if (!r.IsSuccess || r.Data is null) return PollingResult.From(r);

        var status = await GetOrCreateStatusAsync(db, charId, ct);

        // Written only when something actually moved, or when the stamp has drifted — see
        // StampWriteEvery. Online state is the same on the overwhelming majority of passes.
        var changed = status.Online     != r.Data.Online
                   || status.LastLogin  != r.Data.LastLogin
                   || status.LastLogout != r.Data.LastLogout
                   || status.LoginCount != r.Data.Logins;

        if (changed || StampDue(status.OnlineCheckedAt))
        {
            status.Online          = r.Data.Online;
            status.LastLogin       = r.Data.LastLogin;
            status.LastLogout      = r.Data.LastLogout;
            status.LoginCount      = r.Data.Logins;
            status.OnlineCheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        // ⚠️ Everything below runs whether or not the row was written. It is in-memory state that
        // decides which endpoints run next, and skipping it on an unchanged pass would stop
        // location and ship polling for a character who is still online.
        // Cached so the endpoint loop can skip location/ship without a DB read.
        var wasOnline = state.Online.TryGetValue(charId, out var prev) && prev;
        state.Online[charId] = r.Data.Online;

        // Location and ship are deliberately NOT cleared on logout. Last-known
        // position is the whole point for cross-alt planning ("which of my
        // characters is nearest system X"), which has to work for logged-off alts.
        // Consumers distinguish live from stale via Online and LocationCheckedAt.

        // On the online→offline transition, drop the once-per-run guard so location
        // and ship are read one final time. ESI still answers both while offline, and
        // the last in-session poll could be a whole interval — and several jumps —
        // out of date, so this captures where they actually logged off.
        if (wasOnline && !r.Data.Online)
        {
            state.OfflineFixTaken.TryRemove((charId, "char.location"), out _);
            state.OfflineFixTaken.TryRemove((charId, "char.ship"), out _);
        }

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchLocationAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var status = await GetOrCreateStatusAsync(db, charId, ct);

        var r = await esi.ExecuteAuthAsync<EsiCharacterLocation>(charId,
            $"characters/{charId}/location/", ct);
        if (!r.IsSuccess || r.Data is null) return PollingResult.From(r);

        // A docked character reports the same three values every ten seconds; only a jump or a
        // dock changes any of them. See StampWriteEvery.
        var changed = status.SolarSystemId != r.Data.SolarSystemId
                   || status.StationId     != r.Data.StationId
                   || status.StructureId   != r.Data.StructureId;

        if (changed || StampDue(status.LocationCheckedAt))
        {
            // Docked last time, in space now: an undock, recorded before the docked location is
            // overwritten, because what it left is the fact worth keeping. The row persists, so
            // this holds across a restart too; a character never polled has null ids and is not
            // "docked", so a first poll cannot manufacture one.
            if (status.IsDocked && r.Data.StationId is null && r.Data.StructureId is null)
            {
                status.UndockedAt         = DateTimeOffset.UtcNow;
                status.UndockedFromId     = status.StructureId ?? status.StationId;
                status.UndockedSystemId   = status.SolarSystemId;
                // The ship they left in, as of the ship poll's last word: what the Ship Undocks
                // alarm judges, so a later change of ship cannot re-judge this undock.
                status.UndockedShipTypeId = status.ShipTypeId;
                status.UndockedShipItemId = status.ShipItemId;
                status.UndockedShipName   = status.ShipName;
                state.UndockSeen[charId]       = true;
                state.MoveSeen[charId]         = true;
            }

            // A change of system is travel, whatever carried them; where from is kept so the
            // stargate map can say whether a gate could have.
            if (status.SolarSystemId is { } previous && previous != r.Data.SolarSystemId)
            {
                status.SystemChangedAt  = DateTimeOffset.UtcNow;
                status.PreviousSystemId = previous;
                state.MoveSeen[charId]       = true;
            }

            status.SolarSystemId     = r.Data.SolarSystemId;
            status.StationId         = r.Data.StationId;
            status.StructureId       = r.Data.StructureId;
            status.LocationCheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchShipAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var status = await GetOrCreateStatusAsync(db, charId, ct);

        var r = await esi.ExecuteAuthAsync<EsiCharacterShip>(charId,
            $"characters/{charId}/ship/", ct);
        if (!r.IsSuccess || r.Data is null) return PollingResult.From(r);

        // The ship only changes when the character boards another one. See StampWriteEvery.
        var changed = status.ShipTypeId != r.Data.ShipTypeId
                   || status.ShipItemId != r.Data.ShipItemId
                   || status.ShipName   != r.Data.ShipName;

        if (changed || StampDue(status.ShipCheckedAt))
        {
            status.ShipTypeId    = r.Data.ShipTypeId;
            status.ShipItemId    = r.Data.ShipItemId;
            status.ShipName      = r.Data.ShipName;
            status.ShipCheckedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return PollingResult.From(r);
    }
}
