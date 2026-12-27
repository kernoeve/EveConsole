using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>What there is in the wallets, where it came from and went, and the entries themselves; all of them together, and a page for each.</summary>
public sealed class WalletScreen(WalletLedger ledger, OwnerDirectory owners) : ICompanionScreen
{
    private const int Days = 30, Entries = 200;

    public string Id   => "wallet";
    public string Name => ShellText.NavWallet;
    public string Icon => "wallet";
    public string Heading => ShellText.NavGroupFinance;

    private sealed record Holder(string Type, long Id, string Name)
    {
        public (string, long) Owner => (Type, Id);
        public string Page    => string.Create(CultureInfo.InvariantCulture, $"{Type}-{Id}");
        public string Picture => Say.Owner(Id, Type == "corporation");
    }

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        // ⚠️ The user's own first, as the total has them: the corporations they only read are not their money.
        var corporations = await owners.CorporationsAsync(ct).ConfigureAwait(false);
        List<Holder> all =
        [
            .. (await owners.CharactersAsync(ct).ConfigureAwait(false)).Select(c => new Holder("character", c.Id, c.Name)),
            .. corporations.Where(c => c.IsPersonal).Select(c => new Holder("corporation", c.Id, c.Name)),
            .. corporations.Where(c => !c.IsPersonal).Select(c => new Holder("corporation", c.Id, c.Name)),
        ];
        var one   = ask.Page is null ? null : all.Find(h => h.Page == ask.Page) ?? throw new GoneException();
        var show  = ask.Show is "journal" or "market" ? ask.Show : "overview";
        var reply = new ScreenReply(AppClock.UtcNow, [], Title: one?.Name, Show: show, Find: show == "overview" ? null : "here", Empty: show == "overview" ? PhoneText.NoCharacters : PhoneText.WalletNone,
            Choices: [new("overview", FinanceText.TabOverview), new("journal", FinanceText.TabJournal), new("market", FinanceText.TabMarketTransactions)]);
        var since = AppClock.UtcNow.AddDays(-Days);
        switch (show)
        {
            case "journal":
                var journal = await ledger.JournalPageAsync(new(one?.Owner, since), "\"Date\" DESC, \"EsiId\" DESC", 1, Entries, ct).ConfigureAwait(false);
                return Say.Listed(reply with { Note = Older(journal.Total) }, journal.Entries, e => Entry(e, journal));
            case "market":
                var market = await ledger.TransactionPageAsync(new(one?.Owner, since), "\"Date\" DESC, \"TransactionId\" DESC", 1, Entries, ct).ConfigureAwait(false);
                return Say.Listed(reply with { Note = Older(market.Total) }, market.Entries, t => Trade(t, market));
        }

        var balance = await ledger.BalanceAsync(one?.Owner, ct).ConfigureAwait(false);
        var flows   = WalletCategorizer.Categorize(await ledger.TotalsByTypeAsync(one?.Owner, since, ct).ConfigureAwait(false));
        var income  = flows.Where(f => f.IsIncome).Sum(f => f.Amount);
        var expense = flows.Where(f => !f.IsIncome).Sum(f => f.Amount);
        return reply with
        {
            Note     = string.Format(PhoneText.LastDays, Days),
            Sections = Say.Filled(
            [
                new("", [new(FinanceText.ColBalance, Value: IskText.Short(balance)), new(FinanceText.Income, Value: IskText.Short(income)), new(FinanceText.Expenses, Value: IskText.Short(expense))], "figures"),
                one is { Type: "corporation" } corp ? await DivisionsAsync(corp.Id, ct).ConfigureAwait(false) : null,
                Shares(FinanceText.Income, flows.Where(f => f.IsIncome), income), Shares(FinanceText.Expenses, flows.Where(f => !f.IsIncome), expense),
                one is null ? new("", [.. await Task.WhenAll(all.Select(async h => new ScreenRow(h.Name, Value: IskText.Short(await ledger.BalanceAsync(h.Owner, ct).ConfigureAwait(false)), Picture: h.Picture, Opens: $"wallet/{h.Page}"))).ConfigureAwait(false)]) : null,
            ]),
        };
    }

    private static string Older(int total) => Say.Lines(string.Format(PhoneText.LastDays, Days), total > Entries ? string.Format(PhoneText.OnlyFirst, Entries, total) : null)!;

    private async Task<ScreenSection> DivisionsAsync(long corporation, CancellationToken ct)
    {
        var (names, balances) = await ledger.DivisionsAsync(corporation, ct).ConfigureAwait(false);
        return Say.Facts(FinanceText.TabDivisions, [.. balances.OrderBy(b => b.Key).Select(b => (Division(b.Key, names.GetValueOrDefault(b.Key)), (string?)IskText.Short(b.Value)))]);
    }

    private static string Division(int number, string? name) => !string.IsNullOrEmpty(name) ? name : number == 1 ? FinanceText.MasterWallet : string.Format(FinanceText.DivisionNumbered, number);

    private static ScreenSection Shares(string title, IEnumerable<WalletCategory> flows, decimal all) =>
        Say.Facts(title, [.. flows.OrderByDescending(f => f.Amount).Select(f => (f.Name, (string?)$"{IskText.Short(f.Amount)} · {f.Amount / all:P0}"))]);

    private static ScreenRow Entry(WalletJournalEntry e, WalletJournalPage page)
    {
        var owner    = page.OwnerNames.GetValueOrDefault(e.OwnerId);
        var division = e.Division is { } d ? Division(d, page.Divisions.GetValueOrDefault((e.OwnerId, d))) : null;
        return new(RefTypes.Label(e.RefType), Say.Lines(e.Description, Say.Dots(owner, division)), IskText.Short(e.Amount), Say.When(e.Date), Tone: e.Amount > 0 ? "good" : null,
            More: Say.Filled(
                Say.Facts("", (FinanceText.ColDate, Say.When(e.Date)), (FinanceText.ColAmount, $"{e.Amount:N2}"), (FinanceText.ColBalance, $"{e.Balance:N2}"), (FinanceText.ColOwner, owner), (FinanceText.ColDiv, division)),
                Say.Text("", e.Description, e.Reason)));
    }

    private static ScreenRow Trade(WalletTransaction t, WalletTransactionPage page)
    {
        var owner = page.OwnerNames.GetValueOrDefault(t.OwnerId);
        var place = page.PlaceNames.TryGetValue(t.LocationId, out var name) ? name : null;
        var side  = t.IsBuy ? FinanceText.DirBuy : FinanceText.DirSell;
        var total = t.UnitPrice * t.Quantity;
        return new($"{t.Quantity:N0} × {page.TypeNames.GetValueOrDefault(t.TypeId) ?? string.Format(CommonText.TypeNumbered, t.TypeId)}", Say.Lines(Say.Dots(side, owner), place), IskText.Short(total), Say.When(t.Date),
            Tone: t.IsBuy ? null : "good", Picture: Say.Type(t.TypeId),
            More: Say.Filled(Say.Facts("",
                (FinanceText.ColDate, Say.When(t.Date)), (FinanceText.ColBuySell, side), (FinanceText.ColQty, $"{t.Quantity:N0}"), (FinanceText.ColUnitPrice, $"{t.UnitPrice:N2}"), (FinanceText.ColTotal, $"{total:N2}"),
                (FinanceText.ColOwner, owner), (FinanceText.ColDiv, t.Division is { } d ? Division(d, page.Divisions.GetValueOrDefault((t.OwnerId, d))) : null), (FinanceText.ColLocation, place))));
    }
}
