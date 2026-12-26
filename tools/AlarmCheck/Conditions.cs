using System.Text.Json;
using EveConsole.Alarms;
using EveConsole.Alarms.Conditions;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.AlarmCheck.Checks;
using static EveConsole.Tools.AlarmCheck.Seed;

namespace EveConsole.Tools.AlarmCheck;

/// <summary>
/// Each check an alarm can watch, fed made-up rows and asked what matched. A wrong answer here is
/// an alarm that stays quiet while a freighter sits on an undock, or one that shouts about a fight
/// long over; both look like a working alarm until the night it matters.
/// </summary>
internal static class ConditionChecks
{
    private static World _w = null!;
    private static AlarmConditionRegistry Registry => _w.Get<AlarmConditionRegistry>();

    public static async Task RunAsync(World w)
    {
        _w = w;
        await w.WithAsync(Universe);

        await UndockAsync();
        await AdriftAsync();
        await GameLogAsync();
        await StoreOrdersAsync();
        await MarketAsync();
        await SqlAsync();
        await TimerAsync();
        await PiAsync();
        Registered();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    internal static Task<IReadOnlyList<AlarmMatch>> EvalAsync(string type, string json, DateTimeOffset? now = null,
                                                              long alarmId = 1, IReadOnlySet<string>? seen = null, int poll = 60, string by = "user") =>
        Registry.Find(type)!.EvaluateAsync(JsonElement.Parse(json), new AlarmEvaluationContext
        {
            DbFactory = _w.Db, ConnectionString = "", Now = now ?? DateTimeOffset.UtcNow,
            Alarm = new Alarm { Id = alarmId, PollSeconds = poll, ConditionJson = json, ConditionType = type, CreatedBy = by },
            Seen = seen ?? new HashSet<string>(),
        });

    private static string Keys(IEnumerable<AlarmMatch> m) => string.Join(" ", m.Select(x => x.Key));
    private static string Says(IEnumerable<AlarmMatch> m) => string.Join(" | ", m.Select(x => x.Summary));
    private static object? D(AlarmMatch m, string key) => m.Detail is { } d && d.TryGetValue(key, out var v) ? v : null;

    // ── Undocks ────────────────────────────────────────────────────────────────

    private static async Task UndockAsync()
    {
        var now = DateTimeOffset.UtcNow;
        const long KappaShip = 7_001, LambdaShip = 7_002, NuPod = 7_003, MuShip = 7_004;

        await _w.WithAsync(db =>
        {
            // Kappa left the station two minutes ago in a frigate: an autocannon with 50 small rounds
            // aboard (and 500 medium ones it cannot load), and a laser with no crystal.
            db.CharacterStatuses.Add(new CharacterStatus
            {
                CharacterId = PilotKappa, Online = true, SolarSystemId = Kappa, ShipTypeId = Frigate, ShipItemId = KappaShip,
                UndockedAt = now.AddMinutes(-2), UndockedFromId = Station, UndockedSystemId = Kappa,
                UndockedShipTypeId = Frigate, UndockedShipItemId = KappaShip, UndockedShipName = "Kappa's Frigate",
            });
            // Lambda left the keep a minute ago in a jump freighter: nothing fitted, 3,000 isotopes aboard.
            db.CharacterStatuses.Add(new CharacterStatus
            {
                CharacterId = PilotLambda, Online = true, SolarSystemId = Lambda, ShipTypeId = JumpFreighter, ShipItemId = LambdaShip,
                UndockedAt = now.AddMinutes(-1), UndockedFromId = Keep, UndockedSystemId = Lambda,
            });
            // Nu left in a pod three minutes ago, and Mu half an hour ago: too old to be news.
            db.CharacterStatuses.Add(new CharacterStatus
            {
                CharacterId = PilotNu, Online = true, SolarSystemId = Kappa, ShipTypeId = Pod, ShipItemId = NuPod,
                UndockedAt = now.AddMinutes(-3), UndockedFromId = Station, UndockedSystemId = Kappa,
            });
            db.CharacterStatuses.Add(new CharacterStatus
            {
                CharacterId = PilotMu, Online = true, SolarSystemId = Mu, ShipTypeId = Frigate, ShipItemId = MuShip,
                UndockedAt = now.AddMinutes(-30), UndockedSystemId = Mu,
            });

            CharacterAsset Item(long id, long owner, int type, long at, string flag, int qty) => new()
            {
                ItemId = id, OwnerId = owner, OwnerType = "character", TypeId = type, LocationId = at, LocationType = "item",
                LocationFlag = flag, Quantity = qty, RootLocationId = Station, RootLocationType = "station",
            };
            db.EsiAssets.AddRange(
                Item(KappaShip, PilotKappa, Frigate, Station, "Hangar", 1),
                Item(7_101, PilotKappa, Autocannon, KappaShip, "HiSlot0", 1),
                Item(7_102, PilotKappa, Laser, KappaShip, "HiSlot1", 1),
                Item(7_103, PilotKappa, RoundsS, KappaShip, "Cargo", 50),
                Item(7_104, PilotKappa, RoundsM, KappaShip, "Cargo", 500),
                Item(LambdaShip, PilotLambda, JumpFreighter, Keep, "Hangar", 1),
                Item(7_201, PilotLambda, Isotopes, LambdaShip, "SpecializedFuelBay", 2_000),
                Item(7_202, PilotLambda, Isotopes, LambdaShip, "Cargo", 1_000),
                Item(NuPod, PilotNu, Pod, Station, "Hangar", 1));
            db.EsiCallRecords.Add(new ApiCallRecord { OwnerId = PilotKappa, OwnerType = "character", Endpoint = "char.assets", LastCalledAt = now.AddMinutes(-20) });
        });

        const string T = "ship_undock";
        var all = await EvalAsync(T, "{}");
        Check("undock: every recent undock, newest first, none older than the lookback",
            all.Select(m => D(m, "character")).SequenceEqual(["Pilot Lambda", "Pilot Kappa", "Pilot Nu"]), Says(all));
        Check("undock: the key is the pilot and the moment", all.Count == 3 && all[0].Key.StartsWith($"undock:{PilotLambda}|", StringComparison.Ordinal), Keys(all));
        Check("undock: the summary names place, system and hull",
            all.Count == 3 && all[1].Summary == "Pilot Kappa undocked from Sys-Kappa I - Test Yard in Sys-Kappa, flying a Test Frigate", all.ElementAtOrDefault(1)?.Summary ?? "");
        Check("undock: a structure is named from the structures list",
            all.Count == 3 && all[0].Summary.Contains("from Sys-Lambda - Test Keep", StringComparison.Ordinal), all.ElementAtOrDefault(0)?.Summary ?? "");
        Check("undock: a pod is said as a pod", all.Count == 3 && D(all[2], "is_pod") is true && all[2].Summary.EndsWith("flying a pod", StringComparison.Ordinal), all.ElementAtOrDefault(2)?.Summary ?? "");

        async Task Who(string what, string json, params string[] pilots)
        {
            var got = await EvalAsync(T, json);
            var names = got.Select(m => D(m, "character") as string).ToList();
            Check($"undock: {what}", names.SequenceEqual(pilots), $"{json} → {string.Join(", ", names)}");
        }
        await Who("from a named system", """{"locations":["sys-kappa"]}""", "Pilot Kappa", "Pilot Nu");
        await Who("from a named region", """{"locations":"Reg-Kappa"}""", "Pilot Lambda", "Pilot Kappa", "Pilot Nu");
        await Who("from a named structure", """{"locations":["Sys-Lambda - Test Keep"]}""", "Pilot Lambda");
        await Who("from a place nobody left", """{"locations":["Sys-Mu"]}""");
        await Who("in a named class", """{"ships":["Frigate"]}""", "Pilot Kappa");
        await Who("in a named hull", """{"ships":["test jump freighter"]}""", "Pilot Lambda");
        await Who("in a pod", """{"ships":["Pod"]}""", "Pilot Nu");
        await Who("not fit: a pod has no slots and is neither", """{"fit":"Not fit"}""", "Pilot Lambda");
        await Who("fit", """{"fit":"Fit"}""", "Pilot Kappa");
        await Who("an agent's synonym for not fit", """{"fit":"unfit"}""", "Pilot Lambda");
        await Who("fuel lower than: only a jump drive has fuel to be short of", """{"fuel":"Lower than","fuel_units":5000}""", "Pilot Lambda");
        await Who("fuel not lower than", """{"fuel":"at least","fuel_units":"2,000"}""", "Pilot Lambda");
        await Who("fuel enough is not short", """{"fuel":"below","fuel_units":3000}""");
        await Who("ammunition short: the medium rounds do not fit the small gun", """{"ammo":"Lower than","ammo_units":100}""", "Pilot Kappa");
        await Who("ammunition never short with no crystal for the laser", """{"ammo":"Not lower than","ammo_units":10}""");

        var fuel = await EvalAsync(T, """{"fuel":"Lower than","fuel_units":5000}""");
        Check("undock: fuel short is said with its numbers",
            fuel.Count == 1 && fuel[0].Summary.Contains("3,000 Test Isotopes, under 5,000", StringComparison.Ordinal), Says(fuel));
        var ammo = await EvalAsync(T, """{"ammo":"Lower than","ammo_units":100}""");
        Check("undock: each short gun named, the crystal as a crystal, the snapshot's age given",
            ammo.Count == 1 && ammo[0].Summary.Contains("Test Laser without a crystal", StringComparison.Ordinal)
            && ammo[0].Summary.Contains("Test Autocannon down to 50 rounds", StringComparison.Ordinal)
            && ammo[0].Summary.Contains("EVE)", StringComparison.Ordinal), Says(ammo));
        var unfit = await EvalAsync(T, """{"fit":"Not fit"}""");
        Check("undock: nothing fitted is said", unfit.Count == 1 && unfit[0].Summary.Contains("nothing fitted", StringComparison.Ordinal), Says(unfit));

        var c = Registry.Find(T)!;
        var cfg = JsonElement.Parse("""{"locations":["A","B","C","D"],"ships":["Frigate"],"fit":"Not fit","fuel":"Lower than","fuel_units":100,"ammo":"Not lower than"}""");
        Check("undock: describe lists every filter", c.Describe(cfg) == "Undock from A, B, C +1 in Frigate — not fit, jump fuel under 100, ammo at least 1,000", c.Describe(cfg));
        Check("undock: describe with nothing set", c.Describe(JsonElement.Parse("{}")) == "Undock in any ship, anywhere", c.Describe(JsonElement.Parse("{}")));
        var said = c.Announcement(cfg, [.. unfit, .. ammo]) ?? "";
        Check("undock: the announcement says who, where and what is wrong",
            said.Contains("Pilot Lambda", StringComparison.Ordinal) && said.Contains("Sys-Lambda", StringComparison.Ordinal)
            && said.Contains("Pilot Kappa", StringComparison.Ordinal), said);
        Check("undock: one match titles the dialog with the pilot", c.DefaultText("x", cfg, unfit).Title.Contains("Pilot Lambda", StringComparison.Ordinal), c.DefaultText("x", cfg, unfit).Title);
        Check("undock: several are counted", c.DefaultText("x", cfg, all).Title.Contains('3', StringComparison.Ordinal), c.DefaultText("x", cfg, all).Title);

        var upgraded = ShipUndockCondition.UpgradeConfig("""{"unfit":true,"fuel_below":200,"ammo_below":0,"ships":["Frigate"]}""") ?? "";
        Check("undock: the old config shape is rewritten into the choices",
            upgraded.Contains("\"fit\":\"Not fit\"", StringComparison.Ordinal) && upgraded.Contains("\"fuel_units\":200", StringComparison.Ordinal)
            && upgraded.Contains("\"ammo_units\":1", StringComparison.Ordinal) && upgraded.Contains("\"ships\"", StringComparison.Ordinal)
            && !upgraded.Contains("unfit", StringComparison.Ordinal), upgraded);
        Check("undock: a config already in the new shape is left alone", ShipUndockCondition.UpgradeConfig("""{"fit":"Fit"}""") is null);
        Check("undock: junk is left alone", ShipUndockCondition.UpgradeConfig("not json") is null && ShipUndockCondition.UpgradeConfig("[1]") is null);

        foreach (var p in new[] { "locations", "ships", "fit", "fuel", "ammo", "other" })
            _ = c.ScreenField(p);
        Check("undock: the editor has words for its choices", c.ScreenOption("fit", "Not fit") is { Length: > 0 } && c.ScreenOption("fit", "?") is null);
    }

    // ── Undocked too long ──────────────────────────────────────────────────────

    private static async Task AdriftAsync()
    {
        const string T = "undocked_too_long";
        var now = DateTimeOffset.UtcNow;
        await _w.ClearAsync("CharacterStatuses");
        var undock = now.AddSeconds(-130);
        await _w.WithAsync(db =>
        {
            db.CharacterStatuses.Add(new CharacterStatus
            {
                CharacterId = PilotLambda, Online = true, SolarSystemId = Lambda, ShipTypeId = Freighter, ShipName = "Slow Boat",
                UndockedAt = undock, UndockedSystemId = Lambda,
            });
            // Kappa landed in Sys-Mu by jump drive forty seconds ago; Nu came through the gate into Sys-Lambda.
            db.CharacterStatuses.Add(new CharacterStatus
            {
                CharacterId = PilotKappa, Online = true, SolarSystemId = Mu, ShipTypeId = JumpFreighter,
                SystemChangedAt = now.AddSeconds(-40), PreviousSystemId = Kappa,
            });
            db.CharacterStatuses.Add(new CharacterStatus
            {
                CharacterId = PilotNu, Online = true, SolarSystemId = Lambda, ShipTypeId = JumpFreighter,
                SystemChangedAt = now.AddSeconds(-40), PreviousSystemId = Kappa,
            });
            db.AppPreferences.Add(new AppPreference { Key = "agent.user_name", Value = "Sam" });
        });

        const string Cfg = """{"ships":["Freighter"],"stage1_seconds":60,"stage2_seconds":120,"stage3_seconds":180,"snooze_minutes":10}""";
        var episode = ShipAdriftCondition.EpisodeKey(undock);
        var got = await EvalAsync(T, Cfg, now);
        Check("adrift: past stage two of three, stage two is due",
            got.Count == 1 && got[0].Key == $"adrift:{PilotLambda}|{episode}|-|2" && IAlarmCondition.StageOf(got[0]) == 2, Keys(got));
        Check("adrift: the summary says who, what, where and how long",
            got.Count == 1 && got[0].Summary == "Pilot Lambda — Test Freighter undocked in Sys-Lambda for 2 min, not docked (stage 2)", Says(got));

        var c = Registry.Find(T)!;
        var cfg = JsonElement.Parse(Cfg);
        Check("adrift: the stage's line names the person at the keyboard", (c.Announcement(cfg, got) ?? "").Contains("Sam", StringComparison.Ordinal), c.Announcement(cfg, got) ?? "");
        Check("adrift: the agent is told to wait for any reply",
            (c.AgentPrompt(cfg, got) ?? "").Contains("Stage 2 of 3", StringComparison.Ordinal), c.AgentPrompt(cfg, got) ?? "");
        Check("adrift: one ship, the body names it", c.DefaultText("x", cfg, got).Body.Contains("Pilot Lambda", StringComparison.Ordinal), c.DefaultText("x", cfg, got).Body);
        Check("adrift: describe", c.Describe(cfg).StartsWith("Freighter undocked too long — 60s, 120s, 180s after undock; quiet 10 min", StringComparison.Ordinal), c.Describe(cfg));
        Check("adrift: no ships named, nothing watched", (await EvalAsync(T, """{"stage1_seconds":60}""", now)).Count == 0);
        Check("adrift: no stage set, nothing watched", (await EvalAsync(T, """{"ships":["Freighter"]}""", now)).Count == 0);
        Check("adrift: a hull not named is not watched", (await EvalAsync(T, """{"ships":["Frigate"],"stage1_seconds":60}""", now)).Count == 0);
        Check("adrift: before the first stage nothing is due", (await EvalAsync(T, Cfg, undock.AddSeconds(30))).Count == 0);

        // A reply: quiet for the snooze, on this episode only.
        const long AlarmId = 900;
        await _w.WithAsync(db => db.AlarmSnoozes.Add(new AlarmSnooze { AlarmId = AlarmId, ScopeKey = $"{PilotLambda}", Episode = episode, Until = now.AddMinutes(5) }));
        Check("adrift: acknowledged, quiet until the snooze lapses", (await EvalAsync(T, Cfg, now, AlarmId)).Count == 0);
        var resets = await c.ActivityResetsAsync(cfg, Ctx(AlarmId, now));
        Check("adrift: activity while quiet keeps the later of the snooze and the first stage",
            resets.Count == 1 && !resets[0].Ringing && Math.Abs((resets[0].Until - now.AddMinutes(5)).TotalSeconds) < 1, string.Join(", ", resets));
        var later = now.AddMinutes(6);
        var after = await EvalAsync(T, Cfg, later, AlarmId);
        Check("adrift: when the snooze lapses the stages start over from it",
            after.Count == 1 && IAlarmCondition.StageOf(after[0]) == 2 && after[0].Key.Contains('|' + now.AddMinutes(5).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss") + '|', StringComparison.Ordinal),
            Keys(after));
        var ringing = await c.ActivityResetsAsync(cfg, Ctx(AlarmId, later));
        Check("adrift: activity while a stage is due quiets it for the snooze, ringing",
            ringing.Count == 1 && ringing[0].Ringing && Math.Abs((ringing[0].Until - later.AddMinutes(10)).TotalSeconds) < 1, string.Join(", ", ringing));
        Check("adrift: still holds while undocked and the snooze is over",
            await c.StillHoldsAsync(AlarmId, $"{PilotLambda}", episode, _w.Db, CancellationToken.None) == false);   // snoozed until now+5
        Check("adrift: another episode is not quieted by this snooze",
            await c.StillHoldsAsync(AlarmId + 1, $"{PilotLambda}", episode, _w.Db, CancellationToken.None));
        Check("adrift: a scope that is not a pilot never holds", !await c.StillHoldsAsync(AlarmId, "nobody", episode, _w.Db, CancellationToken.None));

        // Pressing stop ends it.
        await _w.WithAsync(db => db.GameLogEvents.Add(new GameLogEvent
        {
            OccurredAt = GameLogRules.FormatTimestamp(undock.AddSeconds(10)), Kind = GameLogRules.KindShipStopped,
            CharacterId = PilotLambda, SourceFile = "made-up.txt", LineNumber = 1,
        }));
        Check("adrift: a stop after the undock ends it", (await EvalAsync(T, Cfg, now)).Count == 0);
        Check("adrift: and no longer holds", !await c.StillHoldsAsync(AlarmId + 1, $"{PilotLambda}", episode, _w.Db, CancellationToken.None));
        Check("adrift: unless stopping is not to end it",
            (await EvalAsync(T, Cfg.Replace("}", ""","stop_ends":false}""", StringComparison.Ordinal), now)).Count == 1);

        // Jump arrivals: a landing in a system no gate leads to from where it was.
        var landed = await EvalAsync(T, """{"arrivals":true,"stage1_seconds":30}""", now);
        Check("adrift: a jump landing is watched, a gate arrival is not",
            landed.Count == 1 && D(landed[0], "character") as string == "Pilot Kappa" && landed[0].Key.StartsWith("landed:", StringComparison.Ordinal), Says(landed));
        Check("adrift: a landing is said as one", landed.Count == 1 && landed[0].Summary.Contains("landed in Sys-Mu", StringComparison.Ordinal), Says(landed));
        var landCfg = JsonElement.Parse("""{"arrivals":true,"stage1_seconds":30}""");
        Check("adrift: the landing's line", (c.Announcement(landCfg, landed) ?? "").Length > 0 && c.DefaultText("x", landCfg, landed).Body.Contains("Sys-Mu", StringComparison.Ordinal));
        Check("adrift: describe a landing watch", c.Describe(landCfg).StartsWith("Any jump-capable hull landed and not docked", StringComparison.Ordinal), c.Describe(landCfg));
        Check("adrift: three stages' lines all differ",
            new[] { 1, 2, 3 }.Select(s => ShipAdriftCondition.StageLine(s, landed[0].Detail!)).Distinct().Count() == 3);

        // Docked: over.
        await _w.WithAsync(db => db.CharacterStatuses.Single(s => s.CharacterId == PilotKappa).StationId = Station);
        Check("adrift: docked, it no longer holds", !await c.StillHoldsAsync(AlarmId, $"{PilotKappa}", ShipAdriftCondition.EpisodeKey(now.AddSeconds(-40)), _w.Db, CancellationToken.None));
        foreach (var p in new[] { "arrivals", "stop_ends", "ships", "stage1_seconds", "stage2_seconds", "stage3_seconds", "snooze_minutes", "x" }) _ = c.ScreenField(p);
    }

    private static AlarmEvaluationContext Ctx(long alarmId, DateTimeOffset now, string json = "{}", string type = "") => new()
    {
        DbFactory = _w.Db, ConnectionString = "", Now = now,
        Alarm = new Alarm { Id = alarmId, PollSeconds = 60, ConditionJson = json, ConditionType = type },
    };

    // ── The game log ───────────────────────────────────────────────────────────

    private static async Task GameLogAsync()
    {
        const string T = "game_log_event";
        var now = DateTimeOffset.UtcNow;
        await _w.ClearAsync("GameLogEvents", "CharacterStatuses");
        var line = 0;
        GameLogEvent E(int secondsAgo, string kind, long who, string? by = null, string? corp = "XYZ", long? amount = null,
                       string? quality = null, string? target = null, string? near = null) => new()
        {
            OccurredAt = GameLogRules.FormatTimestamp(now.AddSeconds(-secondsAgo)), Kind = kind, CharacterId = who,
            SourceName = by, SourceShip = by is null ? null : "Test Frigate", SourceCorp = corp, Amount = amount, Quality = quality,
            TargetName = target, LocationName = near, SourceFile = "made-up.txt", LineNumber = ++line,
        };
        await _w.WithAsync(db =>
        {
            db.CharacterStatuses.Add(new CharacterStatus { CharacterId = PilotKappa, Online = true, SolarSystemId = Kappa });
            db.GameLogEvents.AddRange(
                E(60, GameLogRules.KindDecloaked, PilotKappa, near: "Test Gate"),
                // One fight: a hit before the window, joined by one inside it, the gap under two minutes.
                E(260, GameLogRules.KindDamageTaken, PilotKappa, "Hostile One", amount: 100),
                E(170, GameLogRules.KindDamageTaken, PilotKappa, "Hostile One", amount: 150),
                // A second fight after a gap of more than two minutes, with a second attacker and an NPC.
                E(20, GameLogRules.KindDamageTaken, PilotKappa, "Hostile Two", amount: 40),
                E(15, GameLogRules.KindDamageTaken, PilotKappa, "Test Rat", corp: null, amount: 5),
                E(30, GameLogRules.KindEwar, PilotKappa, "Hostile Two", quality: "Warp scramble attempt", target: "you!"),
                E(25, GameLogRules.KindEwar, PilotKappa, "Hostile Two", quality: "Warp disruption attempt", target: "someone else"),
                // Lambda is attacked, much too long ago.
                E(3_600, GameLogRules.KindDamageTaken, PilotLambda, "Hostile Three", amount: 999));
        });

        var all = await EvalAsync(T, "{}", now);
        Check("game log: a decloak, a scram and two fights", all.Count == 4, Says(all));
        var decloak = all.FirstOrDefault(m => (string?)D(m, "event") == "decloaked");
        Check("game log: the decloak says where", decloak?.Summary == "Pilot Kappa decloaked near Test Gate in Sys-Kappa", decloak?.Summary ?? "");
        var fights = all.Where(m => (string?)D(m, "event") == "attacked").OrderBy(m => (string?)D(m, "started_at"), StringComparer.Ordinal).ToList();
        Check("game log: a fight reaching back before the window is told from its first hit",
            fights.Count == 2 && (string?)D(fights[0], "started_at") == GameLogRules.FormatTimestamp(now.AddSeconds(-260))
            && fights[0].Summary.Contains("250 damage in 2 hits", StringComparison.Ordinal), Says(fights));
        Check("game log: the later fight counts only players",
            fights.Count == 2 && fights[1].Summary == "Pilot Kappa under attack by Hostile Two (Test Frigate) in Sys-Kappa — 40 damage in 1 hits", Says(fights));
        var scram = all.FirstOrDefault(m => (string?)D(m, "event") == "scrambled");
        Check("game log: a scram on you, not on someone else", scram?.Summary == "Pilot Kappa warp scrambled by Hostile Two (Test Frigate) in Sys-Kappa", scram?.Summary ?? "");

        var npcs = await EvalAsync(T, """{"players_only":false,"decloaked":false,"scrambled":false}""", now);
        Check("game log: NPCs counted when asked", npcs.Count == 2 && npcs.Any(m => m.Summary.Contains("45 damage in 2 hits", StringComparison.Ordinal)), Says(npcs));
        Check("game log: only the named pilots", (await EvalAsync(T, """{"characters":["Pilot Lambda"]}""", now)).Count == 0);
        Check("game log: nothing ticked, nothing watched", (await EvalAsync(T, """{"decloaked":false,"scrambled":false,"attacked":false}""", now)).Count == 0);
        Check("game log: a name no pilot has, nothing watched", (await EvalAsync(T, """{"characters":"Nobody"}""", now)).Count == 0);

        var c = Registry.Find(T)!;
        var cfg = JsonElement.Parse("""{"characters":["A","B","C","D"]}""");
        Check("game log: describe", c.Describe(cfg) == "Decloaked, warp scrambled, under attack, A, B, C +1; players only", c.Describe(cfg));
        Check("game log: describe with nothing ticked",
            c.Describe(JsonElement.Parse("""{"decloaked":false,"scrambled":false,"attacked":false}""")) == "No events ticked, any character");
        var said = c.Announcement(cfg, all) ?? "";
        Check("game log: the announcement says each", said.Contains("Test Gate", StringComparison.Ordinal) && said.Contains("Hostile Two", StringComparison.Ordinal), said);
        Check("game log: a single event titles the dialog", c.DefaultText("x", cfg, [scram!]).Title.Contains("Pilot Kappa", StringComparison.Ordinal));
        Check("game log: several are counted", c.DefaultText("x", cfg, all).Title.Contains('4', StringComparison.Ordinal), c.DefaultText("x", cfg, all).Title);
        Check("game log: polled every five seconds by default", c.DefaultPollSeconds == 5);
    }

    // ── Store orders ───────────────────────────────────────────────────────────

    private static async Task StoreOrdersAsync()
    {
        const string T = "store_order";
        var now = DateTimeOffset.UtcNow;
        var ids = new Dictionary<string, int>();
        await _w.WithAsync(db =>
        {
            db.Stores.Add(new Store { Id = 1, Name = "Test Shop", CharacterId = PilotKappa, CharacterName = "Pilot Kappa" });
            db.Stores.Add(new Store { Id = 2, Name = "Other Shop", CharacterId = PilotKappa, CharacterName = "Pilot Kappa" });
        });
        async Task<int> Add(string label, TrackedOrder o)
        {
            await _w.WithAsync(db => db.TrackedOrders.Add(o));
            return ids[label] = o.Id;
        }
        TrackedOrder O(int units, string status = "pending", string source = "", int store = 1, double days = 1) => new()
        {
            TypeId = Frigate, Units = units, Buyer = "Buyer One", PurchasePrice = 12_500_000, Status = status,
            FulfilmentSource = source, StoreId = store, CreatedAt = now.AddDays(-days),
        };
        var stock = await Add("stock", O(1, source: OrderFulfilmentService.SourceStock));
        var job   = await Add("job", O(2, source: OrderFulfilmentService.SourceJob));
        var part  = await Add("part", Set(O(5, source: OrderFulfilmentService.SourceContract), o => { o.LinkedContractId = 555; o.UnitsContracted = 2; o.OrderRef = "TS-5"; }));
        var deliv = await Add("delivered", Set(O(4), o => { o.UnitsDelivered = 1; }));
        var done  = await Add("done", Set(O(1, "completed"), o => o.CompletedOn = now.ToString("yyyy-MM-dd")));
        var gone  = await Add("canceled", Set(O(1, "canceled"), o => o.CompletedOn = now.ToString("yyyy-MM-dd")));
        var old   = await Add("old", Set(O(1, "completed", days: 60), o => o.CompletedOn = now.AddDays(-30).ToString("yyyy-MM-dd")));
        var offer = await Add("offer", Set(O(3), o =>
        {
            o.Side = StorePosting.Buy; o.LinkedContractId = 777; o.UnitsContracted = 3; o.ContractedPrice = 20_000_000;
        }));
        var elsewhere = await Add("elsewhere", O(1, store: 2));

        var all = await EvalAsync(T, "{}", now);
        AlarmMatch? K(string key) => all.FirstOrDefault(m => m.Key == key);
        Check("store: a new order is news, said with its price and where it stands",
            K($"order:{stock}:new") is { Silent: false } n && n.Summary == $"New order #{stock} at Test Shop: Test Frigate for Buyer One, 12,500,000 ISK — in stock — contract it",
            K($"order:{stock}:new")?.Summary ?? Keys(all));
        Check("store: its stock state is banked with it, not said twice", K($"order:{stock}:source:stock") is { Silent: true });
        Check("store: a part contracted says how much", K($"order:{part}:contract:555") is { } pc && pc.Summary.Contains("2 of 5 contracted", StringComparison.Ordinal), K($"order:{part}:contract:555")?.Summary ?? "");
        Check("store: a part delivered", K($"order:{deliv}:delivered:1") is { } dv && dv.Summary.Contains("1 of 4 delivered", StringComparison.Ordinal));
        Check("store: completed and canceled", K($"order:{done}:completed") is not null && K($"order:{gone}:canceled") is not null);
        Check("store: an order closed long ago is not looked at", all.All(m => !m.Key.StartsWith($"order:{old}:", StringComparison.Ordinal)));
        Check("store: an offer contracted to us asks more than quoted",
            K($"order:{offer}:contract:777") is { } oc && oc.Summary.Contains("asks 20,000,000 ISK against 12,500,000 quoted", StringComparison.Ordinal), K($"order:{offer}:contract:777")?.Summary ?? "");
        Check("store: a new offer", K($"order:{offer}:new") is { } on && on.Summary.Contains("waiting for their contract", StringComparison.Ordinal));
        Check("store: in build", K($"order:{job}:source:job") is { Silent: true });

        var seen = all.Where(m => m.Key.EndsWith(":new", StringComparison.Ordinal)).Select(m => m.Key).ToHashSet();
        var next = await EvalAsync(T, "{}", now, seen: seen);
        Check("store: once the order is known, its later states are news", next.FirstOrDefault(m => m.Key == $"order:{stock}:source:stock") is { Silent: false });
        var off = await EvalAsync(T, """{"new_orders":false,"canceled":false}""", now);
        Check("store: a kind switched off is banked silently, not dropped",
            off.First(m => m.Key == $"order:{stock}:new").Silent && off.First(m => m.Key == $"order:{gone}:canceled").Silent);
        var other = await EvalAsync(T, """{"store":"other shop"}""", now);
        Check("store: only the named store", other.Count == 1 && other[0].Key == $"order:{elsewhere}:new", Keys(other));

        var c = Registry.Find(T)!;
        var cfg = JsonElement.Parse("""{"store":"Test Shop","in_build":false}""");
        Check("store: describe", c.Describe(cfg) == "Store orders at Test Shop — new orders, in stock, contracted, accepted, canceled", c.Describe(cfg));
        Check("store: describe with all off",
            c.Describe(JsonElement.Parse("""{"new_orders":false,"in_stock":false,"in_build":false,"contracted":false,"accepted":false,"canceled":false}""")).EndsWith("nothing switched on", StringComparison.Ordinal));
        var spoken = c.Announcement(cfg, all) ?? "";
        Check("store: the announcement says the first four and counts the rest", spoken.Length > 0, spoken);
        foreach (var m in all.Concat(next)) { _ = c.DefaultText("x", cfg, [m]); _ = c.Announcement(cfg, [m]); }
        Check("store: one event titles the dialog", c.DefaultText("Alarm", cfg, [K($"order:{stock}:new")!]).Title != "Alarm");
        Check("store: ISK in words", StoreOrderCondition.Isk(1_500_000_000) == "1.5 billion ISK" && StoreOrderCondition.Isk(2_000) == "2 thousand ISK"
                                    && StoreOrderCondition.Isk(12) == "12 ISK" && StoreOrderCondition.Isk(3_250_000) == "3.25 million ISK");
        foreach (var p in new[] { "new_orders", "in_stock", "in_build", "contracted", "accepted", "canceled", "store", "x" }) _ = c.ScreenField(p);

        static TrackedOrder Set(TrackedOrder o, Action<TrackedOrder> change) { change(o); return o; }
    }

    // ── A market or contract price ─────────────────────────────────────────────

    private static async Task MarketAsync()
    {
        const string T = "market_contract";
        var now = DateTimeOffset.UtcNow;
        await _w.WithAsync(db =>
        {
            db.MarketPricingConfigs.Add(new MarketPricingConfig { Id = 1, LocationName = "Test Hub", LocationId = Station });
            MarketRawOrder O(long id, double price, int volume, bool buy = false) => new()
            {
                ConfigId = 1, OrderId = id, TypeId = Isotopes, IsBuyOrder = buy, Price = price, VolumeRemain = volume, VolumeTotal = volume,
                LocationId = Station, SystemId = Kappa, Issued = now, FetchedAt = now,
            };
            db.MarketRawOrders.AddRange(O(1, 4.5, 1_000), O(2, 6, 1_000), O(3, 4, 10), O(4, 3, 5_000, buy: true));
            ContractRecord C(int id, decimal price) => new()
            {
                ContractId = id, OwnerId = 0, OwnerType = "public", Type = "item_exchange", Status = "outstanding", Price = price,
                DateIssued = now.AddDays(-1), DateExpired = now.AddDays(10), RegionId = Region, Title = id == 11 ? "Cheap fuel" : null,
            };
            db.EsiContracts.AddRange(C(11, 4_000), C(12, 3_000), C(13, 9_000));
            db.EsiContractItems.AddRange(
                new ContractItem { ContractId = 11, RecordId = 1, TypeId = Isotopes, Quantity = 1_000, IsIncluded = true },
                // 12 bundles a frigate with its fuel; 13 is too dear.
                new ContractItem { ContractId = 12, RecordId = 1, TypeId = Isotopes, Quantity = 1_000, IsIncluded = true },
                new ContractItem { ContractId = 12, RecordId = 2, TypeId = Frigate, Quantity = 1, IsIncluded = true },
                new ContractItem { ContractId = 13, RecordId = 1, TypeId = Isotopes, Quantity = 1_000, IsIncluded = true });
        });

        var got = await EvalAsync(T, """{"item":"test isotopes","max_unit_price":5,"min_quantity":100}""", now);
        Check("market: a sell order under the price, and enough of it, on the market and on a contract",
            Keys(got) == "order:1 contract:11", Says(got));
        Check("market: the order says where", got.Count > 0 && got[0].Summary == "test isotopes × 1,000 at 4.50 ISK on the market in Sys-Kappa (Test Hub)", Says(got));
        Check("market: the contract says its unit price, its total and its title",
            got.Count > 1 && got[1].Summary == "test isotopes × 1,000 at 4.00 ISK each on a contract (4,000.00 ISK total) — \"Cheap fuel\"", Says(got));
        Check("market: a contract's expiry is kept", got.Count > 1 && D(got[1], "expires") is string { Length: > 0 }, $"{D(got.ElementAtOrDefault(1) ?? got[0], "expires")}");
        var bundled = await EvalAsync(T, """{"item":"Test Isotopes","max_unit_price":"5","source":"contracts","bundled_contracts":true}""", now);
        Check("market: a bundle counts when asked", Keys(bundled) == "contract:12 contract:11", Keys(bundled));
        Check("market: the market only", Keys(await EvalAsync(T, """{"item":"Test Isotopes","max_unit_price":5,"source":"market"}""", now)) == "order:3 order:1");
        Check("market: a market name that matches no hub", (await EvalAsync(T, """{"item":"Test Isotopes","max_unit_price":5,"source":"market","market":"Elsewhere"}""", now)).Count == 0);
        Check("market: a named hub", (await EvalAsync(T, """{"item":"Test Isotopes","max_unit_price":5,"source":"market","market":"hub"}""", now)).Count == 2);
        Check("market: an item that does not exist", (await EvalAsync(T, """{"item":"No Such Thing","max_unit_price":5}""", now)).Count == 0);
        Check("market: no price, nothing watched", (await EvalAsync(T, """{"item":"Test Isotopes"}""", now)).Count == 0);
        var c = Registry.Find(T)!;
        _ = c.Describe(JsonElement.Parse("""{"item":"Test Isotopes","max_unit_price":5,"min_quantity":100,"source":"market","market":"Hub"}"""));
        _ = c.Describe(JsonElement.Parse("{}"));
    }

    // ── A query of the capsuleer's own ─────────────────────────────────────────

    private static async Task SqlAsync()
    {
        const string T = "sql";
        var rows = await EvalAsync(T, """{"sql":"SELECT \"Id\", \"Name\" FROM \"Characters\" WHERE \"Name\" LIKE 'Pilot K%'","label_column":"Name"}""");
        Check("query: a row a match, keyed by its Id, said by the label", Keys(rows) == $"sql:{PilotKappa}" && Says(rows) == "Pilot Kappa", Keys(rows));
        var keyed = await EvalAsync(T, """{"sql":"SELECT \"Name\" AS who, 7 AS n FROM \"Characters\" WHERE \"Id\" = 91990002","key_column":"who"}""");
        Check("query: keyed by the column named, described by its values", Keys(keyed) == "sql:Pilot Lambda" && Says(keyed) == "who=Pilot Lambda, n=7", Says(keyed));
        var plain = await EvalAsync(T, """{"sql":"WITH x AS (SELECT 1 AS a) SELECT a FROM x;"}""");
        Check("query: a WITH query, and no Id, keys by the row", Keys(plain) == "sql:a=1", Keys(plain));
        Check("query: absent fires on no rows", Keys(await EvalAsync(T, """{"sql":"SELECT 1 WHERE 1 = 0","mode":"absent"}""")) == "absent");
        Check("query: absent is quiet while rows come back", (await EvalAsync(T, """{"sql":"SELECT 1","mode":"absent"}""")).Count == 0);
        Check("query: no query, nothing watched", (await EvalAsync(T, "{}")).Count == 0);
        foreach (var bad in new[] { "DELETE FROM \\\"Characters\\\"", "SELECT 1; DELETE FROM \\\"Characters\\\"" })
        {
            var threw = false;
            try { await EvalAsync(T, $$"""{"sql":"{{bad}}"}"""); }
            catch (InvalidOperationException) { threw = true; }
            Check($"query: refused, not run: {bad}", threw);
        }
        Check("query: nothing was deleted", await _w.ReadAsync(db => db.Characters.CountAsync()) == 4);
        // Nobody's alarm reads a key, and one the agent made reads no private conversation: it could send either away.
        foreach (var (what, sql, by) in new[]
        {
            ("the keys kept among the preferences", """SELECT * FROM \"AppPreferences\" """, "user"),
            ("a WITH that deletes", """WITH x AS (SELECT 1) DELETE FROM \"Characters\" """, "user"),
            ("a private conversation, for the agent", """SELECT * FROM \"JabberMessages\" """, "agent"),
        })
        {
            var threw = false;
            try { await EvalAsync(T, $$"""{"sql":"{{sql}}"}""", by: by); }
            catch (InvalidOperationException) { threw = true; }
            Check($"query: {what} is refused", threw);
        }
        Check("query: the capsuleer's own may read their conversations", (await EvalAsync(T, """{"sql":"SELECT COUNT(*) AS n FROM \"JabberMessages\""}""")).Count == 1);
        Check("query: still nothing deleted", await _w.ReadAsync(db => db.Characters.CountAsync()) == 4);

        var c = Registry.Find(T)!;
        Check("query: forgets keys that go away", c.ForgetsUnseenKeys);
        _ = c.Describe(JsonElement.Parse("""{"sql":"SELECT 1","mode":"absent"}"""));
        _ = c.Describe(JsonElement.Parse("{}"));
    }

    // ── A timer ────────────────────────────────────────────────────────────────

    private static async Task TimerAsync()
    {
        const string T = "timer";
        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        var once = await EvalAsync(T, """{"at":"2026-12-13T11:30:00Z"}""", now);
        Check("timer: due once its time has come", Keys(once) == "timer:2026-12-13T11:30:00Z" && Says(once) == "Timer due Sun 13 Dec 11:30 EVE", Says(once));
        Check("timer: not before", (await EvalAsync(T, """{"at":"2026-12-13T12:30:00Z"}""", now)).Count == 0);
        Check("timer: a time without an offset is EVE time", Keys(await EvalAsync(T, """{"at":"2026-12-13 11:00"}""", now)) == "timer:2026-12-13T11:00:00Z");
        var every = await EvalAsync(T, """{"at":"2026-12-13T10:00:00Z","repeat_every_seconds":1800}""", now);
        Check("timer: a repeat, every occurrence so far, newest first",
            Keys(every) == "timer:2026-12-13T12:00:00Z timer:2026-12-13T11:30:00Z timer:2026-12-13T11:00:00Z timer:2026-12-13T10:30:00Z timer:2026-12-13T10:00:00Z", Keys(every));
        var long_ = await EvalAsync(T, """{"at":"2026-12-12T05:30:00Z","repeat_every_seconds":3600}""", now);
        Check("timer: no further back than a day", long_.Count == 24 && long_[^1].Key == "timer:2026-12-12T12:30:00Z", $"{long_.Count} {long_.LastOrDefault()?.Key}");
        Check("timer: at most fifty at once", (await EvalAsync(T, """{"at":"2026-12-13T09:00:00Z","repeat_every_seconds":60}""", now)).Count == 50);
        Check("timer: a repeat not yet started", (await EvalAsync(T, """{"at":"2026-12-14T09:00:00Z","repeat_every_seconds":60}""", now)).Count == 0);
        Check("timer: no time, nothing", (await EvalAsync(T, """{"at":""}""", now)).Count == 0 && (await EvalAsync(T, "{}", now)).Count == 0);

        var local = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 13, 11, 0, 0));
        var atLocal = await EvalAsync(T, """{"at":"2026-12-13T11:00:00","zone":"local"}""", new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero));
        Check("timer: a local time is the PC's own clock",
            atLocal.Count == 1 && atLocal[0].Key == $"timer:{new DateTimeOffset(2026, 12, 13, 11, 0, 0, local).ToUniversalTime():yyyy-MM-ddTHH:mm:ss}Z"
            && atLocal[0].Summary.EndsWith(" local", StringComparison.Ordinal), Keys(atLocal));

        var c = Registry.Find(T)!;
        Check("timer: describe", c.Describe(JsonElement.Parse("""{"at":"2026-12-13T10:00:00Z","repeat_every_seconds":5400}""")) == "At Sun 13 Dec 2026 10:00 EVE, then every 01:30:00",
            c.Describe(JsonElement.Parse("""{"at":"2026-12-13T10:00:00Z","repeat_every_seconds":5400}""")));
        foreach (var (s, want) in new[] { (30, "30s"), (600, "10 min"), (7200, "2 h"), (172800, "2 d") })
            Check($"timer: an interval of {s}s reads {want}", c.Describe(JsonElement.Parse($$"""{"at":"2026-12-13T10:00:00Z","repeat_every_seconds":{{s}}}""")).EndsWith("every " + want, StringComparison.Ordinal));
        Check("timer: describe unset", c.Describe(JsonElement.Parse("{}")) == "Timer (not configured)");
        Check("timer: describe local", c.Describe(JsonElement.Parse("""{"at":"2026-12-13T10:00:00","zone":"local"}""")).EndsWith(" local", StringComparison.Ordinal));
    }

    // ── A planet ───────────────────────────────────────────────────────────────

    private static async Task PiAsync()
    {
        const string T = "pi";
        Check("planets: no colonies, nothing", (await EvalAsync(T, """{"watch":"extractors","lead_hours":"4"}""")).Count == 0);
        var c = Registry.Find(T)!;
        foreach (var json in new[] { "{}", """{"watch":"storage","lead_hours":2}""", """{"watch":"inputs"}""", """{"watch":"bogus","lead_hours":999}""" })
            Check($"planets: describe {json}", c.Describe(JsonElement.Parse(json)).Length > 0);
    }

    // ── What the editor and the agent are told ─────────────────────────────────

    private static void Registered()
    {
        foreach (var c in Registry.All)
        {
            Check($"{c.TypeKey}: has a name and a note on screen", c.ScreenName.Length > 0 && c.ScreenDescription.Length > 0);
            Check($"{c.TypeKey}: its schema serialises", JsonSerializer.Serialize(c.ParameterSchema).Length > 10);
            var schema = JsonSerializer.SerializeToElement(c.ParameterSchema);
            if (schema.TryGetProperty("properties", out var props))
                foreach (var p in props.EnumerateObject())
                {
                    _ = c.ScreenField(p.Name);
                    if (p.Value.TryGetProperty("enum", out var e))
                        foreach (var v in e.EnumerateArray()) _ = c.ScreenOption(p.Name, v.GetString() ?? "");
                }
            _ = c.ScreenSection("x");
            _ = c.NormaliseConfig("{}");
        }
        Check("registry: finds a check by its key whatever the case", Registry.Find("SHIP_UNDOCK") is ShipUndockCondition && Registry.Find("nope") is null);
    }
}
