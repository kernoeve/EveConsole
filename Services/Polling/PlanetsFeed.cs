using System.Collections.Concurrent;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services.Pi;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Planetary Industry colonies and what is built on each.
/// </summary>
public sealed class PlanetsFeed(EsiClient esi, AppErrorLogger errorLogger, PiService pi)
{
    public async Task<PollingResult> FetchPlanetsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<List<EsiPlanetaryColony>>(charId,
            $"characters/{charId}/planets/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // ⚠️ One transaction: deleting and then inserting outside one leaves a moment with no
        // colonies at all, and the PI tool reading then would show the character with none.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.EsiPlanetaryColonies.Where(p => p.CharacterId == charId).ExecuteDeleteAsync(ct);
        db.EsiPlanetaryColonies.AddRange(r.Data!.DistinctBy(p => p.PlanetId).Select(p => new PlanetaryColony
        {
            CharacterId   = charId,
            PlanetId      = p.PlanetId,
            PlanetType    = p.PlanetType,
            SolarSystemId = p.SolarSystemId,
            LastUpdate    = p.LastUpdate,
            NumPins       = p.NumPins,
            UpgradeLevel  = p.UpgradeLevel,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PollingResult.From(r);
    }

    /// <summary>
    /// Each colony's layout — pins, contents, routes and links — read on every pass.
    ///
    /// <para>⚠️ Every colony, every time: not only those whose last_update on the colony list has
    /// moved. Reading only those left a layout wrong for good whenever one read went wrong — a
    /// cached copy from before the save, stored under the save's date, matched the list ever after
    /// and was never asked for again (2026-10-23: extractors restarted from the game's colony list
    /// still read stopped). Read every pass, anything wrong is put right on the next. It is cheap:
    /// at most six colonies a character every ten minutes, a few percent of the char-industry
    /// allowance it shares with jobs and mining.</para>
    ///
    /// <para>What has not changed is not written again: a layout whose save date is the one stored
    /// and whose ETag is the one last stored only has its read time moved. The first pass after a
    /// start writes each colony once, which also replaces any wrong copy kept from before.</para>
    ///
    /// <para>⚠️ Not for a character whose PI box is clear: they are not in the PI tool, so their
    /// layouts are not wanted. Their colony list is still read — it is one cheap call, and
    /// existed before PI did.</para>
    ///
    /// <para>Each colony is replaced in one transaction (PiLayoutStore), and the tax rates are
    /// then learned again for the character, since a new snapshot can be exactly what an export
    /// in the journal was waiting for.</para>
    /// </summary>
    /// <summary>How long after a colony's save a layout made before it is taken for a stale
    /// cached copy (FetchPlanetLayoutsAsync). ESI caches a layout for ten minutes.</summary>
    private static readonly TimeSpan StaleLayoutWindow = TimeSpan.FromMinutes(30);

    /// <summary>The ETag of the layout last stored for each colony, (character, planet): what lets
    /// a pass leave an unchanged layout as it is. Kept in memory only, so a start writes each once.</summary>
    private readonly ConcurrentDictionary<(long, int), string> _layoutETags = new();

    public async Task<PollingResult> FetchPlanetLayoutsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        if (!await EveConsole.Services.Pi.PiCharacters.IsOnAsync(db, charId, ct))
            return new PollingResult(true, 200);

        var colonies = await db.EsiPlanetaryColonies.AsNoTracking()
            .Where(c => c.CharacterId == charId).ToListAsync(ct);
        var stored = await db.EsiPlanetaryLayouts.AsNoTracking()
            .Where(l => l.CharacterId == charId).ToListAsync(ct);

        // A colony given up in the game: its layout goes too.
        var current = colonies.Select(c => c.PlanetId).ToHashSet();
        foreach (var gone in stored.Where(l => !current.Contains(l.PlanetId)))
            await EveConsole.Services.Pi.PiLayoutStore.DeleteAsync(db, charId, gone.PlanetId, ct);

        // Compared in memory: ⚠️ DateTimeOffset comparisons do not translate on SQLite.
        var storedAt = stored.ToDictionary(l => l.PlanetId, l => l.LastUpdate);
        var due = colonies;

        PollingResult? last = null;
        if (due.Count > 0)
        {
            var sd = await pi.StaticDataAsync(ct);
            foreach (var colony in due)
            {
                ct.ThrowIfCancellationRequested();
                var r = await esi.ExecuteAuthAsync<EsiPlanetLayout>(charId,
                    $"characters/{charId}/planets/{colony.PlanetId}/", ct);
                last = PollingResult.From(r);
                // The rest wait for the next cycle: a failure here is ESI's, and asking again at
                // once for the next colony would only spend more of the error budget.
                if (!r.IsSuccess || r.Data is null) break;

                // ⚠️ A layout ESI made before the colony's last save is the colony as it was:
                // the list and the layout are cached apart, so a list read just after the owner
                // reset the extractors can name the new save while the layout still answers with
                // the old one. Stored under the new date, it was never read again — stopped
                // extractors and full storage the owner had already dealt with, until they next
                // looked at the planet. Left due, it is read again when the cached copy expires.
                // Only for a recent save: well past one, no cached copy can predate it, and a
                // layout is never held back for good.
                if (r.LastModified is { } made && made < colony.LastUpdate
                    && DateTimeOffset.UtcNow - colony.LastUpdate < StaleLayoutWindow)
                {
                    errorLogger.Warn(nameof(EsiPollingService), $"PI layout for {charId}",
                        $"Planet {colony.PlanetId}: ESI answered with a layout made {made:u}, before the colony was saved at "
                        + $"{colony.LastUpdate:u}. Not stored; read again on the next pass.");
                    continue;
                }

                // Unchanged since it was stored: only the read time moves.
                var layoutKey = (charId, colony.PlanetId);
                if (r.ETag is { Length: > 0 } tag && _layoutETags.TryGetValue(layoutKey, out var storedTag) && storedTag == tag
                    && storedAt.TryGetValue(colony.PlanetId, out var storedUpdate) && storedUpdate == colony.LastUpdate)
                {
                    var readAt = DateTimeOffset.UtcNow;
                    await db.EsiPlanetaryLayouts
                        .Where(l => l.CharacterId == charId && l.PlanetId == colony.PlanetId)
                        .ExecuteUpdateAsync(u => u.SetProperty(l => l.FetchedAt, readAt), ct);
                    continue;
                }

                await EveConsole.Services.Pi.PiLayoutStore.ReplaceAsync(db, colony, r.Data, sd,
                    DateTimeOffset.UtcNow, ct);
                if (r.ETag is { Length: > 0 } stored2) _layoutETags[layoutKey] = stored2;
                else                                    _layoutETags.TryRemove(layoutKey, out _);
            }
        }

        // Best effort: a fault in learning a tax rate is not a failed poll.
        try
        {
            var sd = await pi.StaticDataAsync(ct);
            await EveConsole.Services.Pi.PiTaxLearning.LearnAsync(db, charId, sd, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(EsiPollingService), $"PI tax learning for {charId}", ex);
        }

        return last ?? new PollingResult(true, 200);
    }
}
