using System.Globalization;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Worklist;

// ─────────────────────────────────────────────────────────────────────────────
//  Logistics generator check
//
//  Drives LogisticsGenerator — the hauling plan — through its public face (GenerateAsync,
//  NeedsAsync, LastFacts, SpareOriginalMoves) against a throwaway SQLite database seeded with a
//  small made-up map: five systems, four of them joined by gates in a line, one out of reach, and
//  a station or two in each (see World.cs). Every scenario starts from a fresh copy of that map
//  and adds only the stock, levels, jobs and settings it is about.
//
//  WHY. A wrong haul plan does not look wrong: it looks like a list of trips. A station drawn
//  below its own need, a level topped up ahead of a stopped job, a courier's cargo hauled a
//  second time — each is a plausible task on screen and a real cost in the game.
// ─────────────────────────────────────────────────────────────────────────────

DbEngine.Pin(DbBackend.Sqlite);
CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

var failures = new List<string>();
var checks   = 0;

void Check(string name, bool ok, string detail = "")
{
    checks++;
    if (!ok) failures.Add($"  FAIL  {name}{(detail.Length > 0 ? "  — " + detail : "")}");
}

// What a plan came to, for a failure's detail.
string Show(IEnumerable<WorklistItem> items) =>
    string.Join(" | ", items.Select(i => $"{i.Key} [{string.Join(", ", i.Lines.Select(l => $"{l.TypeId}×{l.Quantity}{(l.Contract > 0 ? $"#{l.Contract}" : "")}"))}]"));

// The trip between two stations, if the plan has one.
WorklistItem? Trip(List<WorklistItem> items, long from, long to) => items.FirstOrDefault(i => i.Key == $"haul:{from}:{to}");

// How many of a type a task carries.
long Carries(WorklistItem? item, int typeId) => item?.Lines.Where(l => l.TypeId == typeId).Sum(l => l.Quantity) ?? 0;

// Into a station, from anywhere.
long Into(List<WorklistItem> items, long to, int typeId) =>
    items.Where(i => i.DestinationId == to).Sum(i => Carries(i, typeId));

string Lane(string part, string key) => $"worklist.hauling.{part}.{key}";

var scratch  = Path.Combine(Path.GetTempPath(), $"logisticscheck-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
var template = Path.Combine(scratch, "template.db");

try
{
    await Map.CreateTemplateAsync(template);
    Task<World> NewWorld(Action<Seed>? seed = null) => World.CreateAsync(template, scratch, seed);
    var now = DateTimeOffset.UtcNow;

    // ═════ Nothing to plan ═════════════════════════════════════════════════════

    // No park chosen and none flagged default: silent, since the park decides where work is.
    {
        await using var w = await NewWorld(s =>
        {
            s.Db.IndyParks.Single().IsDefault = false;
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        Check("no park: no tasks", (await w.Gen.GenerateAsync()).Count == 0);
        Check("no park: no needs", (await w.Gen.NeedsAsync()).Count == 0);
        Check("no park: no plan facts", w.Gen.LastFacts is null);
    }

    // The park named in the settings counts as much as a default one.
    {
        await using var w = await NewWorld(s =>
        {
            s.Db.IndyParks.Single().IsDefault = false;
            s.Pref(WorklistSettings.IndustryParkKey, Map.Park.ToString(CultureInfo.InvariantCulture));
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("configured park: planned against", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1_000, Show(items));
    }

    // Nobody set up to run industry: there is no plan to haul for.
    {
        await using var w = await NewWorld(s =>
        {
            s.Db.WorklistIndyChars.RemoveRange(s.Db.WorklistIndyChars);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        Check("no industry characters: no tasks", (await w.Gen.GenerateAsync()).Count == 0);
        Check("no industry characters: no plan facts", w.Gen.LastFacts is null);
        Check("no industry characters: no needs", (await w.Gen.NeedsAsync()).Count == 0);
    }

    // Stock and no wants: nothing to move, and the facts say so.
    {
        await using var w = await NewWorld(s => s.Asset(Map.HubA, Map.MinA, 5_000));
        Check("nothing wanted: no tasks", (await w.Gen.GenerateAsync()).Count == 0);
        Check("nothing wanted: the empty facts", ReferenceEquals(w.Gen.LastFacts, HaulPlanFacts.None));
        Check("nothing wanted: no needs", (await w.Gen.NeedsAsync()).Count == 0);
        Check("the generator's own id and name", w.Gen.Id == "logistics" && w.Gen.DisplayName == WorklistText.SourceLogistics);
    }

    // ═════ A station level filled from the hub ═════════════════════════════════

    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        Check("facts: none before a plan has run", w.Gen.LastFacts is null);
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardC);

        Check("level: one trip, hub to the yard", items.Count == 1 && t is not null, Show(items));
        Check("level: carries exactly the level", Carries(t, Map.MinA) == 1_000, Show(items));
        Check("level: a haul task from this generator", t is { Kind: WorklistKind.Haul, Source: "logistics", Readiness: WorklistReadiness.Ready });
        Check("level: one item is titled by its name", t?.Title == PrintLabel.Name(Map.MinA, "Test Mineral A", PrintKind.None), t?.Title ?? "");
        Check("level: says it tops the station up", t?.Detail == WorklistText.HaulWhyRestock, t?.Detail ?? "");
        Check("level: ranked as a restock", t?.Priority == WorklistPriority.HaulRestock, $"{t?.Priority}");
        Check("level: both ends named", t?.LocationName == Map.NameOf(Map.HubA) && t?.DestinationName == Map.NameOf(Map.YardC),
              $"{t?.LocationName} → {t?.DestinationName}");
        Check("level: two gates is nearby, through the gates", t is { Lane: HaulLane.Nearby, HaulJumps: 2, HaulMethod: HaulMethod.Gating },
              $"{t?.Lane} {t?.HaulJumps} {t?.HaulMethod}");
        Check("level: lands where it is wanted", t?.Landings.SingleOrDefault() == new WorklistDelivered(Map.YardC, Map.MinA, 1_000));
        Check("level: no build waits on a level", t?.WaitingJobs.Count == 0);
        Check("level: nobody set to fly it", t is { CharacterId: 0, CharacterName: "" });

        var facts = w.Gen.LastFacts;
        Check("facts: the yard's own need", facts?.Need.GetValueOrDefault((Map.YardC, Map.MinA)) == 1_000);
        Check("facts: the hub could spare all of it before", facts?.Spare.GetValueOrDefault((Map.HubA, Map.MinA)) == 5_000);
        Check("facts: and the rest after the trip", facts?.SpareLeft.GetValueOrDefault((Map.HubA, Map.MinA)) == 4_000);

        var needs = await w.Gen.NeedsAsync();
        var n = needs.SingleOrDefault();
        Check("needs: one row, the yard's", n is { StationId: Map.YardC, TypeId: Map.MinA }, string.Join(", ", needs.Select(x => $"{x.StationId}/{x.TypeId}")));
        Check("needs: the level, nothing held", n is { StationLevels: 1_000, OnHand: 0, Jobs: 0, OrderJobs: 0, InventoryLevels: 0 });
        Check("needs: the shortfall is the level", n?.Shortfall == 1_000 && n.Total == 1_000);
        Check("needs: named for the screen", n?.StationName == Map.NameOf(Map.YardC) && n.TypeName == "Test Mineral A");
        Check("needs: asked for by a station level", n?.Why.SingleOrDefault() is { DriverKind: NeedDriverKind.StationLevel, DriverTypeId: 0 } d
                                                     && d.Label == WorklistText.DriverStationLevel && d.Qty == 1_000);

        // The same inputs give the same plan.
        var again = await w.Gen.GenerateAsync();
        Check("level: the same plan on a second run", Show(again) == Show(items), Show(again));
    }

    // ═════ One task per pair of stations ═══════════════════════════════════════

    // A hauler flying from the hub to the yard carries everything the yard needs from the hub.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000), (Map.MinB, 500), (Map.Crate, 3)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
            s.Asset(Map.HubA, Map.MinB, 5_000);
            s.Asset(Map.HubA, Map.Crate, 10);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardC);
        Check("pair: one task for three items", items.Count == 1 && t?.Lines.Count == 3, Show(items));
        Check("pair: titled by the item count", t?.Title == string.Format(WorklistText.HaulTitleItems, 3), t?.Title ?? "");
        Check("pair: largest line first", t?.Lines.Select(l => l.TypeId).SequenceEqual([Map.MinA, Map.MinB, Map.Crate]) == true, Show(items));
        Check("pair: every item lands at the yard", t?.Landings.Count == 3 && t.Landings.All(l => l.Site == Map.YardC));
        Check("pair: the task's type is its largest line", t?.TypeId == Map.MinA && t.TypeName == "Test Mineral A");
    }

    // The key is the pair, not the cargo: a task keeps its age as its lines change.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
            s.Asset(Map.HubA, Map.MinB, 5_000);
        });
        var before = await w.Gen.GenerateAsync();
        await w.AddAsync(s => s.Level(Map.YardC, s.Group("More yard stock", 1, (Map.MinB, 200))));
        var after = await w.Gen.GenerateAsync();
        Check("pair: the key survives a new line", before.Single().Key == after.Single().Key && after.Single().Lines.Count == 2,
              Show(before) + " / " + Show(after));
    }

    // ═════ Where it comes from ═════════════════════════════════════════════════

    // Gates: the yard in Charlie is one jump from Delta and two from Alpha.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 2_000);
            s.Asset(Map.PostD, Map.MinA, 2_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("ranking: the nearer source by gates", Carries(Trip(items, Map.PostD, Map.YardC), Map.MinA) == 1_000 && items.Count == 1, Show(items));
        Check("ranking: one jump is said", Trip(items, Map.PostD, Map.YardC)?.HaulJumps == 1);
    }

    // A source holding the whole amount beats a nearer one holding part: one stop, not two.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 2_000);
            s.Asset(Map.PostD, Map.MinA, 300);
        });
        var items = await w.Gen.GenerateAsync();
        Check("ranking: the whole amount from one source", items.Count == 1 && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1_000, Show(items));
    }

    // Nobody holds it all: nearest first, then the station id breaks a tie, the rest from further.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 500);
            s.Asset(Map.YardB, Map.MinA, 400);
            s.Asset(Map.PostD, Map.MinA, 300);
        });
        var items = await w.Gen.GenerateAsync();
        Check("ranking: split, nearest and lowest id first",
              Carries(Trip(items, Map.YardB, Map.YardC), Map.MinA) == 400
              && Carries(Trip(items, Map.PostD, Map.YardC), Map.MinA) == 300
              && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 300, Show(items));
        Check("ranking: tasks in a fixed order", items.Select(i => i.Key).SequenceEqual(
              [$"haul:{Map.HubA}:{Map.YardC}", $"haul:{Map.YardB}:{Map.YardC}", $"haul:{Map.PostD}:{Map.YardC}"]), Show(items));
        Check("ranking: the hub keeps what was not taken", w.Gen.LastFacts?.SpareLeft.GetValueOrDefault((Map.HubA, Map.MinA)) == 200);
    }

    // A source with no gate route sorts last rather than dropping out.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.FarE, Map.MinA, 5_000);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("ranking: a reachable source before an unreachable one", items.Count == 1 && Trip(items, Map.HubA, Map.YardC) is not null, Show(items));
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.FarE, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.FarE, Map.YardC);
        Check("ranking: an unreachable source is still an answer", Carries(t, Map.MinA) == 1_000, Show(items));
        Check("ranking: no route is long distance, by a service", t is { Lane: HaulLane.LongDistance, HaulJumps: -1, HaulMethod: HaulMethod.Service },
              $"{t?.Lane} {t?.HaulJumps} {t?.HaulMethod}");
    }

    // Between two equal sources, the one with no use for the item gives it.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Level(Map.YardB, s.Group("Bravo stock", 1, (Map.MinA, 500)));
            s.Asset(Map.YardB, Map.MinA, 2_000);
            s.Asset(Map.PostD, Map.MinA, 2_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("ranking: indifferent source before one holding a level", items.Count == 1 && Trip(items, Map.PostD, Map.YardC) is not null, Show(items));
    }

    // An item rides a run already going to the destination rather than starting a second trip.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000), (Map.MinB, 1_000)));
            s.Asset(Map.PostD, Map.MinA, 1_000);
            s.Asset(Map.PostD, Map.MinB, 1_000);
            s.Asset(Map.YardB, Map.MinB, 1_000);   // as near, and a lower id: it would win alone
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.PostD, Map.YardC);
        Check("ranking: the second item rides the run already going", items.Count == 1 && t?.Lines.Count == 2, Show(items));
    }

    // ═════ A station is never drawn below its own need ═════════════════════════

    // Its level protects what it holds: only the excess is spare.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Level(Map.HubA, s.Group("Hub stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 1_500);
        });
        var items = await w.Gen.GenerateAsync();
        Check("own need: only the excess goes", items.Count == 1 && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 500, Show(items));
        Check("own need: spare is what is over its level", w.Gen.LastFacts?.Spare.GetValueOrDefault((Map.HubA, Map.MinA)) == 500);
        Check("own need: none left to spare after", !w.Gen.LastFacts!.SpareLeft.ContainsKey((Map.HubA, Map.MinA)));
    }

    // A group's multiplier is part of its target.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 3, (Map.MinA, 100)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("level: target times the multiplier", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 300, Show(items));
    }

    // A level switched off asks for nothing.
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)), enabled: false);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        Check("level: disabled, nothing hauled", (await w.Gen.GenerateAsync()).Count == 0);
    }

    // ═════ What a transfer has still to hand over is not to be picked up ═══════

    // In Pilot B's own hangar, for the corporation: Pilot B's to hand over, and only then a trip.
    {
        const string home = WorklistSettings.DefaultCorpKey;
        void Yard(Seed s)
        {
            s.Pref(home, Map.OwnCorp.ToString(CultureInfo.InvariantCulture));
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinB, 1, Map.OwnCorp, "corporation");   // the corporation's hangar at the hub
        }

        await using var w = await NewWorld(s => { Yard(s); s.Asset(Map.HubA, Map.MinA, 1_000, Map.PilotB); });
        var items = await w.Gen.GenerateAsync();
        Check("hand over: nothing hauled out of another pilot's hangar", items.Count == 0, Show(items));
        Check("hand over: nor counted as spare", !w.Gen.LastFacts!.Spare.ContainsKey((Map.HubA, Map.MinA)));
        await w.AddAsync(s =>
        {
            s.Db.EsiAssets.Remove(s.Db.EsiAssets.Single(a => a.TypeId == Map.MinA));
            s.Asset(Map.HubA, Map.MinA, 1_000, Map.OwnCorp, "corporation");
        });
        items = await w.Gen.GenerateAsync();
        Check("hand over: hauled once it is the corporation's", items.Count == 1 && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1_000, Show(items));

        // Only the pilot's part is held back, and the corporation's own covers what it can.
        await using var part = await NewWorld(s => { Yard(s); s.Asset(Map.HubA, Map.MinA, 900, Map.PilotB); s.Asset(Map.HubA, Map.MinA, 400, Map.OwnCorp, "corporation"); });
        items = await part.Gen.GenerateAsync();
        Check("hand over: the corporation's own part still goes", items.Count == 1 && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 400, Show(items));

        // Stock that can be fetched comes first, even from further away.
        await using var other = await NewWorld(s => { Yard(s); s.Asset(Map.PostD, Map.MinA, 1_000, Map.PilotB); s.Asset(Map.PostD, Map.MinB, 1, Map.OwnCorp, "corporation");
                                                      s.Asset(Map.HubA, Map.MinA, 1_000, Map.OwnCorp, "corporation"); });
        items = await other.Gen.GenerateAsync();
        Check("hand over: fetched from where it can be", items.Count == 1 && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1_000, Show(items));

        // No corporation hangar there, so no transfer either: fetched as it always was.
        await using var alone = await NewWorld(s => { Yard(s); s.Asset(Map.PostD, Map.MinA, 1_000, Map.PilotB); });
        items = await alone.Gen.GenerateAsync();
        Check("hand over: no transfer, no waiting", items.Count == 1 && Carries(Trip(items, Map.PostD, Map.YardC), Map.MinA) == 1_000, Show(items));

        // What a pilot's level keeps with them is not to hand over, nor to haul off.
        await using var kept = await NewWorld(s => { Yard(s); s.Asset(Map.HubA, Map.MinA, 1_000, Map.PilotB); s.CharacterLevel(Map.HubA, s.Group("Pilot B's", 1, (Map.MinA, 1_000)), Map.PilotB); });
        items = await kept.Gen.GenerateAsync();
        Check("hand over: a level kept with its pilot stays", items.Count == 0, Show(items));
    }

    // Surplus going home, and ore going to be refined, wait for it as well.
    {
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.DefaultCorpKey, Map.OwnCorp.ToString(CultureInfo.InvariantCulture));
            s.Level(Map.YardC, s.Group("Collected", 1, (Map.MinA, 10), (Map.Ore, 10)), acceptsSurplus: true);
            s.Processing("reprocessing", Map.YardB);
            s.Asset(Map.YardC, Map.MinA, 10, Map.OwnCorp, "corporation");
            s.Asset(Map.YardC, Map.Ore, 10, Map.OwnCorp, "corporation");
            s.Asset(Map.HubA, Map.MinA, 500, Map.PilotB);
            s.Asset(Map.HubA, Map.Ore, 500, Map.PilotB);
            s.Asset(Map.HubA, Map.MinA, 70, Map.OwnCorp, "corporation");
        });
        var items = await w.Gen.GenerateAsync();
        Check("hand over: only the corporation's surplus goes home", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 70, Show(items));
        Check("hand over: no ore hauled out of the pilot's hangar", Trip(items, Map.HubA, Map.YardB) is null, Show(items));
    }

    // ═════ Deadbands: a level may run a little light, a job may not ════════════

    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.YardC, Map.MinA, 950);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        Check("band: 5% light is not worth a trip", (await w.Gen.GenerateAsync()).Count == 0);
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.YardC, Map.MinA, 850);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("band: past it, filled all the way back to the level", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 150, Show(items));
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.RestockBandKey, "0");
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.YardC, Map.MinA, 999);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("band: set to none, one unit short is a trip", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1, Show(items));
    }

    // ═════ Jobs: the park's factory building a component ═══════════════════════
    //
    // A stock rule wants ten Test Components; the factory in Bravo builds them from ten Mineral A
    // and five Mineral B a run (ME 10: 90 and 45). The print is an original.

    void Factory(Seed s, bool printAtHub = false)
    {
        s.Factory(Map.YardB);
        s.BuildRule(Map.Part, 10);
        s.Print(printAtHub ? Map.HubA : Map.YardB, Map.PartPrint, original: true);
    }

    {
        await using var w = await NewWorld(s =>
        {
            Factory(s);
            s.Asset(Map.HubA, Map.MinA, 5_000);
            s.Asset(Map.HubA, Map.MinB, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardB);
        Check("job: its materials to the factory", Carries(t, Map.MinA) == 90 && Carries(t, Map.MinB) == 45 && items.Count == 1, Show(items));
        Check("job: says it is for work", t?.Detail == WorklistText.HaulWhyForWork, t?.Detail ?? "");
        Check("job: ranked at least as work", t?.Priority >= WorklistPriority.HaulForWork, $"{t?.Priority}");
        var job = t?.WaitingJobs.SingleOrDefault();
        Check("job: the build waiting is named", job is { TypeId: Map.Part, TypeName: "Test Component", Units: 10 },
              string.Join(", ", t?.WaitingJobs.Select(j => $"{j.TypeId}/{j.Units}") ?? []));
        Check("job: and starts once it lands", job is { Unblocked: true, ByLoop: false } && job.MissingLines.Count == 0 && job.WantsUnits == 135,
              $"{job?.Unblocked} {job?.WantsUnits} {string.Join("+", job?.MissingLines.Select(m => $"{m.TypeId}×{m.Quantity}") ?? [])}");
        Check("job: the print already there is not hauled", Carries(t, Map.PartPrint) == 0);

        var needs = await w.Gen.NeedsAsync();
        var a = needs.SingleOrDefault(n => n.StationId == Map.YardB && n.TypeId == Map.MinA);
        Check("job needs: the material at the factory", a is { Total: 90, Shortfall: 90, StationLevels: 0 }, $"{a?.Total}");
        Check("job needs: traced to a stock rule", a?.InventoryLevels == 90 && a.OrderJobs == 0 && a.Jobs == 0);
        Check("job needs: what asks for it is the build", a?.Why.SingleOrDefault() is { DriverKind: NeedDriverKind.Build, DriverTypeId: Map.Part, Units: 10, Qty: 90 } d
                                                          && d.Label == "Test Component ×10" && d.DriverName == "Test Component" && d.Print == PrintKind.None,
              string.Join(", ", a?.Why.Select(x => x.Label) ?? []));
        var print = needs.SingleOrDefault(n => n.TypeId == Map.PartPrint);
        Check("job needs: the original wanted where it is built", print is { StationId: Map.YardB, Total: 1, OnHand: 1, Shortfall: 0, Print: PrintKind.Original },
              $"{print?.StationId} {print?.Total} {print?.OnHand} {print?.Print}");
        Check("job needs: in order of station, then item", needs.Select(n => (n.StationName, n.TypeName)).SequenceEqual(
              needs.OrderBy(n => n.StationName).ThenBy(n => n.TypeName).Select(n => (n.StationName, n.TypeName))));
    }

    // A job needs every unit: one short is a trip, with no band.
    {
        await using var w = await NewWorld(s =>
        {
            Factory(s);
            s.Asset(Map.YardB, Map.MinA, 89);
            s.Asset(Map.YardB, Map.MinB, 45);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardB);
        Check("job: one unit short is hauled", Carries(t, Map.MinA) == 1 && t?.Lines.Count == 1, Show(items));
        Check("job: and only what it is short of waits on it", t?.WaitingJobs.SingleOrDefault()?.Unblocked == true);
    }

    // Material the factory needs is not spare for a level elsewhere.
    {
        await using var w = await NewWorld(s =>
        {
            Factory(s);
            s.Asset(Map.YardB, Map.MinA, 100);
            s.Asset(Map.YardB, Map.MinB, 45);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
        });
        var items = await w.Gen.GenerateAsync();
        Check("own need: a job's material stays, only the excess goes", Carries(Trip(items, Map.YardB, Map.YardC), Map.MinA) == 10, Show(items));
    }

    // Jobs before levels: the level takes only what no job still wants.
    {
        await using var w = await NewWorld(s =>
        {
            Factory(s);
            s.Asset(Map.YardB, Map.MinB, 45);
            s.Asset(Map.HubA, Map.MinA, 100);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
        });
        var items = await w.Gen.GenerateAsync();
        Check("jobs first: the factory filled first", Into(items, Map.YardB, Map.MinA) == 90, Show(items));
        Check("jobs first: the level gets what is left", Into(items, Map.YardC, Map.MinA) == 10, Show(items));
    }
    {
        await using var w = await NewWorld(s =>
        {
            Factory(s);
            s.Asset(Map.YardB, Map.MinB, 45);
            s.Asset(Map.HubA, Map.MinA, 50);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
        });
        var items = await w.Gen.GenerateAsync();
        Check("jobs first: a job still short takes it all", Into(items, Map.YardB, Map.MinA) == 50, Show(items));
        Check("jobs first: and no level is filled while one is", Into(items, Map.YardC, Map.MinA) == 0, Show(items));
        Check("jobs first: the build is still short once it lands", Trip(items, Map.HubA, Map.YardB)?.WaitingJobs.SingleOrDefault() is { Unblocked: false } j
                                                                     && j.MissingLines.SingleOrDefault() is { TypeId: Map.MinA, Quantity: 40 },
              string.Join(", ", Trip(items, Map.HubA, Map.YardB)?.WaitingJobs.SelectMany(x => x.MissingLines).Select(m => $"{m.TypeId}×{m.Quantity}") ?? []));
    }

    // A run is worth its best cargo: job material and a level top-up together are work.
    {
        await using var w = await NewWorld(s =>
        {
            Factory(s);
            s.Asset(Map.YardB, Map.MinB, 45);
            s.Level(Map.YardB, s.Group("Bravo stock", 1, (Map.MinC, 100)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
            s.Asset(Map.HubA, Map.MinC, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardB);
        Check("best cargo: one run with both", t?.Lines.Count == 2 && items.Count == 1, Show(items));
        Check("best cargo: the run is for work", t?.Detail == WorklistText.HaulWhyForWork && t.Priority >= WorklistPriority.HaulForWork, t?.Detail ?? "");
    }

    // ── The print ───────────────────────────────────────────────────────────────

    // A free original elsewhere goes to the factory, once.
    {
        await using var w = await NewWorld(s =>
        {
            Factory(s, printAtHub: true);
            s.Asset(Map.YardB, Map.MinA, 90);
            s.Asset(Map.YardB, Map.MinB, 45);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardB);
        Check("print: the original goes to the factory", Carries(t, Map.PartPrint) == 1 && items.Count == 1, Show(items));
        Check("print: one print, not one per reason", t?.Lines.Count == 1);
        Check("print: shown as an original", t?.Lines.Single().Print == PrintKind.Original && t.Print == PrintKind.Original);
        Check("print: titled as one", t?.Title == PrintLabel.Name(Map.PartPrint, "Test Component Blueprint", PrintKind.Original), t?.Title ?? "");

        // The build has every material at the factory and this trip brings its print, so it starts
        // on arrival. ⚠️ The spare-original move once added a second "blueprint for" beside the one
        // the want had recorded, so the build was reckoned to want two prints and stayed short one.
        Check("print: the build starts once its print lands", t?.WaitingJobs.SingleOrDefault() is { Unblocked: true });
        Check("print needs: one reason for one print",
              (await w.Gen.NeedsAsync()).Single(n => n.TypeId == Map.PartPrint).Why.Count == 1);
    }

    // A copy is moved as any stock is, and shown as a copy.
    {
        await using var w = await NewWorld(s =>
        {
            s.Factory(Map.YardB);
            s.BuildRule(Map.Part, 10);
            s.Print(Map.HubA, Map.PartPrint, original: false, runs: 10);
            s.Asset(Map.YardB, Map.MinA, 90);
            s.Asset(Map.YardB, Map.MinB, 45);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardB);
        Check("print: a copy covering the runs goes", Carries(t, Map.PartPrint) == 1, Show(items));
        Check("print: shown as a copy", t?.Lines.SingleOrDefault()?.Print == PrintKind.Copy);
        Check("print: with nothing else missing the build starts", t?.WaitingJobs.SingleOrDefault() is { Unblocked: true });
    }

    // An original busy in a job at the factory: the factory HAS its print (a busy one is in no
    // asset list, but comes back to the same hangar), so it asks for none.
    {
        await using var w = await NewWorld(s =>
        {
            s.Factory(Map.YardB);
            s.BuildRule(Map.Part, 10);
            var busy = s.Print(Map.YardB, Map.PartPrint, original: true, busy: true);
            s.Job(Map.YardB, Map.PartPrint, Map.Part, runs: 1, printItem: busy);
            s.Asset(Map.HubA, Map.MinA, 5_000);
            s.Asset(Map.HubA, Map.MinB, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardB);
        Check("print: busy at the factory, none is wanted there", Carries(t, Map.PartPrint) == 0
                                                                 && !(await w.Gen.NeedsAsync()).Any(n => n.TypeId == Map.PartPrint), Show(items));
        Check("print: the running job's output counts against the rule", Carries(t, Map.MinA) == 81 && Carries(t, Map.MinB) == 41, Show(items));
    }

    // ...but a free original elsewhere still goes where its print is built (SpareOriginalMoves:
    // "a site whose own original is busy asks for nothing, which left a new original where it
    // landed with nothing asking for it").
    {
        await using var w = await NewWorld(s =>
        {
            s.Factory(Map.YardB);
            s.BuildRule(Map.Part, 10);
            var busy = s.Print(Map.YardB, Map.PartPrint, original: true, busy: true);
            s.Job(Map.YardB, Map.PartPrint, Map.Part, runs: 1, printItem: busy);
            s.Print(Map.HubA, Map.PartPrint, original: true);
            s.Asset(Map.YardB, Map.MinA, 81);
            s.Asset(Map.YardB, Map.MinB, 41);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardB);
        Check("print: a free original goes to the factory beside its busy one", Carries(t, Map.PartPrint) == 1 && items.Count == 1, Show(items));
        Check("print: and says what it is for", t?.WaitingJobs.SingleOrDefault() is { TypeId: Map.Part, Unblocked: true },
              string.Join(", ", t?.WaitingJobs.Select(j => $"{j.TypeId}:{j.Unblocked}") ?? []));
    }

    // The copy lab keeps an original — unless it is the only one owned.
    {
        await using var w = await NewWorld(s =>
        {
            s.Factory(Map.YardB);
            s.BuildRule(Map.Part, 10);
            s.Processing(InventionService.CopyingCategory, Map.PostD);
            s.Print(Map.PostD, Map.PartPrint, original: true);
            s.Print(Map.PostD, Map.PartPrint, original: true);
            s.Asset(Map.YardB, Map.MinA, 90);
            s.Asset(Map.YardB, Map.MinB, 45);
        });
        var items = await w.Gen.GenerateAsync();
        Check("copy lab: one of two originals goes to the factory", Carries(Trip(items, Map.PostD, Map.YardB), Map.PartPrint) == 1, Show(items));
        Check("copy lab: the other is wanted where it stands", w.Gen.LastFacts?.Need.GetValueOrDefault((Map.PostD, Map.PartPrint)) == 1);
        var kept = (await w.Gen.NeedsAsync()).SingleOrDefault(n => n.StationId == Map.PostD && n.TypeId == Map.PartPrint);
        Check("copy lab: shown as an original held there", kept is { OnHand: 2, Print: PrintKind.Original }, $"{kept?.OnHand} {kept?.Print}");

        // ⚠️ The kept original was once registered with no level and no reason: the plan held it
        // back while Station Needs showed the row as wanting nothing.
        Check("copy lab: the need says one is wanted, and why",
              kept is { Total: 1 } && kept.Why.SingleOrDefault()?.Label == WorklistText.DriverKeptForCopying,
              $"{kept?.Total} {string.Join(", ", kept?.Why.Select(d => d.Label) ?? [])}");
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Factory(Map.YardB);
            s.BuildRule(Map.Part, 10);
            s.Processing(InventionService.CopyingCategory, Map.PostD);
            s.Print(Map.PostD, Map.PartPrint, original: true);
            s.Asset(Map.YardB, Map.MinA, 90);
            s.Asset(Map.YardB, Map.MinB, 45);
        });
        var items = await w.Gen.GenerateAsync();
        Check("copy lab: its only original still goes where it is built", Carries(Trip(items, Map.PostD, Map.YardB), Map.PartPrint) == 1, Show(items));
    }

    // ═════ In transit ══════════════════════════════════════════════════════════
    //
    // A courier's cargo still on its way covers wants; nothing is hauled for it again, and it is
    // never picked up from.

    {
        await using var w = await NewWorld(s =>
        {
            s.AssetClock(Map.PilotA, now.AddMinutes(-30));
            s.Courier(Map.FarE, Map.YardC, Map.MinA, 1_000);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("in transit: covers the want, nothing hauled", items.Count == 0, Show(items));
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.AssetClock(Map.PilotA, now.AddMinutes(-30));
            s.Courier(Map.FarE, Map.YardC, Map.MinA, 300);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("in transit: only the rest is hauled", items.Count == 1 && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 700, Show(items));
    }
    {
        // Bound elsewhere: a want here is a leg on from there, once it has landed.
        await using var w = await NewWorld(s =>
        {
            s.AssetClock(Map.PilotA, now.AddMinutes(-30));
            s.Courier(Map.FarE, Map.PostD, Map.MinA, 1_000);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 500)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("in transit: cargo bound elsewhere still covers the want, and no trip starts from it", items.Count == 0, Show(items));
    }
    {
        // No asset poll for the owner: nothing to measure the courier against, so it is not counted.
        await using var w = await NewWorld(s =>
        {
            s.Courier(Map.FarE, Map.YardC, Map.MinA, 1_000);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("in transit: an owner never polled is not corrected for", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1_000, Show(items));
    }

    // ═════ Surplus goes home ═══════════════════════════════════════════════════

    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Collected", 1, (Map.MinA, 100)), acceptsSurplus: true);
            s.Asset(Map.YardC, Map.MinA, 100);
            s.Asset(Map.PostD, Map.MinA, 500);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.PostD, Map.YardC);
        Check("surplus: what nobody wants goes home", items.Count == 1 && Carries(t, Map.MinA) == 500, Show(items));
        Check("surplus: said as surplus, ranked as it", t?.Detail == WorklistText.HaulWhySurplus && t.Priority == WorklistPriority.HaulSurplus,
              $"{t?.Detail} {t?.Priority}");
    }
    {
        // A station a few units over its own level is left alone; well over, drained back to it.
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Collected", 1, (Map.MinA, 100)), acceptsSurplus: true);
            s.Asset(Map.YardC, Map.MinA, 100);
            s.Level(Map.PostD, s.Group("Delta stock", 1, (Map.MinA, 100)));
            s.Asset(Map.PostD, Map.MinA, 105);
        });
        Check("surplus: within the band, left alone", (await w.Gen.GenerateAsync()).Count == 0);
        await w.AddAsync(s => s.Asset(Map.PostD, Map.MinA, 195));
        var items = await w.Gen.GenerateAsync();
        Check("surplus: past the band, back to its level", Carries(Trip(items, Map.PostD, Map.YardC), Map.MinA) == 200, Show(items));
    }
    {
        // Somewhere still short: served first, and nothing is swept home meanwhile.
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Collected", 1, (Map.MinA, 100)), acceptsSurplus: true);
            s.Asset(Map.YardC, Map.MinA, 100);
            s.Level(Map.YardB, s.Group("Bravo stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.PostD, Map.MinA, 500);
        });
        var items = await w.Gen.GenerateAsync();
        Check("surplus: nothing goes home while a station is short", Into(items, Map.YardC, Map.MinA) == 0, Show(items));
        Check("surplus: the short station is served instead", Into(items, Map.YardB, Map.MinA) == 500, Show(items));
    }
    {
        // Two stations collect the same group: the first set up is home.
        await using var w = await NewWorld(s =>
        {
            var g = s.Group("Collected", 1, (Map.MinA, 100));
            s.Level(Map.YardC, g, acceptsSurplus: true);
            s.Level(Map.PostD, g, acceptsSurplus: true);
            s.Asset(Map.YardC, Map.MinA, 100);
            s.Asset(Map.PostD, Map.MinA, 100);
            s.Asset(Map.HubA, Map.MinA, 400);
        });
        var items = await w.Gen.GenerateAsync();
        Check("surplus: the lowest row id is home", items.Count == 1 && Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 400, Show(items));
    }
    {
        // No station collects it: it stays where it is.
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 100)));
            s.Asset(Map.YardC, Map.MinA, 100);
            s.Asset(Map.PostD, Map.MinA, 500);
        });
        Check("surplus: no home, no sweep", (await w.Gen.GenerateAsync()).Count == 0);
    }

    // ═════ Ore, ice and gas to the refinery ════════════════════════════════════

    {
        await using var w = await NewWorld(s =>
        {
            s.Processing("reprocessing", Map.YardC);
            s.Asset(Map.HubA, Map.Ore, 5_000);
            s.Asset(Map.YardC, Map.Ore, 7_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardC);
        Check("refine: all of it to the refinery", items.Count == 1 && Carries(t, Map.Ore) == 5_000, Show(items));
        Check("refine: said and ranked as refining", t?.Detail == WorklistText.HaulWhyRefine && t.Priority == WorklistPriority.HaulToRefine,
              $"{t?.Detail} {t?.Priority}");
    }
    {
        // Each route to its own facility; the general one catches the rest.
        await using var w = await NewWorld(s =>
        {
            s.Processing("reprocessing", Map.YardC);
            s.Processing(RefiningRoutes.IceKey, Map.PostD);
            s.Asset(Map.HubA, Map.Ore, 5_000);
            s.Asset(Map.HubA, Map.Ice, 20);
        });
        var items = await w.Gen.GenerateAsync();
        Check("refine: ice to the ice refinery", Carries(Trip(items, Map.HubA, Map.PostD), Map.Ice) == 20 && Carries(Trip(items, Map.HubA, Map.PostD), Map.Ore) == 0, Show(items));
        Check("refine: ore to the general one", Carries(Trip(items, Map.HubA, Map.YardC), Map.Ore) == 5_000, Show(items));
    }
    {
        await using var w = await NewWorld(s => s.Asset(Map.HubA, Map.Ore, 5_000));
        Check("refine: no facility set, nothing moves", (await w.Gen.GenerateAsync()).Count == 0);
    }
    {
        // Riding with a restock, the run is worth the restock.
        await using var w = await NewWorld(s =>
        {
            s.Processing("reprocessing", Map.YardC);
            s.Asset(Map.HubA, Map.Ore, 5_000);
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardC);
        Check("refine: one run with the restock, worth the restock", t?.Lines.Count == 2 && t.Detail == WorklistText.HaulWhyRestock
                                                                     && t.Priority == WorklistPriority.HaulRestock, Show(items));
    }

    // ═════ Capital hulls are flown, never carried ═════════════════════════════

    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.Dread, 1), (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.Dread, 1);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var cargo = Trip(items, Map.HubA, Map.YardC);
        var hull  = items.FirstOrDefault(i => i.Key == $"haul:{Map.HubA}:{Map.YardC}:hull{Map.Dread}");
        Check("hull: its own task", hull is not null && items.Count == 2, Show(items));
        Check("hull: not in the cargo", Carries(cargo, Map.Dread) == 0 && Carries(cargo, Map.MinA) == 1_000, Show(items));
        Check("hull: flown, by nobody in particular", hull is { HaulMethod: HaulMethod.Fly, CharacterId: 0, HaulShipTypeId: 0 }, $"{hull?.HaulMethod}");
        Check("hull: titled as a flight", hull?.Title == string.Format(WorklistText.HaulTitleFlyHull, "Test Dreadnought", 1L), hull?.Title ?? "");
    }
    {
        // A structure of unknown type may have nowhere for it to dock: no trip is raised.
        const long Unknown = 1_000_000_900_001;
        await using var w = await NewWorld(s =>
        {
            s.Db.Structures.Add(new EveConsole.Models.Structure { StructureId = Unknown, Name = "Sys-Charlie - Unknown Hall", SolarSystemId = Map.SysC });
            var g = s.Group("Hall stock", 1, (Map.Dread, 1));
            s.Db.WorklistStationLevels.Add(new EveConsole.Models.WorklistStationLevel { Id = Seed.NextId(), GroupId = g, LocationId = Unknown, Enabled = true });
            s.Asset(Map.HubA, Map.Dread, 1);
        });
        var items = await w.Gen.GenerateAsync();
        Check("hull: nowhere it can dock, no trip", items.Count == 0, Show(items));
    }

    // ═════ Contracts: a service's trip split by volume ═════════════════════════

    {
        // 500 crates of 1,000 m³ against a 350,000 m³ contract: two contracts, one task.
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.Crate, 500)));
            s.Asset(Map.FarE, Map.Crate, 500);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.FarE, Map.YardC);
        Check("contracts: one task", items.Count == 1 && t is not null, Show(items));
        Check("contracts: titled by item and contract count", t?.Title == string.Format(WorklistText.HaulTitleItemsContracts, 1, 2), t?.Title ?? "");
        Check("contracts: the first filled, the rest in the second",
              t?.Lines.Select(l => (l.Contract, l.Quantity)).SequenceEqual([(1, 350L), (2, 150L)]) == true, Show(items));
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.Crate, 300)));
            s.Asset(Map.FarE, Map.Crate, 300);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.FarE, Map.YardC);
        Check("contracts: fits in one, no contract marks", t?.Lines.SingleOrDefault() is { Contract: 0, Quantity: 300 }
                                                         && t.Title == PrintLabel.Name(Map.Crate, "Test Crate", PrintKind.None), Show(items));
    }
    {
        // Bigger than any contract: alone, whole, last.
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.Huge, 1), (Map.Crate, 400)));
            s.Asset(Map.FarE, Map.Huge, 1);
            s.Asset(Map.FarE, Map.Crate, 400);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.FarE, Map.YardC);
        var huge = t?.Lines.SingleOrDefault(l => l.TypeId == Map.Huge);
        Check("contracts: an item bigger than a contract goes alone, last",
              huge?.Quantity == 1 && huge.Contract == t!.Lines.Max(l => l.Contract) && t.Lines.Count(l => l.Contract == huge.Contract) == 1, Show(items));
        Check("contracts: the crates still split", t?.Lines.Where(l => l.TypeId == Map.Crate).Sum(l => l.Quantity) == 400
                                                   && t.Lines.Count(l => l.TypeId == Map.Crate) == 2, Show(items));
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("long_distance", "contract_m3"), "100000");
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.Crate, 250)));
            s.Asset(Map.FarE, Map.Crate, 250);
        });
        var items = await w.Gen.GenerateAsync();
        Check("contracts: sized as the lane is set", Trip(items, Map.FarE, Map.YardC)?.Lines
                  .Select(l => (l.Contract, l.Quantity)).SequenceEqual([(1, 100L), (2, 100L), (3, 50L)]) == true, Show(items));
    }
    {
        // A jump freighter is not a service: one load, unsplit.
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("long_distance", "method"), nameof(HaulMethod.JumpFreighter));
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.Crate, 500)));
            s.Asset(Map.FarE, Map.Crate, 500);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.FarE, Map.YardC);
        Check("contracts: not a service, not split", t?.Lines.SingleOrDefault() is { Contract: 0, Quantity: 500 } && t.HaulMethod == HaulMethod.JumpFreighter,
              Show(items));
    }

    // ═════ Lanes, staging and drop-off stations ════════════════════════════════

    {
        // Fewer gates set as nearby: two jumps is long distance now.
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.HaulNearJumpsKey, "1");
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var t = Trip(await w.Gen.GenerateAsync(), Map.HubA, Map.YardC);
        Check("lanes: past the nearby limit is long distance", t is { Lane: HaulLane.LongDistance, HaulJumps: 2, HaulMethod: HaulMethod.Service },
              $"{t?.Lane} {t?.HaulJumps} {t?.HaulMethod}");
    }
    {
        // The lane's lead pilot flies it, and shows on it.
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("nearby", "characters"), $"{Map.PilotB},{Map.PilotA}");
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var t = Trip(await w.Gen.GenerateAsync(), Map.HubA, Map.YardC);
        Check("lanes: the lead pilot is named on the trip", t is { CharacterId: Map.PilotB, CharacterName: "Pilot B", HaulPilots: 2 },
              $"{t?.CharacterId} {t?.CharacterName} {t?.HaulPilots}");
    }
    {
        // A staging station for long-distance hauls: the trip stops there, and says where next.
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.HaulDeliverToKey, Map.PostD.ToString(CultureInfo.InvariantCulture));
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Level(Map.PostD, s.Group("Delta stock", 1, (Map.MinB, 200)));
            s.Asset(Map.FarE, Map.MinA, 5_000);
            s.Asset(Map.FarE, Map.MinB, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.FarE, Map.PostD);
        Check("staging: one trip to the staging station", items.Count == 1 && t?.Lines.Count == 2, Show(items));
        Check("staging: the trip says where it goes on to",
              t?.Detail == WorklistText.HaulWhyRestock + " " + string.Format(WorklistText.HaulOnwardTo, Map.NameOf(Map.YardC)), t?.Detail ?? "");
        Check("staging: each line lands where it is for", t?.Landings.Any(l => l.Site == Map.YardC && l.TypeId == Map.MinA) == true
                                                          && t.Landings.Any(l => l.Site == Map.PostD && l.TypeId == Map.MinB), Show(items));
    }
    {
        // A drop-off station: one source calling at two of a system's stations goes there instead.
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.HaulDropStationsKey, $"{Map.SysC}={Map.YardC}");
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Level(Map.AnnexC, s.Group("Annex stock", 1, (Map.MinB, 500)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
            s.Asset(Map.HubA, Map.MinB, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var t = Trip(items, Map.HubA, Map.YardC);
        Check("drop-off: one trip to the drop-off", items.Count == 1 && Carries(t, Map.MinA) == 1_000 && Carries(t, Map.MinB) == 500, Show(items));
        Check("drop-off: onward to the other station", t?.Detail.EndsWith(string.Format(WorklistText.HaulOnwardTo, Map.NameOf(Map.AnnexC)), StringComparison.Ordinal) == true,
              t?.Detail ?? "");
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.HaulDropStationsKey, $"{Map.SysC}={Map.YardC}");
            s.Level(Map.AnnexC, s.Group("Annex stock", 1, (Map.MinB, 500)));
            s.Asset(Map.HubA, Map.MinB, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("drop-off: one station to call at, straight to it", items.Count == 1 && Trip(items, Map.HubA, Map.AnnexC) is not null, Show(items));
    }

    // ═════ What counts as stock ════════════════════════════════════════════════

    {
        // Another corporation's hangar is not the player's to take from.
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000, owner: Map.OtherCorp, ownerType: "corporation");
            s.Asset(Map.PostD, Map.MinA, 5_000, owner: Map.OwnCorp, ownerType: "corporation");
        });
        var items = await w.Gen.GenerateAsync();
        Check("ownership: only the player's own corporation's stock", items.Count == 1 && Trip(items, Map.PostD, Map.YardC) is not null, Show(items));
    }
    {
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.IncludeNonPersonalCorpsKey, "1");
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000, owner: Map.OtherCorp, ownerType: "corporation");
        });
        var items = await w.Gen.GenerateAsync();
        Check("ownership: other corporations counted when asked", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1_000, Show(items));
    }
    {
        // An asset scope: stock outside it is out of reach, unless its station is added to it.
        await using var w = await NewWorld(s =>
        {
            s.Pref(WorklistSettings.IndustryScopeKey, "System");
            s.Pref(WorklistSettings.IndustryScopeIdKey, Map.SysC.ToString(CultureInfo.InvariantCulture));
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        Check("scope: stock outside it is not hauled", (await w.Gen.GenerateAsync()).Count == 0);
        await w.AddAsync(s => s.ScopeStation(Map.HubA));
        var items = await w.Gen.GenerateAsync();
        Check("scope: a station added to it is", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 1_000, Show(items));
    }

    // ═════ Inside one system: the loop ═════════════════════════════════════════

    {
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.DepotA, s.Group("Depot stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
            s.Asset(Map.YardB, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var loop = items.SingleOrDefault();
        Check("loop: same system first, as one loop", loop?.Key == $"haulloop:{Map.SysA}", Show(items));
        Check("loop: flown inside the system", loop is { Lane: HaulLane.InSystem, HaulMethod: HaulMethod.Fly, HaulJumps: 0, LoopSystemId: Map.SysA });
        Check("loop: a pick-up at the hub", loop?.Stops.SingleOrDefault(st => st.StationId == Map.HubA)?.PickUp.SingleOrDefault()
                                            is { TypeId: Map.MinA, Quantity: 1_000, OtherId: Map.DepotA }, Show(items));
        Check("loop: a drop at the depot", loop?.Stops.SingleOrDefault(st => st.StationId == Map.DepotA)?.DropOff.SingleOrDefault()
                                           is { TypeId: Map.MinA, Quantity: 1_000, OtherId: Map.HubA });
        Check("loop: starts at its first stop", loop?.LocationId == Map.HubA && loop.LocationName == Map.NameOf(Map.HubA));
        Check("loop: its manifest and reason", loop?.Lines.SingleOrDefault() is { TypeId: Map.MinA, Quantity: 1_000 }
                                               && loop.Detail.StartsWith(WorklistText.HaulWhyRestock, StringComparison.Ordinal)
                                               && loop.Priority == WorklistPriority.HaulRestock, loop?.Detail ?? "");
    }
    {
        // The lane's pilot on hand in a hauler flies it, from where they are docked.
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("in_system", "characters"), Map.PilotA.ToString(CultureInfo.InvariantCulture));
            s.Pref(Lane("in_system", "cargo_m3"), "60000");
            s.Status(Map.PilotA, Map.SysA, Map.HubA, Map.Hauler);
            s.Level(Map.DepotA, s.Group("Depot stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var loop = items.SingleOrDefault();
        Check("loop: the pilot's own errand", loop?.Key == $"haulloop:{Map.SysA}:{Map.PilotA}", Show(items));
        Check("loop: their name, their hull, the lane's hold",
              loop is { CharacterId: Map.PilotA, CharacterName: "Pilot A", HaulShipTypeId: Map.Hauler, HaulShipName: "Test Hauler", HaulCapacity: 60_000, HaulPilots: 1 },
              $"{loop?.CharacterId} {loop?.HaulShipName} {loop?.HaulCapacity} {loop?.HaulPilots}");
        Check("loop: the leg is pinned to the pilot", w.Settings.LoopShares.GetValueOrDefault($"{Map.SysA}:{Map.HubA}:{Map.DepotA}") == Map.PilotA,
              string.Join(";", w.Settings.LoopShares.Select(kv => $"{kv.Key}={kv.Value}")));
    }
    {
        // Two pilots on hand: the work is theirs to share; a leg already pinned stays with its pilot.
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("in_system", "characters"), $"{Map.PilotA},{Map.PilotB}");
            s.Pref(Lane("in_system", "cargo_m3"), "60000");
            s.Pref(WorklistSettings.LoopSharesKey, $"{Map.SysA}:{Map.HubA}:{Map.DepotA}={Map.PilotB}");
            s.Status(Map.PilotA, Map.SysA, Map.HubA, Map.Hauler);
            s.Status(Map.PilotB, Map.SysA, Map.DepotA, Map.Hauler);
            s.Level(Map.DepotA, s.Group("Depot stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("loop: a pinned leg stays with its pilot", items.SingleOrDefault()?.Key == $"haulloop:{Map.SysA}:{Map.PilotB}", Show(items));
        Check("loop: both pilots counted on it", items.SingleOrDefault()?.HaulPilots == 2);
    }
    {
        // Sitting in a shuttle is not flying the loop: the lane's lead stands in, and only one.
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("in_system", "characters"), $"{Map.PilotB},{Map.PilotA}");
            s.Pref(Lane("in_system", "cargo_m3"), "60000");
            s.Status(Map.PilotA, Map.SysA, Map.HubA, Map.Hauler);
            s.Status(Map.PilotB, Map.SysA, Map.HubA, Map.Shuttle);
            s.Level(Map.DepotA, s.Group("Depot stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("loop: a pilot in a shuttle is not on hand", items.SingleOrDefault() is { CharacterId: Map.PilotA, HaulPilots: 1 },
              $"{Show(items)} {items.SingleOrDefault()?.HaulPilots}");
    }
    {
        // Picked up and not yet put down: the cargo is aboard, and the shelf gives only the rest.
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("in_system", "characters"), Map.PilotA.ToString(CultureInfo.InvariantCulture));
            s.Pref(Lane("in_system", "cargo_m3"), "60000");
            s.Status(Map.PilotA, Map.SysA, null, null);
            s.Tick(Map.PilotA, Map.HubA, Map.DepotA, Map.MinA, 300, now.AddMinutes(-5), null);
            s.Level(Map.DepotA, s.Group("Depot stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var loop = items.SingleOrDefault();
        var drops = loop?.Stops.SingleOrDefault(st => st.StationId == Map.DepotA)?.DropOff ?? [];
        Check("aboard: put down out of the pilot's hold",
              drops.SingleOrDefault(l => l.OtherId == HaulLoopPlanner.HoldOf(Map.PilotA)) is { Quantity: 300 } h
              && h.OtherName == string.Format(WorklistText.HaulInHold, "Pilot A"),
              string.Join(", ", drops.Select(l => $"{l.OtherId}:{l.OtherName}:{l.Quantity}")));
        Check("aboard: only the rest is picked up", loop?.Stops.SingleOrDefault(st => st.StationId == Map.HubA)?.PickUp.Sum(l => l.Quantity) == 700, Show(items));
        Check("aboard: the loop still carries the whole level", loop?.Lines.Sum(l => l.Quantity) == 1_000, Show(items));
    }
    {
        // Delivered since the asset poll: done, and not asked for again.
        await using var w = await NewWorld(s =>
        {
            s.AssetClock(Map.PilotA, now.AddMinutes(-60));
            s.Tick(Map.PilotA, Map.HubA, Map.DepotA, Map.MinA, 400, now.AddMinutes(-10), now.AddMinutes(-5));
            s.Level(Map.DepotA, s.Group("Depot stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("ticked: a leg delivered is off the plan", items.SingleOrDefault()?.Lines.Sum(l => l.Quantity) == 600, Show(items));
    }
    {
        // Loose in a lane pilot's hauler: freight, sent where it is wanted before any shelf is.
        await using var w = await NewWorld(s =>
        {
            s.Pref(Lane("in_system", "characters"), Map.PilotA.ToString(CultureInfo.InvariantCulture));
            s.Pref(Lane("in_system", "cargo_m3"), "60000");
            s.AssetClock(Map.PilotA, now.AddMinutes(-10));
            var ship = s.Ship(Map.HubA, Map.Hauler, (Map.MinA, 600));
            s.Status(Map.PilotA, Map.SysA, Map.HubA, Map.Hauler, shipItem: ship);
            s.Level(Map.DepotA, s.Group("Depot stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        var loop = items.SingleOrDefault();
        var drops = loop?.Stops.SingleOrDefault(st => st.StationId == Map.DepotA)?.DropOff ?? [];
        Check("hold: its cargo goes first", drops.SingleOrDefault(l => l.OtherId == HaulLoopPlanner.HoldOf(Map.PilotA))?.Quantity == 600,
              string.Join(", ", drops.Select(l => $"{l.OtherId}:{l.Quantity}")));
        Check("hold: the shelf gives the rest", loop?.Stops.SingleOrDefault(st => st.StationId == Map.HubA)?.PickUp.Sum(l => l.Quantity) == 400, Show(items));
    }

    // ═════ Needs: prices, what is in build, character levels ═══════════════════

    {
        await using var w = await NewWorld(s =>
        {
            s.Prices((Map.MinA, 5));
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 1_000)));
            s.Level(Map.PostD, s.Group("Delta stock", 1, (Map.MinA, 1_000)));
            s.Asset(Map.YardC, Map.MinA, 700);
            s.Asset(Map.PostD, Map.MinA, 900);
            // 5 runs of 100 in the ovens at the factory: 500 coming.
            s.Job(Map.YardB, Map.MinAPrint, Map.MinA, runs: 5);
        });
        var needs = await w.Gen.NeedsAsync();
        var c = needs.SingleOrDefault(n => n.StationId == Map.YardC);
        var d = needs.SingleOrDefault(n => n.StationId == Map.PostD);
        Check("needs: priced at the valuation's side", c is { UnitPrice: 5, UnitVolume: 0.01 } && c.ShortfallValue == 1_500 && Math.Abs(c.ShortfallVolume - 3) < 1e-9,
              $"{c?.UnitPrice} {c?.ShortfallValue} {c?.ShortfallVolume}");
        Check("needs: runs times output, shared by how short each is", c?.InBuild == 375 && d?.InBuild == 125, $"{c?.InBuild} {d?.InBuild}");
        Check("needs: short against the shelf, not against the build", c is { Shortfall: 300, ShortAfterBuild: 0 }, $"{c?.Shortfall} {c?.ShortAfterBuild}");
    }
    {
        // A character's level is hauled to its station like a station level, added to one there.
        await using var w = await NewWorld(s =>
        {
            s.Level(Map.YardC, s.Group("Yard stock", 1, (Map.MinA, 300)));
            s.CharacterLevel(Map.YardC, s.Group("Pilot B's kit", 1, (Map.MinA, 200)), Map.PilotB);
            s.Asset(Map.HubA, Map.MinA, 5_000);
        });
        var items = await w.Gen.GenerateAsync();
        Check("character level: added to the station's", Carries(Trip(items, Map.HubA, Map.YardC), Map.MinA) == 500, Show(items));
        var n = (await w.Gen.NeedsAsync()).SingleOrDefault();
        Check("character level: one level driver for both", n?.StationLevels == 500 && n.Why.SingleOrDefault() is { DriverKind: NeedDriverKind.StationLevel, Qty: 500 },
              string.Join(", ", n?.Why.Select(x => $"{x.DriverKind}:{x.Qty}") ?? []));
    }

    // ═════ The records the screens read ════════════════════════════════════════

    {
        var need = new StationNeed(1, "Station", 2, "Item", OnHand: 40, OrderJobs: 10, Jobs: 20, InventoryLevels: 30, StationLevels: 40,
                                   UnitPrice: 2, UnitVolume: 0.5, InBuild: 25);
        Check("record: total is every kind of demand", need.Total == 100);
        Check("record: shortfall against what is here", need.Shortfall == 60);
        Check("record: and after what is in build", need.ShortAfterBuild == 35);
        Check("record: valued and sized on the shortfall", need.ShortfallValue == 120 && need.ShortfallVolume == 30);
        Check("record: never short of nothing", (need with { OnHand = 500 }).Shortfall == 0 && (need with { OnHand = 500 }).ShortAfterBuild == 0);
        Check("record: no drivers is an empty list", need.Why.Count == 0);

        Check("driver: one unit, the name alone", new NeedDriver(Map.Part, "Test Component", NeedDriverKind.Build, 1, 5).Label == "Test Component");
        Check("driver: no product, the kind", new NeedDriver(0, "", NeedDriverKind.Invention, 0, 5).Label == WorklistText.DriverInvention);
        Check("driver: each kind is worded", new[] { NeedDriverKind.Build, NeedDriverKind.BlueprintFor, NeedDriverKind.Invention,
                                                      NeedDriverKind.CopiesForInvention, NeedDriverKind.StationLevel }
                                             .Select(k => new NeedDriver(0, "", k, 0, 1).Kind).Distinct().Count() == 5);
        Check("facts: the empty plan is empty", HaulPlanFacts.None.Need.Count == 0 && HaulPlanFacts.None.Spare.Count == 0 && HaulPlanFacts.None.SpareLeft.Count == 0);
    }

    // ═════ Spare originals (the static rule) ═══════════════════════════════════

    {
        BlueprintStock Print(long item, long site, bool original = true, bool busy = false) => new()
        {
            ItemId = item, TypeId = Map.PartPrint, IsOriginal = original, Runs = original ? int.MaxValue : 5, Me = 10, Te = 20,
            LocationId = site, OwnerType = "character", OwnerId = Map.PilotA, LockedInJob = busy,
        };
        var park  = new HashSet<long> { Map.YardB, Map.PostD };
        var build = new Dictionary<int, WantedPrint> { [Map.PartPrint] = new(Map.YardB, 77, Map.Part, 12) };
        var none  = new Dictionary<int, WantedPrint>();

        var moves = LogisticsGenerator.SpareOriginalMoves([Print(2, Map.HubA), Print(1, Map.FarE)], park, Map.PostD, null, build, none);
        Check("spare: in item order", moves.Select(m => m.From).SequenceEqual([Map.FarE, Map.HubA]));
        Check("spare: carries the want's priority and product", moves.All(m => m is { To: Map.YardB, Priority: 77, ProductTypeId: Map.Part, Units: 12, TypeId: Map.PartPrint }));
        Check("spare: a print with no place is skipped", LogisticsGenerator.SpareOriginalMoves([Print(3, 0)], park, Map.PostD, null, build, none).Count == 0);
        Check("spare: no copy lab, still to the factory", LogisticsGenerator.SpareOriginalMoves([Print(4, Map.HubA)], park, null, null, build, none).Count == 1);
    }
}
catch (Exception ex)
{
    failures.Add($"  FAIL  the check threw: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
}
finally
{
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException) { /* a file still held open: left for the temp folder's own cleanup */ }
    catch (UnauthorizedAccessException) { /* likewise */ }
}

Console.WriteLine($"Logistics generator check: {checks} check(s), {failures.Count} failure(s).");
foreach (var f in failures) Console.WriteLine(f);
return failures.Count == 0 ? 0 : 1;
