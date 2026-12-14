using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// Data Retention's sweeps over rows dated either side of each rule's window: the error log,
/// killmails ours and everyone else's with everything hanging off them, price history, the game
/// and chat logs; each window's floor; the old single killmail rule and the old chat setting
/// carried over; and the daily sweep running only what is due, and not stamping a run that failed.
/// </summary>
internal static class RetentionChecks
{
    private const long Ours = 90_000_501, Stranger = 90_000_599;
    private const int OurCorp = 98_000_501, StrangerCorp = 98_000_599;

    public static async Task RunAsync(World world)
    {
        var prefs = world.Get<AppPreferencesService>();
        await world.ClearAsync("KillMailItems", "KillMailAttackers", "EsiKillMailRefs", "ZkbKillFlags", "KillMailDetails",
                               "AppErrorLog", "MarketTypeHistories", "TypePriceSnapshots", "GameLogEvents", "ChatMessages");
        await world.WithAsync(db =>
        {
            db.Characters.Add(new Character { Id = Ours, Name = "Retention Pilot", CorporationId = OurCorp });
            db.Corporations.Add(new Corporation { Id = OurCorp, Name = "Retention Corp", Ticker = "RTN" });
        });
        try
        {
            await CarryOverAsync(world, prefs);
            await KillmailsAsync(world, prefs);
            await TablesAsync(world, prefs);
            await SweepAsync(world, prefs);
        }
        finally
        {
            await world.WithAsync(db =>
            {
                db.Characters.RemoveRange(db.Characters.Where(c => c.Id == Ours));
                db.Corporations.RemoveRange(db.Corporations.Where(c => c.Id == OurCorp));
            });
        }
    }

    private static async Task Prefs(AppPreferencesService prefs, params (string Key, string? Value)[] values)
    {
        foreach (var (k, v) in values) await prefs.SetAsync(k, v);
    }

    private static async Task CarryOverAsync(World world, AppPreferencesService prefs)
    {
        // The one killmail rule from before the split: both halves start from it.
        var last = new DateTimeOffset(2026, 11, 1, 3, 0, 0, TimeSpan.Zero);
        await Prefs(prefs, ("retention.killmails.ours.enabled", null), ("retention.killmails.others.enabled", null),
                    ("retention.killmails.enabled", "1"), ("retention.killmails.days", "120"), ("retention.killmails.lastrun", last.ToString("O")),
                    ("retention.agenttelemetry.enabled", null),
                    ("retention.directmessages.enabled", null), ("retention.groupchat.enabled", null), ("jabber.history_days", "0"));
        var r = new DataRetentionService(world.Db, prefs);
        Check("carry over: both killmail rules from the old one", r.OurKillmails is { Enabled: true, Days: 120 } && r.OtherKillmails is { Enabled: true, Days: 120 });
        Check("carry over: and its last run", r.OurKillmails.LastRunUtc == last && r.OtherKillmails.LastRunUtc == last, $"{r.OurKillmails.LastRunUtc:O}");
        Check("carry over: agent telemetry on when never set", r.AgentTelemetry.Enabled);
        Check("carry over: chat history kept forever stays kept", r.DirectMessages is { Enabled: false, Days: 30 } && r.GroupChat is { Enabled: false, Days: 30 });

        // Written once, the old rule is never read again; the new chat rules stand as set.
        r.OurKillmails.Days = 200;
        r.AgentTelemetry.Enabled = false;
        await Prefs(prefs, ("retention.killmails.days", "45"), ("jabber.history_days", "14"));
        r = new DataRetentionService(world.Db, prefs);
        Check("carry over: once split, the old rule is left alone", r.OurKillmails.Days == 200 && r.OtherKillmails.Days == 120);
        Check("carry over: telemetry ticked off stays off", !r.AgentTelemetry.Enabled);
        Check("carry over: a chat rule set is not carried again", r.DirectMessages is { Enabled: false });

        await Prefs(prefs, ("retention.directmessages.enabled", null), ("retention.groupchat.enabled", null));
        r = new DataRetentionService(world.Db, prefs);
        Check("carry over: chat kept for a number of days", r.DirectMessages is { Enabled: true, Days: 14 } && r.GroupChat is { Enabled: true, Days: 14 });

        r.OurKillmails.Days = 3;
        r.OtherKillmails.Days = 0;
        Check("rules: never under their floor", r.OurKillmails.Days == 30 && r.OtherKillmails.Days == 7 && r.ErrorLog.MinimumDays == 7 && r.PriceHistory.DefaultDays == 90);
        await Prefs(prefs, ("retention.killmails.enabled", null), ("retention.killmails.days", null), ("retention.killmails.lastrun", null), ("jabber.history_days", null));
    }

    private static async Task KillmailsAsync(World world, AppPreferencesService prefs)
    {
        var now = DateTimeOffset.UtcNow;
        var id = 7_100_000;
        await world.WithAsync(db =>
        {
            void Kill(int kill, double daysAgo, long victim = Stranger, long victimCorp = StrangerCorp, long? attacker = null, int? attackerCorp = null)
            {
                db.KillMailDetails.Add(new KillMailDetail { KillMailId = kill, KillMailHash = $"h{kill}", KillMailTime = now.AddDays(-daysAgo), VictimCharId = victim, VictimCorpId = victimCorp });
                db.KillMailAttackers.Add(new KillMailAttacker { KillMailId = kill, CharacterId = attacker ?? Stranger + 1, CorporationId = attackerCorp ?? StrangerCorp + 1, FinalBlow = true });
                db.KillMailItems.Add(new KillMailItem { KillMailId = kill, ItemTypeId = 34, QuantityDropped = 1 });
                db.ZkbKillFlags.Add(new ZkbKillFlag { KillMailId = kill });
            }
            Kill(id + 1, 40, victim: Ours);                 // ours: the victim
            Kill(id + 2, 40, attacker: Ours);               // ours: an attacker
            Kill(id + 3, 40, attackerCorp: OurCorp);        // ours: an attacker's corporation
            Kill(id + 4, 40);                               // ours: handed to us by ESI
            db.EsiKillMailRefs.Add(new KillMailRef { OwnerId = Ours, OwnerType = "character", KillMailId = id + 4, KillMailHash = $"h{id + 4}" });
            Kill(id + 5, 40);                               // someone else's, old
            Kill(id + 6, 1);                                // someone else's, recent
            Kill(id + 7, 1, victimCorp: OurCorp);           // ours, recent
        });
        var r = new DataRetentionService(world.Db, prefs);

        var steps = new List<(int, int)>();
        var removed = await r.PurgeOtherKillmailsAsync(1, new SyncProgress<(int, int)>(steps.Add));
        Equal("killmails: everyone else's, a week at least", 1, removed);
        Check("killmails: progress from none to all", steps.SequenceEqual([(0, 1), (1, 1)]), string.Join(" ", steps));
        Check("killmails: the old stranger's kill went whole",
            await world.ReadAsync(async db => !await db.KillMailDetails.AnyAsync(k => k.KillMailId == id + 5) && !await db.KillMailAttackers.AnyAsync(k => k.KillMailId == id + 5)
                                              && !await db.KillMailItems.AnyAsync(k => k.KillMailId == id + 5) && !await db.ZkbKillFlags.AnyAsync(k => k.KillMailId == id + 5)));

        steps.Clear();
        removed = await r.PurgeOurKillmailsAsync(1, new SyncProgress<(int, int)>(steps.Add));
        Equal("killmails: ours over a month old, every way they are ours", 4, removed);
        var left = await world.ReadAsync(db => db.KillMailDetails.OrderBy(k => k.KillMailId).Select(k => k.KillMailId).ToListAsync());
        Check("killmails: the recent ones stay", left.SequenceEqual([id + 6, id + 7]), string.Join(",", left));
        Check("killmails: the reference went with its kill", !await world.ReadAsync(db => db.EsiKillMailRefs.AnyAsync(k => k.KillMailId == id + 4)));

        steps.Clear();
        Equal("killmails: nothing old, nothing done", 0, await r.PurgeOtherKillmailsAsync(7, new SyncProgress<(int, int)>(steps.Add)));
        Check("killmails: and said so", steps.SequenceEqual([(0, 0)]), string.Join(" ", steps));
        await world.ClearAsync("KillMailItems", "KillMailAttackers", "EsiKillMailRefs", "ZkbKillFlags", "KillMailDetails");
    }

    private static async Task TablesAsync(World world, AppPreferencesService prefs)
    {
        var now = DateTimeOffset.UtcNow;
        string Day(int ago) => now.AddDays(-ago).UtcDateTime.ToString("yyyy-MM-dd");
        string Iso(int ago) => now.AddDays(-ago).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
        await world.WithAsync(db =>
        {
            db.AppErrors.AddRange(new AppErrorEntry { OccurredAt = now.AddDays(-10), Source = "old", Message = "m" },
                                  new AppErrorEntry { OccurredAt = now.AddDays(-2), Source = "new", Message = "m" });
            db.MarketTypeHistories.AddRange(new MarketTypeHistory { RegionId = 1, TypeId = 34, Date = Day(100) }, new MarketTypeHistory { RegionId = 1, TypeId = 34, Date = Day(1) });
            db.TypePriceSnapshots.AddRange(new TypePriceSnapshot { TypeId = 34, Date = Day(100) }, new TypePriceSnapshot { TypeId = 34, Date = Day(20) });
            db.GameLogEvents.AddRange(new GameLogEvent { OccurredAt = Iso(400), Kind = "k", SourceFile = "a", LineNumber = 1 }, new GameLogEvent { OccurredAt = Iso(20), Kind = "k", SourceFile = "a", LineNumber = 2 });
            db.ChatMessages.AddRange(new ChatMessage { OccurredAt = Iso(100), ChannelName = "c", SourceFile = "a", LineNumber = 1 }, new ChatMessage { OccurredAt = Iso(20), ChannelName = "c", SourceFile = "a", LineNumber = 2 });
        });
        var r = new DataRetentionService(world.Db, prefs);
        Equal("error log: older than a week", 1, await r.PurgeErrorLogAsync(1));
        Equal("error log: the newer kept", "new", await world.ReadAsync(db => db.AppErrors.Select(e => e.Source).SingleAsync()));
        Equal("price history: both tables, a month at least", 2, await r.PurgePriceHistoryAsync(1));
        Check("price history: the newer kept", await world.ReadAsync(async db => await db.MarketTypeHistories.CountAsync() == 1 && await db.TypePriceSnapshots.CountAsync() == 1));
        Equal("game log: a month at least", 1, await r.PurgeGameLogAsync(1));
        Equal("chat log: a month at least", 1, await r.PurgeChatMessagesAsync(1));
        Check("logs: the newer kept", await world.ReadAsync(async db => await db.GameLogEvents.CountAsync() == 1 && await db.ChatMessages.CountAsync() == 1));
        await world.ClearAsync("AppErrorLog", "MarketTypeHistories", "TypePriceSnapshots", "GameLogEvents", "ChatMessages");
    }

    private static async Task SweepAsync(World world, AppPreferencesService prefs)
    {
        var r = new DataRetentionService(world.Db, prefs);
        foreach (var rule in new[] { r.ErrorLog, r.OurKillmails, r.OtherKillmails, r.PriceHistory, r.GameLog, r.ChatMessages, r.Intel, r.AgentTelemetry, r.DirectMessages, r.GroupChat })
            rule.Enabled = false;
        async Task OldError() => await world.WithAsync(db => db.AppErrors.Add(new AppErrorEntry { OccurredAt = DateTimeOffset.UtcNow.AddDays(-40), Source = "old", Message = "m" }));
        Task<int> Errors() => world.ReadAsync(db => db.AppErrors.CountAsync());

        await OldError();
        await r.PurgeDueAsync();
        Equal("sweep: a rule switched off does not run", 1, await Errors());

        r.ErrorLog.Enabled = true;
        r.ErrorLog.LastRunUtc = null;
        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            await r.PurgeDueAsync(cancelled.Token);
        }
        Check("sweep: a run that failed is not stamped, so it stays due", r.ErrorLog.LastRunUtc is null && r.ErrorLog.IsDue(DataRetentionService.Interval) && await Errors() == 1);

        await r.PurgeDueAsync();
        Check("sweep: due, it runs and is stamped", r.ErrorLog.LastRunUtc is not null && await Errors() == 0);
        await OldError();
        await r.PurgeDueAsync();
        Equal("sweep: run today, not again until tomorrow", 1, await Errors());

        r.ErrorLog.LastRunUtc = DateTimeOffset.UtcNow - DataRetentionService.Interval - TimeSpan.FromMinutes(1);
        r.Start();
        r.Start();
        Check("sweep: started, the first pass runs at once", await UntilAsync(async () => await Errors() == 0));
        await r.StopAsync();
        await r.StopAsync();
        r.ErrorLog.Enabled = false;
    }

    /// <summary>Progress reported on the caller's thread, so the steps are in order when the purge returns.</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
