using System.Globalization;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The corporations' structures, starbases and skyhooks by how soon they run dry.</summary>
public sealed class StructuresScreen(CorpStructureStore store, OwnerDirectory owners) : ICompanionScreen
{
    private const string Every = "all";

    public string Id   => "structures";
    public string Name => ShellText.NavCorpStructures;
    public string Icon => "structure";
    public string Heading => ShellText.NavGroupCorp;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var now   = AppClock.UtcNow;
        var found = new List<(OwnCorporation Corp, CorpStructureList List)>();
        foreach (var corp in await owners.CorporationsAsync(ct).ConfigureAwait(false))
            if (await store.LoadAsync(corp.Id, ct).ConfigureAwait(false) is { Structures.Count: > 0 } list) found.Add((corp, list));

        var one    = found.Find(f => f.Corp.Id.ToString(CultureInfo.InvariantCulture) == ask.Show).Corp;
        var shown  = found.Where(f => one is null || f.Corp == one).ToList();
        var sheets = shown.SelectMany(f => f.List.Structures.Select(s => (f.Corp, Sheet: new CorpStructureSheet(s, now, s.Kind == CorpStructureKind.Tower ? f.List.TowersRead : f.List.StructuresRead))))
                          .OrderBy(s => s.Sheet.FuelSort).ThenBy(s => s.Sheet.Info.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return Say.Listed(new(now, sheets.Count == 0 ? [] :
            [
                new("",
                [
                    new(CorpText.CsColStructures, Value: $"{sheets.Count:N0}"), new(CorpText.CsOutOfFuel, Value: $"{sheets.Count(s => s.Sheet.Urgency == FuelUrgency.Out):N0}"),
                    new(PhoneText.StructuresLow, Value: $"{sheets.Count(s => s.Sheet.Urgency is FuelUrgency.Critical or FuelUrgency.Soon):N0}"),
                ], "figures"),
            ], Show: one is null ? Every : ask.Show, Find: "here", Empty: PhoneText.StructuresNone,
            Choices: found.Count < 2 ? null : [new(Every, CorpText.KillTabAll), .. found.Select(f => new ScreenChoice(f.Corp.Id.ToString(CultureInfo.InvariantCulture), f.Corp.Name))],
            Note: Say.Lines(shown.SelectMany(f => (string?[])
            [
                Stale(f.List.StructuresRead, f.List.Structures.Any(s => s.Kind != CorpStructureKind.Tower), CorpText.CsStaleStructures),
                Stale(f.List.TowersRead, f.List.Structures.Any(s => s.Kind == CorpStructureKind.Tower), CorpText.CsStaleTowers),
            ]).Distinct())), sheets, s => Row(s.Corp, s.Sheet, now, found.Count > 1));
    }

    private static string Stale(CorpListRead read, bool any, string words) => CorpStructureWords.StaleText(read, any, words);

    private static string? Tone(FuelUrgency u) => u switch { FuelUrgency.Out or FuelUrgency.Critical => "bad", FuelUrgency.Soon => "warn", FuelUrgency.Fine => "good", _ => null };

    private static ScreenRow Row(OwnCorporation corp, CorpStructureSheet s, DateTimeOffset now, bool several)
    {
        var i      = s.Info;
        var counts = !s.FuelUnknown && i.RunsOut is { } dry && dry > now ? i.RunsOut : null;
        var fit    = i.FitCheck is { Known: true, HasProblems: true } ? CorpStructureWords.FitSummary(i.FitCheck).Text : null;
        return new(i.Name, Say.Lines(Say.Dots(i.TypeName, SdeNames.SolarSystem(i.SystemId, i.SystemName)), Say.Dots(s.StateText, s.StateEnds), fit, several ? corp.Name : null),
            Value: s.FuelLeft, Under: s.ServicesText, Tone: Tone(s.Urgency), Picture: Say.Type(i.TypeId), Until: counts, Passed: CorpText.CsOutOfFuel,
            More: Say.Filled(
            [
                Fields(CorpText.CsSectionStatus, s.Status),
                new(CorpText.CsSectionFuel, [.. s.Fuel.Select(f => new ScreenRow(f.Name, Say.Lines(f.PerDay.Length > 1 ? $"{CorpText.CsColPerDay}: {f.PerDay}" : null, f.RunsOut), f.Lasts, f.OnHand, Tone(f.Urgency), Say.Type(f.TypeId)))]),
                new(CorpText.CsSectionServices, [.. s.Services.Select(v => new ScreenRow(v.Name, Value: v.StateText, Tone: v.IsOnline ? "good" : "bad"))]),
                Fields(CorpText.CsSectionFitCheck, s.FitCheck), Fields(CorpText.CsSectionSkyhook, s.Skyhook),
                new(CorpText.CsSkyColReagent, [.. s.Reagents.Select(r => new ScreenRow(r.Name, $"{CorpText.CsSkyColSecured}: {r.Units}\n{CorpText.CsSkyColUnsecured}: {r.Volume}", Under: r.Value, Picture: Say.Type(r.TypeId)))]),
                Fields(CorpText.CsSkyDens, s.Dens), Fields(CorpText.CsSectionMoon, s.Moon), Say.Text("", s.MoonBayFill),
                new("", [.. s.MoonBay.Where(b => !b.IsTotal).Select(b => new ScreenRow(b.Name, $"{b.Volume} m³", b.Value, b.Units, Picture: Say.Type(b.TypeId)))]),
                Fields(CorpText.CsSectionTower, s.Tower),
                .. s.Fit.Select(b => new ScreenSection(b.Title, [.. b.Items.Select(f => new ScreenRow(f.Name, f.ByHand ? CorpText.CsByHand : null, f.Quantity, Picture: Say.Type(f.TypeId)))])),
                Fields(CorpText.CsSectionLocation, s.Location),
            ]));
    }

    private static ScreenSection Fields(string title, IEnumerable<CorpStructureField> fields) => Say.Facts(title, [.. fields.Select(f => (f.Label, (string?)f.Value))]);
}
