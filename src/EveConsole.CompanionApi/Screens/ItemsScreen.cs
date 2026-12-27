using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Online;

namespace EveConsole.Companion;

/// <summary>An item: what it is and is worth, who sells it and who wants it, where one is kept, and what others say of it.</summary>
public sealed class ItemsScreen(ItemDetailsService details, GameData game, MarketSources sources, AssetList assets, OnlineServers servers) : ICompanionScreen
{
    private const int Found = 60, BestOrders = 5, MostPlaces = 12;
    private const string Talk = "talk", Post = "post ", Quickbar = "quickbar", Browse = "browse";
    /// <summary>What a market group's page starts with, where an item's is its number.</summary>
    private const char Group = 'g';

    public string Id   => "items";
    public string Name => ShellText.NavItemBrowser;
    public string Icon => "item";
    public string Heading => ShellText.NavGroupAssets;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page)
        {
            if (page.StartsWith(Group))
                return int.TryParse(page.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var group) ? await GroupAsync(group, ct).ConfigureAwait(false) : throw new GoneException();
            var parts = page.Split('-');
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) throw new GoneException();
            return parts.Length > 1 && parts[1] == Talk ? await TalkAsync(id, ask.Show, ct).ConfigureAwait(false) : await ItemAsync(id, ct).ConfigureAwait(false);
        }
        if (ask.Find is { Length: > 1 } find)
            return Say.Listed(new(AppClock.UtcNow, [], Find: "pc", Empty: PhoneText.ItemsNone), await game.FindItemsAsync(find, ItemsOffered.Any, Found, ct).ConfigureAwait(false), m => Row(m.TypeId, m.Shown));

        // Nothing looked for yet: the market's groups, or what is kept at hand on the PC.
        var show = ask.Show == Quickbar ? Quickbar : Browse;
        List<ScreenSection> sections = [];
        if (show == Quickbar)
        {
            // ⚠️ The quickbar keeps an item's number only: a name there is a folder's.
            var kept  = await details.QuickbarAsync(ct).ConfigureAwait(false);
            var names = await game.TypeNamesAsync(ItemQuickbar.TypeIds(kept), ct).ConfigureAwait(false);
            sections = [new("", Rows(kept, names)), .. Folders(kept, names, "")];
        }
        else
        {
            sections.Add(new("", Within(await game.MarketGroupsAsync(ct).ConfigureAwait(false), null)));
        }
        return new(AppClock.UtcNow, Say.Filled(sections), Find: "pc", Show: show, Choices: [new(Browse, AssetsText.TabBrowse), new(Quickbar, AssetsText.TabQuickbar)], Empty: PhoneText.ItemsHello);
    }

    /// <summary>One group of the market's tree: the groups in it, then its items.</summary>
    private async Task<ScreenReply> GroupAsync(int id, CancellationToken ct)
    {
        var all = await game.MarketGroupsAsync(ct).ConfigureAwait(false);
        if (!all.TryGetValue(id, out var group)) throw new GoneException();
        var items = await game.ItemsInMarketGroupAsync(id, ct).ConfigureAwait(false);
        return new(AppClock.UtcNow, Say.Filled([new("", Within(all, id)), new("", [.. items.Select(i => Row(i.TypeId, i.Shown))])]), Title: NameOf(group), Empty: PhoneText.ItemsNone);
    }

    private static List<ScreenRow> Within(Dictionary<int, SdeMarketGroup> all, int? parent) =>
        [.. all.Values.Where(g => g.ParentGroupId == parent).Select(g => (Name: NameOf(g), g.MarketGroupId)).OrderBy(g => g.Name, StringComparer.CurrentCulture)
            .Select(g => new ScreenRow(g.Name, Opens: string.Create(CultureInfo.InvariantCulture, $"items/{Group}{g.MarketGroupId}")))];

    private static string NameOf(SdeMarketGroup g) =>
        g.Name.Length > 0 ? SdeNames.MarketGroup(g.MarketGroupId, g.Name) : string.Format(AssetsText.FallbackGroupName, g.MarketGroupId);

    private static ScreenRow Row(int type, string name, string? about = null, string? value = null) =>
        new(name, about, value, Picture: Say.Type(type), Opens: string.Create(CultureInfo.InvariantCulture, $"items/{type}"));

    private static List<ScreenRow> Rows(IEnumerable<QuickbarEntry> entries, Dictionary<int, string> names) =>
        [.. entries.Where(e => e.TypeId is not null).Select(e => Row(e.TypeId!.Value, SdeNames.Type(e.TypeId.Value, names.GetValueOrDefault(e.TypeId.Value, $"#{e.TypeId}"))))
            .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)];

    private static IEnumerable<ScreenSection> Folders(IEnumerable<QuickbarEntry> entries, Dictionary<int, string> names, string inside)
    {
        foreach (var folder in entries.Where(e => e.IsFolder).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var name = inside + folder.Name;
            yield return new(name, Rows(folder.Children ?? [], names));
            foreach (var within in Folders(folder.Children ?? [], names, name + " › ")) yield return within;
        }
    }

    // ── One item ─────────────────────────────────────────────────────────────

    private async Task<ScreenReply> ItemAsync(int id, CancellationToken ct)
    {
        var item = await details.GetAsync(id, ct).ConfigureAwait(false) ?? throw new GoneException();
        var type = item.Type;
        var all  = await sources.ListAsync(ct).ConfigureAwait(false);
        var (orders, places) = await details.OrdersAsync([.. all.Select(s => s.Id)], id, ct).ConfigureAwait(false);
        var mine = assets.OfType(id, true, ct);
        var text = await SdeTexts.GetAsync(SdeTextKind.TypeDescription, id, type.Description, ct).ConfigureAwait(false);

        List<ScreenRow> worth = [];
        void Worth(string name, double? isk, string? under = null) { if (isk is > 0 and { } v) worth.Add(new(name, Value: IskText.Short(v), Under: under)); }
        Worth(AssetsText.GroupMarketValue, item.MarketValue, MarketPriceType.Label(item.MarketPriceType));
        Worth(AssetsText.AssetColBuildCost, (double?)(item.BuildCost ?? item.CopyRunCost), item.BuildCost is null ? PhoneText.ItemsARun : null);
        Worth(AssetsText.GroupReprocessedValue, item.ReprocessValue);

        List<ScreenSection?> sections =
        [
            new("", worth, "figures"),
            new("", [new(CommunityText.TabCommunity, PhoneText.ItemsTalk, await CountAsync(id, ct).ConfigureAwait(false) is > 0 and { } said ? $"{said:N0}" : null,
                Opens: string.Create(CultureInfo.InvariantCulture, $"items/{id}-{Talk}"))]),
            Say.Text("", EveMailMarkup.ToPlainText(text)),
            Orders(AssetsText.MarketSellOrders, orders.Where(o => !o.IsBuyOrder).OrderBy(o => o.Price), places),
            Orders(AssetsText.MarketBuyOrders, orders.Where(o => o.IsBuyOrder).OrderByDescending(o => o.Price), places),
            Mine(mine),
            .. item.Industry.ProducedBy.Select(m => new ScreenSection(string.Format(PhoneText.ItemsMadeFrom, SdeNames.Type(m.BlueprintTypeId, m.Name ?? $"#{m.BlueprintTypeId}")), [.. m.Materials.Select(x => Of(x))])),
            new(PhoneText.ItemsReprocessed, [.. item.Industry.ReprocessedTo.Select(x => Of(x))]),
            Say.Facts("", (AssetsText.ColItemVolume, Say.Volume(type.Volume)), (AssetsText.TitleGroup, SdeNames.Group(type.GroupId, item.Group))),
        ];
        return new(AppClock.UtcNow, Say.Filled(sections), Title: SdeNames.Type(id, type.Name));
    }

    private static ScreenRow Of(ItemAmount x) => Row(x.TypeId, SdeNames.Type(x.TypeId, x.Name), value: $"× {x.Quantity:N0}");

    private static ScreenSection Orders(string title, IEnumerable<MarketRawOrder> orders, Dictionary<long, OrderPlace> places) =>
        new(title, [.. orders.Take(BestOrders).Select(o => new ScreenRow(IskText.Price(o.Price), places[o.LocationId].Shown(o.LocationId), $"× {o.VolumeRemain:N0}"))]);

    private static ScreenSection Mine(List<AssetOfType> stacks)
    {
        var places = stacks.GroupBy(s => (s.LocationId, s.Location)).Select(g => (g.Key.Location, Many: g.Sum(s => s.Quantity), Whose: g.Select(s => s.Owner).Distinct().ToList())).OrderByDescending(p => p.Many).ToList();
        return new(string.Format(PhoneText.ItemsYours, $"{stacks.Sum(s => s.Quantity):N0}"),
            [.. places.Take(MostPlaces).Select(p => new ScreenRow(AssetText.LocationLabel(p.Location), string.Join(", ", p.Whose), $"× {p.Many:N0}"))]);
    }

    // ── What others say ──────────────────────────────────────────────────────

    private static OnlineSubject About(int id) => new(OnlineSubject.Type, id);

    private async Task<int> CountAsync(int id, CancellationToken ct)
    {
        var there = await servers.SignedInAsync(ct).ConfigureAwait(false);
        return (await Task.WhenAll(there.Select(s => s.Community.CountAsync(About(id), ct))).ConfigureAwait(false)).Sum(c => c?.Comments ?? 0);
    }

    /// <summary>⚠️ Strangers' words: shown as they come and kept nowhere.</summary>
    private async Task<ScreenReply> TalkAsync(int id, string? show, CancellationToken ct)
    {
        var there = await servers.SignedInAsync(ct).ConfigureAwait(false);
        var name  = (await game.TypeNamesAsync([id], ct).ConfigureAwait(false)).GetValueOrDefault(id) is { } english ? SdeNames.Type(id, english) : null;
        if (there.Count == 0) return new(AppClock.UtcNow, [], Title: name, Empty: PhoneText.ItemsSignedOut);

        var on     = there.FirstOrDefault(s => s.Server.Address == show) ?? there[0];
        var answer = await on.Community.CommentsAsync(About(id), ct: ct).ConfigureAwait(false);
        var said   = answer.Value?.Comments ?? [];
        return new(AppClock.UtcNow, said.Count == 0 ? [] : [new("", [.. said.Select(c => new ScreenRow(c.Author.Name, c.Body, Reactions(c), Say.When(c.CreatedAt), c.Mine ? "mine" : null, Say.Portrait(c.Author.Id)))], "talk")],
            Title: name, Show: on.Server.Address, Choices: there.Count > 1 ? [.. there.Select(s => new ScreenChoice(s.Server.Address, s.Server.Name))] : null,
            Note: answer.Error, Empty: CommunityText.NoComments, AskAgain: 120, Write: new(CommunityText.CommentHint, CommunityText.PostComment, Post + on.Server.Address));
    }

    private static string? Reactions(OnlineComment c) => c.Reactions is { Count: > 0 } all ? string.Join(' ', all.Select(r => $"{r.Emoji} {r.Count:N0}")) : null;

    public async Task<ActReply> ActAsync(ActRequest act, CancellationToken ct)
    {
        if (!act.Action.StartsWith(Post, StringComparison.Ordinal) || act.Text is not { Length: > 0 } text
            || !int.TryParse(act.Row.Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)) throw new GoneException();
        var on = (await servers.SignedInAsync(ct).ConfigureAwait(false)).FirstOrDefault(s => s.Server.Address == act.Action[Post.Length..]) ?? throw new GoneException();
        var answer = await on.Community.PostCommentAsync(About(id), text, ct).ConfigureAwait(false);
        return answer.Ok ? new() : new(answer.Error, Failed: true);
    }
}
