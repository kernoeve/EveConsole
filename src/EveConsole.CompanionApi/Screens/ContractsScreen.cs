using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The contracts the user's characters and corporations are part of, what is on each, and where it stands.</summary>
public sealed class ContractsScreen(ContractsStore store, ContractNameResolver resolver, OwnerDirectory owners) : ICompanionScreen
{
    private const string Active = "active", All = "all", Everybody = "everybody";

    public string Id   => "contracts";
    public string Name => ShellText.NavContracts;
    public string Icon => "contract";
    public string Heading => ShellText.NavGroupMarket;

    private sealed record Known(List<ContractRecord> Contracts, Dictionary<int, List<ContractItem>> Items, IReadOnlyDictionary<int, string> Types,
        IReadOnlyDictionary<long, string> Parties, HashSet<long> Mine);

    private readonly Kept<Known> _known = new(TimeSpan.FromMinutes(1));

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        var (known, at) = await _known.GetAsync(LoadAsync, ask.Fresh, ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(known, at, page, ct).ConfigureAwait(false);

        var show = ask.Show is All or Everybody ? ask.Show : Active;
        var now  = AppClock.UtcNow;
        var rows = known.Contracts.Where(c => (show == Everybody || IsOf(c, known.Mine)) && (show == All || ContractWords.IsActive(c, now)));
        return Say.Listed(new(at, [], Show: show, Find: "here", Empty: MarketText.NoContractsStored,
            Choices: [new(Active, MarketText.FilterActive), new(All, MarketText.FilterAllContracts), new(Everybody, MarketText.ScopeAllOwners)]),
            rows.OrderByDescending(c => c.DateIssued), c => Row(c, known, now));
    }

    private async Task<Known> LoadAsync(CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        var (contracts, items) = await store.OwnedAsync(ct).ConfigureAwait(false);
        // One contract is stored once for each side of it that is ours: the row that knows the most stands for it.
        contracts = [.. contracts.GroupBy(c => c.ContractId).Select(g => g.OrderBy(c => OrderFulfilmentService.Settledness(c.Status)).First())];
        var types = (await store.ItemFactsAsync(items.Values.SelectMany(i => i), ct).ConfigureAwait(false)).TypeNames;
        return new(contracts, items, types,
            await resolver.ResolveAsync(contracts.SelectMany(c => new[] { c.IssuerId, c.AssigneeId ?? 0, c.AcceptorId ?? 0, c.IssuerCorporationId }).Where(id => id > 0).Distinct()).ConfigureAwait(false),
            [
                .. (await owners.CharactersAsync(ct).ConfigureAwait(false)).Select(c => c.Id),
                .. (await owners.CorporationsAsync(ct).ConfigureAwait(false)).Where(c => c.IsPersonal).Select(c => (long)c.Id),
            ]);
    }

    private static bool IsOf(ContractRecord c, HashSet<long> mine) => mine.Contains(ContractWords.From(c)) || mine.Contains(c.AssigneeId ?? 0) || mine.Contains(c.AcceptorId ?? 0);

    private static string? Tone(ContractRecord c) => c.Status switch
    {
        _ when ContractWords.IsExpired(c.Status, c.DateExpired) => "warn",
        "finished"             => "good",
        "rejected" or "failed" => "bad",
        "outstanding" or "in_progress" => null,
        _                      => "dim",
    };

    private static ScreenRow Row(ContractRecord c, Known known, DateTimeOffset now)
    {
        var (contents, type) = ContractWords.Contents(c, known.Items.GetValueOrDefault(c.ContractId) ?? [], known.Types);
        var isk  = c.Price > 0 ? c.Price : c.Reward;
        var from = ContractWords.Party(ContractWords.From(c), known.Parties);
        // Its price is what is looked for; how long it still has comes with it, and as a day when that is long.
        var left = c.Status == "outstanding" && c.DateExpired > now ? c.DateExpired - now : (TimeSpan?)null;
        return new(contents, Say.Lines(Say.Dots(ContractWords.TypeLabel(c.Type), ContractWords.EffectiveStatusLabel(c.Status, c.DateExpired)),
                c.AssigneeId is > 0 and { } to ? $"{from} → {ContractWords.Party(to, known.Parties)}" : from),
            isk > 0 ? IskText.Short(isk) : null, left is { } l ? string.Format(PhoneText.TimeLeft, EveConsole.Services.Pi.PiFormat.Duration(l)) : Say.When(c.DateIssued),
            Tone(c), type > 0 ? Say.Type(type) : null,
            Opens: string.Create(CultureInfo.InvariantCulture, $"contracts/{c.ContractId}"));
    }

    private async Task<ScreenReply> OneAsync(Known known, DateTimeOffset at, string page, CancellationToken ct)
    {
        var c      = known.Contracts.Find(x => x.ContractId.ToString(CultureInfo.InvariantCulture) == page) ?? throw new GoneException();
        var items  = known.Items.GetValueOrDefault(c.ContractId) ?? [];
        var values = (await store.ItemFactsAsync(items, ct).ConfigureAwait(false)).Values;
        var places = await resolver.ResolveLocationsAsync(new[] { c.StartLocationId ?? 0, c.EndLocationId ?? 0 }.Where(id => id > 0)).ConfigureAwait(false);

        ScreenSection Items(string title, bool included)
        {
            var rows = items.Where(i => i.IsIncluded == included)
                .Select(i => (Item: i, Name: ContractWords.ItemName(i.TypeId, known.Types), Worth: values.MarketUnit.GetValueOrDefault(i.TypeId) * i.Quantity))
                .OrderBy(i => i.Name, StringComparer.CurrentCulture).ToList();
            var all = rows.Sum(r => r.Worth);
            return new(rows.Count > 1 && all > 0 ? Say.Dots(title, IskText.Short(all)) : title,
            [
                .. rows.Select(r => new ScreenRow(r.Name, ContractWords.ItemNotes(r.Item) is { Length: > 0 } notes ? notes : null, $"× {r.Item.Quantity:N0}", r.Worth > 0 ? IskText.Short(r.Worth) : null,
                    Picture: Say.Type(r.Item.TypeId, ContractWords.IsCopy(r.Item) ? PrintKind.Copy : r.Item.RawQuantity == -1 ? PrintKind.Original : PrintKind.None))),
            ]);
        }
        static string? Isk(decimal value) => value > 0 ? $"{IskText.Short(value)} ISK" : null;
        string? Party(long? id) => id is > 0 ? ContractWords.Party(id.Value, known.Parties) : null;
        return new(at, Say.Filled(
        [
            Say.Facts("",
                (MarketText.ColType, ContractWords.TypeLabel(c.Type)), (MarketText.ColStatus, ContractWords.EffectiveStatusLabel(c.Status, c.DateExpired)),
                (MarketText.ColPrice, Isk(c.Price)), (MarketText.ColReward, Isk(c.Reward)), (MarketText.Collateral, Isk(c.Collateral)), (MarketText.Buyout, Isk(c.Buyout)),
                (MarketText.Volume, Say.Volume((double)c.Volume)),
                (MarketText.Issuer, Party(ContractWords.From(c))), (MarketText.Assignee, Party(c.AssigneeId)), (MarketText.Acceptor, Party(c.AcceptorId))),
            Say.Facts("", (MarketText.ColIssued, Say.When(c.DateIssued)), (MarketText.ColExpires, Moment(c.DateExpired)), (MarketText.Accepted, Moment(c.DateAccepted)), (MarketText.Completed, Moment(c.DateCompleted))),
            Say.Text(MarketText.ColLocation, c.StartLocationId is > 0 ? ContractWords.Place(c.StartLocationId, places) : null,
                c.Type == "courier" && c.EndLocationId is > 0 ? $"→ {ContractWords.Place(c.EndLocationId, places)}" : null),
            Items(MarketText.Offered, true), Items(MarketText.ItemRequested, false),
        ]), Title: ContractWords.Contents(c, items, known.Types).Text);
    }

    private static string? Moment(DateTimeOffset? at) => at is { } t ? Say.When(t) : null;
}
