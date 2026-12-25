using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services.Polling;

/// <summary>
/// Wallet balances, journals and transactions, a character's and a corporation's, and what its divisions are called.
/// </summary>
public sealed class WalletFeed(EsiClient esi, AssetActivity assetActivity)
{
    public async Task<PollingResult> FetchWalletBalanceAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteAuthAsync<double>(charId, $"characters/{charId}/wallet/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        var existing = await db.EsiWalletBalances.FindAsync([charId, "character", 0], ct);
        if (existing is null)
        {
            db.EsiWalletBalances.Add(new CharacterWalletBalance
            {
                OwnerId   = charId,
                OwnerType = "character",
                Division  = 0,
                Balance   = (decimal)r.Data,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.Balance   = (decimal)r.Data;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    // The fast "stop at the first already-stored page" catch-up assumes our stored history is
    // contiguous. A poll interrupted mid-way (error / rate-limit / shutdown) can break that
    // assumption and leave a hole that a later fast catch-up would skip forever. These markers make
    // the fetch re-page the whole ESI window until one full pass completes cleanly.

    private static async Task<bool> IsBackfillCompleteAsync(
        AppDbContext db, long ownerId, string ownerType, string kind, int division, CancellationToken ct)
        => await db.WalletBackfillStates.AsNoTracking().AnyAsync(
            s => s.OwnerId == ownerId && s.OwnerType == ownerType && s.Kind == kind
              && s.Division == division && s.Complete, ct);

    private static async Task SetBackfillCompleteAsync(
        AppDbContext db, long ownerId, string ownerType, string kind, int division, bool complete, CancellationToken ct)
    {
        var row = await db.WalletBackfillStates.FirstOrDefaultAsync(
            s => s.OwnerId == ownerId && s.OwnerType == ownerType && s.Kind == kind && s.Division == division, ct);
        if (row is null)
            db.WalletBackfillStates.Add(new WalletBackfillState
            {
                OwnerId = ownerId, OwnerType = ownerType, Kind = kind, Division = division, Complete = complete,
            });
        else
            row.Complete = complete;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    public async Task<PollingResult> FetchWalletJournalAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        // Fetch page-by-page. Once a clean full pass is confirmed we stop at the first all-stored
        // page (fast catch-up); until then (first run / after an interruption) we page the whole
        // window so any hole left by a partial poll is filled.
        var existingIds = await db.EsiWalletJournal
            .Where(w => w.OwnerId == charId && w.OwnerType == "character")
            .Select(w => w.EsiId)
            .ToHashSetAsync(ct);

        bool fullScan   = !await IsBackfillCompleteAsync(db, charId, "character", "journal", 0, ct);
        bool interrupted = false, reachedEnd = false;
        PollingResult? lastResult = null;

        for (int page = 1; ; page++)
        {
            ct.ThrowIfCancellationRequested();
            var r = await esi.ExecuteAuthAsync<List<EsiWalletJournalEntry>>(
                charId, $"characters/{charId}/wallet/journal/", ct, page: page);
            lastResult = PollingResult.From(r);
            if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
            if (r.Data.Count == 0) { reachedEnd = true; break; }

            // ⚠️ Once per id. ESI can send the same entry twice in one page, and two objects with
            // one key cannot be added to the same save: it threw, nothing from the page was kept,
            // and the next poll met the same page again — the character's wallet never filled
            // (issue #153). The corporation fetches below have always done this.
            var newEntries = r.Data
                .DistinctBy(e => e.Id)
                .Where(e => !existingIds.Contains(e.Id))
                .Select(e => new WalletJournalEntry
                {
                    EsiId          = e.Id,
                    OwnerId        = charId,
                    OwnerType      = "character",
                    Date           = e.Date,
                    RefType        = e.RefType,
                    FirstPartyId   = e.FirstPartyId,
                    SecondPartyId  = e.SecondPartyId,
                    Amount         = (decimal)(e.Amount ?? 0),
                    Balance        = (decimal)(e.Balance ?? 0),
                    Description    = e.Description,
                    Reason         = e.Reason,
                    Tax            = e.Tax.HasValue ? (decimal)e.Tax.Value : null,
                    TaxReceiverId  = e.TaxReceiverId,
                    ContextId      = e.ContextId,
                    ContextIdType  = e.ContextIdType,
                })
                .ToList();

            if (newEntries.Count > 0)
            {
                db.EsiWalletJournal.AddRange(newEntries);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                foreach (var e in newEntries) existingIds.Add(e.EsiId);
            }

            // Fast catch-up (only once fully backfilled): all entries on this page already stored,
            // so everything older is stored too.
            if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }

            // Reached the last page ESI has.
            if (page >= r.TotalPages) { reachedEnd = true; break; }
        }

        if (interrupted)
            await SetBackfillCompleteAsync(db, charId, "character", "journal", 0, false, ct);
        else if (reachedEnd && fullScan)
            await SetBackfillCompleteAsync(db, charId, "character", "journal", 0, true, ct);

        return lastResult ?? new PollingResult(true, 200);
    }

    public async Task<PollingResult> FetchWalletTransactionsAsync(long charId, AppDbContext db, CancellationToken ct)
    {
        // ESI wallet/transactions uses from_id cursor pagination (not X-Pages).
        // Each call returns at most 2500 entries ordered newest-first.
        // Cursor backwards by passing from_id = oldest transaction ID in the last batch.
        var existingIds = await db.EsiWalletTransactions
            .Where(w => w.OwnerId == charId && w.OwnerType == "character")
            .Select(w => w.TransactionId)
            .ToHashSetAsync(ct);

        bool fullScan   = !await IsBackfillCompleteAsync(db, charId, "character", "transactions", 0, ct);
        bool interrupted = false, reachedEnd = false;
        PollingResult? lastResult = null;
        long? fromId = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var path = fromId.HasValue
                ? $"characters/{charId}/wallet/transactions/?from_id={fromId.Value}"
                : $"characters/{charId}/wallet/transactions/";

            var r = await esi.ExecuteAuthAsync<List<EsiWalletTransaction>>(charId, path, ct);
            lastResult = PollingResult.From(r);
            if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
            if (r.Data.Count == 0) { reachedEnd = true; break; }

            // ⚠️ Once per id, as the journal above (issue #153): the most active trader's market
            // transactions never loaded, because one page carried a transaction twice.
            var newEntries = r.Data
                .DistinctBy(t => t.TransactionId)
                .Where(t => !existingIds.Contains(t.TransactionId))
                .Select(t => new WalletTransaction
                {
                    TransactionId = t.TransactionId,
                    OwnerId       = charId,
                    OwnerType     = "character",
                    Date          = t.Date,
                    ClientId      = t.ClientId,
                    LocationId    = t.LocationId,
                    Quantity      = t.Quantity,
                    TypeId        = t.TypeId,
                    UnitPrice     = (decimal)t.UnitPrice,
                    IsBuy         = t.IsBuy,
                    IsPersonal    = t.IsPersonal,
                    JournalRefId  = t.JournalRefId,
                })
                .ToList();

            if (newEntries.Count > 0)
            {
                db.EsiWalletTransactions.AddRange(newEntries);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                foreach (var e in newEntries) existingIds.Add(e.TransactionId);
            }

            // < 2500 means we've reached the end of ESI's window — a natural stop for any pass.
            if (r.Data.Count < 2500) { reachedEnd = true; break; }
            // Fast catch-up (only once fully backfilled): caught up with stored data.
            if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }

            fromId = r.Data.Min(t => t.TransactionId);
        }

        if (interrupted)
            await SetBackfillCompleteAsync(db, charId, "character", "transactions", 0, false, ct);
        else if (reachedEnd && fullScan)
            await SetBackfillCompleteAsync(db, charId, "character", "transactions", 0, true, ct);

        // An order closed, or something bought: into the assets now. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return lastResult ?? new PollingResult(true, 200);
    }

    public async Task<PollingResult> FetchCorpWalletBalancesAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<List<EsiCorpWalletBalance>>(
            corpId, $"corporations/{corpId}/wallets/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiWalletBalances
            .Where(b => b.OwnerId == corpId && b.OwnerType == "corporation")
            .ExecuteDeleteAsync(ct);

        db.EsiWalletBalances.AddRange(r.Data!.Select(b => new CharacterWalletBalance
        {
            OwnerId   = corpId,
            OwnerType = "corporation",
            Division  = b.Division,
            Balance   = (decimal)b.Balance,
            UpdatedAt = DateTimeOffset.UtcNow,
        }));
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpDivisionsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        var r = await esi.ExecuteCorpAuthAsync<EsiCorpDivisionsResponse>(
            corpId, $"corporations/{corpId}/divisions/", ct);
        if (!r.IsSuccess) return PollingResult.From(r);

        await db.EsiCorpDivisions
            .Where(d => d.CorporationId == corpId)
            .ExecuteDeleteAsync(ct);

        var entries = new List<CorpDivision>();
        foreach (var w in r.Data!.Wallet ?? [])
            entries.Add(new CorpDivision { CorporationId = corpId, Division = w.Division, DivisionType = "wallet", Name = w.Name ?? "" });
        foreach (var h in r.Data.Hangar ?? [])
            entries.Add(new CorpDivision { CorporationId = corpId, Division = h.Division, DivisionType = "hangar", Name = h.Name ?? "" });

        db.EsiCorpDivisions.AddRange(entries);
        await db.SaveChangesAsync(ct);
        return PollingResult.From(r);
    }

    public async Task<PollingResult> FetchCorpWalletJournalAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // ESI IDs are unique per corp across divisions; load once and share.
        // Query all corp journal IDs up front to prevent change-tracker conflicts on the shared PK.
        var existingIds = await db.EsiWalletJournal
            .Where(e => e.OwnerId == corpId && e.OwnerType == "corporation")
            .Select(e => e.EsiId)
            .ToHashSetAsync(ct);

        PollingResult? lastResult = null;

        for (int division = 1; division <= 7; division++)
        {
            bool fullScan   = !await IsBackfillCompleteAsync(db, corpId, "corporation", "journal", division, ct);
            bool interrupted = false, reachedEnd = false;

            for (int page = 1; ; page++)
            {
                ct.ThrowIfCancellationRequested();
                var r = await esi.ExecuteCorpAuthAsync<List<EsiWalletJournalEntry>>(
                    corpId, $"corporations/{corpId}/wallets/{division}/journal/", ct, page: page);
                lastResult = PollingResult.From(r);
                if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
                if (r.Data.Count == 0) { reachedEnd = true; break; }

                var newEntries = r.Data
                    .DistinctBy(e => e.Id)
                    .Where(e => !existingIds.Contains(e.Id))
                    .Select(e => new WalletJournalEntry
                    {
                        EsiId          = e.Id,
                        OwnerId        = corpId,
                        OwnerType      = "corporation",
                        Division       = division,
                        Date           = e.Date,
                        RefType        = e.RefType,
                        FirstPartyId   = e.FirstPartyId,
                        SecondPartyId  = e.SecondPartyId,
                        Amount         = (decimal)(e.Amount ?? 0),
                        Balance        = (decimal)(e.Balance ?? 0),
                        Description    = e.Description,
                        Reason         = e.Reason,
                        Tax            = e.Tax.HasValue ? (decimal)e.Tax.Value : null,
                        TaxReceiverId  = e.TaxReceiverId,
                        ContextId      = e.ContextId,
                        ContextIdType  = e.ContextIdType,
                    })
                    .ToList();

                if (newEntries.Count > 0)
                {
                    db.EsiWalletJournal.AddRange(newEntries);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    foreach (var e in newEntries) existingIds.Add(e.EsiId);
                }

                if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }
                if (page >= r.TotalPages) { reachedEnd = true; break; }
            }

            if (interrupted)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "journal", division, false, ct);
            else if (reachedEnd && fullScan)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "journal", division, true, ct);
        }

        return lastResult ?? new PollingResult(true, 200);
    }

    public async Task<PollingResult> FetchCorpWalletTransactionsAsync(long corpId, AppDbContext db, CancellationToken ct)
    {
        // Corp wallet transactions use from_id cursor pagination per division, same as character.
        var existingIds = await db.EsiWalletTransactions
            .Where(t => t.OwnerId == corpId && t.OwnerType == "corporation")
            .Select(t => t.TransactionId)
            .ToHashSetAsync(ct);

        PollingResult? lastResult = null;

        for (int division = 1; division <= 7; division++)
        {
            bool fullScan   = !await IsBackfillCompleteAsync(db, corpId, "corporation", "transactions", division, ct);
            bool interrupted = false, reachedEnd = false;
            long? fromId = null;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var path = fromId.HasValue
                    ? $"corporations/{corpId}/wallets/{division}/transactions/?from_id={fromId.Value}"
                    : $"corporations/{corpId}/wallets/{division}/transactions/";

                var r = await esi.ExecuteCorpAuthAsync<List<EsiWalletTransaction>>(corpId, path, ct);
                lastResult = PollingResult.From(r);
                if (!r.IsSuccess || r.Data is null) { interrupted = true; break; }
                if (r.Data.Count == 0) { reachedEnd = true; break; }

                var newEntries = r.Data
                    .DistinctBy(t => t.TransactionId)
                    .Where(t => !existingIds.Contains(t.TransactionId))
                    .Select(t => new WalletTransaction
                    {
                        TransactionId = t.TransactionId,
                        OwnerId       = corpId,
                        OwnerType     = "corporation",
                        Division      = division,
                        Date          = t.Date,
                        ClientId      = t.ClientId,
                        LocationId    = t.LocationId,
                        Quantity      = t.Quantity,
                        TypeId        = t.TypeId,
                        UnitPrice     = (decimal)t.UnitPrice,
                        IsBuy         = t.IsBuy,
                        IsPersonal    = t.IsPersonal,
                        JournalRefId  = t.JournalRefId,
                    })
                    .ToList();

                if (newEntries.Count > 0)
                {
                    db.EsiWalletTransactions.AddRange(newEntries);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    foreach (var e in newEntries) existingIds.Add(e.TransactionId);
                }

                if (r.Data.Count < 2500) { reachedEnd = true; break; }
                if (!fullScan && newEntries.Count == 0) { reachedEnd = true; break; }

                fromId = r.Data.Min(t => t.TransactionId);
            }

            if (interrupted)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "transactions", division, false, ct);
            else if (reachedEnd && fullScan)
                await SetBackfillCompleteAsync(db, corpId, "corporation", "transactions", division, true, ct);
        }

        // An order closed, or something bought: into the assets now. See AssetActivity.
        await assetActivity.RefreshAsync(ct);

        return lastResult ?? new PollingResult(true, 200);
    }
}
