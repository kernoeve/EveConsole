using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Pi;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.MapCheck.Checks;
using static EveConsole.Tools.MapCheck.Seed;

namespace EveConsole.Tools.MapCheck;

/// <summary>
/// The corporation's structures as the app reads them from what ESI gave: fit, fuel, burn,
/// towers and skyhooks; the fit each structure type should carry; and the alerts raised from them
/// — fuel, a fit short or wrong, ammunition low, and attacks.
/// </summary>
internal static class StructureChecks
{
    private static World _w = null!;

    private const long U1 = 1_099_100_000_020, U2 = 1_099_100_000_021, U3 = 1_099_100_000_022, U4 = 1_099_100_000_023;
    private const long Tower = 1_099_100_000_030, Hook = 1_099_100_000_040;
    private const long Corp2 = 98_991_002;

    public static async Task RunAsync(World w)
    {
        _w = w;
        Pieces();
        await SeedAsync();
        await ListReadAsync();
        await FitsAsync();
        await LoadAsync();
        await AlertsAsync();
        await FitFollowsAsync();
    }

    private static void Pieces()
    {
        Check("bands: slots by number", CorpStructures.BandOf("HiSlot3") == ("HiSlot", 3) && CorpStructures.BandOf("ServiceSlot1") == ("ServiceSlot", 1)
                                        && CorpStructures.BandOf("FighterTube2") == ("FighterTube", 2));
        Check("bands: the core and the fighter bay", CorpStructures.BandOf("QuantumCoreRoom") == ("QuantumCoreRoom", 0) && CorpStructures.BandOf("FighterBay") == ("FighterBay", 0));
        Check("bands: anything else is none", CorpStructures.BandOf("Cargo") == (null, 0) && CorpStructures.BandOf("HiSlotX") == (null, 0));
        Check("bands: shown in slot order", new[] { "HiSlot", "MedSlot", "LoSlot", "RigSlot", "ServiceSlot", "QuantumCoreRoom", "FighterTube", "FighterBay", "Cargo", "?" }
                                               .Select(CorpStructures.BandRank).SequenceEqual(Enumerable.Range(0, 10)));
        Check("towers: blocks an hour by size", CorpStructures.TowerBlocksPerHour(1, "Test Tower Small") == 10 && CorpStructures.TowerBlocksPerHour(2, "Test Tower") == 20
                                                && CorpStructures.TowerBlocksPerHour(3, "Test Tower") == 40);
        Check("towers: strontium an hour by size", CorpStructures.TowerStrontiumPerHour(1) == 100 && CorpStructures.TowerStrontiumPerHour(2) == 200 && CorpStructures.TowerStrontiumPerHour(9) == 400);
        Check("skyhooks: states as structures name them", CorpStructures.SkyhookState("ArmorReinforced") == "armor_reinforce" && CorpStructures.SkyhookState("HullVulnerable") == "hull_vulnerable"
                                                           && CorpStructures.SkyhookState("ShieldVulnerable") == "shield_vulnerable" && CorpStructures.SkyhookState("Idle") == "Idle");

        var f = CorpStructureAlerts.Fields("structureID: &id001 1099100000020\nsolarsystemID: 30991003\ncorpName: 'Made-up Raiders'\nallianceName: \"Made-up Pact\"\n  indented: no\nempty:\n");
        Check("notification fields: anchors, quotes", f["structureID"] == "1099100000020" && f["corpName"] == "Made-up Raiders" && f["allianceName"] == "Made-up Pact" && f["empty"] == "",
            string.Join("; ", f.Select(kv => $"{kv.Key}={kv.Value}")));
        Check("notification fields: an indented line is not a field", !f.ContainsKey("indented"));
        Check("notification fields: none", CorpStructureAlerts.Fields(null).Count == 0 && CorpStructureAlerts.Fields("").Count == 0);
        Check("modules: counted where more than one", CorpStructureAlerts.Modules([new("HiSlot", 1, "A", 2), new("HiSlot", 2, "B", 1)]) == string.Format(CorpText.CsCountOf, 2, "A") + ", B");
        Check("stock: have of want", CorpStructureAlerts.Stock([new(1, "Ammo", 100, 1000)]) == string.Format(CorpText.CsHaveOfWant, "Ammo", "100", "1,000"));
    }

    private static async Task SeedAsync()
    {
        var now = DateTimeOffset.UtcNow;
        await _w.ClearAsync("EsiCorpStructures", "EsiAssets", "StructureFittings");
        await _w.WithAsync(db =>
        {
            db.Corporations.Add(new Corporation { Id = (int)Corp2, Name = "Made-up Ventures", Ticker = "MUV", StructureAlerts = false, LastUpdated = now });

            CorpStructure U(long id, long corp, int type, int system, string name, DateTimeOffset? fuel) => new()
            {
                CorporationId = corp, StructureId = id, TypeId = type, SystemId = system, Name = name, State = "shield_vulnerable", FuelExpires = fuel, ReinforceHour = 20,
            };
            db.EsiCorpStructures.AddRange(
                U(U1, Corp, TCitadel, S3, "Ns-Three - Made-up Citadel", now.AddDays(2)),
                U(U2, Corp, TRefinery, S2, "Ls-Two - Made-up Refinery", null),
                U(U3, Corp, TRefinery, S4, "", now.AddDays(40)),
                U(U4, Corp2, TCitadel, S5, "Ns-Five - Made-up Outpost", now.AddDays(30)));
            CorpStructureService Svc(long corp, long id, string name, string state) => new() { CorporationId = corp, StructureId = id, Name = name, State = state };
            db.EsiCorpStructureServices.AddRange(
                Svc(Corp, U1, "Manufacturing (Standard)", "online"), Svc(Corp, U1, "Clone Bay", "online"),
                Svc(Corp, U2, "Reprocessing", "offline"),
                Svc(Corp2, U4, "Manufacturing (Standard)", "online"), Svc(Corp2, U4, "Clone Bay", "offline"));

            var item = 70_991_100L;
            CharacterAsset In(long location, string flag, int type, int qty = 1, string locationType = "item") => new()
            {
                ItemId = ++item, OwnerId = Corp, OwnerType = "corporation", TypeId = type, LocationId = location, LocationType = locationType,
                LocationFlag = flag, Quantity = qty, IsSingleton = qty == 1,
            };
            db.EsiAssets.AddRange(
                In(U1, "ServiceSlot0", TManufacturing), In(U1, "ServiceSlot1", TCloning),
                In(U1, "HiSlot0", TLauncher), In(U1, "HiSlot1", TLauncher), In(U1, "LoSlot0", TPowerModule),
                In(U1, "Cargo", TMissile, 60), In(U1, "Cargo", TMissile, 40),
                In(S3, "AutoFit", TBattery, 1, "solar_system"));
            // Entered by hand: a mid slot the assets leave empty is filled, a high slot they hold is not.
            db.StructureFittings.AddRange(
                new StructureFitting { StructureId = U1, Band = "Mid", SlotIndex = 0, TypeId = TWeb },
                new StructureFitting { StructureId = U1, Band = "High", SlotIndex = 0, TypeId = TWeb },
                new StructureFitting { StructureId = U1, Band = "Odd", SlotIndex = 0, TypeId = TWeb });

            // The citadel's bay burned 32 blocks in two hours, the refinery's its last 96 in eight; the tower's has just been read.
            db.EsiCorpFuelBays.AddRange(
                new CorpFuelBay { CorporationId = Corp, LocationId = U1, TypeId = TFuelBlock, Quantity = 768, SeenAt = now, BaselineQuantity = 800, BaselineAt = now.AddHours(-2) },
                new CorpFuelBay { CorporationId = Corp, LocationId = U2, TypeId = TFuelBlock, Quantity = 0, SeenAt = now, BaselineQuantity = 96, BaselineAt = now.AddHours(-8) },
                new CorpFuelBay { CorporationId = Corp, LocationId = Tower, TypeId = TFuelBlock, Quantity = 200, SeenAt = now, BaselineQuantity = 200, BaselineAt = now },
                new CorpFuelBay { CorporationId = Corp, LocationId = Tower, TypeId = TStrontium, Quantity = 400, SeenAt = now, BaselineQuantity = 400, BaselineAt = now });

            db.EsiCorpStarbases.Add(new CorpStarbase { CorporationId = Corp, StarbaseId = Tower, TypeId = TTower, SystemId = S3, MoonId = Moon, State = "online", OnlinedSince = now.AddDays(-40) });
            db.EsiCorpSkyhooks.Add(new CorpSkyhook { CorporationId = Corp, SkyhookId = Hook, PlanetId = Planet, State = "ArmorReinforced", IsActive = true, ReinforcedUntil = now.AddHours(20), PulledAt = now });
            db.EsiCorpSkyhookReagents.Add(new CorpSkyhookReagent { CorporationId = Corp, SkyhookId = Hook, TypeId = TIsotopes, SecuredStock = 500, UnsecuredStock = 20, LastCycle = now.AddMinutes(-30) });

            ApiCallRecord Read(long owner, string endpoint, int status, TimeSpan ago) => new()
            {
                OwnerId = owner, OwnerType = "corporation", Endpoint = endpoint, LastCalledAt = now - ago, LastStatusCode = status,
            };
            db.EsiCallRecords.AddRange(
                Read(Corp, CorpStructures.StructuresEndpoint, 200, TimeSpan.FromMinutes(10)),
                Read(Corp, CorpStructures.StarbasesEndpoint, 304, TimeSpan.FromMinutes(10)),
                Read(Corp2, CorpStructures.StructuresEndpoint, 403, TimeSpan.FromMinutes(10)),
                Read(Corp2, CorpStructures.StarbasesEndpoint, 200, TimeSpan.FromHours(4)));

            // The fit the citadel should carry, saved in the game by a member.
            db.EsiFittings.Add(new StoredFitting { FittingId = 900, CharacterId = PilotA, Name = "Made-up Citadel Fit", ShipTypeId = TCitadel });
            FittingItem I(int fitting, string flag, int type, int qty = 1) => new() { FittingId = fitting, Flag = flag, TypeId = type, Quantity = qty };
            db.EsiFittingItems.AddRange(
                I(900, "HiSlot0", TLauncher), I(900, "HiSlot1", TLauncher), I(900, "MedSlot0", TWeb), I(900, "LoSlot0", TDamageControl),
                I(900, "ServiceSlot0", TManufacturing), I(900, "ServiceSlot1", TCloning), I(900, "Cargo", TMissile, 1000));
        });
    }

    private static async Task ListReadAsync()
    {
        var mine = await CorpStructures.ListReadAsync(_w.Db, Corp, CorpStructures.StructuresEndpoint);
        Check("list read: fresh", mine is { Stale: false, Denied: false, ReadAt: not null });
        Check("list read: a 304 is a read", (await CorpStructures.ListReadAsync(_w.Db, Corp, CorpStructures.StarbasesEndpoint)) is { Stale: false, ReadAt: not null });
        Check("list read: refused", (await CorpStructures.ListReadAsync(_w.Db, Corp2, CorpStructures.StructuresEndpoint)) is { Denied: true, Stale: true, ReadAt: null });
        Check("list read: old", (await CorpStructures.ListReadAsync(_w.Db, Corp2, CorpStructures.StarbasesEndpoint)) is { Denied: false, Stale: true, ReadAt: not null });
        Check("list read: never", (await CorpStructures.ListReadAsync(_w.Db, Corp, "corp.other")) is { Stale: true, ReadAt: null });
        await _w.WithAsync(db => db.Corporations.Single(c => c.Id == (int)Corp2).DeniedEndpoints = "corp.assets, corp.starbases");
        Check("list read: an endpoint the corporation has stopped", (await CorpStructures.ListReadAsync(_w.Db, Corp2, CorpStructures.StarbasesEndpoint)) is { Denied: true, Stale: true });
    }

    private static async Task FitsAsync()
    {
        var choices = await CorpStructureFits.ChoicesAsync(_w.Db, [TCitadel]);
        var game = choices.SingleOrDefault();
        Check("fit choices: the members' saved fittings for the hull", game is { Source: CorpFitChoice.Game, FitId: 900, OwnerId: PilotA, OwnerName: "Pilot Alpha", Name: "Made-up Citadel Fit" },
            string.Join(", ", choices.Select(c => c.Display)));
        Check("fit choices: none for another hull", (await CorpStructureFits.ChoicesAsync(_w.Db, [TRefinery])).Count == 0);
        Check("fit choices: none shown as none", CorpFitChoice.None.Display == CorpText.CsFitNone);

        await CorpStructureFits.SetAsync(_w.Db, Corp, TCitadel, game);
        await CorpStructureFits.SetAsync(_w.Db, Corp2, TCitadel, game);
        await CorpStructureFits.SetAsync(_w.Db, Corp, TRefinery, game);
        await CorpStructureFits.SetAsync(_w.Db, Corp, TRefinery, null);
        await CorpStructureFits.SetAsync(_w.Db, Corp, TRefinery, null);   // twice is harmless
        var required = await CorpStructureFits.RequiredAsync(_w.Db, Corp);
        Check("required fit: set for the citadel, cleared for the refinery", required.Keys.SequenceEqual([TCitadel]) && required[TCitadel] is { Name: "Made-up Citadel Fit", OwnerName: "Pilot Alpha", FromCopy: false }
                                                                             && required[TCitadel].Items.Count == 7);
        Check("required fit: none for a corporation with none", (await CorpStructureFits.RequiredAsync(_w.Db, 1)).Count == 0);
    }

    private static async Task LoadAsync()
    {
        var all = await CorpStructures.LoadAsync(_w.Db, Corp);
        var u1 = all.SingleOrDefault(i => i.Id == U1);
        Check("load: the citadel, tower and skyhook, and the two refineries", all.Count == 5 && all.Count(i => i.Kind == CorpStructureKind.Upwell) == 3, $"{all.Count}");
        if (u1 is null) return;
        Check("load: where it is", u1 is { SystemName: "Ns-Three", RegionName: "Reg-Alpha", RegionId: RegA, TypeName: "Test Citadel", GroupName: "Citadel", IsPowered: true, NeedsFuel: true } && u1.Security == -0.4);
        Check("load: the fit in slot order, hand entries only in empty slots, the cargo summed",
            string.Join(",", u1.Fit.Select(f => $"{f.Band}{f.Order}:{f.Name}{(f.ByHand ? "*" : "")}x{f.Quantity}"))
                == "HiSlot0:Test Launcherx1,HiSlot1:Test Launcherx1,MedSlot0:Test Web*x1,LoSlot0:Test Power Modulex1,ServiceSlot0:Test Manufacturing Plantx1,ServiceSlot1:Test Cloning Centerx1,Cargo0:Test Missilex100",
            string.Join(",", u1.Fit.Select(f => $"{f.Band}{f.Order}:{f.Name}{(f.ByHand ? "*" : "")}x{f.Quantity}")));
        // (12 + 10) blocks an hour, 25% off: 16.5, and the game burns whole blocks of the total.
        var block = u1.Fuel.Single();
        Check("load: the burn worked out from the modules, rounded down as the game does", block.ExpectedPerHour == 16 && u1.BlocksPerHour == 16 && !u1.BurnFromTypeFit,
            $"{block.ExpectedPerHour} {u1.BlocksPerHour}");
        Check("load: two hours of burn is too short to measure", block.MeasuredPerHour is null && block.MeasuredOver == TimeSpan.FromHours(2) && block.OnHandNow(block.ReadAt.AddHours(3)) == 720);
        Check("load: ESI's own expiry is when it runs out", u1.RunsOut == u1.FuelExpires && block.RunsOut == u1.FuelExpires && block.ImpliedPerHour is > 15 and < 17);
        Check("load: no prices, no cost a day", u1.FuelIskPerDay is null);
        Check("load: the fit known, and checked", u1.FitKnown && u1.FitCheck is { Known: true, FitName: "Made-up Citadel Fit", FitSource: "Pilot Alpha" });
        var check = u1.FitCheck!;
        Check("fit check: a web missing in an empty slot", check.Missing.Select(m => (m.Band, m.Name, m.Count)).SequenceEqual([("MedSlot", "Test Web", 1)]));
        Check("fit check: a damage control where a power module is", check.Wrong.Select(m => m.Name).SequenceEqual(["Test Damage Control"]) && check.Instead.Select(m => m.Name).SequenceEqual(["Test Power Module"]));
        Check("fit check: 100 of 1,000 missiles is low", check.AmmoLow.SingleOrDefault() is { Have: 100, Want: 1000 } && check.FightersLow.Count == 0 && check.HasProblems);

        var u2 = all.Single(i => i.Id == U2);
        Check("load: a structure with its services offline and no fuel", u2 is { IsPowered: false, NeedsFuel: true, RunsOut: null } && u2.FitCheck is null);
        Check("load: an empty bay measured over eight hours", u2.Fuel.Single() is { MeasuredPerHour: 12, Quantity: 0 } && u2.BlocksPerHour == 12, $"{u2.Fuel.Single().MeasuredPerHour} {u2.BlocksPerHour}");
        var u3 = all.Single(i => i.Id == U3);
        Check("load: a structure with no name takes its type's", u3.Name == "Test Refinery" && !u3.NeedsFuel);

        var tower = all.Single(i => i.Id == Tower);
        Check("tower: named for its moon, 20 blocks an hour (medium)", tower is { Kind: CorpStructureKind.Tower, Name: "Ns-Three I - Moon 1", BlocksPerHour: 20, IsPowered: true, StrontiumHours: 2 });
        Check("tower: runs out by its blocks, not its strontium", tower.RunsOut is { } r && Math.Abs((r - tower.Fuel[0].ReadAt).TotalHours - 10) < 0.01, $"{tower.RunsOut}");
        Check("tower: the modules anchored beside it", tower.FitKnown && tower.Fit.Select(f => f.Name).SequenceEqual(["Test Battery Array"]) && tower.Fit[0].Band == "Test Battery");
        Check("tower: blocks first, strontium last", tower.Fuel.Select(f => f.TypeId).SequenceEqual([TFuelBlock, TStrontium]) && tower.Fuel[1].PerHour == 0);

        var hook = all.Single(i => i.Id == Hook);
        Check("skyhook: on its planet, its state as a structure's", hook is { Kind: CorpStructureKind.Skyhook, Name: "Ns-Three II", SystemName: "Ns-Three", State: "armor_reinforce", SkyhookActive: true }
                                                                   && hook.Reagents.Single() is { Secured: 500, Unsecured: 20 });

        // A corporation whose assets cannot be read: the fit set for the type is the word on what burns.
        var other = (await CorpStructures.LoadAsync(_w.Db, Corp2)).Single();
        Check("no assets: the burn from the type's fit, a service offline not counted",
            other is { BurnFromTypeFit: true, BlocksPerHour: 9, FitKnown: false } && other.FitCheck is { Known: false }, $"{other.BlocksPerHour} {other.BurnFromTypeFit}");
        Check("load: a corporation with nothing", (await CorpStructures.LoadAsync(_w.Db, 1)).Count == 0);
    }

    private static async Task AlertsAsync()
    {
        var now = DateTimeOffset.UtcNow;
        const string at = "structureID: &id001 1099100000020\n";
        await _w.WithAsync(db =>
        {
            CharacterNotification N(long id, string type, TimeSpan ago, string text) => new()
            {
                NotificationId = id, CharacterId = PilotA, Type = type, Timestamp = now - ago, Text = text, SenderType = "corporation",
            };
            db.EsiNotifications.AddRange(
                N(990_101, "StructureUnderAttack", TimeSpan.FromHours(1), at + "shieldPercentage: 40.25\narmorPercentage: 100.0\nhullPercentage: 100.0\ncorpName: Made-up Raiders\nallianceName: Made-up Pact\n"),
                N(990_102, "StructureLostShields", TimeSpan.FromMinutes(30), at + "timestamp: 134100000000000000\n"),
                N(990_103, "TowerAlertMsg", TimeSpan.FromHours(2), "moonID: 40991001\nshieldValue: 0.25\narmorValue: 1.0\nhullValue: 1.0\n"),
                N(990_104, "SkyhookUnderAttack", TimeSpan.FromHours(3), "skyhookID: 1099100000040\nshieldPercentage: 89.9\n"),
                N(990_105, "StructureUnderAttack", TimeSpan.FromDays(2), "structureID: 1099100000021\n"),
                N(990_106, "StructureDestroyed", TimeSpan.FromMinutes(10), "structureID: 1099100000022\n"),
                N(990_107, "StructureUnderAttack", TimeSpan.FromMinutes(5), "structureID: 1\n"),
                N(990_108, "CharTerminated", TimeSpan.FromMinutes(5), at));
            db.DismissedAlerts.Add(new DismissedAlert { CharacterId = PilotA, NotificationId = 990_106 });
        });

        var s = new AlertSettings
        {
            Id = 1, StructureFuel = true, StructureFuelDays = 3, StructureAttacked = true, StructureFitMissing = true, StructureFitWrong = true,
            StructureAmmoLow = true, StructureAmmoPct = 50, StructureFightersLow = true, StructureFightersPct = 50,
        };
        CorpStructureAlerts.Forget();
        var alerts = await CorpStructureAlerts.EvaluateAsync(_w.Db, s);
        string Of(CorpStructureAlertKind k) => string.Join(" | ", alerts.Where(a => a.Kind == k).Select(a => a.Message));

        var fuel = alerts.Where(a => a.Kind == CorpStructureAlertKind.Fuel).ToList();
        Check("fuel: the refinery out, the tower in hours, the citadel in two days, soonest first",
            fuel.Select(a => a.StructureId).SequenceEqual([U2, Tower, U1]) && fuel[0].Message == string.Format(OverviewText.AlertStructureFuelOut, "Ls-Two - Made-up Refinery", "Ls-Two"),
            Of(CorpStructureAlertKind.Fuel));
        Check("fuel: says how long", fuel.Count == 3 && fuel[2].Message.StartsWith("Ns-Three - Made-up Citadel (Ns-Three) runs out of fuel in ", StringComparison.Ordinal), Of(CorpStructureAlertKind.Fuel));
        Check("fit: the web missing", Of(CorpStructureAlertKind.FitMissing) == string.Format(OverviewText.AlertStructureFitMissing, "Ns-Three - Made-up Citadel", "Ns-Three", "Test Web"));
        Check("fit: the wrong module, and what is there instead",
            Of(CorpStructureAlertKind.FitWrong) == string.Format(OverviewText.AlertStructureFitWrong, "Ns-Three - Made-up Citadel", "Ns-Three", "Test Power Module", "Test Damage Control"), Of(CorpStructureAlertKind.FitWrong));
        Check("fit: ammunition low", Of(CorpStructureAlertKind.AmmoLow).Contains(string.Format(CorpText.CsHaveOfWant, "Test Missile", "100", "1,000"), StringComparison.Ordinal));
        Check("fit: no fighters wanted, none low", alerts.All(a => a.Kind != CorpStructureAlertKind.FightersLow));

        var attacks = alerts.Where(a => a.Kind == CorpStructureAlertKind.Attacked).ToList();
        Check("attacks: the citadel, the tower, the skyhook, newest first; old, dismissed and unknown ones left out",
            attacks.Select(a => a.StructureId).SequenceEqual([U1, Tower, Hook]), Of(CorpStructureAlertKind.Attacked));
        Check("attacks: the newest notice says it — shields lost, with the timer",
            attacks.Count == 3 && attacks[0].Message.StartsWith("Ns-Three - Made-up Citadel (Ns-Three) lost its shields — armor timer ", StringComparison.Ordinal)
            && attacks[0].Notifications.Count == 2, attacks.FirstOrDefault()?.Message ?? "");
        Check("attacks: a tower's shield as a share", attacks.Count == 3 && attacks[1].Message.StartsWith("Ns-Three I - Moon 1 (Ns-Three) under attack — shield 25%, armor 100%, hull 100%", StringComparison.Ordinal), attacks.ElementAtOrDefault(1)?.Message ?? "");
        Check("attacks: a skyhook, by its planet", attacks.Count == 3 && attacks[2].Message.StartsWith("Ns-Three II (Ns-Three) under attack — shield 90%, armor ?, hull ?", StringComparison.Ordinal), attacks.ElementAtOrDefault(2)?.Message ?? "");

        // The attacker named, once the shields-lost notice is dismissed.
        await _w.WithAsync(db => db.DismissedAlerts.Add(new DismissedAlert { CharacterId = PilotA, NotificationId = 990_102 }));
        var by = (await CorpStructureAlerts.EvaluateAsync(_w.Db, s)).First(a => a.Kind == CorpStructureAlertKind.Attacked);
        Check("attacks: by whom", by.Message.StartsWith("Ns-Three - Made-up Citadel (Ns-Three) under attack by Made-up Raiders (Made-up Pact) — shield 40%, armor 100%, hull 100%", StringComparison.Ordinal), by.Message);
        Check("cache: the structure alerts kept for the same rules", (await CorpStructureAlerts.EvaluateAsync(_w.Db, s)).Count(a => a.Kind == CorpStructureAlertKind.Fuel) == 3);

        Check("off: nothing wanted, nothing read", (await CorpStructureAlerts.EvaluateAsync(_w.Db, Off())).Count == 0);
        var onlyAttacks = await CorpStructureAlerts.EvaluateAsync(_w.Db, Off(a => a.StructureAttacked = true));
        Check("only attacks", onlyAttacks.Count == 3 && onlyAttacks.All(a => a.Kind == CorpStructureAlertKind.Attacked));

        // Many at once: one line for the corporation, not one each.
        var many = await CorpStructureAlerts.EvaluateAsync(_w.Db, Off(a => { a.StructureFuel = true; a.StructureFuelDays = 60; }));
        Check("many: four structures low on fuel are one line",
            many.Count == 1 && many[0] is { StructureId: null, Kind: CorpStructureAlertKind.Fuel } && many[0].Message.Contains("Made-up Holdings", StringComparison.Ordinal), string.Join(" | ", many.Select(a => a.Message)));

        // A structure list not read for hours says nothing of a structure out of fuel since.
        await _w.WithAsync(db => db.EsiCallRecords.Single(r => r.OwnerId == Corp && r.Endpoint == CorpStructures.StructuresEndpoint).LastCalledAt = now.AddHours(-5));
        CorpStructureAlerts.Forget();
        var stale = await CorpStructureAlerts.EvaluateAsync(_w.Db, Off(a => a.StructureFuel = true));
        Check("stale list: the refinery out of fuel is not raised; what runs out later still is",
            stale.Select(a => a.StructureId).SequenceEqual([Tower, U1]), string.Join(" | ", stale.Select(a => a.Message)));

        await _w.WithAsync(db => db.Corporations.Single(c => c.Id == (int)Corp).StructureAlerts = false);
        Check("no corporation watched, nothing", (await CorpStructureAlerts.EvaluateAsync(_w.Db, s)).Count == 0);
        await _w.WithAsync(db => db.Corporations.Single(c => c.Id == (int)Corp).StructureAlerts = true);
    }

    private static AlertSettings Off(Action<AlertSettings>? on = null)
    {
        var a = new AlertSettings
        {
            StructureFuel = false, StructureAttacked = false, StructureFitMissing = false, StructureFitWrong = false,
            StructureAmmoLow = false, StructureFightersLow = false,
        };
        on?.Invoke(a);
        return a;
    }

    private static async Task FitFollowsAsync()
    {
        // The fitting saved again in the game gets a new id: the required fit follows it by name.
        await _w.WithAsync(db =>
        {
            db.EsiFittings.Remove(db.EsiFittings.Single(f => f.FittingId == 900));
            db.EsiFittings.Add(new StoredFitting { FittingId = 901, CharacterId = PilotA, Name = "Made-up Citadel Fit", ShipTypeId = TCitadel });
            db.EsiFittingItems.Add(new FittingItem { FittingId = 901, Flag = "HiSlot0", TypeId = TLauncher, Quantity = 1 });
        });
        var follow = (await CorpStructureFits.RequiredAsync(_w.Db, Corp))[TCitadel];
        Check("required fit: follows the fitting saved again", follow is { FitId: 901, FromCopy: false } && follow.Items.Count == 1, $"{follow.FitId} {follow.Items.Count}");

        await _w.WithAsync(db => db.EsiFittings.Remove(db.EsiFittings.Single(f => f.FittingId == 901)));
        var copy = (await CorpStructureFits.RequiredAsync(_w.Db, Corp))[TCitadel];
        Check("required fit: the fitting deleted, its last copy kept", copy is { FromCopy: true } && copy.Items.Count == 1);
    }
}
