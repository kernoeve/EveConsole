using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The inventory level groups by how much of them there is, and what each is short of.</summary>
public sealed class LevelsScreen(InvLevelService levels) : ICompanionScreen
{
    public string Id   => "levels";
    public string Name => ShellText.NavInventoryLevels;
    public string Icon => "boxes";
    public string Heading => ShellText.NavGroupAssets;

    private sealed record Item(InvLevelItem Level, InvTypeMeta Type, InvAvailability Have, long Target)
    {
        public string Name     => SdeNames.Type(Level.TypeId, Type.Name);
        public long   Over     => Have.Total - Target;
        public double Cover    => Target > 0 ? Math.Min(1, (double)Have.Total / Target) : 1;
        /// <summary>As the desktop colours it: short of it, or short of half of it.</summary>
        public string Tone     => Over >= 0 ? "good" : Cover < 0.5 ? "bad" : "warn";
    }
    private sealed record Group(InvLevelGroup Level, List<Item> Items)
    {
        public double Cover => Items.Count == 0 ? 1 : Items.Average(i => i.Cover);
        public int    Short => Items.Count(i => i.Over < 0);
    }
    private sealed record All(List<InvLevelCollection> Collections, List<Group> Groups);

    private readonly Kept<All> _all = new(TimeSpan.FromMinutes(1));

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var (all, at) = await _all.GetAsync(LoadAsync, ask.Fresh, ct).ConfigureAwait(false);
        if (ask.Page is { } page)
        {
            var one = all.Groups.Find(g => g.Level.Id.ToString(CultureInfo.InvariantCulture) == page) ?? throw new GoneException();
            return Say.Listed(new(at, [], Title: one.Level.Name, Find: "here", Empty: PhoneText.LevelsNone), one.Items.OrderBy(i => i.Cover).ThenBy(i => i.Name, StringComparer.CurrentCulture), Row);
        }

        ScreenSection Of(string title, int? collection) => new(title,
            [.. all.Groups.Where(g => g.Level.CollectionId == collection).OrderBy(g => g.Level.Name, StringComparer.CurrentCultureIgnoreCase).Select(Row)]);
        return new(at, Say.Filled([.. all.Collections.Select(c => Of(c.Name, c.Id)), Of(all.Collections.Count == 0 ? "" : AssetsText.DefaultCollection, null)]), Find: "here", Empty: PhoneText.LevelsNone);
    }

    private async Task<All> LoadAsync(CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var groups = new List<(InvLevelGroup Group, List<InvLevelItem> Items)>();
        foreach (var g in await levels.LoadGroupsAsync(ct).ConfigureAwait(false)) groups.Add((g, await levels.LoadItemsAsync(g.Id, ct).ConfigureAwait(false)));
        var types = await levels.GetTypeMetaAsync(groups.SelectMany(g => g.Items).Select(i => i.TypeId), ct).ConfigureAwait(false);
        var have  = await levels.LoadAvailableAsync([.. groups.Where(g => g.Items.Count > 0).Select(g => (g.Group, (IReadOnlyList<int>)[.. g.Items.Select(i => i.TypeId)]))], ct).ConfigureAwait(false);
        return new(await levels.LoadCollectionsAsync(ct).ConfigureAwait(false),
        [
            .. groups.Select(g => new Group(g.Group,
            [
                .. g.Items.Select(i => new Item(i, types.GetValueOrDefault(i.TypeId) ?? new InvTypeMeta(i.TypeId.ToString(CultureInfo.InvariantCulture), 0, null, null),
                    have.GetValueOrDefault(g.Group.Id)?.GetValueOrDefault(i.TypeId) ?? new InvAvailability(0, 0, 0), (long)i.TargetQuantity * Math.Max(1, g.Group.Multiplier))),
            ])),
        ]);
    }

    private static ScreenRow Row(Group g) =>
        new(g.Level.Name, InvLevelService.ScopePlaceName(g.Level.Scope, g.Level.LocationId, g.Level.LocationName) is { Length: > 0 } place ? place : null, $"{g.Cover:P0}",
            g.Short > 0 ? string.Format(PhoneText.LevelsShort, g.Short, g.Items.Count) : null, Tone: g.Items.Count == 0 ? null : g.Short == 0 ? "good" : g.Cover < 0.5 ? "bad" : "warn",
            Opens: string.Create(CultureInfo.InvariantCulture, $"levels/{g.Level.Id}"));

    private static ScreenRow Row(Item i)
    {
        static string? Units(long units) => units != 0 ? $"{units:N0}" : null;
        return new(i.Name, null, $"{i.Have.Total:N0} / {i.Target:N0}", i.Over < 0 ? $"{i.Over:N0}" : null, i.Tone, Say.Type(i.Level.TypeId, i.Type.Print),
            More: Say.Filled(
                Say.Facts("", (PhoneText.LevelsTarget, $"{i.Target:N0}"), (PhoneText.LevelsHave, $"{i.Have.Total:N0}"), (PhoneText.LevelsMissing, i.Over < 0 ? $"{-i.Over:N0}" : null),
                    (PhoneText.LevelsMissingWorth, i is { Over: < 0, Type.MarketPrice: > 0 and { } price } ? $"{IskText.Short(price * -i.Over)} ISK" : null)),
                Say.Facts("", (ShellText.NavAssets, Units(i.Have.Assets)), (ShellText.NavIndustryJobs, Units(i.Have.IndustryJobs)), (PhoneText.LevelsBuying, Units(i.Have.BuyOrders)), (PhoneText.LevelsSelling, Units(i.Have.SellOrders)),
                    (PhoneText.LevelsContracts, Units(i.Have.Contracts + i.Have.ContractsSelling)))));
    }
}
