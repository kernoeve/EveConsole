using System.Text;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Monitoring;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.ServicesCheck.Checks;

namespace EveConsole.Tools.ServicesCheck;

/// <summary>
/// The game log: every kind of line the rules read, in English and in the other seven client
/// languages, and the importer following a made-up Gamelogs folder as a client writes to it.
/// </summary>
internal static class GameLogChecks
{
    public const long Kilo = 90_000_101;

    public static async Task RunAsync(World world)
    {
        Rules();
        Languages();
        await ImporterAsync(world);
    }

    private static GameLogEvent? Row(string line, string? listener = "Pilot Kilo") =>
        GameLogRules.TryParseLine(line) is { } parsed ? GameLogRules.Match(parsed, Kilo, listener) : null;

    private static string L(string channel, string body) => $"[ 2026.11.30 20:15:42 ] ({channel}) {body}";

    // ── The English lines ────────────────────────────────────────────────────

    private static void Rules()
    {
        Step = "game logs: rules";

        // The line itself: its time, channel, and the body with its markup gone.
        var parsed = GameLogRules.TryParseLine("[ 2026.11.30 20:15:42 ] (combat) <color=0xFFCC0000><b>412</b> from &lt;Hostile&gt;");
        Equal("a line's time", "2026-11-30T20:15:42Z", parsed?.Timestamp is { } t ? GameLogRules.FormatTimestamp(t) : null);
        Equal("a line's channel", "combat", parsed?.Channel);
        Equal("a line's body, markup stripped and entities turned back", "412 from <Hostile>", parsed?.Body);
        Equal("the colour it opens with, lower case", "0xffcc0000", parsed?.LeadColor);
        Check("a header rule is not a line", GameLogRules.TryParseLine("------------------------------------------------------------") is null);
        Check("a blank is not a line", GameLogRules.TryParseLine("   ") is null);
        Equal("the listener in the header", "Pilot Kilo", GameLogRules.TryParseListener("  Listener: Pilot Kilo  "));
        Check("a line that is not the listener", GameLogRules.TryParseListener("  Session Started: 2026.11.30 20:15:00") is null);

        // Entities, both forms the client has written, and a bare NPC.
        var modern = GameLogRules.ParseEntity(" Hostile One [HOST][ALLY] Testhull ");
        Equal("a pilot today: name", "Hostile One", modern.Name);
        Equal("a pilot today: corporation", "HOST", modern.Corp);
        Equal("a pilot today: alliance", "ALLY", modern.Alliance);
        Equal("a pilot today: ship", "Testhull", modern.Ship);
        var noAlliance = GameLogRules.ParseEntity("Hostile One [HOST] Testhull");
        Check("a pilot with no alliance", noAlliance is { Corp: "HOST", Alliance: null, Ship: "Testhull" });
        var legacy = GameLogRules.ParseEntity("Hostile Two[HOS2](Testhull)");
        Check("a pilot in the older form", legacy is { Name: "Hostile Two", Corp: "HOS2", Alliance: null, Ship: "Testhull" });
        Check("an NPC is a bare name", GameLogRules.ParseEntity("Test Rat") is { Name: "Test Rat", Corp: null, Ship: null });

        // Combat.
        var taken = Row(L("combat", "<color=0xffcc0000><b>412</b> <color=0x77ffffff><font size=10>from</font> <b><color=0xffffffff>Hostile One [HOST][ALLY] Testhull</b><font size=10><color=0x77ffffff> - Test Blaster I - Hits"));
        Check("damage taken", taken is { Kind: GameLogRules.KindDamageTaken, Amount: 412, SourceName: "Hostile One", SourceCorp: "HOST",
                                         SourceAlliance: "ALLY", SourceShip: "Testhull", Weapon: "Test Blaster I", Quality: "Hits", CharacterId: Kilo, CharacterName: "Pilot Kilo" },
              Describe(taken));
        Equal("damage taken: when", "2026-11-30T20:15:42Z", taken?.OccurredAt);
        var dealt = Row(L("combat", "300 to Hostile Two[HOS2](Testhull) - Test Blaster I - Smashes"));
        Check("damage dealt to a pilot in the older form", dealt is { Kind: GameLogRules.KindDamageDealt, Amount: 300, TargetName: "Hostile Two",
                                                                        TargetCorp: "HOS2", TargetShip: "Testhull", Quality: "Smashes", SourceName: null }, Describe(dealt));
        var npc = Row(L("combat", "55 to Test Rat - Test Drone I"));
        Check("damage dealt to an NPC, no quality", npc is { Kind: GameLogRules.KindDamageDealt, Amount: 55, TargetName: "Test Rat", Weapon: "Test Drone I", Quality: null }, Describe(npc));
        var missOut = Row(L("combat", "Your group of Test Blaster I misses Test Rat completely - Test Blaster I"));
        Check("a miss dealt", missOut is { Kind: GameLogRules.KindMissDealt, Amount: 0, Weapon: "Test Blaster I", TargetName: "Test Rat", SourceName: "Pilot Kilo" }, Describe(missOut));
        var missIn = Row(L("combat", "Test Rat misses you completely - Test Gun"));
        Check("a miss taken", missIn is { Kind: GameLogRules.KindMissTaken, Amount: 0, Weapon: "Test Gun", SourceName: "Test Rat", TargetName: "Pilot Kilo" }, Describe(missIn));
        var missBare = Row(L("combat", "Test Rat misses you completely"));
        Check("a miss taken with no weapon named", missBare is { Kind: GameLogRules.KindMissTaken, Weapon: null, SourceName: "Test Rat" }, Describe(missBare));
        var neut = Row(L("combat", "156 GJ energy neutralized Hostile One [HOST] Testhull - Test Neutralizer I"));
        Check("a neutraliser", neut is { Kind: GameLogRules.KindEwar, Amount: 156, Quality: "Energy neutralized", Weapon: "Test Neutralizer I", SourceName: "Hostile One", SourceShip: "Testhull" }, Describe(neut));
        var drain = Row(L("combat", "40 GJ energy drained from Hostile One [HOST] Testhull - Test Nosferatu I"));
        Check("a nosferatu", drain is { Kind: GameLogRules.KindEwar, Amount: 40, Quality: "Energy drained" }, Describe(drain));
        var jam = Row(L("combat", "Your target locks broken by Hostile One [HOST] Testhull - Test Jammer I"));
        Check("a jam", jam is { Kind: GameLogRules.KindEwar, Quality: "Target lock broken", Weapon: "Test Jammer I", TargetName: "Pilot Kilo", SourceName: "Hostile One" }, Describe(jam));
        var rep = Row(L("combat", "187 remote shield boosted by Friendly One [FRND] Testhull - Test Shield Booster I"));
        Check("a remote repair", rep is { Kind: GameLogRules.KindRemoteAssist, Amount: 187, Quality: "remote shield boosted", Weapon: "Test Shield Booster I", SourceName: "Friendly One" }, Describe(rep));
        var scram = Row(L("combat", "Warp scramble attempt from Hostile One [HOST] Testhull to you!"));
        Check("a scram", scram is { Kind: GameLogRules.KindEwar, Quality: "Warp scramble attempt", SourceName: "Hostile One", TargetName: "you!" }, Describe(scram));
        var point = Row(L("combat", "Warp disruption attempt from Pilot Kilo [MADE] Testhull to Hostile Two [HOS2] Testhull"));
        Check("a point on somebody else", point is { Kind: GameLogRules.KindEwar, Quality: "Warp disruption attempt", SourceName: "Pilot Kilo", TargetName: "Hostile Two", TargetShip: "Testhull" }, Describe(point));
        Check("combat nobody has a rule for", Row(L("combat", "Something the client has never written")) is null);

        // Movement.
        var jump = Row(L("None", "Jumping from Sys-Alpha to Sys-Bravo"));
        Check("a jump", jump is { Kind: GameLogRules.KindJumped, FromSystem: "Sys-Alpha", ToSystem: "Sys-Bravo" }, Describe(jump));
        var undock = Row(L("None", "Undocking from Test Station to Sys-Alpha solar system."));
        Check("an undock", undock is { Kind: GameLogRules.KindUndocked, LocationName: "Test Station", ToSystem: "Sys-Alpha" }, Describe(undock));
        Check("a stop", Row(L("notify", "Ship stopping")) is { Kind: GameLogRules.KindShipStopped });
        var decloak = Row(L("notify", "Your cloak deactivates due to proximity to a nearby Stargate (Sys-Bravo)."));
        Check("a decloak, and what did it", decloak is { Kind: GameLogRules.KindDecloaked, LocationName: "Stargate (Sys-Bravo)" }, Describe(decloak));

        // Mining, bounties, a capsule.
        var mined = Row(L("mining", "You mined 1,200 units of Test Ore with a lost residue of 30 units"));
        Check("a mining cycle", mined is { Kind: GameLogRules.KindUnitsMined, Amount: 1200, SecondaryAmount: 30, TargetName: "Test Ore", SourceName: "Pilot Kilo" }, Describe(mined));
        var minedClean = Row(L("mining", "You mined 900 units of Test Ore"));
        Check("a mining cycle with nothing lost", minedClean is { Amount: 900, SecondaryAmount: null }, Describe(minedClean));
        Check("the mining line in another channel", Row(L("notify", "You mined 900 units of Test Ore")) is null);
        var bounty = Row(L("bounty", "34,166 ISK added to next bounty payout (payment adjusted)"));
        Check("a bounty", bounty is { Kind: GameLogRules.KindBounty, Amount: 34166, Quality: "payment adjusted", SourceName: "Pilot Kilo" }, Describe(bounty));
        var capsule = Row(L("notify", "Capsule belonging to Hostile Two self-destructs."));
        Check("a capsule", capsule is { Kind: GameLogRules.KindCapsuleDestroyed, TargetName: "Hostile Two" }, Describe(capsule));

        // What no rule reads.
        var hint = GameLogRules.TryParseLine(L("hint", "A hint the client gives " + new string('x', 600)))!;
        Check("a hint has no rule", GameLogRules.Match(hint, Kilo, "Pilot Kilo") is null);
        var unmatched = GameLogRules.Unmatched(hint, Kilo, "Pilot Kilo");
        Check("kept as unmatched, its channel noted", unmatched is { Kind: GameLogRules.KindUnmatched, Quality: "hint", CharacterId: Kilo });
        Equal("an unmatched line's text is cut at 500", 500, unmatched.RawText?.Length);
    }

    // ── The other seven languages ────────────────────────────────────────────

    private static void Languages()
    {
        Step = "game logs: languages";

        foreach (var listener in new[] { "Empfänger: Pilot Kilo", "Oyente: Pilot Kilo", "Auditeur : Pilot Kilo", "傍聴者: Pilot Kilo",
                                         "청취자: Pilot Kilo", "Слушатель: Pilot Kilo", "收听者：Pilot Kilo" })
            Equal($"the listener: {listener}", "Pilot Kilo", GameLogRules.TryParseListener(listener));

        foreach (var line in new[]
                 {
                     "Springe von Sys-Alpha nach Sys-Bravo", "Saltando de Sys-Alpha a Sys-Bravo", "Saute de Sys-Alpha à Sys-Bravo",
                     "Sys-AlphaからSys-Bravoへジャンプ中", "점프 중 - Sys-Alpha 출발, Sys-Bravo 도착",
                     "Осуществляется прыжок из Sys-Alpha в Sys-Bravo", "从Sys-Alpha跳到Sys-Bravo",
                 })
        {
            var r = Row(L("None", line));
            Check($"a jump: {line}", r is { Kind: GameLogRules.KindJumped, FromSystem: "Sys-Alpha", ToSystem: "Sys-Bravo" }, Describe(r));
        }

        foreach (var line in new[]
                 {
                     "Abdocken von Test Station zum Sonnensystem Sys-Alpha.",
                     "Desacoplando nave de Test Station en dirección al sistema solar Sys-Alpha.",
                     "Part de Test Station pour rejoindre le système solaire Sys-Alpha.",
                     "Test StationからSys-Alphaへ出港。",
                     "Test Station에서 도킹 해제하여 Sys-Alpha 항성계로 이동합니다.",
                     "Выход из дока Test Station в звездную систему Sys-Alpha.",
                     "正在从Test Station离站进入Sys-Alpha恒星系。",
                 })
        {
            var r = Row(L("None", line));
            Check($"an undock: {line}", r is { Kind: GameLogRules.KindUndocked, LocationName: "Test Station", ToSystem: "Sys-Alpha" }, Describe(r));
        }

        foreach (var (line, what) in new (string, string?)[]
                 {
                     ("Ihr Tarnmodul wird aufgrund des Abstands zu einem nahe gelegenen Stargate deaktiviert.", "Stargate"),
                     ("Tu camuflaje se desactiva por la cercanía de lo siguiente: Stargate.", "Stargate"),
                     ("Tu camuflaje se desactiva por proximidad a un objeto cercano.", "objeto"),
                     ("Votre camouflage est désactivé à cause de la proximité avec Stargate.", "Stargate"),
                     ("Votre camouflage est désactivé à cause d'un objet à proximité.", "objet"),
                     ("付近のStargateに接近したため、クロークが解除されます。", "Stargate"),
                     ("Stargate(으)로 인해 클로킹이 해제됩니다.", "Stargate"),
                     ("Маскировка выключается: вы подлетели к объекту.", null),
                     ("由于附近的Stargate的影响，你的隐形状态已解除。", "Stargate"),
                 })
        {
            var r = Row(L("notify", line));
            Check($"a decloak: {line}", r is { Kind: GameLogRules.KindDecloaked } && r.LocationName == what, Describe(r));
        }

        foreach (var line in new[] { "Schiff hält an", "Nave deteniéndose", "Arrêt du vaisseau.", "船を停止中。", "함선 정지 중", "Корабль останавливается", "舰船正在停止" })
            Check($"a stop: {line}", Row(L("notify", line)) is { Kind: GameLogRules.KindShipStopped });

        foreach (var line in new[]
                 {
                     "Test Rat verfehlt Sie völlig - Test Gun", "Test Rat falla por mucho - Test Gun", "Test Rat vous a complètement manqué - Test Gun",
                     "Test Ratはあなたを完全に外した - Test Gun", "Test Rat이(가) 당신을 완전히 빗나감 - Test Gun",
                     "Test Rat промахнулся мимо вашего корабля - Test Gun", "Test Rat完全没有打中你 - Test Gun",
                 })
        {
            var r = Row(L("combat", line));
            Check($"a miss taken: {line}", r is { Kind: GameLogRules.KindMissTaken, SourceName: "Test Rat", Weapon: "Test Gun", TargetName: "Pilot Kilo" }, Describe(r));
        }

        foreach (var line in new[]
                 {
                     "Ihre Test Blaster I hat Test Rat völlig verfehlt - Test Blaster I",
                     "Tu grupo de Test Blaster I no acierta en Test Rat por mucho - Test Blaster I",
                     "Votre groupe de Test Blaster I a complètement manqué Test Rat - Test Blaster I",
                     "あなたのTest Blaster Iの攻撃はTest Ratを完全に外した - Test Blaster I",
                     "Test Blaster I이(가) Test Rat을(를) 완전히 빗나감 - Test Blaster I",
                     "Ваше орудие Test Blaster I промахнулось мимо Test Rat - Test Blaster I",
                     "你的Test Blaster I完全没有打中Test Rat - Test Blaster I",
                 })
        {
            var r = Row(L("combat", line));
            Check($"a miss dealt: {line}", r is { Kind: GameLogRules.KindMissDealt, TargetName: "Test Rat", Weapon: "Test Blaster I" }, Describe(r));
        }

        // Damage: the direction from the words, or from the colour where the words do not say.
        foreach (var (line, kind, quality) in new (string, string, string?)[]
                 {
                     ("120 von Hostile One [HOST] Testhull - Test Gun - Treffer", GameLogRules.KindDamageTaken, "Hits"),
                     ("80 nach Hostile One [HOST] Testhull - Test Gun - Schwerer Treffer", GameLogRules.KindDamageDealt, "Smashes"),
                     ("50 de Hostile One [HOST] Testhull - Test Gun - Roza", GameLogRules.KindDamageTaken, "Grazes"),
                     ("70 à Hostile One [HOST] Testhull - Test Gun - Pénètre", GameLogRules.KindDamageDealt, "Penetrates"),
                     ("90 из Hostile One [HOST] Testhull - Test Gun - Попал", GameLogRules.KindDamageTaken, "Hits"),
                     ("60 对Hostile One [HOST] Testhull - Test Gun - 致命一击", GameLogRules.KindDamageDealt, "Wrecks"),
                     ("<color=0xffcc0000>40 からHostile One [HOST] Testhull - Test Gun - 直撃", GameLogRules.KindDamageTaken, "Hits"),
                     ("<color=0xff00ffff>45 からHostile One [HOST] Testhull - Test Gun - 大破", GameLogRules.KindDamageDealt, "Wrecks"),
                     ("100의 피해를 Hostile One [HOST] Testhull에게 입힘 - Test Gun - 명중", GameLogRules.KindDamageDealt, "Hits"),
                     ("100의 피해를 Hostile One [HOST] Testhull에 의해 입음 - Test Gun", GameLogRules.KindDamageTaken, null),
                     ("75 von Hostile One [HOST] Testhull - Test Gun - Unbekannt", GameLogRules.KindDamageTaken, "Unbekannt"),
                 })
        {
            var r = Row(L("combat", line));
            var name = kind == GameLogRules.KindDamageTaken ? r?.SourceName : r?.TargetName;
            Check($"damage: {line}", r is not null && r.Kind == kind && r.Quality == quality && name == "Hostile One" && r.Weapon == "Test Gun" && r.Amount > 0, Describe(r));
        }
        Check("Japanese damage with no colour to tell the way is left alone", Row(L("combat", "30 からHostile One [HOST] Testhull - Test Gun")) is null);

        foreach (var (line, quality) in new[]
                 {
                     ("Warp-Unterbrechungsversuch von Hostile One [HOST] Testhull gegen Sie!", "Warp scramble attempt"),
                     ("Warp-Störversuch von Hostile One [HOST] Testhull gegen Sie!", "Warp disruption attempt"),
                     ("Intento de distorsión de warp de Hostile One [HOST] Testhull a ti.", "Warp scramble attempt"),
                     ("Intento de disrupción de warp por parte de Hostile One [HOST] Testhull hacia ti.", "Warp disruption attempt"),
                     ("Tentative d'inhibition de warp par Hostile One [HOST] Testhull contre vous !", "Warp scramble attempt"),
                     ("Tentative de perturbation de warp par Hostile One [HOST] Testhull contre vous !", "Warp disruption attempt"),
                     ("ワープスクランブル 発信源: Hostile One [HOST] Testhull 対象: あなた!", "Warp scramble attempt"),
                     ("ワープ妨害 発信源: Hostile One [HOST] Testhull 対象: あなた!", "Warp disruption attempt"),
                     ("워프 스크램블 시도: 시전자 - Hostile One [HOST] Testhull, 대상 - 당신!", "Warp scramble attempt"),
                     ("워프 디스럽트 시도: 시전자 - Hostile One [HOST] Testhull, 대상 - 당신!", "Warp disruption attempt"),
                     ("Попытка варп-глушения: источник Hostile One [HOST] Testhull, цель вы!", "Warp scramble attempt"),
                     ("Попытка варп-подавления: источник Hostile One [HOST] Testhull, цель вы!", "Warp disruption attempt"),
                     ("来自Hostile One [HOST] Testhull试图跃迁扰频你!", "Warp scramble attempt"),
                     ("来自Hostile One [HOST] Testhull试图跃迁扰断你!", "Warp disruption attempt"),
                 })
        {
            var r = Row(L("combat", line));
            Check($"ewar on the listener: {line}", r is { Kind: GameLogRules.KindEwar, TargetName: "you!", SourceName: "Hostile One", SourceShip: "Testhull" } && r.Quality == quality, Describe(r));
        }
    }

    // ── The importer ─────────────────────────────────────────────────────────

    private static async Task ImporterAsync(World world)
    {
        Step = "game logs: importer";
        var settings = world.Get<MonitoringSettings>();
        var importer = world.Get<GameLogImportService>();
        var logs = Path.Combine(MonitoringSettings.LogsFolderForChecks!, "Gamelogs");
        Check("no Gamelogs folder, none found", MonitoringSettings.DefaultGameLogDirectory() is null);
        Directory.CreateDirectory(logs);
        Equal("the made-up folder found as this computer's own", logs, MonitoringSettings.DefaultGameLogDirectory());

        settings.GameLogEnabled = true;
        settings.ScanSeconds = 2;
        settings.StoreUnmatched = true;
        settings.GameLogDirectories = [];
        Check("this computer's folder alone is read", settings.ResolveDirectories().SequenceEqual([logs]));
        Check("the local folder is the local default", MonitoringSettings.IsLocalDefault(logs + Path.DirectorySeparatorChar, logs));

        // A session as the client writes it: the header, a few lines, one still being written.
        var now = DateTime.UtcNow;
        var live = Path.Combine(logs, $"{now:yyyyMMdd}_{now:HHmmss}_{Kilo}.txt");
        var header = """
            ------------------------------------------------------------
              Gamelog
              Listener: Pilot Kilo
              Session Started: 2026.11.30 20:15:00
            ------------------------------------------------------------

            """.Replace("\n", "\r\n");
        // ⚠️ With a byte-order mark, as some clients write: the first line must still be read.
        await File.WriteAllTextAsync(live, header
            + L("None", "Undocking from Test Station to Sys-Alpha solar system.") + "\r\n"
            + L("combat", "412 from Hostile One [HOST] Testhull - Test Blaster I - Hits") + "\r\n"
            + L("hint", "A hint the client gives") + "\r\n"
            + L("combat", "99 to Test Rat - Test Blaster I - Gra"), new UTF8Encoding(true));

        var statuses = new List<string>();
        importer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GameLogImportService.StatusText)) lock (statuses) statuses.Add(importer.StatusText);
        };
        bool Said(string status) { lock (statuses) return statuses.Contains(status); }
        string AllSaid() { lock (statuses) return string.Join(" | ", statuses.Distinct()); }

        importer.Start();
        Check("the tail stores what the session has logged so far",
              await UntilAsync(async () => await Count(world, live) == 3, 15), $"{await Count(world, live)} rows");
        var rows = await Rows(world, live);
        Check("the undock read", rows.Any(r => r is { Kind: GameLogRules.KindUndocked, LineNumber: 6, CharacterId: Kilo, CharacterName: "Pilot Kilo" }), string.Join("; ", rows.Select(Describe)));
        Check("the hint kept as unmatched", rows.Any(r => r is { Kind: GameLogRules.KindUnmatched, Quality: "hint" }));
        Check("a half-written line left for later", rows.All(r => r.Amount != 99));
        Check("the status says what came in", await Until(() => Said(string.Format(SettingsText.GameLogStatusNew, 3))), AllSaid());
        Check("counted", importer.ImportedTotal >= 3, $"{importer.ImportedTotal}");
        var record = await world.ReadAsync(db => db.GameLogFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Path == live));
        Check("the file's place kept", record is { CharacterId: Kilo, CharacterName: "Pilot Kilo", LastLineNumber: 8 }, $"{record?.LastLineNumber}");
        Check("nothing new: the status says it is watching", await Until(() => Said(SettingsText.GameLogStatusWatching), 8), AllSaid());

        // The client finishes the line and writes another; unmatched lines no longer kept.
        settings.StoreUnmatched = false;
        await File.AppendAllTextAsync(live, "zes\r\n" + L("hint", "Another hint") + "\r\n" + L("None", "Jumping from Sys-Alpha to Sys-Bravo") + "\r\n");
        Check("the rest of the session read", await UntilAsync(async () => await Count(world, live) == 5, 15), $"{await Count(world, live)} rows");
        rows = await Rows(world, live);
        Check("the finished line, whole", rows.Any(r => r is { Kind: GameLogRules.KindDamageDealt, Amount: 99, Quality: "Grazes", LineNumber: 9 }), string.Join("; ", rows.Select(Describe)));
        Check("an unmatched line not kept once that is off", rows.Count(r => r.Kind == GameLogRules.KindUnmatched) == 1);
        Check("the jump read, its line counted past the one not kept", rows.Any(r => r is { Kind: GameLogRules.KindJumped, LineNumber: 11 }));

        // The file cut short and written again: its old rows go, the new ones are read from the top.
        await File.WriteAllTextAsync(live, header + L("None", "Jumping from Sys-Bravo to Sys-Alpha") + "\r\n");
        Check("a file cut short is read again from the top",
              await UntilAsync(async () => (await Rows(world, live)) is [{ Kind: GameLogRules.KindJumped, FromSystem: "Sys-Bravo", LineNumber: 6 }], 15),
              string.Join("; ", (await Rows(world, live)).Select(Describe)));

        // An older file the tail never looks at, a folder configured that is not there.
        var oldDay = now.AddDays(-10);
        var old = Path.Combine(logs, $"{oldDay:yyyyMMdd}_{oldDay:HHmmss}.txt");
        await File.WriteAllTextAsync(old, header.Replace("Pilot Kilo", "Pilot Lima") + L("mining", "You mined 10 units of Test Ore") + "\r\n");
        File.SetLastWriteTimeUtc(old, oldDay);
        var nowhere = Path.Combine(world.Scratch, "no-such-share", "Gamelogs");
        settings.GameLogDirectories = [nowhere, logs];
        Check("a configured folder that is the local one is listed once", settings.ResolveDirectories().SequenceEqual([logs, nowhere]),
              string.Join(", ", settings.ResolveDirectories()));
        Check("a folder out of reach is reported", await Until(() => Said(string.Format(SettingsText.GameLogStatusUnreachable, 1)), 8), AllSaid());
        Check("the tail never read the old file", await Count(world, old) == 0);

        settings.GameLogEnabled = false;
        Check("switched off, it says so", await Until(() => Said(SettingsText.GameLogStatusDisabled), 8), AllSaid());
        await importer.StopAsync();
        Equal("stopped", SettingsText.GameLogStatusStopped, importer.StatusText);

        // A history import: what it would read first, then read it.
        Equal("a history import's estimate: every file in the window", 2, importer.EstimateHistoryFiles(30));
        Equal("a narrower window leaves the old file out", 1, importer.EstimateHistoryFiles(5));
        Equal("all of history", 2, importer.EstimateHistoryFiles(0));
        var progress = new List<string>();
        importer.PropertyChanged += Watch;
        await importer.ImportHistoryAsync(30);
        importer.PropertyChanged -= Watch;
        Equal("the history import's verdict", string.Format(SettingsText.GameLogImportDone, 1, 2), importer.StatusText);
        Check("its progress told file by file", progress.Any(p => p.Contains(Path.GetFileName(old), StringComparison.Ordinal)), string.Join(" | ", progress));
        Check("not importing once done", !importer.IsImporting);
        Check("history marked as imported", importer.HistoryImported && settings.HistoryImported);
        var mined = await Rows(world, old);
        Check("the old file read, with no character id in its name", mined is [{ Kind: GameLogRules.KindUnitsMined, Amount: 10, CharacterId: null, CharacterName: "Pilot Lima" }],
              string.Join("; ", mined.Select(Describe)));
        await importer.ImportHistoryAsync(30);
        Equal("a second import finds nothing new", string.Format(SettingsText.GameLogImportDone, 0, 2), importer.StatusText);

        settings.GameLogDirectories = [];
        await world.ClearAsync("GameLogEvents", "GameLogFiles");

        void Watch(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(GameLogImportService.ProgressText)) progress.Add(importer.ProgressText);
        }
    }

    private static Task<int> Count(World world, string path) =>
        world.ReadAsync(db => db.GameLogEvents.CountAsync(e => e.SourceFile == path));

    private static Task<List<GameLogEvent>> Rows(World world, string path) =>
        world.ReadAsync(db => db.GameLogEvents.AsNoTracking().Where(e => e.SourceFile == path).OrderBy(e => e.LineNumber).ToListAsync());

    public static string Describe(GameLogEvent? r) => r is null ? "(no row)"
        : $"{r.Kind} #{r.LineNumber} amt={r.Amount}/{r.SecondaryAmount} src={r.SourceName}|{r.SourceCorp}|{r.SourceAlliance}|{r.SourceShip} "
        + $"tgt={r.TargetName}|{r.TargetCorp}|{r.TargetShip} weapon={r.Weapon} q={r.Quality} {r.FromSystem}->{r.ToSystem} at={r.LocationName}";
}
