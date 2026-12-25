using System.Net.Http;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The zKillboard reads intel and the kill overlays are built from, against a made-up zKillboard
/// and R2Z2: the kill lists, an entity's pages and statistics, the daily dumps, the stream and the
/// search for where in it a time falls, and the pause after R2Z2 refuses.
/// </summary>
internal static class ZkbChecks
{
    private static readonly DateTimeOffset Base = new(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Another section's daily dumps, answering for every day while it is set.</summary>
    internal static Func<string, FakeResponse?>? DumpFor;

    internal static string Kill(int id, long victim, long corp, int minutes = 0, string? hash = "h")
    {
        var at = Base.AddMinutes(minutes).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var zkb = hash is null ? "" : ",\"zkb\":{\"hash\":\"" + hash + id + "\"}";
        return "{\"killmail_id\":" + id + ",\"killmail_time\":\"" + at + "\",\"solar_system_id\":" + S3
             + ",\"victim\":{\"character_id\":" + victim + ",\"corporation_id\":" + corp + ",\"ship_type_id\":" + TJumpFreighter + ",\"damage_taken\":100}"
             + ",\"attackers\":[{\"character_id\":91991099,\"corporation_id\":98991099,\"final_blow\":true,\"damage_done\":100}]" + zkb + "}";
    }

    public static async Task RunAsync(World w)
    {
        var web = World.Web;
        var zkb = w.Get<ZkillboardApiClient>();
        const string Host = "zkillboard.com", R2 = "r2z2.zkillboard.com";

        web.Map(Host, HttpMethod.Get, "api/kills/characterID/{}/pastSeconds/{}", c =>
            FakeResponse.Text($"[{{\"killmail_id\":11,\"zkb\":{{\"hash\":\"aa\"}}}},{{\"killmail_id\":12,\"zkb\":{{}}}},{{\"killmail_id\":13}}]", "application/json"));
        web.Map(Host, HttpMethod.Get, "api/kills/corporationID/{}/pastSeconds/{}", _ => FakeResponse.Text("not json", "application/json"));
        web.Map(Host, HttpMethod.Get, "api/characterID/{}/page/{}", c => c.Args[1] switch
        {
            "1" => FakeResponse.Text($"[{Kill(21, PilotA, Corp)},{Kill(22, PilotA, Corp, hash: null)},{Kill(0, PilotA, Corp)}]", "application/json"),
            "2" => FakeResponse.Text("{\"error\":\"made-up refusal\"}", "application/json"),
            "3" => FakeResponse.Text("\"odd\"", "application/json"),
            _   => FakeResponse.Text("", "application/json", status: 503),
        });
        web.Map(Host, HttpMethod.Get, "api/stats/characterID/{}", c => c.Args[0] == PilotA.ToString()
            ? FakeResponse.Text("""
                {"id":91991001,"shipsDestroyed":120,"shipsLost":30,"pointsDestroyed":900,"pointsLost":60,"iskDestroyed":1.5e10,"iskLost":2e9,
                 "soloKills":12,"soloLosses":3,
                 "labels":{"solo":{"shipsDestroyed":12},"#:2+":{"shipsDestroyed":8},"#:10+":{"shipsDestroyed":0}},
                 "rankings":{"alltime":{"all":{"ranks":{"overall":4321,"shipsDestroyed":1000}}},
                             "recent":{"all":{"metrics":{"shipsDestroyed":10,"shipsLost":2},"ranks":{"overall":99}},"solo":{"metrics":{"shipsDestroyed":4,"shipsLost":1}}},
                             "weekly":{"all":{"metrics":{"shipsDestroyed":3,"shipsLost":0}}}},
                 "weeklyLabels":{"solo":{"shipsDestroyed":1},"#:5+":{"shipsDestroyed":2}}}
                """, "application/json")
            : c.Args[0] == "1" ? FakeResponse.Text("{\"error\":\"no such entity\"}", "application/json")
            : c.Args[0] == "2" ? FakeResponse.Text("[]", "application/json")
            : FakeResponse.Text("", "text/plain", status: 500));
        web.Map(Host, HttpMethod.Get, "api/killID/{}", c => FakeResponse.Text(c.Args[0] is "31" or "66" ? "[{\"killmail_id\":31}]" : c.Args[0] is "32" or "61" or "62" or "63" or "64" or "65" ? "[]" : "x",
                                                                              "application/json", status: c.Args[0] == "33" ? 404 : 200));

        // R2Z2: a stream whose sequence numbers are minutes past midnight; the first 40 have expired.
        web.Map(R2, HttpMethod.Get, "ephemeral/sequence.json", _ => FakeResponse.Text("{\"sequence\":200}", "application/json"));
        web.Map(R2, HttpMethod.Get, "ephemeral/{}", c =>
        {
            var n = int.Parse(c.Args[0].Replace(".json", ""), System.Globalization.CultureInfo.InvariantCulture);
            return n < 40 || n > 200 ? FakeResponse.Text("", "application/json", status: 404)
                 : n == 150 ? FakeResponse.Text("{\"esi\":{}}", "application/json")
                 : FakeResponse.Text($"{{\"hash\":\"e{n}\",\"esi\":{Kill(1000 + n, PilotA, Corp, n)}}}", "application/json");
        });
        web.Map(R2, HttpMethod.Get, "history/raw/{}", c => DumpFor?.Invoke(c.Args[0]) ?? (c.Args[0] switch
        {
            "20261212.json" => FakeResponse.Text($"{{\"41\":{Kill(41, PilotA, Corp)},\"42\":{Kill(42, 91_991_050, 98_991_050)},\"43\":{Kill(43, 91_991_051, Corp)}}}", "application/json"),
            _ => FakeResponse.Text("", "application/json", status: 404),
        }));

        var refs = await zkb.GetKillRefsAsync("character", PilotA, 3600);
        Check("kill list: ids with their hash, those without left out", refs.SequenceEqual([(11, "aa")]), string.Join(", ", refs));
        Check("kill list: an answer that cannot be read is none", (await zkb.GetKillRefsAsync("corporation", Corp, 3600)).Count == 0);
        Check("kill list: only characters and corporations", Throws(() => zkb.GetKillRefsAsync("alliance", 1, 1)));

        var page = await zkb.GetEntityPageAsync("character", PilotA, 1);
        Check("page: the kills with a hash and an id", page.Problem is null && page.Kills?.Select(k => (k.Kill.KillMailId, k.Hash)).SequenceEqual([(21, "h21")]) == true,
            page.Problem ?? string.Join(", ", page.Kills!.Select(k => k.Kill.KillMailId)));
        Check("page: zKillboard's own message", (await zkb.GetEntityPageAsync("character", PilotA, 2)).Problem == string.Format(DataText.ZkbSaid, "made-up refusal"));
        Check("page: an answer of another shape", (await zkb.GetEntityPageAsync("character", PilotA, 3)).Problem == DataText.ZkbUnexpectedAnswer);
        Check("page: an HTTP error", (await zkb.GetEntityPageAsync("character", PilotA, 4)).Problem == string.Format(DataText.ZkbAnsweredHttp, 503));
        Check("page: past the last it serves", (await zkb.GetEntityPageAsync("character", PilotA, ZkillboardApiClient.MaxEntityPage + 1)).Problem
                                               == string.Format(DataText.ZkbServesNoFurther, ZkillboardApiClient.MaxEntityPage));
        Check("page: nowhere to reach", (await zkb.GetEntityPageAsync("alliance", 1, 1)).Problem == DataText.ZkbUnreachable);
        Check("page: only the three kinds", Throws(() => zkb.GetEntityPageAsync("faction", 1, 1)));

        var stats = (await zkb.GetEntityStatsAsync("character", PilotA)).Stats;
        Check("stats: all time from the totals, ranks from the rankings",
            stats?.AllTime is { ShipsDestroyed: 120, ShipsLost: 30, PointsDestroyed: 900, SoloKills: 12, SoloLosses: 3, IskDestroyed: 1.5e10 } && stats.AllTime.Ranks?.Overall == 4321,
            $"{stats?.AllTime}");
        // (12 × 1 + 8 × 2) / 20 = 1.4
        Check("stats: the average gang from the attacker buckets", stats?.AllTime.AvgGangSize == 1.4, $"{stats?.AllTime.AvgGangSize}");
        Check("stats: 90 days, solo from its solo rankings", stats?.Recent is { ShipsDestroyed: 10, ShipsLost: 2, SoloKills: 4, SoloLosses: 1, IsEmpty: false } && stats.Recent.Ranks?.Overall == 99);
        // (1 × 1 + 2 × 5) / 3 = 3.7
        Check("stats: 7 days, solo from its own bucket where unranked", stats?.Weekly is { ShipsDestroyed: 3, SoloKills: 1, AvgGangSize: 3.7, Ranks: null }, $"{stats?.Weekly}");
        Check("stats: none on record is no problem", (await zkb.GetEntityStatsAsync("character", 1)) is { Stats: null, Problem: null });
        Check("stats: an odd answer", (await zkb.GetEntityStatsAsync("character", 2)).Problem == DataText.ZkbUnexpectedAnswer);
        Check("stats: an HTTP error", (await zkb.GetEntityStatsAsync("character", 3)).Problem == string.Format(DataText.ZkbAnsweredHttp, 500));
        Check("stats: nowhere to reach", (await zkb.GetEntityStatsAsync("corporation", 3)).Problem == DataText.ZkbUnreachable);
        Check("stats: an empty period", ZkillboardApiClient.ZkbPeriod.None.IsEmpty);

        Check("kill on zKillboard: there", await zkb.KillExistsOnZkbAsync(31) == true);
        Check("kill on zKillboard: not there", await zkb.KillExistsOnZkbAsync(32) == false);
        Check("kill on zKillboard: can't tell", await zkb.KillExistsOnZkbAsync(33) is null && await zkb.KillExistsOnZkbAsync(34) is null);

        Check("stream: the head", await zkb.GetSequenceAsync() == 200);
        var e = await zkb.GetEphemeralAsync(120);
        Check("stream: an entry, its hash and kill", e.Answer == ZkillboardApiClient.R2Z2Answer.Found && e.Kill is { Hash: "e120" } && e.Kill.Kill.KillMailId == 1120);
        Check("stream: expired", (await zkb.GetEphemeralAsync(10)).Answer == ZkillboardApiClient.R2Z2Answer.Missing);
        Check("stream: no hash", (await zkb.GetEphemeralAsync(150)).Answer == ZkillboardApiClient.R2Z2Answer.Missing);
        var at = await zkb.FindSequenceAtAsync(Base.AddMinutes(100));
        Check("stream: where a time falls, past the expired ones", at == 100, $"{at}");
        Check("stream: a time after the head is the head", await zkb.FindSequenceAtAsync(Base.AddDays(1)) == 200);

        var tracked = new List<long>();
        await foreach (var k in zkb.GetDailyDumpAsync(new DateOnly(2026, 12, 12), new HashSet<long> { PilotA }, new HashSet<long> { Corp }))
            tracked.Add(k.Kill.KillMailId);
        Check("daily dump: only kills of those followed, by pilot or corporation", tracked.Order().SequenceEqual([41L, 43L]), string.Join(", ", tracked));
        var status = new ZkillboardApiClient.DumpStatus();
        var everything = new List<long>();
        await foreach (var k in zkb.GetDailyDumpAsync(new DateOnly(2026, 12, 12), status: status)) everything.Add(k.Kill.KillMailId);
        Check("daily dump: everything when nobody is named", everything.Count == 3 && status.Available);
        var none = 0;
        await foreach (var _ in zkb.GetDailyDumpAsync(new DateOnly(2026, 12, 11))) none++;
        Check("daily dump: a day not yet published", none == 0);

        // A refusal pauses every R2Z2 request: for as long as it says, or five minutes.
        var fresh = new ZkillboardApiClient(w.Get<IHttpClientFactory>(), w.Get<AppErrorLogger>());
        web.Arm("ephemeral/sequence.json", null, () => { var r = FakeResponse.Text("exceeded rate limit", "text/plain", status: 429); r.Headers["Retry-After"] = "120"; return r; });
        Check("refused: no head", await fresh.GetSequenceAsync() is null);
        var until = fresh.R2Z2PausedUntil;
        Check("refused: paused as long as asked", until is { } u && Math.Abs((u - DateTimeOffset.UtcNow).TotalSeconds - 120) < 10, $"{until}");
        Check("refused: nothing more sent meanwhile", (await fresh.GetEphemeralAsync(120)).Answer == ZkillboardApiClient.R2Z2Answer.Refused && await fresh.FindSequenceAtAsync(Base) is null);
        var threw = false;
        try { await foreach (var _ in fresh.GetDailyDumpAsync(new DateOnly(2026, 12, 12))) { } }
        catch (ZkillboardApiClient.R2Z2RefusedException ex) { threw = ex.Until == until; }
        Check("refused: a dump read says until when", threw);

        // Where the stream is now is asked once in ten minutes, whoever wants it: R2Z2 blocks an IP that asks more.
        var calm = new ZkillboardApiClient(w.Get<IHttpClientFactory>(), w.Get<AppErrorLogger>());
        var before = HeadRequests();
        await calm.GetSequenceAsync();
        var again = await calm.GetSequenceAsync();
        await calm.FindSequenceAtAsync(Base.AddMinutes(100));
        Check("stream: the head asked for once, then remembered", again == 200 && HeadRequests() - before == 1, $"{again}, {HeadRequests() - before}");
        using (AppClock.Use(new Later(TimeSpan.FromMinutes(11)))) await calm.GetSequenceAsync();
        Check("stream: the head asked for again ten minutes on", HeadRequests() - before == 2, $"{HeadRequests() - before}");

        await BrowserAsync(w);
    }

    /// <summary>How often the stream's head has been asked for.</summary>
    internal static int HeadRequests() => World.Web.Seen.Count(r => r.PathAndQuery.EndsWith("ephemeral/sequence.json", StringComparison.Ordinal));

    /// <summary>The clock, so much later than it is.</summary>
    internal sealed class Later(TimeSpan by) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + by;
    }

    /// <summary>Every slot and hold a killmail item can sit in, one item each: the detail lists them in the game's order.</summary>
    private static readonly int[] Flags = [27, 19, 11, 92, 125, 87, 158, 159, 90, 155, 133, 134, 181, 182, 135, 136, 137, 138, 139, 140, 141, 142, 143, 5, 999];

    /// <summary>The killmail browser over what zKillboard pages bring in: stored once, listed by every filter, opened.</summary>
    private static async Task BrowserAsync(World w)
    {
        var web = World.Web;
        const string Host = "zkillboard.com";
        var items = string.Join(",", Flags.Select((f, i) =>
            "{\"item_type_id\":" + (i % 2 == 0 ? TWeb : TMissile) + ",\"flag\":" + f + ",\"quantity_destroyed\":1,\"singleton\":0}"));
        var withItems = Kill(51, PilotA, Corp, minutes: 60).Replace("\"damage_taken\":100}", "\"damage_taken\":100,\"items\":[" + items + "]}", StringComparison.Ordinal);
        web.Map(Host, HttpMethod.Get, "api/allianceID/{}/page/{}", c => FakeResponse.Text(c.Args[1] == "1" ? $"[{withItems}]" : "[]", "application/json"));

        var browser = w.Get<KillmailBrowserService>();
        var first = await browser.PullEntityPageAsync(EntityKind.Pilot, PilotA, 1);
        Check("pull: a pilot's page stored", first is { Kills: 1, Stored: 1, Reached: true } && first.Oldest == Base, $"{first}");
        Check("pull: again, nothing new", await browser.PullEntityPageAsync(EntityKind.Pilot, PilotA, 1) is { Kills: 1, Stored: 0 });
        Check("pull: refused, said why", await browser.PullEntityPageAsync(EntityKind.Pilot, PilotA, 2) is { Reached: false, Problem: { Length: > 0 } });
        Check("pull: not a kind zKillboard keeps", await browser.PullEntityPageAsync(EntityKind.Agent, 1, 1) is { Reached: false, Problem: null }
                                                   && await browser.PullEntityPageAsync(EntityKind.Pilot, 0, 1) is { Reached: false });
        Check("pull: an alliance's page, items and all", await browser.PullEntityPageAsync(EntityKind.Alliance, Alliance1, 1) is { Kills: 1, Stored: 1 });
        Check("pull: past its last page", await browser.PullEntityPageAsync(EntityKind.Alliance, Alliance1, 2) is { Kills: 0, Reached: true });

        var s1 = await browser.ZkbStatsAsync(EntityKind.Pilot, PilotA);
        var s2 = await browser.ZkbStatsAsync(EntityKind.Pilot, PilotA);
        Check("stats: asked once, kept", s1.Stats is not null && ReferenceEquals(s1, s2));
        Check("stats: none for a kind zKillboard does not keep", await browser.ZkbStatsAsync(EntityKind.Station, 1) is { Stats: null, Problem: null });

        async Task<List<int>> List(string? character = null, string? corporation = null, string? ship = null, string? system = null,
                                   DateOnly? from = null, DateOnly? thru = null, int solarSystem = 0, bool shown = false,
                                   DateTimeOffset? since = null, DateTimeOffset? before = null, IReadOnlyCollection<long>? involved = null) =>
            [.. (await browser.GetListAsync(0, 100, from, thru, character, corporation, ship, system, solarSystem, matchShownNames: shown,
                                            since: since, before: before, involvedCharacterIds: involved)).Rows
                .Select(r => r.KillMailId).Where(id => id is 21 or 51).Order()];
        Check("list: both kills", (await List()).SequenceEqual([21, 51]));
        Check("list: by the victim's name, any case", (await List(character: "pilot ALPHA")).SequenceEqual([21, 51]));
        Check("list: by a name nobody has", (await List(character: "Nobody Atall")).Count == 0);
        Check("list: by corporation", (await List(corporation: "made-up hold")).SequenceEqual([21, 51]) && (await List(corporation: "Made-up Holdings", shown: true)).SequenceEqual([21, 51]));
        Check("list: by a corporation nobody has", (await List(corporation: "Nobody Corp")).Count == 0);
        Check("list: by hull", (await List(ship: "jump freighter", shown: true)).SequenceEqual([21, 51]) && (await List(ship: "Covert")).Count == 0);
        Check("list: by system or region", (await List(system: "ns-three")).SequenceEqual([21, 51]) && (await List(system: "Reg-Alpha", shown: true)).SequenceEqual([21, 51])
                                            && (await List(system: "Ns-Six")).Count == 0);
        Check("list: by day", (await List(from: DateOnly.FromDateTime(Base.UtcDateTime), thru: DateOnly.FromDateTime(Base.UtcDateTime))).SequenceEqual([21, 51])
                              && (await List(from: DateOnly.FromDateTime(Base.UtcDateTime.AddDays(1)))).Count == 0);
        Check("list: by time", (await List(since: Base.AddMinutes(30))).SequenceEqual([51]) && (await List(before: Base.AddMinutes(30))).SequenceEqual([21]));
        Check("list: in one system", (await List(solarSystem: S3)).SequenceEqual([21, 51]) && (await List(solarSystem: S5)).Count == 0);
        Check("list: anyone involved", (await List(involved: [91_991_099])).SequenceEqual([21, 51]) && (await List(involved: [])).Count == 0);

        var detail = await browser.GetDetailAsync(51);
        Check("detail: found", detail is not null && await browser.GetDetailAsync(1) is null);
        if (detail is null) return;
        var groups = detail.SlotGroups.Select(g => g.GroupName).ToList();
        Check("detail: a section for every slot and hold, in the game's order, the hull last",
            groups.Count == Flags.Length + 1 && groups[0] == CorpText.SlotHigh && groups[1] == CorpText.SlotMid && groups[2] == CorpText.SlotLow
            && groups.Contains(CorpText.SlotCargoHold) && groups[^2] == CorpText.KillmailGroupOther && groups[^1] == CorpText.SlotShip,
            string.Join(" | ", groups));
        Check("detail: who and where", detail is { VictimCharId: PilotA, SystemId: S3, SystemName: "Ns-Three", VictimDamageTaken: 100 } && detail.Attackers.Count == 1);
    }

    private static bool Throws(Func<Task> act)
    {
        try { act().GetAwaiter().GetResult(); return false; }
        catch (ArgumentOutOfRangeException) { return true; }
    }
}
