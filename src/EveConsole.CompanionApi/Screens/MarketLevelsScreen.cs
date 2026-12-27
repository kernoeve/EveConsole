using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The market level groups by how much of them is on sale where they should be, and what each is short of.</summary>
public sealed class MarketLevelsScreen(MarketLevelService levels) : ICompanionScreen
{
    public string Id   => "marketlevels";
    public string Name => ShellText.NavMarketLevels;
    public string Icon => "bars";
    public string Heading => ShellText.NavGroupMarket;

    private sealed record Item(MarketLevelRowData Row, long Target)
    {
        public string Name  => SdeNames.Type(Row.TypeId, Row.TypeName);
        public long   Over  => Row.AvailableUnits - Target;
        public double Cover => Target > 0 ? Math.Min(1, (double)Row.AvailableUnits / Target) : 1;
        public string Tone  => Over >= 0 ? "good" : Cover < 0.5 ? "bad" : "warn";
    }
    private sealed record Group(MarketLevelGroup Level, List<Item> Items, DateTimeOffset? ReadAt)
    {
        public double Cover => Items.Count == 0 ? 1 : Items.Average(i => i.Cover);
        public int    Short => Items.Count(i => i.Over < 0);
        public string Place => SdeNames.Location(Level.StationId, Level.StationName);
    }
    private sealed record All(List<MarketLevelCollection> Collections, List<Group> Groups);

    private readonly Kept<All> _all = new(TimeSpan.FromMinutes(1));

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var (all, at) = await _all.GetAsync(LoadAsync, ask.Fresh, ct).ConfigureAwait(false);
        if (ask.Page is { } page)
        {
            var one = all.Groups.Find(g => g.Level.Id.ToString(CultureInfo.InvariantCulture) == page) ?? throw new GoneException();
            return Say.Listed(new(at, [], Title: one.Level.Name, Find: "here", Empty: PhoneText.MarketLevelsNone, Note: Say.Lines(one.Place, PriceAges.Of((one.Place, one.ReadAt)))),
                one.Items.OrderBy(i => i.Cover).ThenBy(i => i.Name, StringComparer.CurrentCulture), Row);
        }

        ScreenSection Of(string title, int? collection) => new(title,
            [.. all.Groups.Where(g => g.Level.CollectionId == collection).OrderBy(g => g.Level.Name, StringComparer.CurrentCultureIgnoreCase).Select(Row)]);
        return new(at, Say.Filled([.. all.Collections.Select(c => Of(c.Name, c.Id)), Of(all.Collections.Count == 0 ? "" : MarketText.CollectionDefault, null)]), Find: "here", Empty: PhoneText.MarketLevelsNone);
    }

    private async Task<All> LoadAsync(CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var groups = new List<Group>();
        foreach (var g in await levels.GetGroupsAsync().ConfigureAwait(false))
        {
            var found = await levels.LoadGroupDataAsync(g, ct).ConfigureAwait(false);
            groups.Add(new(g, [.. found.Rows.Select(r => new Item(r, (long)r.TargetQuantity * Math.Max(1, g.Multiplier)))], found.DataFetchedAt));
        }
        return new(await levels.GetCollectionsAsync().ConfigureAwait(false), groups);
    }

    private static ScreenRow Row(Group g) =>
        new(g.Level.Name, g.Place.Length > 0 ? g.Place : null, $"{g.Cover:P0}", g.Short > 0 ? string.Format(PhoneText.LevelsShort, g.Short, g.Items.Count) : null,
            Tone: g.Items.Count == 0 ? null : g.Short == 0 ? "good" : g.Cover < 0.5 ? "bad" : "warn", Opens: string.Create(CultureInfo.InvariantCulture, $"marketlevels/{g.Level.Id}"));

    private static ScreenRow Row(Item i)
    {
        static string? Isk(double? price) => price is > 0 and { } p ? IskText.Price(p) : null;
        return new(i.Name, null, $"{i.Row.AvailableUnits:N0} / {i.Target:N0}", i.Over < 0 ? $"{i.Over:N0}" : null, i.Tone, Say.Type(i.Row.TypeId), More: Say.Filled(
            Say.Facts("", (PhoneText.LevelsTarget, $"{i.Target:N0}"), (PhoneText.MarketLevelsThere, $"{i.Row.AvailableUnits:N0}"), (PhoneText.LevelsMissing, i.Over < 0 ? $"{-i.Over:N0}" : null),
                (MarketText.ColVolumeM2, i.Over < 0 ? Say.Volume(i.Row.Volume * -i.Over) : null)),
            Say.Facts("", (PhoneText.MarketLevelsCheapest, Isk(i.Row.StationMin)), (PhoneText.MarketLevelsAverage, Isk(i.Row.StationAvg)),
                (AssetsText.GroupMarketValue, Isk(i.Row.MarketPrice)), (AssetsText.AssetColBuildCost, Isk(i.Row.BuildPrice)))));
    }
}
