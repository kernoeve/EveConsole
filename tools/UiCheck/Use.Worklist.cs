using System.Reactive.Threading.Tasks;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  The Worklist's rows as the screen words and colours them, built from findings written here
//  rather than waited for from a run: every kind of task with its heading, mark and tip; every
//  verdict the Bottlenecks tab can reach for an item short, a haul held up and a print in demand,
//  in the language's own words and colour; the slot pools; a courier trip's contracts. Then the
//  summary above the list on the world's own run: a figure picked narrows the list to it, picked
//  again lets go, and a next move goes to its row.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    private static void Same(IBrush expected, IBrush actual, string what) =>
        Check.That(ReferenceEquals(expected, actual), $"{what}: the wrong colour");

    private static async Task WorklistRowsAsync()
    {
        var opened = new List<(string Kind, long Id)>();
        var nav = EntityNavigator.Instance;
        var (oldItem, oldEntity, oldStructure, oldSystem) = (nav.OpenItem, nav.OpenEntity, nav.OpenStructure, nav.OpenSystem);
        nav.OpenItem = id => opened.Add(("item", id));
        nav.OpenEntity = (k, id) => opened.Add((k.ToString(), id));
        nav.OpenStructure = id => opened.Add(("structure", id));
        nav.OpenSystem = id => opened.Add(("system", id));
        try
        {
            WorklistKinds(opened);
            WorklistTrip();
            WorklistPlanets();
            await WorklistShortagesAsync(opened);
            await WorklistHaulsHeldAsync(opened);
            await WorklistPrintsAsync(opened);
            WorklistSlots();
        }
        finally
        {
            (nav.OpenItem, nav.OpenEntity, nav.OpenStructure, nav.OpenSystem) = (oldItem, oldEntity, oldStructure, oldSystem);
        }
    }

    private static WorklistItem WorkItem(string key, WorklistKind kind, IndustryPool? pool = null, HaulLane lane = HaulLane.InSystem,
                                     WorklistReadiness readiness = WorklistReadiness.Ready) => new()
    {
        Key = key, Source = "harness", Kind = kind, Title = $"Harness {key}", Pool = pool, Lane = lane, Readiness = readiness,
        TypeId = FakeWorld.Part, TypeName = "Test Component", Quantity = 3, CharacterId = FakeWorld.AlphaId, CharacterName = "Pilot Alpha",
        LocationId = FakeWorld.Hub, LocationName = "Sys-Alpha I - Hub", DestinationId = FakeWorld.Citadel, DestinationName = FakeWorld.CitadelName,
    };

    // Each kind of task: its heading, its mark's tip, and where it sorts.
    private static void WorklistKinds(List<(string Kind, long Id)> opened)
    {
        (WorklistItem Item, string Heading, string Tip)[] kinds =
        [
            (WorkItem("buy", WorklistKind.Buy), WorklistText.KindBuy, WorklistText.KindBuy),
            (WorkItem("in", WorklistKind.Haul, lane: HaulLane.InSystem), WorklistText.KindHaulInSystem, WorklistText.KindHaul),
            (WorkItem("near", WorklistKind.Haul, lane: HaulLane.Nearby), WorklistText.KindHaulNearby, WorklistText.KindHaul),
            (WorkItem("far", WorklistKind.Haul, lane: HaulLane.LongDistance), WorklistText.KindHaulLongDistance, WorklistText.KindHaul),
            (WorkItem("lane", WorklistKind.Haul, lane: (HaulLane)99), WorklistText.KindHaul, WorklistText.KindHaul),
            (WorkItem("transfer", WorklistKind.Transfer), WorklistText.KindTransfer, WorklistText.KindTipTransfer),
            (WorkItem("refine", WorklistKind.Refine), WorklistText.KindRefine, WorklistText.KindTipRefine),
            (WorkItem("decompress", WorklistKind.Decompress), WorklistText.KindDecompress, WorklistText.KindTipDecompress),
            (WorkItem("build", WorklistKind.Job, IndustryPool.Manufacturing), WorklistText.KindJob, WorklistText.KindTipManufacturing),
            (WorkItem("react", WorklistKind.Job, IndustryPool.Reaction), WorklistText.KindJob, WorklistText.KindTipReaction),
            (WorkItem("science", WorklistKind.Job, IndustryPool.Science), WorklistText.KindJob, WorklistText.KindTipScience),
            (WorkItem("job", WorklistKind.Job), WorklistText.KindJob, WorklistText.KindTipIndustry),
            (WorkItem("safety", WorklistKind.AssetSafety), WorklistText.KindAssetSafety, WorklistText.KindTipAssetSafety),
            (WorkItem("skills", WorklistKind.SkillQueue), WorklistText.KindSkillQueue, WorklistText.KindTipSkillQueue),
            (WorkItem("pi", WorklistKind.Pi), WorklistText.KindPi, WorklistText.KindTipPi),
            (WorkItem("structure", WorklistKind.Structure), WorklistText.KindStructure, WorklistText.KindTipStructure),
            (WorkItem("project", WorklistKind.CorpProject), WorklistText.KindCorpProject, WorklistText.KindTipCorpProject),
        ];
        var glyphs = new HashSet<string>();
        foreach (var (item, heading, tip) in kinds)
        {
            var row = new WorklistRowVm(item, 1);
            Check.Equal(heading, row.KindText, $"the heading of a {item.Key} task");
            Check.Equal(tip, row.KindGlyphTip, $"the mark's tip on a {item.Key} task");
            Check.Equal((int)item.Kind * 10 + item.Pool switch { IndustryPool.Manufacturing => 1, IndustryPool.Reaction => 2, IndustryPool.Science => 3, _ => 0 },
                row.KindSort, $"where a {item.Key} task sorts");
            Check.That(row.KindGlyph.Length > 0, $"no mark on a {item.Key} task");
            glyphs.Add(row.KindGlyph);
            Check.Equal(item.Pool, row.Pool, $"the pool of a {item.Key} task");
        }
        Check.Equal(14, glyphs.Count, "different marks: one per kind, one per slot pool, one for an unknown pool");

        // Readiness in words and colours; how long it has asked and how old its data is.
        var waiting = new WorklistRowVm(WorkItem("wait", WorklistKind.Job, IndustryPool.Manufacturing, readiness: WorklistReadiness.Waiting), 1);
        Check.Equal(WorklistText.TopNoSlot, waiting.ReadinessText, "a job waiting for a slot");
        Same(Palette.Accent, waiting.ReadinessColor, "a waiting row's text");
        Same(Palette.Accent, waiting.ReadinessBarColor, "a waiting row's bar");
        var due = new WorklistRowVm(WorkItem("due", WorklistKind.Buy, readiness: WorklistReadiness.Waiting), 1);
        Check.Equal(WorklistText.StateWaiting, due.ReadinessText, "a task waiting on time");
        var blocked = new WorklistRowVm(WorkItem("blocked", WorklistKind.Buy, readiness: WorklistReadiness.Blocked) with { BlockedBy = "Harness reason" }, 1);
        Same(Palette.Bad, blocked.ReadinessColor, "a blocked row's text");
        Same(Palette.Bad, blocked.InfoColor, "a row with a note");
        Check.Equal("Harness reason", blocked.Note, "a blocked row's note");
        var ready = new WorklistRowVm(WorkItem("ready", WorklistKind.Buy) with { Priority = 7 }, 1);
        Same(Palette.Good, ready.ReadinessColor, "a ready row's text");
        Same(Palette.GoodSurface, ready.ReadinessBarColor, "a ready row's bar");
        Check.Equal(7, ready.Priority, "the priority carried");
        var now = DateTimeOffset.UtcNow;
        foreach (var (ago, text) in new[]
                 {
                     (TimeSpan.FromSeconds(10), WorklistText.AgoJustNow), (TimeSpan.FromMinutes(5), string.Format(WorklistText.AgoMinutes, 5)),
                     (TimeSpan.FromHours(3), string.Format(WorklistText.AgoHours, 3)), (TimeSpan.FromDays(2), string.Format(WorklistText.AgoDays, 2)),
                 })
        {
            var aged = new WorklistRowVm(WorkItem("aged", WorklistKind.Buy) with { FirstSeenAt = now - ago, DataAsOf = now - ago }, 1);
            Check.Equal(text, aged.AgeText, $"asking for {ago}");
            Check.Equal(string.Format(WorklistText.DataAge, text), aged.DataAgeText, $"data {ago} old");
        }
        Check.That(ready.AgeText == "" && ready.DataAgeText == "", "an age with no time to go by");
        Check.That(ready.DetailLines is not null && ready.SourceName == "harness", "the detail lines and source");

        // The links: a pilot, a station, a structure, a system, a planet (nothing), the item.
        opened.Clear();
        ready.OpenCharacter(); ready.OpenLocation(); ready.OpenDestination(); ready.OpenItem();
        new WorklistRowVm(WorkItem("sys", WorklistKind.Pi) with { LocationId = FakeWorld.SysAlpha }, 1).OpenLocation();
        new WorklistRowVm(WorkItem("planet", WorklistKind.Pi) with { LocationId = FakeWorld.Planet }, 1).OpenLocation();
        Check.That(opened.SequenceEqual([
                (EntityKind.Pilot.ToString(), FakeWorld.AlphaId), (EntityKind.Station.ToString(), FakeWorld.Hub), ("structure", FakeWorld.Citadel),
                ("item", (long)FakeWorld.Part), ("system", (long)FakeWorld.SysAlpha)]),
            $"opened: {string.Join(", ", opened)}");
    }

    // A courier trip in two contracts: a heading per contract with its volume, then its lines.
    // How the trip is flown: the ship and its hold, loads shared between the pilots.
    private static void WorklistTrip()
    {
        var trip = WorkItem("courier", WorklistKind.Haul, lane: HaulLane.Nearby) with
        {
            Lines =
            [
                new WorklistLine(FakeWorld.MinA, "Mineral Alpha", 1_000) { Contract = 1, Volume = 10, Place = "Sys-Alpha I - Hub" },
                new WorklistLine(FakeWorld.MinB, "Mineral Bravo", 500) { Contract = 2, Volume = 5, Value = 2_500 },
                new WorklistLine(FakeWorld.Part, "Test Component", 2) { Contract = 2, Volume = 20 },
            ],
            Volume = 35_000, HaulShipName = "Testhauler", HaulShipTypeId = FakeWorld.Hauler, HaulCapacity = 10_000, HaulPilots = 2, HaulJumps = 3,
        };
        var row = new WorklistRowVm(trip, 1);
        Check.That(row.CanExpand, "a trip with lines does not open");
        Check.That(row.Children.Any(c => c.IsChildStop && c.ChildLabel == string.Format(WorklistText.HaulContractHeading, 1, 2))
                   && row.Children.Any(c => c.IsChildStop && c.ChildLabel == string.Format(WorklistText.HaulContractHeading, 2, 2)),
            $"the contract headings: {string.Join(" | ", row.Children.Select(c => c.ChildLabel))}");
        var titles = row.Children.Select(c => c.ChildLabel).ToList();
        Check.That(titles.IndexOf(string.Format(WorklistText.HaulContractHeading, 2, 2)) < titles.IndexOf("Mineral Bravo")
                   && titles.IndexOf("Mineral Alpha") < titles.IndexOf(string.Format(WorklistText.HaulContractHeading, 2, 2)),
            $"each contract's lines under it: {string.Join(" | ", titles)}");
        var plan = row.HaulPlanText;
        Check.That(plan.Contains(string.Format(WorklistText.HaulShipHold, "Testhauler", 10_000.0), StringComparison.Ordinal)
                   && plan.Contains(string.Format(WorklistText.HaulLoadsShared, 4, 2, 2), StringComparison.Ordinal)
                   && plan.Contains(string.Format(WorklistText.HaulJumps, 3), StringComparison.Ordinal),
            $"the trip's plan: {plan}");
        var alone = new WorklistRowVm(trip with { HaulPilots = 1, HaulCapacity = 0, Lane = HaulLane.InSystem }, 1);
        Check.That(alone.HaulPlanText.Contains("Testhauler", StringComparison.Ordinal) && !alone.HaulPlanText.Contains(string.Format(WorklistText.HaulLoads, 4), StringComparison.Ordinal),
            $"a hold of unknown size: {alone.HaulPlanText}");
        var one = new WorklistRowVm(trip with { HaulPilots = 1 }, 1);
        Check.That(one.HaulPlanText.Contains(string.Format(WorklistText.HaulLoads, 4), StringComparison.Ordinal), $"one pilot's loads: {one.HaulPlanText}");
    }

    // A visit to two planets: each named, what to do there, what comes off it and what goes to it with
    // where that is; then what was snoozed of it.
    private static void WorklistPlanets()
    {
        var visit = WorkItem("visit", WorklistKind.Pi) with
        {
            Detail = "all of it in a sentence", Note = "part of it was snoozed",
            Lines = [new WorklistLine(PiInput, "Test Biocells", 960), new WorklistLine(PiOutput, "Test Alloy", 25)],
            Planets =
            [
                new WorklistPlanet(FakeWorld.Planet, "Sys-Alpha I", "Restart the extractors.", [], []),
                new WorklistPlanet(FakeWorld.Planet + 1, "Sys-Alpha II", "Take the output off. Bring input.",
                    [new WorklistLine(PiOutput, "Test Alloy", 25)], [new WorklistLine(PiInput, "Test Biocells", 960) { Place = "500 at the Hub" }]),
            ],
        };
        var row = new WorklistRowVm(visit, 1);
        Check.That(row.CanExpand && !row.HasLines, "a visit to planets does not open, or lists its lines twice");
        var shown = row.Children.Select(c => $"{c.ChildLabel}{(c.ChildAction.Length > 0 ? $" [{c.ChildAction} {c.ChildQty} {c.ChildOther}]" : "")}").ToList();
        string[] wanted =
        [
            "Sys-Alpha I", "Restart the extractors.", "Sys-Alpha II", "Take the output off. Bring input.",
            $"Test Alloy [{WorklistText.HaulStopPickUp} 25 ]", $"Test Biocells [{WorklistText.HaulStopDropOff} 960 500 at the Hub]", "part of it was snoozed",
        ];
        Check.Equal(string.Join(" | ", wanted), string.Join(" | ", shown), "the rows under a visit");
    }

    // An item short, in each state its finding can reach: the verdict in words and colour.
    private static async Task WorklistShortagesAsync(List<(string Kind, long Id)> opened)
    {
        ItemShortage S(double used, double made, long level, long onHand, int blocked, bool mustBuy, bool buildable,
                       double recent = 0, long totalShort = 0, long onOrder = 0) =>
            new(FakeWorld.MinA, "Mineral Alpha", used, made, level, onHand, blocked, blocked + 1, mustBuy, buildable, 30,
                recent == 0 ? used : recent, 7, totalShort, 1, 2, 3, 4, onOrder,
                [new ShortageTask("consumer", 1, "Test Component", "Harness job", nameof(WorklistReadiness.Blocked), "short", FakeWorld.Part)]);
        (ItemShortage S, string Key, string Text, IBrush Colour)[] cases =
        [
            (S(10, 0, 0, 0, 1, true, false, totalShort: 5, onOrder: 10), "On order", WorklistText.ContentionVerdictOnOrder, Palette.Good),
            (S(10, 0, 0, 0, 1, true, false, totalShort: 5), "Buy now", WorklistText.ContentionVerdictBuyNow, Palette.Bad),
            (S(10, 5, 0, 0, 1, false, true), "No buffer", WorklistText.ContentionVerdictNoBuffer, Palette.Bad),
            (S(10, 5, 100, 10, 1, false, true, recent: 20), "Buffer spent", WorklistText.ContentionVerdictBufferSpent, Palette.Bad),
            (S(10, 5, 100, 10, 1, false, true), "Blocked", WorklistText.ContentionVerdictBlocked, Palette.Bad),
            (S(10, 5, 100, 50, 1, false, true, totalShort: 10), "Level too low", WorklistText.ContentionVerdictLevelTooLow, Palette.Bad),
            (S(10, 5, 100, 50, 1, false, true), "Not the shelf", WorklistText.ContentionVerdictNotTheShelf, Palette.TextMuted),
            (S(10, 0, 0, 0, 0, true, false), "Buy", WorklistText.ContentionVerdictBuy, Palette.Info),
            (S(10, 5, 100, 50, 0, false, true), "Making too few", WorklistText.ContentionVerdictMakingTooFew, Palette.Accent),
            (S(10, 5, 100, 50, 0, false, true, recent: 20), "Wave", WorklistText.ContentionVerdictWave, Palette.TextMuted),
            (S(10, 10, 0, 50, 0, false, true), "No level set", WorklistText.ContentionVerdictNoLevelSet, Palette.Accent),
            (S(10, 10, 50, 50, 0, false, true), "Buffer thin", WorklistText.ContentionVerdictBufferThin, Palette.Accent),
            (S(10, 10, 100, 50, 0, false, true), "Holding", WorklistText.ContentionVerdictHolding, Palette.TextDim),
        ];
        foreach (var (s, key, text, colour) in cases)
        {
            Check.Equal(key, s.Verdict, $"the finding for an item {key.ToLowerInvariant()}");
            var row = new ItemShortageRowVm(s, 1);
            Check.Equal(text, row.Verdict, $"'{key}' in words");
            Same(colour, row.VerdictColor, $"'{key}'");
            Check.Equal(s.Advice, row.Advice, $"'{key}': the advice");
        }

        // What each column sorts on.
        var r = new ItemShortageRowVm(cases[5].S, 1);
        Check.That(r is { UsedSort: 10, MadeSort: 5, OnHandSort: 50, LevelSort: 100, NeedSort: 60, BlockingSort: 2, SurgeSort: 0 }
                   && r.MakeRunningSort == 1 && r.MakeReadySort == 2 && r.MakeWaitingSort == 3 && r.MakeBlockedSort == 4
                   && Math.Abs(r.BalanceSort - 0.5) < 1e-9 && Math.Abs(r.CoverSort - 10) < 1e-9,
            $"sorts: used {r.UsedSort} made {r.MadeSort} need {r.NeedSort} cover {r.CoverSort} balance {r.BalanceSort}");
        var bought = new ItemShortageRowVm(cases[1].S, 2);
        Check.That(bought is { MadeSort: -1, BalanceSort: -1, CoverSort: double.MaxValue }, "a bought item sorts after the made ones, and with no level, last on cover");
        Check.That(new ItemShortageRowVm(cases[3].S, 3).SurgeSort == 2, "a surge sorts by how big it is");

        // Its tasks under it, opened and closed; the item opened.
        Check.That(r.CanExpand && r.HasTasks && r.Glyph == "▸", $"a shortage with tasks does not open: '{r.Glyph}'");
        r.IsExpanded = true;
        Check.That(r.Glyph == "▾" && r.Children.Count > 0 && r.Children.Any(c => c.IsChildTask), "opened, its tasks under it");
        r.IsExpanded = true;
        r.IsExpanded = false;
        Check.That(r.Glyph == "▸" && !r.IsExpanded, "closed again");
        var child = r.Children.First(c => c.IsChildTask);
        Check.That(child is { IsChild: true, IsParent: false, IsChildText: false, CanExpand: false } && child.Children.Count == 0 && child.ChildTask!.State == WorklistText.StateBlocked,
            "a task row under the shortage");
        opened.Clear();
        r.Open();
        Check.That(opened.SequenceEqual([("item", (long)FakeWorld.MinA)]), $"opened: {string.Join(", ", opened)}");
        await Task.CompletedTask;

        // A task's state in words, and its colour.
        (string State, string Text, IBrush Colour)[] states =
        [
            (nameof(WorklistReadiness.Ready), WorklistText.StateReady, Palette.Good),
            (nameof(WorklistReadiness.Blocked), WorklistText.StateBlocked, Palette.Bad),
            (nameof(WorklistReadiness.Waiting), WorklistText.StateWaiting, Palette.Accent),
            ("Running", WorklistText.StateRunning, Palette.Good),
            ("3 stops", "3 stops", Palette.TextMuted),
        ];
        foreach (var (state, text, colour) in states)
        {
            var t = new ShortageTaskRowVm(new ShortageTask("consumer", 2, "Test Component", "Harness task", state, "why", FakeWorld.Part));
            Check.Equal(text, t.State, $"a task {state}");
            Same(colour, t.StateColor, $"a task {state}");
            Check.That(t.HasIcon && t.Item == "Test Component" && t.Title == "Harness task" && t.Why == "why", $"a task {state}: its fields");
        }
        Check.That(!new ShortageTaskRowVm(new ShortageTask("installed", 0, "", "Harness job", "Running", "")).HasIcon, "an installed job has no picture");
    }

    // A station's hauls held up: nothing moving, several stops, a haul raised.
    private static async Task WorklistHaulsHeldAsync(List<(string Kind, long Id)> opened)
    {
        ShortageTask[] tasks = [new("consumer", 1, "Test Component", "Harness build", nameof(WorklistReadiness.Blocked), "waiting on minerals", FakeWorld.Part)];
        HaulBlock H(int hauls, int sources, double volume, long station, string stationName) =>
            new("haul:harness", "Harness supplies", FakeWorld.MinA, station, stationName, 2, 3, volume, sources, hauls, tasks, []);
        (HaulBlock H, string Text, IBrush Colour)[] cases =
        [
            (H(0, 0, 500, FakeWorld.Hub, "Sys-Alpha I - Hub"), WorklistText.HaulingVerdictNothingMoving, Palette.Bad),
            (H(1, 2, 2_500_000, FakeWorld.Citadel, FakeWorld.CitadelName), WorklistText.HaulingVerdictSeveralStops, Palette.Accent),
            (H(1, 1, 5_000, FakeWorld.Yard, ""), WorklistText.HaulingVerdictHaulRaised, Palette.Good),
        ];
        foreach (var (h, text, colour) in cases)
        {
            var row = new HaulPressureRowVm(h, 1);
            Check.Equal(text, row.Verdict, $"a haul held up: {h.Verdict}");
            Same(colour, row.VerdictColor, $"a haul held up: {h.Verdict}");
            Check.That(row.Advice == h.Advice && row.Task == "Harness supplies" && row.Blocking == "2" && row.Items == "3"
                       && row.Hauls == (h.HaulTasks > 0 ? "1" : "") && row.Sources == (h.Sources > 0 ? h.Sources.ToString() : ""),
                $"a haul held up: its columns ({row.Hauls}/{row.Sources})");
            Check.That(row is { VolumeSort: > 0, BlockingSort: 2, ItemsSort: 3, HasItemLink: true, HasStationLink: true, ShowsPlainTask: false, ShowsPlainStation: false }
                       && row.HaulsSort == h.HaulTasks && row.SourcesSort == h.Sources, "its sorts and links");
            Check.That(row.Station.Length > 0, "no station named");
            Check.Equal(h.TaskKey, row.ExpandKey, "what keeps it open across a refresh");
        }
        var big = new HaulPressureRowVm(cases[1].H, 2);
        Check.That(big.Volume.Contains('M') && !new HaulPressureRowVm(cases[0].H, 1).Volume.Contains('M'), $"volumes: {big.Volume}");

        var held = new HaulPressureRowVm(cases[0].H, 1);
        Check.That(held.CanExpand && held.HasTasks && held.Glyph == "▸", "the stalled tasks do not open");
        held.IsExpanded = true;
        Check.That(held.Glyph == "▾" && held.Children.Count == 1 && held.Children[0] is { IsChildTask: true, IsChild: true, IsParent: false, IsChildText: false, CanExpand: false, HasTasks: false }
                   && held.Children[0].Children.Count == 0 && held.Children[0].ChildText == "",
            "the stalled task under it");
        held.IsExpanded = true;
        held.IsExpanded = false;
        opened.Clear();
        held.OpenItem(); held.OpenStation(); big.OpenStation();
        new HaulPressureRowVm(H(1, 1, 1, 0, "")).OpenStation();
        Check.That(opened.SequenceEqual([("item", (long)FakeWorld.MinA), (EntityKind.Station.ToString(), FakeWorld.Hub), ("structure", FakeWorld.Citadel)]),
            $"opened: {string.Join(", ", opened)}");
        await Task.CompletedTask;
    }

    // A print in demand, in each state: verdict, trend, what it is used for, its columns and sorts.
    private static async Task WorklistPrintsAsync(List<(string Kind, long Id)> opened)
    {
        ShortageTask[] tasks = [new("consumer", 1, "Test Component", "Harness build", nameof(WorklistReadiness.Waiting), "", FakeWorld.Part)];
        ItemBandwidth P(double contention, double rank, int wanted, int blocked, int noSlot = 0, double recent = 0, int recentDays = 7,
                        PrintRole role = PrintRole.Build, bool reaction = false, int print = FakeWorld.PartPrint, double cycle = 2) =>
            new(FakeWorld.Part, "Test Component", cycle, 2, 1, 3, 20, 10, 30, wanted, blocked, reaction)
            {
                BlueprintTypeId = print, Tasks = tasks, StalledTasks = 1, NoSlotNow = noSlot, Role = role,
                ContentionPercent = contention, ContentionRank = rank, RecentContentionPercent = recent, RecentDays = recentDays,
            };
        (ItemBandwidth P, string Key, string Text, IBrush Colour)[] cases =
        [
            (P(50, 95, 0, 1), "Blocking", WorklistText.BlueprintVerdictBlocking, Palette.Bad),
            (P(10, 40, 0, 0, noSlot: 1), "NoSlot", WorklistText.BlueprintVerdictNoSlot, Palette.Info),
            (P(50, 95, 1, 0), "Steady", WorklistText.BlueprintVerdictSteady, Palette.Bad),
            (P(50, 95, 0, 0), "Contended", WorklistText.BlueprintVerdictContended, Palette.TextMuted),
            (P(10, 70, 0, 1), "Blocked", WorklistText.BlueprintVerdictBlocked, Palette.Accent),
            (P(10, 40, 1, 0), "Surge", WorklistText.BlueprintVerdictSurge, Palette.Info),
            (P(30, 70, 1, 0), "Building", WorklistText.BlueprintVerdictBuilding, Palette.TextMuted),
            (P(0, 0, 0, 0), "Minor", WorklistText.BlueprintVerdictMinor, Palette.TextDim),
        ];
        foreach (var (p, key, text, colour) in cases)
        {
            Check.Equal(key, p.Verdict, $"the finding for a print {key}");
            var row = new PrintPressureRowVm(p, 1);
            Check.Equal(text, row.Verdict, $"'{key}' in words");
            Same(colour, row.VerdictColor, $"'{key}'");
            Same(p.IsTight ? Palette.Bad : p.IsIdle ? Palette.TextDim : Palette.Accent, row.CoverColor, $"'{key}': how covered");
            Same(Palette.TextDim, row.UsedColor, $"'{key}': used");
        }

        (ItemBandwidth P, string Text, IBrush Colour, int Sort)[] trends =
        [
            (P(10, 40, 0, 0, recent: 30), WorklistText.BlueprintTrendRising, Palette.Bad, 2),
            (P(50, 40, 0, 0, recent: 10), WorklistText.BlueprintTrendEasing, Palette.Good, 0),
            (P(50, 40, 0, 0, recent: 50), WorklistText.BlueprintTrendSteady, Palette.TextDim, 1),
            (P(50, 40, 0, 0, recent: 50, recentDays: 0), "", Palette.TextDim, -1),
        ];
        foreach (var (p, text, colour, sort) in trends)
        {
            var row = new PrintPressureRowVm(p, 1);
            Check.Equal(text, row.Trend, $"a trend of {p.RecentContentionPercent} against {p.ContentionPercent}");
            Same(colour, row.TrendColor, $"the trend '{p.Trend}'");
            Check.Equal(sort, row.TrendSort, $"where '{p.Trend}' sorts");
            Check.Equal(p.RecentContentionPercent <= 0 ? "" : $"{p.RecentContentionPercent:N0}%", row.Recent, "the recent share");
        }

        foreach (var (role, text) in new[] { (PrintRole.Copy, WorklistText.PrintUseCopy), (PrintRole.Both, WorklistText.PrintUseBoth), (PrintRole.Build, WorklistText.PrintUseBuild) })
            Check.Equal(text, new PrintPressureRowVm(P(0, 0, 0, 0, role: role)).Use, $"a print used to {role}");

        var b = cases[0].P;
        var r = new PrintPressureRowVm(b, 1);
        Check.That(r.Product == "Test Component" && r.Prints == "2" && r.Busy == "1" && r.Blocked == "1" && r.Wanted == "" && r.Blocking == "1"
                   && r.Cycle == string.Format(WorklistText.DaysN1, 2.0) && r.Capacity == string.Format(WorklistText.PerDayN2, b.CapacityPerDay)
                   && r.Demand == string.Format(WorklistText.PerDayN2, b.MadePerDay) && r.Cover == "50%" && r.Used == $"{b.UtilPercent:N0}%"
                   && r.WithOneMore == string.Format(WorklistText.PerDayN2, b.CeilingWithOneMore) && r.Rank == string.Format(WorklistText.RankTopPercent, 5.0),
            $"the columns: {r.Cycle} {r.Capacity} {r.Cover} {r.Rank}");
        Check.That(r is { CycleSort: 2, PrintsSort: 2, BusySort: 1, BlockedSort: 1, WantedSort: 0, BlockingSort: 1, CoverSort: 50, RankSort: 5 }
                   && r.CapacitySort == b.CapacityPerDay && r.MadeSort == 3 && r.UsedSort == b.UtilPercent && r.WithOneMoreSort == b.CeilingWithOneMore
                   && r.RecentSort == 0 && r.HasLink && !r.ShowsPlainItem, "the sorts");
        Check.That(new PrintPressureRowVm(P(0, 0, 0, 0, cycle: 0.5)).Cycle == string.Format(WorklistText.HoursN1, 12.0), "a cycle under a day, in hours");
        Check.That(new PrintPressureRowVm(cases[7].P) is { Rank: "", RankSort: 101 }, "a print never contended ranks last");
        Check.Equal($"{b.ProductTypeId}/{b.Role}", r.ExpandKey, "what keeps it open across a refresh");

        // Its advice a sentence a line, then its tasks; reactions and unknown prints drawn too.
        Check.That(r.CanExpand && r.HasTasks && r.Glyph == "▸", "the print does not open");
        r.IsExpanded = true;
        var sentences = FamilyRows.Sentences(b.Advice).Count();
        Check.That(r.Glyph == "▾" && r.Children.Count == sentences + 1 && r.Children.Take(sentences).All(c => c.IsChildText && c.ChildText.Length > 0)
                   && r.Children[^1].IsChildTask && r.Children.All(c => c is { IsChild: true, IsParent: false, CanExpand: false, HasTasks: false, HasLink: false } && c.Children.Count == 0),
            $"under it: {r.Children.Count} row(s), {sentences} sentence(s)");
        r.IsExpanded = true;
        r.IsExpanded = false;
        _ = new PrintPressureRowVm(P(0, 0, 0, 0, reaction: true));
        _ = new PrintPressureRowVm(P(0, 0, 0, 0, print: 0));
        opened.Clear();
        r.Open();
        Check.That(opened.SequenceEqual([("item", (long)FakeWorld.Part)]), $"opened: {string.Join(", ", opened)}");
        await Task.CompletedTask;
    }

    // The slot pools: busy with a queue, idle, and with nobody to run them.
    private static void WorklistSlots()
    {
        SlotPressure Pool(IndustryPool pool, int capacity, int inUse, int waiting, double avg, int done) =>
            new(pool, capacity, inUse, waiting, 1, 6, avg, done, 30, []);
        var queued = new SlotPressureRowVm(Pool(IndustryPool.Manufacturing, 3, 3, 2, 2, 10));
        Check.That(queued.IsBottleneck && queued.Pool == WorklistText.PoolManufacturing && queued.Waiting == "2" && queued.Blocked == "1"
                   && queued.Utilised == "100%" && queued.ClearDays == string.Format(WorklistText.DaysN0, 2.0) && queued.Throughput.Length > 0
                   && queued.AvgJob == string.Format(WorklistText.DaysN1, 2.0) && queued.Headline.Length > 0,
            $"a queued pool: {queued.Headline} {queued.ClearDays} {queued.AvgJob}");
        Same(Palette.Accent, queued.UtilisedColor, "a pool with a queue");
        var idle = new SlotPressureRowVm(Pool(IndustryPool.Reaction, 4, 1, 0, 0.5, 0));
        Check.That(!idle.IsBottleneck && idle.Pool == WorklistText.PoolReaction && idle.ClearDays == "" && idle.Throughput == ""
                   && idle.AvgJob == string.Format(WorklistText.HoursN1, 12.0) && idle.Headline == string.Format(WorklistText.SlotsNothingQueued, 3, 4) && idle.Waiting == "",
            $"an idle pool: {idle.Headline} {idle.AvgJob}");
        Same(Palette.TextDim, idle.UtilisedColor, "an idle pool");
        Same(Palette.TextMuted, new SlotPressureRowVm(Pool(IndustryPool.Science, 10, 9, 0, 0, 0)).UtilisedColor, "a pool nine tenths used");
        foreach (var (pool, text) in new[] { (IndustryPool.Manufacturing, WorklistText.SlotsNoCharacterManufacturing), (IndustryPool.Reaction, WorklistText.SlotsNoCharacterReaction), (IndustryPool.Science, WorklistText.SlotsNoCharacterScience) })
        {
            var none = new SlotPressureRowVm(Pool(pool, 0, 0, 0, 0, 0));
            Check.Equal(text, none.Headline, $"no pilot for {pool}");
            Check.Equal("", none.AvgJob, $"no jobs in {pool}");
        }
        Check.Equal("—", new SlotPressureRowVm(Pool(IndustryPool.Science, 0, 0, 2, 1, 1)).ClearDays, "a queue nobody can clear");
    }

    // The summary above the list, on the world's own run: a figure picked narrows the list to its
    // rows, picked again lets go; a next move goes to its row, filters and all cleared on the way.
    private static async Task WorklistTopAsync(WorklistViewModel vm)
    {
        await Ui.Expect(() => !vm.IsLoading && vm.TopGroups.Count > 0, "the summary above the list is empty", 30);
        vm.ShowNotReady = false;
        await Ui.Expect(() => !vm.IsLoading, "the list did not settle", 30);
        var all = vm.Rows.Count(r => !r.IsChild);
        // ⚠️ Found again by key each time: a refresh builds the figures anew, and one held from
        // before it is no longer on screen.
        TopStatVm? Find(string key) => vm.TopGroups.SelectMany(g => g.Parts.Prepend(g.Headline))
            .Concat(vm.TopSlots.Select(s => s.Stat)).FirstOrDefault(s => s.Key == key);
        var keys = vm.TopGroups.SelectMany(g => g.Parts.Prepend(g.Headline)).Concat(vm.TopSlots.Select(s => s.Stat))
            .Where(s => s.Value != "0").Select(s => s.Key).Distinct().ToList();
        if (!Check.That(keys.Count > 0, "no figure above the list to pick")) return;
        foreach (var key in keys)
        {
            if (Find(key) is not { } stat) { Check.Fail($"the figure {key} went away"); continue; }
            await Ui.Wait(stat.Pick.Execute().ToTask(), $"picking '{stat.Label}'");
            await Ui.Expect(() => !vm.IsLoading && Find(key)?.IsActive == true
                                  && vm.TopGroups.SelectMany(g => g.Parts.Prepend(g.Headline)).Concat(vm.TopSlots.Select(s => s.Stat)).Count(s => s.IsActive) == 1,
                $"'{stat.Label}' picked is not the one figure marked", 20);
            var shown = vm.Rows.Where(r => !r.IsChild).ToList();
            if (key.StartsWith("slot:", StringComparison.Ordinal))
            {
                // A pool's figure: that pool's work, and nothing of any other pool.
                var pool = Enum.Parse<IndustryPool>(key[5..]);
                Check.That(shown.All(r => r.Pool == pool), $"'{stat.Label}' shows work of another pool: {string.Join(", ", shown.Select(r => r.Pool))}");
            }
            else
                Check.That(shown.Count > 0, $"'{stat.Label}' ({stat.Value}) shows no row");
            await Ui.Wait(Find(key)!.Pick.Execute().ToTask(), $"letting go of '{stat.Label}'");
            await Ui.Expect(() => !vm.IsLoading && Find(key)?.IsActive == false && !vm.ShowNotReady, $"'{stat.Label}' picked again did not let go", 20);
        }
        await Ui.Expect(() => vm.Rows.Count(r => !r.IsChild) == all, $"{vm.Rows.Count(r => !r.IsChild)} row(s) after letting go, not {all}", 20);

        // A next move, with a filter hiding its row: the filter is cleared and the row shown.
        if (vm.NextMoves.FirstOrDefault() is { } move)
        {
            WorklistRowVm? shownRow = null;
            void Shown(WorklistRowVm row) => shownRow = row;
            vm.ShowRow += Shown;
            vm.CharacterFilter = "Nobody Of That Name";
            await Ui.Expect(() => vm.Rows.All(r => r.IsChild || r.Key != move.Row.Key), "the filter did not hide the next move's row");
            await Ui.Wait(move.Go.Execute().ToTask(), "going to the next move");
            await Ui.Expect(() => shownRow?.Key == move.Row.Key && !vm.HasFilters, $"the next move did not show its row: {shownRow?.Key}", 20);
            vm.ShowRow -= Shown;
            Check.That(move.Verb.Length > 0 && move.Line.Length > 0, "a next move without a verb or a line");
        }
    }
}
