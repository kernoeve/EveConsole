using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Services;

/// <summary>An open contract, once however many of the user's characters and corporations see it.</summary>
public sealed record LiveContract(
    int ContractId, long IssuerId, long IssuerCorporationId, bool ForCorporation, long? AssigneeId, DateTimeOffset DateIssued, DateTimeOffset? DateExpired);

/// <summary>The Overview's activity: what was traded and done since a moment, and what is open now.</summary>
public sealed record OverviewActivity(
    decimal Sold, int Sales, decimal Bought, int Purchases, int SellOrders, decimal SellOrdersIsk, int BuyOrders, decimal BuyOrdersIsk,
    int Contracts, int JobsRunning, int JobsDelivered, int Kills, int Losses);

/// <summary>The figures and the alerts of the Overview.</summary>
/// <remarks>
/// Owners are pairs of "character" or "corporation" and an id. Each group of them is one query, not one each: run one after
/// another, thirty-odd owners took seconds on a database busy with everything else the app reads as it starts.
/// </remarks>
public sealed class OverviewData(IDbContextFactory<AppDbContext> dbFactory)
{
    // ── Owners ────────────────────────────────────────────────────────────────

    /// <summary>Whose figures the Overview adds up: characters still signed in, and personal corporations.</summary>
    public async Task<(List<long> Characters, List<long> Corporations)> OwnersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var characters   = await db.Characters.AsNoTracking().Where(c => c.RefreshToken != "").Select(c => c.Id).ToListAsync(ct).ConfigureAwait(false);
        var corporations = await db.Corporations.AsNoTracking().Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync(ct).ConfigureAwait(false);
        return (characters, corporations);
    }

    /// <summary>Those characters' names, by id.</summary>
    public async Task<List<(long Id, string Name)>> CharactersAsync(List<long> ids, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var found = await db.Characters.AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Name }).ToListAsync(ct).ConfigureAwait(false);
        return [.. found.Select(c => (c.Id, c.Name))];
    }

    private static (List<long> Characters, List<long> Corporations) OwnerIds(List<(string Type, long Id)> owners) =>
        ([.. owners.Where(o => o.Type == "character").Select(o => o.Id)],
         [.. owners.Where(o => o.Type == "corporation").Select(o => o.Id)]);

    /// <summary>A WHERE condition matching any of the owners, for raw SQL. Only ever our own owner ids, written in as
    /// numbers; the two owner types are this class's own constants.</summary>
    private static string OwnersSql(List<(string Type, long Id)> owners)
    {
        var (characters, corporations) = OwnerIds(owners);
        var parts = new List<string>();
        if (characters.Count > 0)   parts.Add($"(\"OwnerType\" = 'character' AND \"OwnerId\" IN ({string.Join(",", characters)}))");
        if (corporations.Count > 0) parts.Add($"(\"OwnerType\" = 'corporation' AND \"OwnerId\" IN ({string.Join(",", corporations)}))");
        return parts.Count == 0 ? "FALSE" : string.Join(" OR ", parts);
    }

    // ── Activity ──────────────────────────────────────────────────────────────

    /// <summary>All of the activity, for these owners. For none, every figure is zero and nothing is read.</summary>
    /// <remarks>
    /// ⚠️ Every transaction, with nothing filtered out. This and the income pie both print a figure called "Market Sales",
    /// and two different numbers under one name is a defect however well each is justified on its own. The pie reads the
    /// wallet journal, which records what the wallet received and knows nothing about any marking done elsewhere in the
    /// app; this reads the transaction log, which is the same events from the other side. Left alone they agree to the
    /// ISK — measured per owner across 7, 30, 90 and 180 day windows. Sales the Sales Tracker has marked "not for profit"
    /// used to be subtracted here: that is a profit question, and this is not a profit figure.
    /// </remarks>
    /// <param name="step">Told what is being read, as it comes to it.</param>
    public async Task<OverviewActivity> ActivityAsync(
        List<(string Type, long Id)> owners, DateTimeOffset since, Action<string>? step = null, CancellationToken ct = default)
    {
        if (owners.Count == 0) return new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        step?.Invoke(OverviewText.StepMarketTransactions);
        var (sold, sales, bought, purchases) = await TradingAsync(owners, since, ct).ConfigureAwait(false);

        step?.Invoke(OverviewText.StepMarketOrders);
        var orders = (await OpenOrdersAsync(owners, ct).ConfigureAwait(false)).ToLookup(o => o.IsBuy);

        step?.Invoke(OverviewText.StepContracts);
        var contracts = await OutstandingContractsAsync(owners, ct).ConfigureAwait(false);

        step?.Invoke(OverviewText.StepIndustryJobs);
        var jobs = await JobsAsync(owners, ct).ConfigureAwait(false);

        step?.Invoke(OverviewText.StepKillsLosses);
        var characters = OwnerIds(owners).Characters;
        var (kills, losses) = characters.Count > 0 ? await KillsAsync(characters, since, ct).ConfigureAwait(false) : (0, 0);

        return new(sold, sales, bought, purchases,
            orders[false].Count(), orders[false].Sum(o => o.Price * o.VolRemain), orders[true].Count(), orders[true].Sum(o => o.Price * o.VolRemain),
            contracts, jobs.Count(j => j.Status == "active"), jobs.Count(j => j.Status == "delivered" && j.Completed >= since), kills, losses);
    }

    private sealed class TradingTotals
    {
        public double SellTotal { get; set; }
        public int    SellCount { get; set; }
        public double BuyTotal  { get; set; }
        public int    BuyCount  { get; set; }
    }

    /// <summary>What was sold and bought on the market since a moment.</summary>
    public async Task<(decimal Sold, int Sales, decimal Bought, int Purchases)> TradingAsync(
        List<(string Type, long Id)> owners, DateTimeOffset since, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
#pragma warning disable EF1002, EF1003
        var s = await db.Database.SqlQueryRaw<TradingTotals>(
            $"""
            SELECT
                COALESCE(SUM(CASE WHEN "IsBuy" = FALSE THEN "Quantity" * CAST("UnitPrice" AS DOUBLE PRECISION) ELSE 0.0 END), 0.0) AS "SellTotal",
                COALESCE(SUM(CASE WHEN "IsBuy" = FALSE THEN 1 ELSE 0 END), 0)                                          AS "SellCount",
                COALESCE(SUM(CASE WHEN "IsBuy" = TRUE THEN "Quantity" * CAST("UnitPrice" AS DOUBLE PRECISION) ELSE 0.0 END), 0.0) AS "BuyTotal",
                COALESCE(SUM(CASE WHEN "IsBuy" = TRUE THEN 1 ELSE 0 END), 0)                                          AS "BuyCount"
            FROM "EsiWalletTransactions"
            WHERE ({OwnersSql(owners)}) AND "Date" >= {"{0}"}
            """, since).SingleAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003
        return ((decimal)s.SellTotal, s.SellCount, (decimal)s.BuyTotal, s.BuyCount);
    }

    /// <summary>The market orders still open.</summary>
    public async Task<List<(bool IsBuy, int VolRemain, decimal Price)>> OpenOrdersAsync(List<(string Type, long Id)> owners, CancellationToken ct = default)
    {
        var (characters, corporations) = OwnerIds(owners);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var orders = await db.EsiMarketOrders.AsNoTracking()
            .Where(o => !o.IsHistory
                     && (o.OwnerType == "character" && characters.Contains(o.OwnerId)
                      || o.OwnerType == "corporation" && corporations.Contains(o.OwnerId)))
            .Select(o => new { o.IsBuyOrder, o.VolumeRemain, o.Price })
            .ToListAsync(ct).ConfigureAwait(false);
        return [.. orders.Select(o => (o.IsBuyOrder, o.VolumeRemain, o.Price))];
    }

    /// <summary>
    /// How many contracts these owners have out.
    /// <para>⚠️ Only the ones they issued. ESI returns every contract an owner could act on, and for a corporation that
    /// includes everything assigned to its alliance: 73 of the 77 "outstanding" this once showed were other people's
    /// alliance contracts, fetched through the personal corporation. Each once: a corporation contract issued by one of the
    /// characters comes back under the character and under the corporation.</para>
    /// </summary>
    public async Task<int> OutstandingContractsAsync(List<(string Type, long Id)> owners, CancellationToken ct = default)
    {
        var contracts = new HashSet<int>();
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        foreach (var (type, id) in owners)
        {
            var corpId = (int)id;
            var open = db.EsiContracts.AsNoTracking()
                .Where(c => c.OwnerType == type && c.OwnerId == id && c.Status == "outstanding");
            open = type == "character"
                ? open.Where(c => c.IssuerId == id)
                : open.Where(c => c.ForCorporation && c.IssuerCorporationId == corpId);
            contracts.UnionWith(await open.Select(c => c.ContractId).ToListAsync(ct).ConfigureAwait(false));
        }
        return contracts.Count;
    }

    /// <summary>Every industry job, with when it was delivered.</summary>
    public async Task<List<(string Status, DateTimeOffset? Completed)>> JobsAsync(List<(string Type, long Id)> owners, CancellationToken ct = default)
    {
        var (characters, corporations) = OwnerIds(owners);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var jobs = await db.EsiIndustryJobs.AsNoTracking()
            .Where(j => j.OwnerType == "character" && characters.Contains(j.OwnerId)
                     || j.OwnerType == "corporation" && corporations.Contains(j.OwnerId))
            .Select(j => new { j.Status, j.CompletedDate })
            .ToListAsync(ct).ConfigureAwait(false);
        return [.. jobs.Select(j => (j.Status, j.CompletedDate))];
    }

    /// <summary>
    /// How many ships these characters killed and lost since a moment: a loss where one of them is the victim, a kill where
    /// one of them attacked and none was the victim. Details exist only for the killmails we hold, from a character's or a
    /// corporation's.
    /// </summary>
    public async Task<(int Kills, int Losses)> KillsAsync(List<long> characterIds, DateTimeOffset since, CancellationToken ct = default)
    {
        var cutoff = since.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var ids    = string.Join(",", characterIds);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
#pragma warning disable EF1002, EF1003
        var losses = await db.Database.SqlQueryRaw<int>($"""
            SELECT CAST(COUNT(DISTINCT d."KillMailId") AS INTEGER) AS "Value"
            FROM "KillMailDetails" d
            WHERE d."KillMailTime" >= '{cutoff}' AND d."VictimCharId" IN ({ids})
            """).FirstAsync(ct).ConfigureAwait(false);
        // Non-correlated IN-subquery: computes the attacker killmail set once. A correlated EXISTS here scans the attackers
        // table per killmail. IX_KillMailAttackers_CharacterId (CharacterId, KillMailId) covers the sub-query outright:
        // without it, it was a full scan of a table of millions on every refresh.
        var kills = await db.Database.SqlQueryRaw<int>($"""
            SELECT CAST(COUNT(DISTINCT d."KillMailId") AS INTEGER) AS "Value"
            FROM "KillMailDetails" d
            WHERE d."KillMailTime" >= '{cutoff}'
              AND d."VictimCharId" NOT IN ({ids})
              AND d."KillMailId" IN (SELECT a."KillMailId" FROM "KillMailAttackers" a
                                     WHERE a."CharacterId" IN ({ids}))
            """).FirstAsync(ct).ConfigureAwait(false);
#pragma warning restore EF1002, EF1003
        return (kills, losses);
    }

    /// <summary>What came in and went out, by the game's entry type. See <see cref="WalletJournalTotals"/>.</summary>
    public async Task<Dictionary<string, RefTypeFlow>> WalletTotalsAsync(List<(string Type, long Id)> owners, DateTimeOffset since, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await WalletJournalTotals.ByRefTypeAsync(db, owners, since, ct).ConfigureAwait(false);
    }

    // ── Sections ──────────────────────────────────────────────────────────────

    /// <summary>The corporations with standing projects.</summary>
    public async Task<List<long>> StandingProjectCorporationsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.CorpStandingProjects.AsNoTracking().Select(p => p.CorporationId).Distinct().ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The orders still to be delivered, of every store and those entered by hand, in no order, with their items' names.</summary>
    public async Task<(List<TrackedOrder> Orders, Dictionary<int, string> TypeNames)> OpenStoreOrdersAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var open = await db.TrackedOrders.AsNoTracking().Where(o => o.Status == "pending").ToListAsync(ct).ConfigureAwait(false);
        return (open, await db.TypeNamesAsync(open.Select(o => o.TypeId), ct).ConfigureAwait(false));
    }

    // ── Alerts ────────────────────────────────────────────────────────────────

    /// <summary>The characters whose skill queue the user has said not to mind.</summary>
    public async Task<HashSet<long>> SkillQueueMutedAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.WorklistIndyChars.AsNoTracking().Where(c => !c.SkillQueue).Select(c => c.CharacterId).ToHashSetAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Everything queued for training on these characters.</summary>
    public async Task<List<StoredSkillQueueEntry>> SkillQueuesAsync(List<long> characterIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.EsiSkillQueue.AsNoTracking()
            .Where(q => characterIds.Contains(q.CharacterId) && q.QueuePosition >= 0)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>These characters' notifications of assets moved to safety, without the ones the user has dismissed.</summary>
    public async Task<List<CharacterNotification>> OpenAssetSafetyAsync(List<long> characterIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var dismissed = await db.DismissedAlerts.AsNoTracking()
            .Where(d => characterIds.Contains(d.CharacterId))
            .Select(d => d.NotificationId)
            .ToHashSetAsync(ct).ConfigureAwait(false);
        return await db.EsiNotifications.AsNoTracking()
            .Where(n => characterIds.Contains(n.CharacterId) &&
                        // "MovedToSafety", not "MovedIntoSafety". The latter is not a type ESI ever sends, so this alert
                        // matched nothing at all until it was fixed.
                        n.Type == AssetSafetyGenerator.SafetyNotification &&
                        !dismissed.Contains(n.NotificationId))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Keeps one notification from being alerted about again.</summary>
    public async Task DismissNotificationAsync(long characterId, long notificationId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "DismissedAlerts" ("CharacterId","NotificationId")
            VALUES ({characterId},{notificationId}) ON CONFLICT DO NOTHING
            """, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// How many industry jobs are finished and wait to be delivered. ESI marks a finished job "ready" only sometimes; more
    /// often it stays "active" past its end date, so both are counted.
    /// </summary>
    public async Task<int> JobsReadyAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var jobs = await db.EsiIndustryJobs.AsNoTracking()
            .Where(j => j.Status == "ready" || j.Status == "active")
            .Select(j => new { j.Status, j.EndDate })
            .ToListAsync(ct).ConfigureAwait(false);
        // The date test is done here: a DateTimeOffset in a LINQ Where does not translate on SQLite.
        var now = AppClock.UtcNow;
        return jobs.Count(j => j.Status == "ready" || j.EndDate <= now);
    }

    /// <summary>The contracts still open at a moment, and the characters and personal corporations that are the user's.</summary>
    public async Task<(HashSet<long> Mine, List<LiveContract> Contracts)> LiveContractsAsync(DateTimeOffset at, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var mine = await db.Characters.AsNoTracking().Select(c => c.Id).ToHashSetAsync(ct).ConfigureAwait(false);
        mine.UnionWith(await db.Corporations.AsNoTracking().Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync(ct).ConfigureAwait(false));
        var open = await db.EsiContracts.AsNoTracking()
            .Where(c => c.Status == "outstanding" && (c.OwnerType == "character" || c.OwnerType == "corporation"))
            .Select(c => new LiveContract(c.ContractId, c.IssuerId, c.IssuerCorporationId, c.ForCorporation, c.AssigneeId, c.DateIssued, c.DateExpired))
            .ToListAsync(ct).ConfigureAwait(false);
        // Expiry is judged here rather than in SQL: a DateTimeOffset in a LINQ Where does not translate on SQLite, and the
        // set is small. Every party that sees a contract stores a copy.
        return (mine, [.. open.Where(c => c.DateExpired is null || c.DateExpired > at).GroupBy(c => c.ContractId).Select(g => g.First())]);
    }

    /// <summary>How many mails nobody has read, each once however many of the characters it came to.</summary>
    public async Task<int> UnreadMailAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.EsiMailHeaders.AsNoTracking()
            .Where(m => !m.IsRead && db.Characters.Any(c => c.Id == m.CharacterId))
            .Select(m => m.MailId).Distinct()
            .CountAsync(ct).ConfigureAwait(false);
    }

    /// <summary>How many direct messages wait to be read, from every service.</summary>
    public async Task<int> UnreadDirectMessagesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.JabberMessages.AsNoTracking().CountAsync(m => !m.IsRead && m.IsAlert && !m.IsRoom, ct).ConfigureAwait(false)
             + await db.MumbleDirectMessages.AsNoTracking().CountAsync(m => !m.IsRead && m.IsAlert, ct).ConfigureAwait(false);
    }

    /// <summary>How many messages in chat rooms name the user and wait to be read.</summary>
    public async Task<int> UnreadRoomMentionsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.JabberMessages.AsNoTracking().CountAsync(m => !m.IsRead && m.IsAlert && m.IsRoom, ct).ConfigureAwait(false);
    }

    /// <summary>What there is to say about the corporations' structures. See <see cref="CorpStructureAlerts"/>.</summary>
    public Task<List<CorpStructureAlert>> StructureAlertsAsync(AlertSettings settings) => CorpStructureAlerts.EvaluateAsync(dbFactory, settings);

    /// <summary>What there is to say about the characters' mercenary dens. See <see cref="MercenaryDenAlerts"/>.</summary>
    public Task<List<MercenaryDenAlert>> DenAlertsAsync(AlertSettings settings) => MercenaryDenAlerts.EvaluateAsync(dbFactory, settings);

    /// <summary>What the user's alarms have raised and the user has not dismissed, the newest fifty, newest first.</summary>
    public async Task<List<AlarmAlert>> AlarmAlertsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.AlarmAlerts.AsNoTracking()
            .Where(a => !a.Dismissed)
            .OrderByDescending(a => a.Id)
            .Take(50)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task DismissAlarmAlertAsync(long id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE "AlarmAlerts" SET "Dismissed" = TRUE, "DismissedAt" = {AppClock.UtcNow}
            WHERE "Id" = {id}
            """, ct).ConfigureAwait(false);
    }
}
