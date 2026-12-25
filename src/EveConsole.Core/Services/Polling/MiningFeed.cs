using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// What characters mined, and what a corporation's refineries saw mined and have scheduled.
/// </summary>
public sealed class MiningFeed(EsiClient esi, AppErrorLogger errorLogger)
{
    public async Task<PollingResult> FetchMiningAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAllPagesAsync<EsiMiningData>(charId,
            $"characters/{charId}/mining/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        // Upsert: ESI only returns ~30 days; older rows are preserved as-is.
        // Quantity on today's entry changes throughout the day as mining continues.
        var existing = await db.EsiMining
            .Where(m => m.CharacterId == charId)
            .ToListAsync(ct);

        var existingMap = existing.ToDictionary(m => (m.Date, m.SolarSystemId, m.TypeId));

        foreach (var m in r.Data!)
        {
            if (existingMap.TryGetValue((m.Date, m.SolarSystemId, m.TypeId), out var row))
                row.Quantity = m.Quantity;
            else
                db.EsiMining.Add(new CharacterMiningEntry
                {
                    CharacterId   = charId,
                    Date          = m.Date,
                    SolarSystemId = m.SolarSystemId,
                    TypeId        = m.TypeId,
                    Quantity      = m.Quantity,
                });
        }

        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    // New API: no /latest/ prefix — use absolute URL so HttpClient.BaseAddress is bypassed.
    private const string NewApiBase = "https://esi.evetech.net/";

    public async Task<PollingResult> FetchCorpMiningExtractionsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // 404 = corp has no active moon extractions (legitimate empty state)
        var r = await esi.ExecuteCorpAllPagesAsync<EsiCorpMiningExtractionEntry>(
            corpId, $"{NewApiBase}corporation/{corpId}/mining/extractions", ct,
            extraHeaders: s_miningHeaders);
        if (r.StatusCode == 404) return new PollingResult(true, 404, null);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpMiningExtractions.Where(e => e.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMiningExtractions.AddRange(r.Data!.Select(e => new CorpMiningExtraction
        {
            CorporationId       = corpId,
            MoonId              = e.MoonId,
            StructureId         = e.StructureId,
            ExtractionStartTime = e.ExtractionStartTime,
            ChunkArrivalTime    = e.ChunkArrivalTime,
            NaturalDecayTime    = e.NaturalDecayTime,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    private static readonly IReadOnlyDictionary<string, string> s_miningHeaders =
        new Dictionary<string, string> { ["X-Compatibility-Date"] = "2026-06-09" };

    public async Task<PollingResult> FetchCorpMiningObserversAndLedgerAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var observersUrl = $"{NewApiBase}corporation/{corpId}/mining/observers";
        var r = await esi.ExecuteCorpAllPagesAsync<EsiCorpMiningObserverEntry>(
            corpId, observersUrl, ct, extraHeaders: s_miningHeaders);
        if (!r.IsSuccess)
        {
            errorLogger.Log("EsiPollingService", "FetchCorpMiningObserversAndLedgerAsync", // NOSONAR - fire-and-forget by design: a log write never holds up the caller, nor waits on a lock its own transaction holds
                $"GET {observersUrl} → HTTP {r.StatusCode}: {r.Error}");
            return PollingResult.From(r);
        }

        var observers = r.Data!.DistinctBy(o => o.ObserverId).ToList();

        // Every ledger is fetched before the database is touched, so the transaction below never
        // waits on ESI. An observer whose ledger fails keeps what is stored for it.
        var ledgers = new List<(long ObserverId, List<CorpMiningLedgerEntry> Days)>();
        foreach (var observer in observers)
        {
            var ledger = await esi.ExecuteCorpAllPagesAsync<EsiCorpMiningLedgerEntry>(
                corpId, $"{NewApiBase}corporation/{corpId}/mining/observers/{observer.ObserverId}", ct,
                extraHeaders: s_miningHeaders);
            if (!ledger.IsSuccess) continue;
            ledgers.Add((observer.ObserverId, MiningLedgerDays(corpId, observer.ObserverId, ledger.Data!)));
        }

        // ⚠️ One transaction: ExecuteDelete commits on its own, and without this a reader could
        // land between an observer's days being deleted and their replacements going in.
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await db.EsiCorpMiningObservers.Where(o => o.CorporationId == corpId).ExecuteDeleteAsync(ct);
        db.EsiCorpMiningObservers.AddRange(observers.Select(o => new CorpMiningObserver
        {
            CorporationId = corpId,
            ObserverId    = o.ObserverId,
            ObserverType  = o.ObserverType,
            LastUpdated   = o.LastUpdated,
        }));

        foreach (var (observerId, days) in ledgers)
            await ReplaceMiningLedgerDaysAsync(db, corpId, observerId, days, ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return PollingResult.From(r);
    }

    /// <summary>
    /// An observer's ledger as ESI sent it, one entry per character, the corp they were in, ore
    /// and day.
    ///
    /// <para>⚠️ ESI's last_updated is a bare date, and the JSON reader makes it midnight in THIS
    /// machine's zone — 06:00 UTC on a machine six hours behind, 22:00 the day before on one two
    /// hours ahead. It is part of the key, so it is taken as that date at 00:00 UTC, the same from
    /// every machine and either side of a clock change.</para>
    ///
    /// <para>A row repeated across pages is the same row, so the larger quantity is kept rather
    /// than the two added.</para>
    /// </summary>
    internal static List<CorpMiningLedgerEntry> MiningLedgerDays(
        long corpId, long observerId, IEnumerable<EsiCorpMiningLedgerEntry> rows) =>
        rows.GroupBy(l => (l.CharacterId, l.RecordedCorporationId, l.TypeId,
                           Day: new DateTimeOffset(l.LastUpdated.Year, l.LastUpdated.Month, l.LastUpdated.Day,
                                                   0, 0, 0, TimeSpan.Zero)))
            .Select(g => new CorpMiningLedgerEntry
            {
                CorporationId         = corpId,
                ObserverId            = observerId,
                CharacterId           = g.Key.CharacterId,
                RecordedCorporationId = g.Key.RecordedCorporationId,
                TypeId                = g.Key.TypeId,
                LastUpdated           = g.Key.Day,
                Quantity              = g.Max(l => l.Quantity),
            })
            .ToList();

    /// <summary>
    /// Replaces the days an observer's ledger covers and keeps every day before them, for the
    /// caller to save. ESI goes back about 90 days, so a day it has stopped sending is history
    /// only this table still holds. From the earliest day it did send, its answer is the whole
    /// truth, and a row stored for one of those days that it no longer lists goes. An empty
    /// ledger replaces nothing.
    /// </summary>
    internal static async Task ReplaceMiningLedgerDaysAsync(
        AppDbContext db, long corpId, long observerId, List<CorpMiningLedgerEntry> days, CancellationToken ct)
    {
        if (days.Count == 0) return;
        var from = days.Min(d => d.LastUpdated);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM "EsiCorpMiningLedgerDays"
            WHERE "CorporationId" = {corpId} AND "ObserverId" = {observerId} AND "LastUpdated" >= {from}
            """, ct);
        db.EsiCorpMiningLedgerDays.AddRange(days);
    }
}
