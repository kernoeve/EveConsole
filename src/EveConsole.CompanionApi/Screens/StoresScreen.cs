using System.Globalization;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;

namespace EveConsole.Companion;

/// <summary>The user's stores: what each has on order, and what has been going on in it.</summary>
public sealed class StoresScreen(StoreDirectory stores) : ICompanionScreen
{
    private const int Most = 100;
    private const string Overview = "overview", Mail = "mail", Web = "web";

    public string Id   => "stores";
    public string Name => ShellText.NavStores;
    public string Icon => "store";
    public string Heading => ShellText.NavGroupMarket;

    public async Task<ScreenReply> ShowAsync(ScreenAsk ask, CancellationToken ct)
    {
        await SdeNames.EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (ask.Page is { } page) return await OneAsync(page, ask.Show, ct).ConfigureAwait(false);

        var all = new List<StoreDetails>();
        foreach (var s in await stores.ListAsync(ct).ConfigureAwait(false))
            if (await stores.DetailsAsync(s.Id, ct).ConfigureAwait(false) is { } details) all.Add(details);
        return Say.Listed(new(AppClock.UtcNow, [], Empty: PhoneText.StoresNone), all, d => new(StoreWords.Name(d.Store), Say.Lines(StoreWords.State(d.Store), d.Store.CharacterName),
            $"{d.Ever.Active:N0}", SalesText.ActiveOrders, Tone: d.WebEvents.Exists(StoreWords.IsHeld) ? "warn" : null, Picture: d.Store.CharacterId > 0 ? Say.Portrait(d.Store.CharacterId) : null,
            Opens: string.Create(CultureInfo.InvariantCulture, $"stores/{d.Store.Id}")));
    }

    private async Task<ScreenReply> OneAsync(string page, string? asked, CancellationToken ct)
    {
        if (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || await stores.DetailsAsync(id, ct).ConfigureAwait(false) is not { } d) throw new GoneException();
        var show   = asked is Mail or Web ? asked : Overview;
        var screen = new ScreenReply(AppClock.UtcNow, [], Title: StoreWords.Name(d.Store), Show: show, Empty: PhoneText.StoreQuiet,
            Choices: [new(Overview, SalesText.TabOverview), new(Mail, SalesText.TabEveMail), new(Web, SalesText.TabWebSite)]);
        string Item(int type) => SdeNames.Type(type, d.TypeNames.GetValueOrDefault(type) ?? string.Format(SalesText.TypeNumbered, type));
        switch (show)
        {
            case Mail:
                return Say.Listed(screen with { Find = "here" }, d.Mails.Take(Most), m => new(m.Subject.Length > 0 ? m.Subject : m.Command, Say.Lines(Say.Dots(StoreWords.Direction(m), StoreWords.Party(m)), m.Detail), m.OrderRef, Say.When(m.At),
                    Tone: StoreWords.IsProblem(m) ? "bad" : null, Picture: Say.Portrait(m.PartyId), More: Say.Filled(Say.Text("", StoreMailService.Strip(m.Body).Trim()), Say.Facts("", (SalesText.ColCommand, m.Command), (SalesText.ColOutcome, m.Outcome), (SalesText.ColOrder, m.OrderRef)))));
            case Web:
                return Say.Listed(screen with { Find = "here" }, d.WebEvents.Take(Most), e => new(Say.Dots(StoreWords.Kind(e), StoreWords.Buyer(e)),
                    Say.Lines([.. (d.WebEventItems.GetValueOrDefault(e.Id) ?? []).Select(i => $"{i.Units:N0} × {Item(i.TypeId)}"), e.Detail]), StoreWords.Outcome(e), Say.When(e.ReceivedAt),
                    Tone: StoreWords.IsHeld(e) ? "warn" : StoreWords.IsProblem(e) ? "bad" : e.Kind == "visit" ? "dim" : null, Picture: e.BuyerId > 0 ? Say.Portrait(e.BuyerId) : null));
        }

        static ScreenRow Figure(string name, int ever, int lately) => new(name, Value: $"{ever:N0}", Under: string.Format(PhoneText.StoreLately, lately));
        return screen with
        {
            Sections = Say.Filled(
                Say.Facts("", (SalesText.ColStatus, StoreWords.State(d.Store)), (SalesText.EveMailbox, d.Store.CharacterName)),
                new("",
                [
                    Figure(SalesText.ActiveOrders, d.Ever.Active, d.Last48h.Active), Figure(SalesText.Completed, d.Ever.Completed, d.Last48h.Completed), Figure(SalesText.Cancelled, d.Ever.Cancelled, d.Last48h.Cancelled),
                    Figure(SalesText.Inquiries, d.Ever.Inquiries, d.Last48h.Inquiries), Figure(SalesText.StatVisits, d.Ever.Visits, d.Last48h.Visits), Figure(SalesText.StatVisitors, d.Ever.Visitors, d.Last48h.Visitors),
                ], "figures"),
                new(SalesText.ActiveOrders,
                [
                    .. d.Orders.Where(o => o.Status == "pending").OrderByDescending(o => o.CreatedAt).Take(Most).Select(o => new ScreenRow($"{o.Units:N0} × {Item(o.TypeId)}", Say.Dots(o.Buyer, o.OrderRef), IskText.Short(o.PurchasePrice), o.EstimatedDate, Picture: Say.Type(o.TypeId))),
                ])),
        };
    }
}
