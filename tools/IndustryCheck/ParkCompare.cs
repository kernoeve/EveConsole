using System.Reactive.Linq;
using System.Text.Json;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using static Checks;

/// <summary>
/// Indy Parks Compare: the same job list costed in two parks, the science lines beside the builds,
/// each park ranked against the other, the costs again at past days' cost indices, and all of it as
/// the Compare tab's summary, charts and tables and a post's. Then the job list as it is edited.
/// </summary>
static class ParkCompareChecks
{
    /// <summary>A second park: one rigged Raitaru in low-security Sys-Mike, its catch-all.</summary>
    const int LowPark = 2, LowOnly = 5;

    public static async Task RunAsync(Func<Action<Seed>?, Task<World>> newWorld)
    {
        await using var w = await newWorld(s =>
        {
            s.Db.IndyParks.Add(new IndyPark { Id = LowPark, Name = "Low Park", IsDefault = false, DefaultStructureId = LowOnly });
            s.Db.IndyStructures.Add(new IndyStructure { Id = LowOnly, ParkId = LowPark, DisplayName = "Low Only", StructureTypeKey = "raitaru", SystemName = "Sys-Mike",
                                                         SecurityClass = "lowsec", FacilityTax = 0m, RealStructureId = Map.LowYard, RealStructureName = Map.NameOf(Map.LowYard) });
            s.Db.IndyStructureRigs.Add(new IndyStructureRig { Id = 3, StructureId = LowOnly, SlotIndex = 0, RigTypeId = Map.Rig });
            // The reaction formula as a blueprint, as the game data lists every formula.
            s.Db.SdeBlueprints.Add(new SdeBlueprint { TypeId = Map.Formula, MaxProductionLimit = 100 });

            // The index's record: two samples on the first of November averaged, none on the second,
            // one on the third at double today's. Sys-Mike's from the fourth only.
            s.Db.MapIndustryIndices.AddRange(
                new MapIndustryIndex { Bucket = "2026-11-01 06", SystemId = Map.SysYard, Activity = "manufacturing", CostIndex = 0.04 },
                new MapIndustryIndex { Bucket = "2026-11-01 18", SystemId = Map.SysYard, Activity = "manufacturing", CostIndex = 0.06 },
                new MapIndustryIndex { Bucket = "2026-11-03 06", SystemId = Map.SysYard, Activity = "manufacturing", CostIndex = 0.10 },
                new MapIndustryIndex { Bucket = "2026-11-04 06", SystemId = Map.SysLow,  Activity = "manufacturing", CostIndex = 0.20 },
                new MapIndustryIndex { Bucket = "garbled",       SystemId = Map.SysLow,  Activity = "manufacturing", CostIndex = 9.99 });
        });
        var parks = new ParkComparisonService(w.Get<ProductionCalculatorService>(), w.Factory);
        var history = new CostIndexHistoryService(w.Factory);

        // ── The parks and the blueprints ──
        var list = await parks.ParksAsync();
        Check("parks: the default first, then by name", list.SequenceEqual([(Map.Park, "Test Park"), (LowPark, "Low Park")]), string.Join(", ", list));
        var bps = await parks.BlueprintsAsync([Map.FrigPrint, Map.ModIPrint, Map.Formula, Map.Frig]);
        Check("blueprints: what each makes, and which can be invented from",
              bps.Count == 3 && bps[Map.FrigPrint] == (Map.Frig, false) && bps[Map.ModIPrint] == (Map.ModI, true) && bps[Map.Formula] == (Map.Polymer, false),
              string.Join(", ", bps.Select(b => $"{b.Key}:{b.Value}")));
        var decryptors = await parks.DecryptorsAsync();
        Check("the decryptors", decryptors.Any(d => d.TypeId == Map.Decryptor));

        // ── The job list: what each line is, in spec form as the tab keeps it ──
        CompareJobSpec[] specs =
        [
            new(Map.Part, "Test Component", 20, 10),
            new(Map.FrigPrint, "Test Frigate Blueprint", 2, 10, B: true),
            new(Map.Formula, "Test Polymer Reaction Formula", 400, 10, B: true),
            new(Map.ModIPrint, "Test Module I Blueprint", 5, 3, nameof(CompareOp.Copy), B: true, I: true),
            new(Map.ModIPrint, "Test Module I Blueprint", 20, 0, nameof(CompareOp.Invention), D: Map.Decryptor, B: true, I: true),
            new(Map.ModIPrint, "Test Module I Blueprint", 1, 7, nameof(CompareOp.MeResearch), B: true, I: true),
            new(Map.ModIPrint, "Test Module I Blueprint", 1, 9, nameof(CompareOp.TeResearch), B: true, I: true),
            new(Map.Junk, "Test Junk", 0, 99),
            new(Map.Part, "Test Component", 1, 10, "NotAnOperation"),
        ];
        var jobs = specs.Select((s, i) => s.ToJob(i)).ToList();
        Check("a build line: its ME clamped, one copy", jobs[7] is { Op: CompareOp.Build, MeLevel: 10, Quantity: 1, Copies: 1, TargetLevel: 10, DecryptorTypeId: 0 });
        Check("a copy line: copies from the second box", jobs[3] is { Op: CompareOp.Copy, Quantity: 5, Copies: 3, MeLevel: 10 });
        Check("an invention line keeps its decryptor", jobs[4] is { Op: CompareOp.Invention, Quantity: 20, DecryptorTypeId: Map.Decryptor, Line: 4 });
        Check("ME research to the level asked", jobs[5] is { Op: CompareOp.MeResearch, TargetLevel: 7 });
        Check("TE research kept in percent, two a level", jobs[6] is { Op: CompareOp.TeResearch, TargetLevel: 4 });
        Check("an operation it does not know is a build", specs[8].Operation == CompareOp.Build && jobs[8].Op == CompareOp.Build);
        Equal("a build is named for its item", "Test Component", specs[0].Label);
        Equal("a science line names its operation", $"Test Module I Blueprint — {IndustryText.CompareOpCopy}", specs[3].Label);
        Equal("a post names a build's operation too", $"Test Component — {IndustryText.CompareOpBuild}", ParkCompareReport.PostLabel(Map.Part, "Test Component", CompareOp.Build));
        foreach (var op in Enum.GetValues<CompareOp>())
            Check($"an operation's label: {op}", ParkCompareReport.OpLabel(op).Length > 0);

        var facts = await parks.JobFactsAsync(jobs, Map.Park);
        Check("facts: a line for each job", facts.Count == jobs.Count && facts.Select(f => f.Line).SequenceEqual(Enumerable.Range(0, jobs.Count)));
        Check("facts: a blueprint built is what it makes, a ship with a render", facts[1] is { Op: CompareOp.Build, ImageTypeId: Map.Frig, HasRender: true, IsReaction: false, Quantity: 2 },
              $"{facts[1]}");
        Check("facts: a formula is a reaction", facts[2] is { ImageTypeId: Map.Polymer, IsReaction: true, HasRender: false });
        Check("facts: an item's value from the default market", facts[0].UnitValue == 400m, $"{facts[0].UnitValue}");
        Check("facts: an item nobody prices has no value", facts[7].UnitValue is null);
        Check("facts: an invention's target, and what the invented copy will be",
              facts[4] is { Target: "Test Module II", TargetRuns: > 0 } f4 && f4.TargetMe >= 0 && f4.TargetTe >= 0, $"{facts[4]}");
        Check("facts: a copy line's copies and runs", facts[3] is { Op: CompareOp.Copy, Copies: 3, Quantity: 5, UnitValue: null });
        var bought = await parks.JobFactsAsync(jobs, Map.Park, 1, MarketPriceType.Buy);
        Check("facts: the market's buy price, when asked for", bought[0].UnitValue == 200m && bought[1].UnitValue == 25_000m, $"{bought[0].UnitValue} {bought[1].UnitValue}");
        var mid = await parks.JobFactsAsync(jobs, Map.Park, 0, MarketPriceType.Midpoint);
        Check("facts: the midpoint of the default market", mid[0].UnitValue == 300m, $"{mid[0].UnitValue}");

        // The words in a post's box for each line.
        Equal("a box's title: a build", string.Format(AlarmsText.JobBoxBuildTitle, "Test Component"), ParkCompareReport.BoxTitle(facts[0], specs[0].Label));
        Equal("a box's title: anything else is its label", specs[3].Label, ParkCompareReport.BoxTitle(facts[3], specs[3].Label));
        var about = ParkCompareReport.BoxAbout(facts[0], 20);
        Check("a build's box: manufacturing, how many, what they sell for",
              about.StartsWith(IndustryText.IndexManufacturing, StringComparison.Ordinal) && about.Contains("Test Component", StringComparison.Ordinal) && about.Split('\n').Length == 3, about);
        Check("a reaction's box", ParkCompareReport.BoxAbout(facts[2], 400).StartsWith(IndustryText.IndexReaction, StringComparison.Ordinal));
        Equal("a build nobody prices: no value line", 2, ParkCompareReport.BoxAbout(facts[7], 1).Split('\n').Length);
        Check("a copy's box", ParkCompareReport.BoxAbout(facts[3], 15).Contains(string.Format(IndustryText.CompareDetailCopy, 3, 5), StringComparison.Ordinal));
        Check("an invention's box names the target", ParkCompareReport.BoxAbout(facts[4], 1).Contains("Test Module II", StringComparison.Ordinal));
        Equal("an invention with no recipe found", IndustryText.IndexInvention, ParkCompareReport.BoxAbout(facts[4] with { Target = "" }, 1));
        Check("ME research's box", ParkCompareReport.BoxAbout(facts[5], 1).StartsWith(IndustryText.IndexMeResearch, StringComparison.Ordinal));
        Check("TE research's box", ParkCompareReport.BoxAbout(facts[6], 1).StartsWith(IndustryText.IndexTeResearch, StringComparison.Ordinal));
        Check("a ship's picture is its render", ParkCompareReport.BoxImage(facts[1]).EndsWith($"/types/{Map.Frig}/render?size=128", StringComparison.Ordinal));
        Check("an item's picture is its icon", ParkCompareReport.BoxImage(facts[0]).EndsWith($"/types/{Map.Part}/icon?size=64", StringComparison.Ordinal));
        Check("a copy's picture is a copy's", ParkCompareReport.BoxImage(facts[3]).EndsWith("/bpc?size=64", StringComparison.Ordinal));
        Check("research pictures the original", ParkCompareReport.BoxImage(facts[5]).EndsWith("/bp?size=64", StringComparison.Ordinal));

        // ── Every line in both parks ──
        var both = new List<(int, string, int)> { (Map.Park, "Test Park", 0), (LowPark, "Low Park", 1) };
        var costs = await parks.CompareAsync(jobs, both);
        Check("a cost for every line in every park", costs.Count == jobs.Count * 2);
        ParkCost At(int park, int line) => costs.Single(c => c.ParkId == park && c.Job.Line == line);

        // Component ×20 in Test Park, as the calculator's own check works it out: 2,106 of
        // materials, 197 of job cost, 4,439.04 s; the index's part 1,940 × 0.05 = 97.
        var part = At(Map.Park, 0);
        Check("the component in Test Park, as the calculator costs it",
              part is { Buildable: true, Produced: 20, Materials: 2_106m, JobCost: 197m, Total: 2_303m } && Math.Abs(part.Seconds!.Value - 4_439.04) < 1e-6,
              $"{part.Materials} {part.JobCost} {part.Total} {part.Seconds}");
        Check("its index term", part.Terms is [{ SystemId: Map.SysYard, Activity: "manufacturing", Gross: 97m } t] && Math.Abs(t.Weight - 1_940) < 1e-9,
              string.Join("; ", part.Terms));
        Equal("its cost a unit", 115.15m, part.PerUnit);
        Equal("no leftovers", 0m, part.Leftovers);
        var lowPart = At(LowPark, 0);
        Check("the component in Low Park: its own structure's index", lowPart is { Buildable: true, Produced: 20 } && lowPart.Terms.Single().SystemId == Map.SysLow,
              string.Join("; ", lowPart.Terms));
        Check("a blueprint built builds what it makes", At(Map.Park, 1) is { Buildable: true, Produced: 2 });
        Check("a reaction", At(Map.Park, 2) is { Buildable: true, Produced: 400 } r && r.Terms.Any(x => x.Activity == "reaction"));
        Check("an item nothing builds is not buildable", At(Map.Park, 7) is { Buildable: false, Total: 0m, Produced: 0 } && At(LowPark, 7) is { Buildable: false });

        var copy = At(Map.Park, 3);
        Check("copying: runs on each copy times copies, no materials",
              copy is { Buildable: true, Produced: 15, Materials: 0m } && copy.Total == copy.JobCost && copy.JobCost > 0 && copy.Terms.Single().Activity == "copying",
              $"{copy.Produced} {copy.Materials} {copy.JobCost}");
        Equal("copying: in words", string.Format(IndustryText.CompareDetailCopy, 3, 5), copy.Detail);
        // 480 s a run, before the skills and the lab.
        Check("copying: a time for fifteen runs", copy.Seconds is > 0 and < 15 * 480, $"{copy.Seconds}");

        var invent = At(Map.Park, 4);
        Check("invention: datacores bought, a copy and the attempts",
              invent is { Buildable: true, Materials: > 0m } && invent.Terms.Select(x => x.Activity).SequenceEqual(["copying", "invention"])
              && invent.Total == invent.Materials + invent.JobCost && invent.Produced >= 20,
              $"{invent.Produced} {invent.Materials} {invent.JobCost} {string.Join(",", invent.Terms.Select(x => x.Activity))}");
        Check("invention: in words, with the decryptor", invent.Detail.Contains("Test Accelerant Decryptor", StringComparison.Ordinal), invent.Detail);
        var plain = await parks.CompareAsync([jobs[4] with { DecryptorTypeId = 0 }], both.Take(1).ToList());
        Check("invention with no decryptor says so", plain.Single().Detail.Contains(IndustryText.CompareNoDecryptor, StringComparison.Ordinal), plain.Single().Detail);

        // No research time is on record for the module's print: research cannot be costed.
        Check("research with no time on record is not done", At(Map.Park, 5) is { Buildable: false } && At(Map.Park, 6) is { Buildable: false });
        var science = await parks.CompareAsync([new ParkCompareJob(Map.Part, "Test Component", 1, 10, CompareOp.Copy)], both);
        Check("science on an item that is no blueprint is not done", science.All(c => !c.Buildable));

        // ── The costs again at another day's index ──
        Equal("today's index gives today's total", part.Total, ParkComparisonService.TotalAt(part, (_, _) => 0.05));
        Equal("an index not known keeps today's share", part.Total, ParkComparisonService.TotalAt(part, (_, _) => null));
        Equal("twice the index: the index's part again", part.Total + 97m, ParkComparisonService.TotalAt(part, (_, _) => 0.10));
        Equal("no index at all: the index's part gone", part.Total - 97m, ParkComparisonService.TotalAt(part, (_, _) => 0.0));

        var current = await history.CurrentAsync([Map.SysYard, Map.SysLow]);
        Check("today's indices", current[(Map.SysYard, "manufacturing")] == 0.05 && current[(Map.SysLow, "manufacturing")] == 0.10 && current.Count == 5,
              string.Join(", ", current.Select(c => $"{c.Key}={c.Value}")));
        Check("no systems, no indices", (await history.CurrentAsync([])).Count == 0);
        var daily = await history.DailyAsync([Map.SysYard, Map.SysLow], ["manufacturing"]);
        var yard = daily[(Map.SysYard, "manufacturing")];
        Check("a day's samples averaged", yard.Count == 2 && Math.Abs(yard[new DateOnly(2026, 11, 1)] - 0.05) < 1e-12 && yard[new DateOnly(2026, 11, 3)] == 0.10,
              string.Join(", ", yard.Select(d => $"{d.Key}={d.Value}")));
        Check("a bucket that is not a date is left out", daily[(Map.SysLow, "manufacturing")].Count == 1);
        Check("no activities, no history", (await history.DailyAsync([Map.SysYard], [])).Count == 0);
        Equal("a day with no sample carries the last one forward", 0.05, CostIndexHistoryService.On(yard, new DateOnly(2026, 11, 2)));
        Equal("a day on record", 0.10, CostIndexHistoryService.On(yard, new DateOnly(2026, 11, 3)));
        Equal("before the first day, nothing", null, CostIndexHistoryService.On(yard, new DateOnly(2026, 10, 31)));
        Equal("no record, nothing", null, CostIndexHistoryService.On(null, new DateOnly(2026, 11, 3)));

        // ── Ranked, pivoted, charted and printed ──
        var ranked = ParkCompareReport.Rank(costs);
        Check("ranked: every cost, in list order", ranked.Count == costs.Count && ranked.Select(r => r.Cost.Job.Line).SequenceEqual(ranked.Select(r => r.Cost.Job.Line).Order()));
        foreach (var line in ranked.GroupBy(r => r.Cost.Job.Line))
        {
            var done = line.Where(r => r.Done).ToList();
            if (done.Count == 0) { Check($"line {line.Key}: nothing done, nothing best", line.All(r => !r.IsBest && r.CostStanding == Standing.None)); continue; }
            Check($"line {line.Key}: the cheapest first, marked best", line.First().IsBest && line.First().Cost.Total == done.Min(r => r.Cost.Total));
            Check($"line {line.Key}: the rest by how far behind",
                  done.Skip(1).All(r => Math.Abs(r.OverBest - (double)((r.Cost.Total - done[0].Cost.Total) / done[0].Cost.Total)) < 1e-12));
        }
        var partRanks = ranked.Where(r => r.Cost.Job.Line == 0).ToList();
        var behind = partRanks.Single(r => !r.IsBest);
        Check("the dearer park's standing", behind.CostStanding == (behind.OverBest >= ParkCompareReport.FarBehind ? Standing.FarBehind : Standing.Behind));
        Equal("vs best, in words", ParkCompareReport.Over(behind.OverBest), behind.OverBestText);
        Equal("the best says so", IndustryText.CompareBest, partRanks[0].OverBestText);
        Equal("a sliver behind gets two decimals", "+0.05%", ParkCompareReport.Over(0.0005));
        Equal("a gap gets one", "+12.5%", ParkCompareReport.Over(0.125));
        var undone = ranked.First(r => !r.Done);
        Check("a line not done in a park: dashes, and not built",
              undone is { UnitsText: "–", MaterialsText: "–", JobCostText: "–", LeftoversText: "–", PerUnitText: "–", OverBestText: "", TimeText: "–", SlowerText: "",
                          TimeStanding: Standing.None } && undone.TotalText == IndustryText.CompareNotBuilt);
        var best = partRanks[0];
        Check("a line done: its figures", best.UnitsText == "20" && best.MaterialsText.Length > 1 && best.JobCostText.Length > 1 && best.LeftoversText == "0"
                                          && best.PerUnitText.Length > 1 && best.TimeText.Length > 1, $"{best.UnitsText} {best.LeftoversText} {best.TimeText}");
        Check("the quickest says so", partRanks.Any(r => r.IsFastest && r.SlowerText == IndustryText.CompareBest && r.TimeStanding == Standing.Best));
        Equal("the item's name", "Test Component", best.ItemName);
        var leftover = best with { Cost = best.Cost with { Total = best.Cost.Total - 50m } };
        Check("leftovers shown as taken off", leftover.LeftoversText.StartsWith('−'), leftover.LeftoversText);

        var order = ParkCompareReport.Parks(costs);
        Check("the parks in the order ticked", order.Select(p => p.Id).SequenceEqual([Map.Park, LowPark]));
        var labels = specs.Select(s => s.Label).ToList();
        var byJob = ParkCompareReport.Pivot(ranked, labels, byPark: false);
        Check("by job: a row a line, a group a park", !byJob.ByPark && byJob.Rows.Count == jobs.Count && byJob.Groups.SequenceEqual(["Test Park", "Low Park"]));
        Check("by job: a line nobody does has empty cells", byJob.Rows[7].Cells.All(c => c is null));
        var byPark = ParkCompareReport.Pivot(ranked, labels, byPark: true);
        Check("by park: a row a park, a group a line", byPark.ByPark && byPark.Rows.Select(r => r.Title).SequenceEqual(["Test Park", "Low Park"]) && byPark.Groups.Count == jobs.Count);
        Check("by park: the same cell either way", ReferenceEquals(byPark.Rows[0].Cells[0], byJob.Rows[0].Cells[0]));

        var table = ParkCompareReport.TableRows(byJob);
        Check("Slack's table: a row a line", table.Count == jobs.Count && table[0].Cells.Count == 2);
        var bestCell = table[0].Cells.Single(c => c is { BestCost: true })!;
        Equal("Slack's table: the best cell is its cost alone", best.TotalText, bestCell.Cost);
        Check("Slack's table: the other cell says how far behind",
              table[0].Cells.Single(c => c is { BestCost: false })!.Cost.EndsWith(behind.OverBestText, StringComparison.Ordinal));

        var summary = ParkCompareReport.SummaryTable(byJob, "Parks", "slack");
        var summaryLines = summary.Split('\n');
        Check("the summary: its heading, then a block", summaryLines[0].Contains("Parks", StringComparison.Ordinal) && summaryLines[1].Trim() == "```" && summaryLines[^1].Trim() == "```", summary);
        Check("the summary: a park's name over its group", summaryLines[2].Contains("Test Park", StringComparison.Ordinal) && summaryLines[2].Contains("Low Park", StringComparison.Ordinal));
        Check("the summary: the job column and a row a line", summaryLines[3].StartsWith(IndustryText.CompareColJob, StringComparison.Ordinal) && summaryLines.Length == jobs.Count + 6, summary);
        Check("the summary: the component's best", summaryLines.Any(l => l.StartsWith("Test Component", StringComparison.Ordinal) && l.Contains(best.TotalText, StringComparison.Ordinal)));
        var parkSummary = ParkCompareReport.SummaryTable(byPark, "", "plain");
        Check("by park, no heading: the park column", parkSummary.StartsWith("```", StringComparison.Ordinal) && parkSummary.Contains(IndustryText.CompareColPark, StringComparison.Ordinal));
        Equal("an empty summary is nothing", "", ParkCompareReport.SummaryTable(new ComparePivot(false, [], []), "x", "slack"));

        var detail = ParkCompareReport.DetailTable(ranked, "Every line", "slack");
        Check("the detail: a row a line a park", detail.Split('\n').Length == ranked.Count + 5, detail);
        Check("the detail: operations named", detail.Contains(IndustryText.CompareOpInvention, StringComparison.Ordinal) && detail.Contains("Low Park", StringComparison.Ordinal));
        Equal("an empty detail is nothing", "", ParkCompareReport.DetailTable([], "x", "slack"));

        // The charts: the cost over the days on record, the time a bar per park.
        Func<SolidColorPaint> paint = () => new SolidColorPaint(SKColors.Gray);
        var dailyAll = await history.DailyAsync([Map.SysYard, Map.SysLow], CostIndexHistoryService.Activities);
        var chart = ParkCompareReport.CostChart(costs, dailyAll, 0, paint, paint);
        if (Ok("the cost chart for one line", chart is not null))
        {
            Check("a line per park", chart!.Series.Length == 2 && chart.Series.Select(s => s.Name).SequenceEqual(["Test Park", "Low Park"]));
            Check("a label a day on record", chart.XAxes[0].Labels!.SequenceEqual(["11-01", "11-03", "11-04"]), string.Join(",", chart.XAxes[0].Labels!));
            Check("the note gives the span", chart.Note == string.Format(IndustryText.CompareChartNote, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 4)), chart.Note);
            var values = ((IEnumerable<double?>)chart.Series[0].Values!).ToList();
            Check("Test Park's component at each day's index", values.SequenceEqual([(double)part.Total, (double)(part.Total + 97m), (double)(part.Total + 97m)]),
                  string.Join(", ", values));
            var lowValues = ((IEnumerable<double?>)chart.Series[1].Values!).ToList();
            Check("Low Park before its first day keeps today's share", lowValues[0] == (double)lowPart.Total, string.Join(", ", lowValues));
            Check("the axis labels", chart.YAxes[0].Labeler(2_303) is { Length: > 0 });
            var png = ParkCompareReport.ChartPng(chart);
            Check("the cost chart drawn for a post", png.Length > 1_000 && png[1] == (byte)'P' && png[2] == (byte)'N' && png[3] == (byte)'G');
        }
        Check("every line's cost chart", ParkCompareReport.CostChart(costs, dailyAll, null, paint, paint) is { Series.Length: 2 });
        Check("no history, no cost chart", ParkCompareReport.CostChart(costs, new Dictionary<(int, string), SortedDictionary<DateOnly, double>>(), null, paint, paint) is null);
        Check("a line nobody does, no cost chart", ParkCompareReport.CostChart(costs, dailyAll, 7, paint, paint) is null);
        var time = ParkCompareReport.TimeChart(costs, labels, null, paint, paint);
        if (Ok("the time chart", time is not null))
        {
            Check("a bar series per park, a group per line, labels tilted past three", time!.Series.Length == 2 && time.XAxes[0].Labels!.Count == jobs.Count && time.XAxes[0].LabelsRotation == 20);
            var hours = ((IEnumerable<double?>)time.Series[0].Values!).ToList();
            Check("the component's time in hours", Math.Abs(hours[0]!.Value - 4_439.04 / 3600) < 1e-9 && hours[7] is null, string.Join(", ", hours));
            Equal("the time axis at nothing", "0", time.YAxes[0].Labeler(0));
        }
        Check("one line's time chart, labels flat", ParkCompareReport.TimeChart(costs, labels, 0, paint, paint) is { XAxes: [{ LabelsRotation: 0 }] });
        Check("nothing with a time, no time chart", ParkCompareReport.TimeChart(costs, labels, 7, paint, paint) is null);

        await JobListAsync(w, parks);
        await ViewModelAsync(w, parks, history);
    }

    // ── The Compare tab ──────────────────────────────────────────────────────

    static async Task ViewModelAsync(World w, ParkComparisonService parks, CostIndexHistoryService history)
    {
        // A remembered list that cannot be read starts empty, and an empty list is not compared.
        UiState.Set(UiState.IndyCompareJobs, "{ not a list");
        var empty = new ParkComparisonViewModel(parks, history, new GameData(w.Factory));
        Check("the tab: a list it cannot read starts empty", empty.Jobs.Count == 0 && empty.StatusText == IndustryText.CompareStart);
        await empty.CalculateCommand.Execute();
        Equal("the tab: nothing to compare", IndustryText.CompareErrNoItems, empty.StatusText);

        // The list and the parks left unticked, as this machine remembers them.
        UiState.Set(UiState.IndyCompareJobs, JsonSerializer.Serialize(new List<CompareJobSpec>
        {
            new(Map.Part, "Test Component", 20, 10),
            new(Map.ModIPrint, "Test Module I Blueprint", 20, 0, nameof(CompareOp.Invention), D: Map.Decryptor, B: true, I: true),
        }));
        UiState.Set(UiState.IndyCompareParksOff, LowPark.ToString());
        UiState.Set(UiState.IndyCompareSummaryBy, null);
        var vm = new ParkComparisonViewModel(parks, history, new GameData(w.Factory));
        Check("the tab: the remembered list", vm.Jobs.Select(j => j.TypeId).SequenceEqual([Map.Part, Map.ModIPrint]) && vm.JobList == vm.JobList);

        // Calculate before the tab has read the parks: it reads them itself.
        vm.Parks.AllSelected = true;
        await vm.CalculateCommand.Execute();
        Check("the tab: the parks read when needed, the one left unticked left out",
              vm.Parks.Items.Select(p => (p.Title, p.Selected)).SequenceEqual([("Test Park", true), ("Low Park", false)]) && vm.Results.Count == 2,
              $"{vm.StatusText}: {vm.Results.Count}");
        vm.Parks.AllSelected = false;
        Equal("the tab: the parks left unticked remembered", $"{Map.Park},{LowPark}", UiState.Get(UiState.IndyCompareParksOff));
        await vm.CalculateCommand.Execute();
        Equal("the tab: no park ticked", IndustryText.CompareErrNoParks, vm.StatusText);

        vm.Parks.AllSelected = true;
        await vm.LoadParksAsync();
        Check("the tab: read again, every park ticked", vm.Parks.Items.All(p => p.Selected) && vm.Parks.Items.Count == 2);
        var said = new List<bool>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsCalculating)) said.Add(vm.IsCalculating); };
        await vm.CalculateCommand.Execute();
        Equal("the tab: done", string.Format(IndustryText.CompareStatusDone, 2, 2), vm.StatusText);
        Check("the tab: busy while it works", said.SequenceEqual([true, false]) && !vm.IsCalculating);

        // The detail: a row a line a park.
        Check("the tab: a row a line a park", vm.Results.Count == 4 && vm.Results.Select(r => r.Cost.Job.Line).SequenceEqual([0, 0, 1, 1]));
        var part = vm.Results.First(r => r.ParkName == "Test Park" && r.Cost.Job.Line == 0);
        Check("the tab: the component's row, as the calculator costs it",
              part is { ItemName: "Test Component", Units: 20, Total: 2_303m, PerUnit: 115.15m, UnitsText: "20" }
              && part.OperationLabel == IndustryText.CompareOpBuild && Math.Abs(part.Seconds - 4_439.04) < 1e-6 && part.Detail.Length == 0,
              $"{part.ItemName} {part.Units} {part.Total} {part.Seconds}");
        Check("the tab: a row's words", new[] { part.MaterialsText, part.JobCostText, part.LeftoversText, part.TotalText, part.PerUnitText, part.TimeText }.All(t => t.Length > 0)
                                        && (part.IsBest ? part.OverBestText == IndustryText.CompareBest : part.OverBestText.StartsWith('+'))
                                        && (part.IsFastest ? part.SlowerText == IndustryText.CompareBest : part.SlowerText.StartsWith('+'))
                                        && part.OverBest >= 0 && part.SlowerBy >= 0);
        var invent = vm.Results.First(r => r.Cost.Job.Line == 1);
        Check("the tab: the invention's row", invent.OperationLabel == IndustryText.CompareOpInvention && invent.Detail.Length > 0);

        // The summary, by job and then by park, remembered.
        Check("the tab: the summary by job", vm.HasSummary && !vm.SummaryByPark && vm.SummaryRows.Count == 2 && vm.SummaryGroups.SequenceEqual(["Test Park", "Low Park"]));
        var cell = vm.SummaryRows[0].Cells[0];
        Check("the tab: a summary cell", cell is { Has: true } && cell.Total == 2_303m && cell.CostText.Length > 0 && cell.TimeText.Length > 0
                                         && cell.FigureColor is not null && cell.OverColor is not null && cell.SlowerColor is not null && cell.Detail is null
                                         && cell.OverBest >= 0 && cell.Seconds > 0 && cell.SlowerBy >= 0 && cell.OverBestText.Length > 0 && cell.SlowerText.Length > 0);
        var blank = new CompareSummaryCellVm(null);
        Check("the tab: an empty cell", blank is { Has: false, CostText: "–", OverBestText: "", TimeText: "–", SlowerText: "", Detail: null }
                                        && blank.Total == decimal.MaxValue && blank.OverBest == double.MaxValue && blank.Seconds == double.MaxValue && blank.SlowerBy == double.MaxValue
                                        && blank.OverColor is not null);
        Check("the tab: the invention's cell says what it did", vm.SummaryRows[1].Cells[0]?.Detail is { Length: > 0 });
        vm.SummaryLayout = vm.SummaryLayouts[0];
        vm.SummaryLayout = null!;
        vm.SummaryLayout = vm.SummaryLayouts[1];
        Check("the tab: the summary by park", vm.SummaryByPark && vm.SummaryRows.Select(r => r.Title).SequenceEqual(["Test Park", "Low Park"]) && vm.SummaryGroups.Count == 2);
        Equal("the tab: the layout remembered", "parks", UiState.Get(UiState.IndyCompareSummaryBy));

        // The charts: every line, then one.
        Check("the tab: a chart choice for all and for each line", vm.ChartChoices.Count == 3 && vm.ChartChoice == vm.ChartChoices[0]);
        Check("the tab: both charts", vm.HasChart && vm.HasTimeChart && vm.Series.Length == 2 && vm.TimeSeries.Length == 2 && vm.ChartNote.Length > 0
                                      && vm.XAxes.Length > 0 && vm.YAxes.Length > 0 && vm.TimeXAxes.Length > 0 && vm.TimeYAxes.Length > 0
                                      && vm.LegendPaint is not null && vm.LegendBackPaint is not null);
        var allTime = vm.TimeSeries;
        vm.ChartChoice = vm.ChartChoices[1];
        Check("the tab: one line's charts", vm.HasChart && !ReferenceEquals(allTime, vm.TimeSeries) && vm.TimeXAxes[0].Labels!.Count == 1);

        vm.ShowStatus("a picture that would not copy");
        Equal("the tab: a line from the view", "a picture that would not copy", vm.StatusText);

        // An edit to the list is remembered.
        vm.Jobs[0].QuantityText = "7";
        Check("the tab: the list remembered as edited", UiState.Get(UiState.IndyCompareJobs)?.Contains("\"Q\":7", StringComparison.Ordinal) == true, UiState.Get(UiState.IndyCompareJobs) ?? "");
        var again = new ParkComparisonViewModel(parks, history, new GameData(w.Factory));
        Check("the tab: opened again, as it was left", again.SummaryByPark && again.Jobs[0].Quantity == 7);
    }

    // ── The job list as it is edited ─────────────────────────────────────────

    static async Task JobListAsync(World w, ParkComparisonService parks)
    {
        var saved = 0;
        var vm = new CompareJobListVm(parks, new GameData(w.Factory),
            [new(Map.Part, "Test Component", 20, 10), new(Map.ModIPrint, "Test Module I Blueprint", 20, 0, nameof(CompareOp.Invention), D: Map.Decryptor, B: true, I: true)]);
        vm.ListChanged += () => saved++;
        Check("the list as kept", vm.Jobs.Count == 2 && vm.Jobs[1] is { Op: CompareOp.Invention, IsBlueprint: true, Inventable: true, DecryptorTypeId: Map.Decryptor });
        Check("an item offers building only", vm.Jobs[0].Operations.Select(o => o.Key).SequenceEqual([nameof(CompareOp.Build)]));
        Check("an inventable print offers everything",
              vm.Jobs[1].Operations.Select(o => o.Key).SequenceEqual(["Build", "Copy", "Invention", "MeResearch", "TeResearch"]));
        Equal("before the decryptors load, the first choice: none", "0", vm.Jobs[1].Decryptor?.Key);
        await vm.LoadDecryptorsAsync();
        await vm.LoadDecryptorsAsync();
        Check("the decryptors, once", vm.Decryptors.Count == 2 && vm.Decryptors[1].Key == Map.Decryptor.ToString());
        Equal("the saved decryptor shows", Map.Decryptor.ToString(), vm.Jobs[1].Decryptor?.Key);

        // Building: units and ME.
        var build = vm.Jobs[0];
        Check("a build's boxes", build is { ShowQuantity: true, ShowSecond: true, ShowDecryptor: false, SecondLabel: "ME" }
                                 && build.QuantityLabel == IndustryText.CompareUnits && build.QuantityTip == IndustryText.TipCompareUnits && build.SecondTip == IndustryText.TipCompareMe);
        build.QuantityText = "1,500";
        build.SecondText = "14";
        Check("a typed number with a comma, and ME held to ten", build.Quantity == 1_500 && build.Second == 10);
        build.SecondText = "x";
        Equal("a word for ME reads as ten", 10, build.Second);
        build.QuantityText = "none";
        Equal("a word for units reads as one", 1L, build.Quantity);
        Check("each edit told the list", saved >= 4, $"{saved}");

        // The print through each of its operations: each starts from its own numbers.
        var print = vm.Jobs[1];
        Check("an invention's boxes", print is { ShowQuantity: true, ShowSecond: false, ShowDecryptor: true, Second: 0 }
                                      && print.QuantityLabel == IndustryText.CompareRunsWanted && print.QuantityTip == IndustryText.TipCompareRunsWanted);
        var before = saved;
        print.Decryptor = vm.Decryptors[0];
        Check("no decryptor picked", print.DecryptorTypeId == 0 && saved > before);
        print.Decryptor = null;
        Equal("the list refilling is not a choice", 0, print.DecryptorTypeId);
        print.Operation = print.Operations.Single(o => o.Key == "Copy");
        Check("copying starts at ten runs, one copy", print is { Op: CompareOp.Copy, QuantityText: "10", SecondText: "1", Quantity: 10, Second: 1 }
                                                       && print.SecondLabel == IndustryText.CompareCopies && print.QuantityLabel == IndustryText.CompareRunsPerCopy
                                                       && print.QuantityTip == IndustryText.TipCompareRunsPerCopy && print.SecondTip == IndustryText.TipCompareCopies);
        print.SecondText = "5000";
        Equal("copies held to a thousand", 1_000, print.Second);
        print.Operation = print.Operations.Single(o => o.Key == "MeResearch");
        Check("ME research starts at level ten", print is { Op: CompareOp.MeResearch, Second: 10, ShowQuantity: false } && print.SecondLabel == IndustryText.CompareToMe
                                                  && print.SecondTip == IndustryText.TipCompareToMe);
        print.SecondText = "15%";
        Equal("ME research held to ten", 10, print.Second);
        print.Operation = print.Operations.Single(o => o.Key == "TeResearch");
        Check("TE research starts at twenty percent", print is { Op: CompareOp.TeResearch, SecondText: "20", Second: 20 } && print.SecondLabel == IndustryText.CompareToTe
                                                       && print.SecondTip == IndustryText.TipCompareToTe);
        print.SecondText = "1";
        Equal("TE research at least two percent", 2, print.Second);
        print.Operation = print.Operations.Single(o => o.Key == "Build");
        Check("back to building", print is { Op: CompareOp.Build, QuantityText: "1", SecondText: "10" });
        before = saved;
        print.Operation = print.Operations.Single(o => o.Key == "Build");
        print.Operation = null!;
        Equal("the same operation again changes nothing", before, saved);
        print.Operation = print.Operations.Single(o => o.Key == "Invention");
        Equal("the line as the service takes it", CompareOp.Invention, print.ToJob(1).Op);
        Equal("the line's label", $"Test Module I Blueprint — {IndustryText.CompareOpInvention}", print.LineLabel);
        Equal("the item's name", "Test Module I Blueprint", print.DisplayName);

        // Added from the search: a print starts on copying, an item on building, an item once only.
        await vm.AddAsync(new ProdTypeSearchResult { TypeId = Map.FrigPrint, TypeName = "Test Frigate Blueprint" });
        Check("a print added starts on copying", vm.Jobs[^1] is { TypeId: Map.FrigPrint, Op: CompareOp.Copy, Inventable: false } && vm.Jobs.Count == 3);
        Check("a print that cannot be invented from offers no invention", !vm.Jobs[^1].Operations.Any(o => o.Key == "Invention"));
        await vm.AddAsync(new ProdTypeSearchResult { TypeId = Map.FrigPrint, TypeName = "Test Frigate Blueprint" });
        Equal("the same print may be listed twice", 4, vm.Jobs.Count);
        await vm.AddAsync(new ProdTypeSearchResult { TypeId = Map.Frig, TypeName = "Test Frigate" });
        Check("an item added starts on building", vm.Jobs[^1] is { TypeId: Map.Frig, Op: CompareOp.Build, IsBlueprint: false } && vm.Jobs.Count == 5);
        await vm.AddAsync(new ProdTypeSearchResult { TypeId = Map.Frig, TypeName = "Test Frigate" });
        Equal("an item is listed once", 5, vm.Jobs.Count);

        // Moved and removed.
        var frigate = vm.Jobs[^1];
        await frigate.MoveUpCommand.Execute();
        Equal("moved up one", 3, vm.Jobs.IndexOf(frigate));
        await vm.Jobs[0].MoveUpCommand.Execute();
        Equal("the first stays first", build, vm.Jobs[0]);
        await frigate.MoveDownCommand.Execute();
        await frigate.MoveDownCommand.Execute();
        Equal("the last stays last", 4, vm.Jobs.IndexOf(frigate));
        await frigate.RemoveCommand.Execute();
        Check("removed", !vm.Jobs.Contains(frigate) && vm.Jobs.Count == 4);
        Check("the list as kept, in order", vm.Specs.Select(s => s.T).SequenceEqual([Map.Part, Map.ModIPrint, Map.FrigPrint, Map.FrigPrint]));

        // The search: what can be built or researched, by part of the name.
        vm.SearchText = "Test Frig";
        var found = await Until(() => vm.ShowResults);
        Check("the search finds the frigate and its print", found && vm.SearchResults.Select(r => r.TypeId).Order().SequenceEqual([Map.Frig, Map.FrigPrint]),
              string.Join(", ", vm.SearchResults.Select(r => r.TypeName)));
        vm.SearchText = "Test Mineral";
        Check("raw materials are not offered", await Until(() => !vm.ShowResults) && vm.SearchResults.Count == 0);
        vm.SearchText = "T";
        Check("one letter searches nothing", await Until(() => !vm.ShowResults));
    }

    static async Task<bool> Until(Func<bool> condition, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until) return false;
            await Task.Delay(25);
        }
        return true;
    }

    static bool Ok(string name, bool ok, string detail = "")
    {
        Check(name, ok, detail);
        return ok;
    }

    static void Equal<T>(string name, T expected, T actual) =>
        Check(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected '{expected}', got '{actual}'");
}
