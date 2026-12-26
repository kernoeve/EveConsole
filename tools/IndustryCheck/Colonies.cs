using System.Globalization;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Pi;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using static Checks;

/// <summary>
/// Planetary colonies in the Worklist: the visit that is due, what has to be bought for it — less
/// what waits on another colony and what is in any hangar, and in one purchase with the builds'
/// own — and what was snoozed under the older kinds of task.
///
/// <para>Pilot A's factory planet takes 40 Mineral A and 40 Test Paste an hour and is empty: seven
/// days are 6,720 of each. Pilot B's planet makes the paste, and has 1,000 of it waiting.</para>
/// </summary>
static class ColonyChecks
{
    private const int Center = 910_700, Unit = 910_701, Basic = 910_702, Advanced = 910_703, Silo = 910_704, Pad = 910_705;
    private const int Ore = 910_710, Paste = 910_711, Alloy = 910_712;
    private const int Factory = 40_910_001, Maker = 40_910_002, Stopped = 40_910_003;
    private static readonly string Visit = $"pi:visit:{Map.PilotA}:{Map.SysYard}";

    private static void Planets(Seed s)
    {
        s.Pref(WorklistSettings.IndustryBuyLocationKey, Map.Hub.ToString(CultureInfo.InvariantCulture));
        s.Pref(WorklistSettings.IndustryBuyLocationNameKey, Map.NameOf(Map.Hub));
        s.Db.WorklistMarketAlts.Add(new WorklistMarketAlt { LocationId = Map.Hub, LocationName = Map.NameOf(Map.Hub), CharacterId = Map.PilotB, CharacterName = "Pilot B" });

        // Only a character signed in does planetary industry; the pilots here are not, to begin with.
        foreach (var c in s.Db.Characters) c.RefreshToken = "t";

        void Type(int id, int group, string name, double volume, double capacity = 0)
            => s.Db.SdeTypes.Add(new SdeType { TypeId = id, GroupId = group, Name = name, Volume = volume, Capacity = capacity, Published = true, PortionSize = 1 });
        Type(Center, PiGroups.CommandCenter, "Test Center", 1, 500);
        Type(Unit, PiGroups.ExtractorControlUnit, "Test Extractor", 1);
        Type(Basic, PiGroups.Processor, "Test Basic Plant", 1);
        Type(Advanced, PiGroups.Processor, "Test Advanced Plant", 1);
        Type(Silo, PiGroups.Storage, "Test Silo Facility", 1, 12_000);
        Type(Pad, PiGroups.Launchpad, "Test Launchpad", 1, 10_000);
        Type(Ore, PiGroups.RawSolid, "Test Ore", 0.005);
        Type(Paste, PiGroups.TierOne, "Test Paste", 0.19);
        Type(Alloy, PiGroups.TierTwo, "Test Alloy", 0.75);
        s.Db.SdePlanetSchematics.AddRange(new SdePlanetSchematic { SchematicId = 1, Name = "Test Paste", CycleTime = 1800 },
                                          new SdePlanetSchematic { SchematicId = 2, Name = "Test Alloy", CycleTime = 3600 });
        s.Db.SdePlanetSchematicTypes.AddRange(
            new SdePlanetSchematicType { SchematicId = 1, TypeId = Ore, IsInput = true, Quantity = 3000 },
            new SdePlanetSchematicType { SchematicId = 1, TypeId = Paste, Quantity = 20 },
            new SdePlanetSchematicType { SchematicId = 2, TypeId = Map.MinA, IsInput = true, Quantity = 40 },
            new SdePlanetSchematicType { SchematicId = 2, TypeId = Paste, IsInput = true, Quantity = 40 },
            new SdePlanetSchematicType { SchematicId = 2, TypeId = Alloy, Quantity = 5 });
        s.Asset(Map.LowYard, Paste, 500);
        s.Asset(Map.Hub, Paste, 720, owner: Map.PilotB);
    }

    private static async Task ColonyAsync(World w, long character, int planet, List<EsiPlanetPin> pins, params EsiPlanetRoute[] routes)
    {
        await using var db = w.Factory.CreateDbContext();
        var saved  = DateTimeOffset.UtcNow.AddHours(-1);
        var colony = new PlanetaryColony { CharacterId = character, PlanetId = planet, PlanetType = "barren", SolarSystemId = Map.SysYard,
                                           LastUpdate = saved, NumPins = pins.Count };
        db.EsiPlanetaryColonies.Add(colony);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await PiLayoutStore.ReplaceAsync(db, colony, new EsiPlanetLayout([], pins, [.. routes]), null, saved);
    }

    private static EsiPlanetPin Pin(long id, int type, int? schematic = null, params EsiPlanetContent[] holds)
        => new(id, type, 0, 0, schematic, null, null, null, [.. holds], null, null);
    // Cycles of four hours, so that none has ended since the colony was saved.
    private static EsiPlanetPin Extractor(long id, double startedDaysAgo, double stopsInDays)
        => new(id, Unit, 0, 0, null, DateTimeOffset.UtcNow.AddDays(-startedDaysAgo), DateTimeOffset.UtcNow.AddDays(stopsInDays), null, [],
               new EsiExtractorDetails(14_400, 0.01, [], Ore, 500), null);

    private static async Task ColoniesAsync(World w)
    {
        await ColonyAsync(w, Map.PilotA, Factory, [Pin(1, Center), Pin(2, Advanced, 2), Pin(3, Pad)],
            new EsiPlanetRoute(1, 3, 2, Map.MinA, 40, null), new EsiPlanetRoute(2, 3, 2, Paste, 40, null), new EsiPlanetRoute(3, 2, 3, Alloy, 5, null));
        await ColonyAsync(w, Map.PilotB, Maker, [Pin(1, Center), Extractor(2, 1 / 24.0, 5), Pin(3, Basic, 1), Pin(4, Silo, null, new EsiPlanetContent(Paste, 1000))],
            new EsiPlanetRoute(1, 2, 4, Ore, 500, null), new EsiPlanetRoute(2, 4, 3, Ore, 3000, null), new EsiPlanetRoute(3, 3, 4, Paste, 20, null));
    }

    private static async Task<List<WorklistItem>> BuildAsync(World w)
    {
        var run = await w.Get<WorklistService>().BuildAsync();
        foreach (var s in run.Sections.Where(s => s.Error is not null)) Fail($"worklist section {s.SourceId} failed", s.Error!);
        return run.AllItems.ToList();
    }

    private static string Dump(IEnumerable<WorklistItem> items) => string.Join(" | ", items.Select(i => $"{i.Key} q{i.Quantity} gross {i.GrossDemand} credit {i.SupplyCredited} '{i.Detail}'"));

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        // ═════ Beside a build that wants the same mineral ═══════════════════════════
        //
        // Keep 20 components: 175 Mineral A (see the Worklist check), with 100 at the yard. With the
        // colony's 6,720 that is 6,895 wanted and 6,795 to buy, in one purchase. Of the paste, 1,000
        // waits on the other planet, and 1,220 lies in two hangars: 4,500 to buy.
        {
            await using var w = await newWorld(s =>
            {
                Planets(s);
                s.Rule("Build", false, (Map.Part, 20));
                s.Print(Map.Yard, Map.PartPrint, original: true);
                s.Asset(Map.Yard, Map.MinA, 100);
            });
            await ColoniesAsync(w);
            var items = await BuildAsync(w);
            var visit = items.SingleOrDefault(i => i.Key == Visit);
            var bring = visit?.Planets.SingleOrDefault()?.Bring ?? [];
            Check("colony: the empty factory planet is due a visit", bring.Count == 2 && bring.All(l => l.Quantity == 6_720 && l.Volume > 0), Dump(items));
            Check("colony: the paste's line says where it is", bring.SingleOrDefault(l => l.TypeId == Paste)?.Place is { } place
                  && place.Contains(Map.NameOf(Map.Hub)) && place.Contains("720") && place.Contains("500") && place.Contains("1,000"),
                  bring.SingleOrDefault(l => l.TypeId == Paste)?.Place ?? "none");
            var mineral = items.Where(i => i.Key == $"industry_buy:{Map.MinA}").ToList();
            Check("colony: one purchase with the build's own", mineral is [{ Quantity: 6_795, GrossDemand: 6_895, LocationId: Map.Hub, CharacterName: "Pilot B" }], Dump(mineral));
            var paste = items.Where(i => i.TypeId == Paste && i.Kind == WorklistKind.Buy).ToList();
            Check("colony: what is on a planet or in a hangar is not bought again", paste is [{ Quantity: 4_500 }], Dump(paste));
            Check("colony: the purchase says who wants it", paste.FirstOrDefault()?.Detail.Contains(EveConsole.Localization.WorklistText.WantedByColonies) == true, Dump(paste));
        }

        // ═════ Nothing set up to build with ═════════════════════════════════════════
        {
            await using var w = await newWorld(s => { Planets(s); s.Db.IndyParks.Single().IsDefault = false; });
            await ColoniesAsync(w);
            var items = await BuildAsync(w);
            var buys  = items.Where(i => i.Kind == WorklistKind.Buy).ToDictionary(i => i.TypeId, i => i.Quantity);
            Check("colony: its input is bought without an industry park", buys.Count == 2 && buys.GetValueOrDefault(Map.MinA) == 6_720 && buys.GetValueOrDefault(Paste) == 4_500,
                  Dump(items));

            // An open buy order for some of it.
            await w.AddAsync(s => s.Db.EsiMarketOrders.Add(new MarketOrder
            {
                OrderId = 77, OwnerId = Map.PilotB, OwnerType = "character", TypeId = Paste, LocationId = Map.Hub, IsBuyOrder = true,
                VolumeRemain = 400, VolumeTotal = 400, Price = 1, Issued = DateTimeOffset.UtcNow, Duration = 90, Range = "station",
            }));
            var ordered = (await BuildAsync(w)).Where(i => i.Kind == WorklistKind.Buy && i.TypeId == Paste).ToList();
            Check("colony: an open buy order counts", ordered is [{ Quantity: 4_100 }], Dump(ordered));

            // Planetary industry switched off as a source: neither the visit nor its input.
            await w.Get<WorklistSettings>().SetSourceEnabledAsync(PiGenerator.SourceId, false);
            var off = await BuildAsync(w);
            Check("colony: with the source off nothing is bought for it", off.All(i => i.Kind != WorklistKind.Buy && i.Kind != WorklistKind.Pi), Dump(off));
        }

        // ═════ What was snoozed under the older tasks ════════════════════════════════
        {
            await using var w = await newWorld(Planets);
            await ColoniesAsync(w);
            var until = DateTimeOffset.UtcNow.AddDays(2);
            await w.Get<WorklistService>().SnoozeAsync($"pi:haul_in:{Map.PilotA}:{Factory}", until);
            var visit = (await BuildAsync(w)).SingleOrDefault(i => i.Key == Visit);
            Check("snooze: a visit made only of snoozed tasks stays snoozed", visit?.SnoozedUntil is { } kept && Math.Abs((kept - until).TotalSeconds) < 1 && visit.Note.Length == 0,
                  $"{visit?.SnoozedUntil} '{visit?.Note}'");
            Check("snooze: and is kept under its own key", await w.ReadAsync(db => db.WorklistItemStates.AnyAsync(s => s.Key == Visit && s.SnoozedUntil != null)));
        }
        {
            // The same, with a stopped extractor beside it that was never snoozed.
            await using var w = await newWorld(Planets);
            await ColoniesAsync(w);
            await ColonyAsync(w, Map.PilotA, Stopped, [Pin(1, Center), Extractor(2, 4, -1), Pin(4, Silo)], new EsiPlanetRoute(1, 2, 4, Ore, 500, null));
            await w.Get<WorklistService>().SnoozeAsync($"pi:haul_in:{Map.PilotA}:{Factory}", DateTimeOffset.UtcNow.AddDays(2));
            var visit = (await BuildAsync(w)).SingleOrDefault(i => i.Key == Visit);
            Check("snooze: with something new to do the visit is listed, and says what was snoozed",
                  visit is { SnoozedUntil: null, Planets.Count: 2, Note.Length: > 0 } && visit.Detail.Contains(visit.Note), $"{visit?.SnoozedUntil} '{visit?.Note}' {visit?.Planets.Count}");
        }
    }
}
