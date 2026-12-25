using System.Net.Http;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The zKillboard services that run on their own, against the made-up zKillboard and R2Z2 of
/// <see cref="ZkbChecks"/>: the daily dumps read back over days (by hand, and to fill a gap), the
/// stream followed live, the polls of the pilots and corporations followed, and kills zKillboard
/// lacks submitted to it. Each service is made here as the app makes it, so one can be given an
/// API client that R2Z2 is refusing.
/// </summary>
internal static class ZkbServiceChecks
{
    private const long Stranger = 91_991_070, StrangerCorp = 98_991_070;

    /// <summary>A day's dump: one kill of a pilot followed, one of a stranger, and in its second
    /// edition one more of the stranger's. Ids from the day, so each day's are its own.</summary>
    private static int _edition = 1;
    private static string? _unpublished;

    private static FakeResponse Dump(string file)
    {
        if (file == _unpublished || !DateOnly.TryParseExact(file.Replace(".json", ""), "yyyyMMdd", out var day))
            return FakeResponse.Text("", "application/json", status: 404);
        var id = 700_000 + day.DayNumber % 10_000 * 10;
        var kills = new List<string> { $"\"{id}\":{ZkbChecks.Kill(id, PilotA, Corp)}", $"\"{id + 1}\":{ZkbChecks.Kill(id + 1, Stranger, StrangerCorp)}" };
        if (_edition > 1) kills.Add($"\"{id + 2}\":{ZkbChecks.Kill(id + 2, Stranger, StrangerCorp)}");
        return FakeResponse.Text("{" + string.Join(",", kills) + "}", "application/json");
    }

    public static async Task RunAsync(World w)
    {
        ZkbChecks.DumpFor = Dump;
        try
        {
            await BackfillAsync(w);
            await FirehoseAsync(w);
            await PollingAsync(w);
            await PostingAsync(w);
        }
        finally
        {
            ZkbChecks.DumpFor = null;
            var settings = w.Get<ZkillboardSettings>();
            settings.Enabled = true;
            settings.Scope = ZkbScope.MineAndCorp;
            settings.PostEnabled = false;
        }
    }

    private static ZkillboardBackfillService NewBackfill(World w, ZkillboardApiClient? api = null) =>
        new(w.Get<IServiceScopeFactory>(), w.Get<ZkillboardSettings>(), api ?? w.Get<ZkillboardApiClient>(),
            w.Get<ZkillboardKillImportService>(), w.Get<EveConsole.Services.Intel.IntelLastSeenFeed>(), w.Get<AppErrorLogger>());

    private static ZkillboardFirehoseService NewFirehose(World w, ZkillboardBackfillService backfill, ZkillboardApiClient? api = null) =>
        new(w.Get<IServiceScopeFactory>(), w.Get<ZkillboardSettings>(), api ?? w.Get<ZkillboardApiClient>(),
            w.Get<ZkillboardKillImportService>(), backfill, w.Get<EveConsole.Services.Intel.IntelLastSeenFeed>(), w.Get<AppErrorLogger>());

    private static async Task<ZkillboardApiClient> RefusedAsync(World w)
    {
        var api = new ZkillboardApiClient(w.Get<IHttpClientFactory>(), w.Get<AppErrorLogger>());
        World.Web.Arm("ephemeral/sequence.json", null, () =>
        {
            var r = FakeResponse.Text("exceeded rate limit", "text/plain", status: 429);
            r.Headers["Retry-After"] = "120";
            return r;
        });
        await api.GetSequenceAsync();
        return api;
    }

    /// <summary>A format's text up to its second value, the first filled in: for a message that ends in an error's own words.</summary>
    private static string Lead(string format, object first) => string.Format(format, first, "\u0001").Split('\u0001')[0];

    private static async Task<int> CountAsync(World w, params int[] ids) =>
        await w.ReadAsync(db => db.KillMailDetails.CountAsync(k => ids.Contains(k.KillMailId)));

    // ── The daily dumps ──────────────────────────────────────────────────────

    private static async Task BackfillAsync(World w)
    {
        var settings = w.Get<ZkillboardSettings>();
        settings.Enabled = true;
        settings.Scope = ZkbScope.MineAndCorp;
        settings.LastFullDay = null;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        int First(DateOnly d) => 700_000 + d.DayNumber % 10_000 * 10;

        var backfill = NewBackfill(w);
        Equal("backfill: before it starts", DataText.ZkbBackfillNotStarted, backfill.StatusText);
        var progress = new List<string>();
        backfill.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(backfill.ProgressText)) progress.Add(backfill.ProgressText); };

        await backfill.BackfillAsync(3);
        Equal("backfill: three days, a kill of a pilot followed from each", string.Format(DataText.ZkbBackfillImported, 3, 3), backfill.StatusText);
        Check("backfill: day by day, oldest first", progress.Contains(string.Format(DataText.ZkbBackfillDay, 1, 3, today.AddDays(-3)))
                                                    && progress.Contains(string.Format(DataText.ZkbBackfillDay, 3, 3, today.AddDays(-1))),
              string.Join(" | ", progress));
        Check("backfill: where it got to", backfill is { ProgressCurrent: 3, ProgressTotal: 3, IsImporting: false });
        Equal("backfill: the last full day", (DateOnly?)today.AddDays(-1), settings.LastFullDay);
        Equal("backfill: only the pilots followed", 3, await CountAsync(w, First(today.AddDays(-3)), First(today.AddDays(-2)), First(today.AddDays(-1))));
        Equal("backfill: no stranger's", 0, await CountAsync(w, First(today.AddDays(-3)) + 1, First(today.AddDays(-1)) + 1));
        var newest = First(today.AddDays(-1));
        Check("backfill: each marked as on zKillboard", await w.ReadAsync(db => db.ZkbKillFlags.AnyAsync(f => f.KillMailId == newest && f.SeenOnZkbAt != null)));

        await backfill.BackfillAsync(3);
        Equal("backfill: again, nothing new", string.Format(DataText.ZkbBackfillImported, 0, 3), backfill.StatusText);

        settings.Scope = ZkbScope.All;
        await backfill.BackfillAsync(2);
        Equal("backfill: every kill, the strangers' too", string.Format(DataText.ZkbBackfillImported, 2, 2), backfill.StatusText);

        // An older backfill never moves the last full day back.
        settings.LastFullDay = today.AddDays(-1);
        await backfill.BackfillAsync(1);
        Equal("backfill: the last full day kept", (DateOnly?)today.AddDays(-1), settings.LastFullDay);

        // The gap fill: nothing on a first run but to start counting, nothing when current.
        settings.LastFullDay = null;
        await backfill.RunGapFillAsync();
        Equal("gap fill: a first run starts from yesterday", (DateOnly?)today.AddDays(-1), settings.LastFullDay);
        var before = backfill.StatusText;
        await backfill.RunGapFillAsync();
        Equal("gap fill: nothing to do when current", before, backfill.StatusText);

        // A gap: the days since the last full one, with a second edition of the dumps out.
        _edition = 2;
        settings.LastFullDay = today.AddDays(-4);
        await backfill.RunGapFillAsync();
        Equal("gap fill: three days, a new kill on each", string.Format(DataText.ZkbGapFillDone, today.AddDays(-1), 4), backfill.StatusText);
        Equal("gap fill: caught up", (DateOnly?)today.AddDays(-1), settings.LastFullDay);

        // A day not yet published is not a full day.
        _unpublished = today.AddDays(-1).ToString("yyyyMMdd") + ".json";
        settings.LastFullDay = today.AddDays(-3);
        await backfill.RunGapFillAsync();
        Equal("gap fill: up to the last day published", (DateOnly?)today.AddDays(-2), settings.LastFullDay);
        _unpublished = null;

        settings.Enabled = false;
        settings.LastFullDay = today.AddDays(-5);
        await backfill.RunGapFillAsync();
        Equal("gap fill: off, nothing done", (DateOnly?)today.AddDays(-5), settings.LastFullDay);
        settings.Enabled = true;

        // R2Z2 refusing: stopped, and said so; the last full day only moves for a day fetched.
        var refusedApi = await RefusedAsync(w);
        var refused = NewBackfill(w, refusedApi);
        await refused.BackfillAsync(1);
        Check("backfill: refused, stopped where it was", refused.StatusText.StartsWith(Lead(DataText.ZkbBackfillStopped, string.Format(DataText.ZkbBackfillDay, 1, 1, today.AddDays(-1))), StringComparison.Ordinal),
              refused.StatusText);
        await refused.RunGapFillAsync();
        Check("gap fill: refused, waiting", refused.StatusText.StartsWith(Lead(DataText.ZkbGapFillWaiting, today.AddDays(-5)), StringComparison.Ordinal), refused.StatusText);
        Equal("gap fill: refused, the last full day kept", (DateOnly?)today.AddDays(-5), settings.LastFullDay);

        // Started, the service fills the gap on its own, and says when its first pass is done.
        settings.LastFullDay = today.AddDays(-2);
        backfill.Start();
        backfill.Start();
        Check("started: the first pass finishes", await Until(() => backfill.InitialGapFillCompleted.IsCompleted, 20));
        Equal("started: the gap filled", (DateOnly?)today.AddDays(-1), settings.LastFullDay);
        await backfill.StopAsync();
        await backfill.StopAsync();
        backfill.CancelImport();
        _edition = 1;
    }

    // ── The stream ──────────────────────────────────────────────────────────

    private static async Task FirehoseAsync(World w)
    {
        var settings = w.Get<ZkillboardSettings>();

        // The firehose waits for the backfill's first pass; off, that pass does nothing.
        settings.Enabled = false;
        var backfill = NewBackfill(w);
        backfill.Start();
        await backfill.InitialGapFillCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        await backfill.StopAsync();

        var off = NewFirehose(w, backfill);
        Equal("stream: before it starts", DataText.ZkbFirehoseNotStarted, off.StatusText);
        off.Start();
        Check("stream: off", await Until(() => off.StatusText == DataText.ZkbFirehoseDisabled));
        await off.StopAsync();
        Equal("stream: stopped", DataText.ZkbFirehoseStopped, off.StatusText);

        settings.Enabled = true;
        settings.Scope = ZkbScope.MineAndCorp;
        var idle = NewFirehose(w, backfill);
        idle.Start();
        Check("stream: idle while only pilots followed are wanted", await Until(() => idle.StatusText == string.Format(DataText.ZkbFirehoseIdle, DataText.ZkbScopeMine)));
        await idle.StopAsync();

        // Every kill: from just past the saved place, a batch at a time to the live edge. In the
        // made-up stream 150 has no hash, so the edge is there.
        settings.Scope = ZkbScope.All;
        settings.LastFullDay = null;
        settings.SaveR2Z2Position(140);
        var headsBefore = ZkbChecks.HeadRequests();
        var live = NewFirehose(w, backfill, new ZkillboardApiClient(w.Get<IHttpClientFactory>(), w.Get<AppErrorLogger>()));
        live.Start();
        var caughtUp = await Until(() => live.StatusText == string.Format(DataText.ZkbFirehoseCaughtUp, 150), 30);
        Check("stream: read up to the edge", caughtUp, live.StatusText);
        Equal("stream: nine kills this run", 9L, live.ImportedThisSession);
        Equal("stream: the place saved", 149L, settings.R2Z2LastSequence);
        Equal("stream: the kills stored", 9, await CountAsync(w, [.. Enumerable.Range(1141, 9)]));
        Equal("stream: a place saved lately resumed, and the edge reached, without asking where the head is", 0, ZkbChecks.HeadRequests() - headsBefore);

        // Empty for minutes, with the head well past it: a hole, asked about once and stepped over.
        using (AppClock.Use(new ZkbChecks.Later(TimeSpan.FromMinutes(6))))
            Check("stream: over the hole, and on to the head", await Until(() => settings.R2Z2LastSequence == 200, 30), $"{settings.R2Z2LastSequence}, {live.StatusText}");
        await live.StopAsync();
        Equal("stream: asked once where the head is", 1, ZkbChecks.HeadRequests() - headsBefore);
        settings.SaveR2Z2Position(149);
        settings.R2Z2SequenceSavedAt = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

        // A day the dumps cover already is not read again: from the first day they do not.
        settings.LastFullDay = new DateOnly(2026, 12, 13);
        var resumed = NewFirehose(w, backfill);
        var said = new List<string>();
        resumed.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(resumed.StatusText)) lock (said) said.Add(resumed.StatusText); };
        resumed.Start();
        Check("stream: from the first day the dumps do not cover",
              await Until(() => { lock (said) return said.Contains(string.Format(DataText.ZkbFirehoseCaughtUp, 201)); }, 20), string.Join(" | ", said));
        await resumed.StopAsync();
        lock (said)
            Check("stream: said where it resumed", said.Contains(string.Format(DataText.ZkbFirehoseResuming, new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), 200L)),
                  string.Join(" | ", said));

        // A saved place from before what R2Z2 keeps: from the oldest it still has.
        settings.LastFullDay = null;
        settings.SaveR2Z2Position(5);
        settings.R2Z2SequenceSavedAt = DateTimeOffset.UtcNow.AddDays(-9);
        var old = NewFirehose(w, backfill);
        old.Start();
        Check("stream: an expired place moved up to what is kept", await Until(() => settings.R2Z2LastSequence >= 40, 20), $"{settings.R2Z2LastSequence}");
        await old.StopAsync();

        // R2Z2 refusing: nothing asked until the pause is over.
        var limited = NewFirehose(w, backfill, await RefusedAsync(w));
        limited.Start();
        var limitedLead = DataText.ZkbFirehoseLimited.Split("{0")[0];
        Check("stream: refused, waiting", await Until(() => limited.StatusText.StartsWith(limitedLead, StringComparison.Ordinal), 20), limited.StatusText);
        await limited.StopAsync();
        settings.Scope = ZkbScope.MineAndCorp;
    }

    // ── The polls ────────────────────────────────────────────────────────────

    private static async Task PollingAsync(World w)
    {
        var settings = w.Get<ZkillboardSettings>();
        var poll = new ZkillboardPollingService(w.Get<IServiceScopeFactory>(), settings, w.Get<ZkillboardApiClient>(), w.Get<AppErrorLogger>());
        Equal("poll: before it starts", DataText.ZkbPollNotStarted, poll.StatusText);

        settings.Enabled = false;
        poll.Start();
        Check("poll: off", await Until(() => poll.StatusText == DataText.ZkbPollDisabled));
        await poll.StopAsync();
        Equal("poll: stopped", DataText.ZkbPollStopped, poll.StatusText);

        settings.Enabled = true;
        settings.Scope = ZkbScope.All;
        poll.Start();
        Check("poll: idle while every kill is streamed", await Until(() => poll.StatusText == string.Format(DataText.ZkbPollIdle, DataText.ZkbScopeAll)));
        await poll.StopAsync();

        // The pilot followed, the last hour: one kill with its hash, kept as the pilot's and marked
        // as on zKillboard; the others without a hash left out.
        settings.Scope = ZkbScope.MineAndCorp;
        var owners = await w.ReadAsync(db => db.Characters.CountAsync(c => c.RefreshToken != ""))
                   + await w.ReadAsync(db => db.Corporations.CountAsync(c => c.RefreshToken != ""));
        poll.Start();
        Check("poll: a kill added", await Until(() => poll.StatusText == string.Format(DataText.ZkbPollAdded, 1, owners), 20), poll.StatusText);
        await poll.StopAsync();
        Check("poll: the pilot's kill, with its hash", await w.ReadAsync(db => db.EsiKillMailRefs.AnyAsync(r => r.OwnerId == PilotA && r.KillMailId == 11 && r.KillMailHash == "aa")));
        Check("poll: marked as on zKillboard", await w.ReadAsync(db => db.ZkbKillFlags.AnyAsync(f => f.KillMailId == 11 && f.SeenOnZkbAt != null)));

        var again = new ZkillboardPollingService(w.Get<IServiceScopeFactory>(), settings, w.Get<ZkillboardApiClient>(), w.Get<AppErrorLogger>());
        again.Start();
        Check("poll: a kill already kept is not added twice", await Until(() => again.StatusText == string.Format(DataText.ZkbPollWatching, owners), 20), again.StatusText);
        await again.StopAsync();
    }

    // ── Submitting what zKillboard lacks ─────────────────────────────────────

    private static readonly DateTimeOffset Base = new(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
    private static int _untrusted;

    private static async Task PostingAsync(World w)
    {
        var settings = w.Get<ZkillboardSettings>();

        // Kills of our own, from ESI, with their hashes; one older, that zKillboard is known to have.
        // Every other kill stored so far is set aside as once submitted and refused: kills of other
        // sections, some timed from now, are no part of what this one counts.
        var others = await w.ReadAsync(db => db.KillMailDetails.Where(k => !db.ZkbKillFlags.Any(f => f.KillMailId == k.KillMailId)).Select(k => k.KillMailId).ToListAsync());
        await w.WithAsync(db =>
        {
            foreach (var id in others) db.ZkbKillFlags.Add(new ZkbKillFlag { KillMailId = id, PostResult = "set aside by the check" });
            db.KillMailDetails.Add(new KillMailDetail { KillMailId = 60, KillMailHash = "k60", KillMailTime = Base.AddHours(-1), SolarSystemId = (int)S3, VictimCharId = PilotA, VictimCorpId = Corp });
            db.ZkbKillFlags.Add(new ZkbKillFlag { KillMailId = 60, SeenOnZkbAt = Base });
            for (var id = 61; id <= 66; id++)
                db.KillMailDetails.Add(new KillMailDetail { KillMailId = id, KillMailHash = "k" + id, KillMailTime = Base.AddMinutes(id), SolarSystemId = (int)S3, VictimCharId = PilotA, VictimCorpId = Corp });
            db.KillMailDetails.Add(new KillMailDetail { KillMailId = 67, KillMailHash = "", KillMailTime = Base.AddMinutes(67), SolarSystemId = (int)S3, VictimCharId = PilotA, VictimCorpId = Corp });
        });

        // zKillboard's add: 65 new to it, 64 known, 63 not a killmail, 62 taken with a page for
        // an answer, 61 an error, then, asked again, "cannot be trusted".
        World.Web.Map("zkillboard.com", HttpMethod.Post, "api/killmail/add/{}/{}", c => c.Args[0] switch
        {
            "65" => FakeResponse.Text("{\"status\":\"success\",\"new\":true}", "application/json"),
            "64" => FakeResponse.Text("{\"status\":\"success\",\"new\":false}", "application/json"),
            "63" => FakeResponse.Text("", "text/plain", status: 422),
            "62" => FakeResponse.Text("<html>a kill page</html>", "text/html"),
            _ => Interlocked.Increment(ref _untrusted) == 1 ? FakeResponse.Text("", "text/plain", status: 503) : FakeResponse.Text("", "text/plain", status: 401),
        });

        async Task<ZkillboardPostService> RunOnce(string want)
        {
            var post = new ZkillboardPostService(w.Get<IServiceScopeFactory>(), settings, w.Get<ZkillboardApiClient>(), w.Get<IHttpClientFactory>(), w.Get<AppErrorLogger>());
            post.Start();
            post.Start();
            Check($"post: {want}", await Until(() => post.StatusText == want, 30), post.StatusText);
            await post.StopAsync();
            await post.StopAsync();
            return post;
        }

        settings.Enabled = false;
        var first = await RunOnce(DataText.ZkbPostingDisabled);
        Equal("post: how far back zKillboard is known to reach", "2026-12-12", first.CoverageText);
        settings.Enabled = true;
        settings.PostEnabled = false;
        await RunOnce(DataText.ZkbPostingOff);
        settings.PostEnabled = true;
        settings.LastFullDay = null;
        await RunOnce(DataText.ZkbPostingNoFullDay);
        settings.LastFullDay = new DateOnly(2026, 12, 12);
        await RunOnce(string.Format(DataText.ZkbPostingNothing, "2026-12-12"));

        // 66 zKillboard turns out to have; the rest submitted: 65 and 62 taken, 64 known already,
        // 63 refused, 61 an error left for another time.
        settings.LastFullDay = new DateOnly(2026, 12, 13);
        await RunOnce(string.Format(DataText.ZkbPostingSubmittedRejected, 2, 2, 1));
        var flags = await w.ReadAsync(db => db.ZkbKillFlags.AsNoTracking().Where(f => f.KillMailId >= 61 && f.KillMailId <= 67).ToDictionaryAsync(f => f.KillMailId));
        Check("post: zKillboard had it", flags.TryGetValue(66, out var f66) && f66.SeenOnZkbAt is not null && f66.PostedAt is null);
        Check("post: new, known and taken all marked as there",
              new[] { (65, "new"), (64, "duplicate"), (62, "accepted") }.All(x => flags.TryGetValue(x.Item1, out var f) && f.PostResult == x.Item2 && f.SeenOnZkbAt is not null && f.PostedAt is not null),
              string.Join(", ", flags.Values.Select(f => $"{f.KillMailId}:{f.PostResult}")));
        Check("post: refused, not marked as there", flags.TryGetValue(63, out var f63) && f63.PostResult == "rejected: invalid killmail" && f63.SeenOnZkbAt is null);
        Check("post: an error leaves it for another time, and one with no hash is never sent", !flags.ContainsKey(61) && !flags.ContainsKey(67));

        await RunOnce(DataText.ZkbPostingHalted);
        Check("post: untrusted, nothing marked", !await w.ReadAsync(db => db.ZkbKillFlags.AnyAsync(f => f.KillMailId == 61)));
    }

    private static async Task<bool> Until(Func<bool> condition, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            bool ok;
            try { ok = condition(); } catch { ok = false; }
            if (ok) return true;
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(50);
        }
    }
}
