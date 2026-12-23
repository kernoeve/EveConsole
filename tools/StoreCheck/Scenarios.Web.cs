using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services.WebStore;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

// ─────────────────────────────────────────────────────────────────────────────
//  The web channel: what the site is told, what buyers did there and what became of it, the
//  owner's decisions, the banner, a new site database, and each way a call goes wrong.
// ─────────────────────────────────────────────────────────────────────────────

sealed partial class Scenarios
{
    private static SiteEventDto Order(string webId, long buyer, string name, params SiteOrderLineDto[] lines) => new()
    {
        Kind = "order", WebOrderId = webId, Lines = [.. lines], MailUpdates = true,
        Buyer = new SiteBuyerDto { Id = buyer, Name = name, CorporationId = buyer == FakeWorld.ZuluId ? FakeWorld.OtherCorp : FakeWorld.CorpId },
    };

    private static SiteEventDto Offer(string webId, long buyer, string name, params SiteOrderLineDto[] lines)
    {
        var e = Order(webId, buyer, name, lines);
        e.Side = StorePosting.Buy;
        e.ExpectedDate = "2027-01-15 ";
        return e;
    }

    private static SiteOrderLineDto Line(int type, long units, double price, int? posting = null) =>
        new() { TypeId = type, Units = units, UnitPrice = price, PostingId = posting };

    private async Task WebAsync()
    {
        // ── The first call: what the site is given ────────────────────────────
        var seqs = new Dictionary<string, long>
        {
            ["booked"]  = Site.Raise(Order("w-1", FakeWorld.BravoId, "Pilot Bravo", Line(FakeWorld.Hull, 2, HullPrice, _sellPosting))),
            ["stranger"] = Site.Raise(Order("w-2", FakeWorld.ZuluId, "Trader Zulu", Line(FakeWorld.Hull, 1, HullPrice))),
            ["cheap"]   = Site.Raise(Order("w-3", FakeWorld.BravoId, "Pilot Bravo", Line(FakeWorld.Part, 5, PartPrice / 2))),
            ["unlisted"] = Site.Raise(Order("w-4", FakeWorld.BravoId, "Pilot Bravo", Line(FakeWorld.Ore, 1, 10))),
            ["empty"]   = Site.Raise(Order("w-5", FakeWorld.BravoId, "Pilot Bravo")),
            ["visit"]   = Site.Raise(new SiteEventDto { Kind = "visit", AwayMinutes = 90, Buyer = new SiteBuyerDto { Id = FakeWorld.BravoId, Name = "Pilot Bravo" } }),
            ["odd"]     = Site.Raise(new SiteEventDto { Kind = "refund", Buyer = new SiteBuyerDto { Id = FakeWorld.BravoId, Name = "Pilot Bravo" } }),
            ["offer"]   = Site.Raise(Offer("w-8", FakeWorld.CharlieId, "Pilot Charlie", Line(FakeWorld.MinA, 1_000, MineralBuy))),
            ["nobody"]  = Site.Raise(Order("w-9", 0, "", Line(FakeWorld.Hull, 1, HullPrice))),
            ["zero"]    = Site.Raise(Order("w-10", FakeWorld.BravoId, "Pilot Bravo", Line(FakeWorld.Part, 0, PartPrice))),
            ["unpriced"] = Site.Raise(Order("w-11", FakeWorld.BravoId, "Pilot Bravo", Line(FakeWorld.Part, 1, 0))),
        };

        var line = await _sync.SyncStoreNowAsync(_storeId);
        Check.Equal(string.Format(SalesText.WebSyncNowBooked, 2, seqs.Count), line, "the first sync's line");

        var first = Site.Requests.FirstOrDefault();
        if (!Check.That(first is not null, "the site was never called")) return;
        Check.Equal("Made-Up Emporium", first!.Store.Name, "the store's name on the site");
        Check.Equal("en", first.Store.Language, "the store's language");
        Check.Equal("list", first.Store.SenderPolicy, "the sender policy");
        Check.Equal("Made-up goods, made-up prices.", first.Store.Blurb, "the blurb");
        Check.That(first.Store.Allowed.Any(a => a.Id == FakeWorld.BravoId && a.Kind == "character")
                && first.Store.Allowed.Any(a => a.Id == FakeWorld.AllianceId && a.Kind == "alliance"),
            $"the allow-list sent: {string.Join(", ", first.Store.Allowed.Select(a => $"{a.Kind} {a.Id}"))}");
        Check.That(first.Store.MailUpdates, "the site is not told the store mails its buyers");
        Check.Equal(FakeWorld.AlphaId, first.Store.BuyAssignee?.Id ?? 0, "who contracts for the Buy listing");
        Check.That(first.Store.BuyLocations?.Any(p => p.Id == FakeWorld.Hub) == true, "the hub is not among the places offers are taken");
        Check.Equal(2, first.Store.Theme.Themes.Count, "themes a buyer may pick");
        Check.Equal(2, first.Listings.Count, "listings on the site");
        var sell = first.Listings.FirstOrDefault(l => l.Side == StorePosting.Sell);
        var buy  = first.Listings.FirstOrDefault(l => l.Side == StorePosting.Buy);
        double? Price(ListingDto? l, int type) => l?.Catalogue.Sections.SelectMany(s => s.Items).FirstOrDefault(i => i.TypeId == type)?.UnitPrice;
        Check.Equal<double?>(HullPrice, Price(sell, FakeWorld.Hull), "the hull's price on the Sell listing (the hub's best sell)");
        // The market poll keeps the made-up world's own book for the part too: its best sell, whichever that is.
        double partBest;
        await using (var db = await Ui.Db.CreateDbContextAsync())
            partBest = (await db.MarketRawOrders.AsNoTracking()
                .Where(o => o.TypeId == FakeWorld.Part && o.LocationId == FakeWorld.Hub && !o.IsBuyOrder).Select(o => o.Price).ToListAsync()).Min();
        Check.Equal<double?>(partBest, Price(sell, FakeWorld.Part), "the part's price on the Sell listing (the hub's best sell)");
        Check.Equal<double?>(MineralBuy, Price(buy, FakeWorld.MinA), "the mineral's price on the Buy listing (the hub's best buy)");
        Check.That(sell?.Catalogue.Hash.Length > 0, "the Sell listing's catalogue has no hash");
        Check.Equal("Wanted", buy?.Title, "the Buy listing's title");

        var store = await StoreRowAsync();
        Check.Equal(Site.Generation, store.WebGeneration, "the site's database recorded");
        Check.Equal("0.3.0", store.WebSiteVersion, "the site's version recorded");
        Check.Equal(seqs.Values.Max(), store.WebCursor, "the cursor after every event");
        Check.Equal("", store.WebLastError, "an error after a clean sync");

        // ── What each event became ───────────────────────────────────────────
        var events = (await EventsAsync()).ToDictionary(e => e.Seq);
        string OutcomeOf(string key) => events.TryGetValue(seqs[key], out var e) ? e.Outcome : "(none)";
        string DetailOf(string key) => events.TryGetValue(seqs[key], out var e) ? e.Detail : "";
        Check.Equal("booked", OutcomeOf("booked"), "Pilot Bravo's order for two hulls");
        Check.Equal("review", OutcomeOf("stranger"), "an order from someone not on the list");
        Check.Has(DetailOf("stranger"), "Trader Zulu", "why the stranger's order waits");
        Check.Equal("review", OutcomeOf("cheap"), "an order at half the posted price");
        Check.Equal("rejected", OutcomeOf("unlisted"), "an order for an item not on the price list");
        Check.Has(DetailOf("unlisted"), FakeWorld.Ore.ToString(), "the reason names the item");
        Check.Equal("rejected", OutcomeOf("empty"), "an order with no lines");
        Check.Equal(StoreText.WebNoLines, DetailOf("empty"), "why an empty order is turned down");
        Check.Equal("noted", OutcomeOf("visit"), "a visit");
        Check.Equal("rejected", OutcomeOf("odd"), "an event of a kind the app does not know");
        Check.Equal("booked", OutcomeOf("offer"), "Pilot Charlie's offer, allowed through the alliance");
        Check.Equal("rejected", OutcomeOf("nobody"), "an order with no buyer");
        Check.Equal(StoreText.WebNoBuyer, DetailOf("nobody"), "why an order with no buyer is turned down");
        Check.Equal("rejected", OutcomeOf("zero"), "an order for no units");
        Check.Equal("review", OutcomeOf("unpriced"), "an order line with no price");

        var orders = await OrdersAsync();
        var hulls = orders.FirstOrDefault(o => o.WebOrderId == "w-1");
        Check.That(hulls is { BuyerId: FakeWorld.BravoId, Units: 2, Status: "pending", Side: StorePosting.Sell }
                   && Math.Abs(hulls.PurchasePrice - 2 * HullPrice) < 0.01 && hulls.OrderRef.Length > 0 && hulls.ContractToId == FakeWorld.BravoId,
            $"Pilot Bravo's order is not two hulls at the posted price, pending: {Describe(hulls)}");
        Check.Equal(hulls?.OrderRef, events.GetValueOrDefault(seqs["booked"])?.OrderRef, "the booked event names its order");
        var offer = orders.FirstOrDefault(o => o.WebOrderId == "w-8");
        Check.That(offer is { Side: StorePosting.Buy, Units: 1_000, BuyerId: FakeWorld.CharlieId, ContractToId: 0, EstimatedDate: "2027-01-15" }
                   && Math.Abs(offer.PurchasePrice - 1_000 * MineralBuy) < 0.01,
            $"Pilot Charlie's offer is not a buy of 1,000 at the posted price with the seller's date: {Describe(offer)}");

        // The follow-up call carried the booked orders back, and told the site what waits and why.
        var last = Site.Last!;
        Check.That(Site.Orders.ContainsKey(hulls?.Id ?? -1) && Site.Orders.ContainsKey(offer?.Id ?? -1),
            $"the site holds {Site.Orders.Count} order row(s), not the two booked");
        Check.Equal("web", Site.Orders.GetValueOrDefault(hulls?.Id ?? -1)?.Channel, "the booked order's channel on the site");
        Check.Equal("Testhull", Site.Orders.GetValueOrDefault(hulls?.Id ?? -1)?.TypeName, "the booked order's item on the site");
        var held = last.WebOrders.ToDictionary(w => w.WebOrderId);
        Check.Equal("review", held.GetValueOrDefault("w-2")?.State, "the site's word on the stranger's order");
        Check.Equal("rejected", held.GetValueOrDefault("w-4")?.State, "the site's word on the unlisted item");
        Check.That(held.GetValueOrDefault("w-4")?.Reason.Length > 0, "the buyer is not told why w-4 was turned down");
        Check.That(!held.ContainsKey("w-1"), "a booked order is still listed as held");

        // A quiet call: nothing new.
        var quiet = await _sync.SyncStoreNowAsync(_storeId);
        Check.Equal(string.Format(SalesText.WebSyncNowDone, 0, 0, Site.Sessions), quiet, "a sync with nothing new");

        await CancelsAsync(orders);
        await DecisionsAsync();
        await LimitAsync();
        await BannerAsync();
        await GenerationAsync();
        await ScreenAndLoopAsync();
    }

    private static string Describe(TrackedOrder? o) => o is null ? "(no order)"
        : $"{o.Units} of {o.TypeId} for {o.BuyerId}, {o.PurchasePrice:0.##}, {o.Status}, {o.Side}, to {o.ContractToId}, date '{o.EstimatedDate}', ref '{o.OrderRef}'";

    // ── Cancellations from the site ──────────────────────────────────────────

    private async Task CancelsAsync(List<TrackedOrder> orders)
    {
        var hulls = orders.First(o => o.WebOrderId == "w-1");
        var offer = orders.First(o => o.WebOrderId == "w-8");
        SiteEventDto Cancel(long buyer, string webId, int? orderId, string reason = "") => new()
        {
            Kind = "cancel", WebOrderId = webId, OrderId = orderId, Reason = reason,
            Buyer = new SiteBuyerDto { Id = buyer, Name = buyer == FakeWorld.ZuluId ? "Trader Zulu" : "Pilot Bravo", CorporationId = buyer == FakeWorld.ZuluId ? FakeWorld.OtherCorp : FakeWorld.CorpId },
        };
        var mine     = Site.Raise(Cancel(FakeWorld.BravoId, "w-1", hulls.Id, "changed my mind"));
        var held     = Site.Raise(Cancel(FakeWorld.ZuluId, "w-2", null));
        var theirs   = Site.Raise(Cancel(FakeWorld.ZuluId, "w-8", offer.Id));
        var unknown  = Site.Raise(Cancel(FakeWorld.BravoId, "w-nope", null));
        var again    = Site.Raise(Cancel(FakeWorld.BravoId, "w-1", hulls.Id));
        await _sync.SyncStoreNowAsync(_storeId);

        var events = (await EventsAsync()).ToDictionary(e => e.Seq);
        Check.Equal("applied", events.GetValueOrDefault(mine)?.Outcome, "Pilot Bravo cancelling his own order");
        Check.Has(events.GetValueOrDefault(mine)?.Detail, "changed my mind", "the cancellation's reason in its detail");
        Check.Equal("canceled", (await OrdersAsync()).First(o => o.Id == hulls.Id).Status, "the cancelled order's status");
        Check.Equal("applied", events.GetValueOrDefault(held)?.Outcome, "withdrawing an order still held");
        Check.Equal(SalesText.WebSyncWithdrawn, events.GetValueOrDefault(held)?.Detail, "what withdrawing a held order says");
        var withdrawn = (await EventsAsync()).First(e => e.WebOrderId == "w-2" && e.Kind == "order");
        Check.Equal("rejected", withdrawn.Outcome, "the withdrawn order's own row");
        Check.Equal(StoreText.WebWithdrawn, withdrawn.Detail, "the withdrawn order's reason for the buyer");
        Check.Equal("rejected", events.GetValueOrDefault(theirs)?.Outcome, "cancelling someone else's order");
        Check.Equal(SalesText.WebSyncNotTheirs, events.GetValueOrDefault(theirs)?.Detail, "why someone else's order is not cancelled");
        Check.Equal(SalesText.WebSyncNoOrderMatches, events.GetValueOrDefault(unknown)?.Detail, "cancelling an order nobody placed");
        Check.Equal(SalesText.WebSyncNothingOpen, events.GetValueOrDefault(again)?.Detail, "cancelling an order already cancelled");
        Check.Equal("pending", (await OrdersAsync()).First(o => o.Id == offer.Id).Status, "the offer after a stranger tried to cancel it");
    }

    // ── The owner's decisions, from the Stores screen ────────────────────────

    private async Task DecisionsAsync()
    {
        var declineSeq = Site.Raise(Order("w-12", FakeWorld.ZuluId, "Trader Zulu", Line(FakeWorld.Part, 1, PartPrice)));
        await _sync.SyncStoreNowAsync(_storeId);

        var vm = _vm;
        await Ui.Wait(vm.LoadAsync(), "reading the store again");
        vm.SelectedStore = vm.Stores.First(s => s.Id == _storeId);
        await Ui.Settle(400);
        var events = await EventsAsync();
        var cheap   = events.First(e => e.WebOrderId == "w-3" && e.Kind == "order");
        var decline = events.First(e => e.Seq == declineSeq);
        var visit   = events.First(e => e.Kind == "visit");
        if (!await Ui.Expect(() => vm.WebEvents.Any(r => r.Id == cheap.Id) && vm.WebEvents.Any(r => r.Id == decline.Id),
                             $"the screen lists {vm.WebEvents.Count} web event(s), not the two held"))
            return;

        await Ui.Wait(vm.ApproveWebEventAsync(vm.WebEvents.First(r => r.Id == cheap.Id)), "approving the order at half price");
        var booked = (await OrdersAsync()).FirstOrDefault(o => o.WebOrderId == "w-3");
        Check.That(booked is { Units: 5 } && Math.Abs(booked.PurchasePrice - 5 * PartPrice / 2) < 0.01,
            $"the approved order is not five parts at the buyer's price: {Describe(booked)}");
        Check.Equal(string.Format(SalesText.WebSyncBookedAs, booked?.OrderRef), vm.Status, "what approving says");
        Check.Equal("booked", (await EventsAsync()).First(e => e.Id == cheap.Id).Outcome, "the approved event");

        await Ui.Wait(vm.DeclineWebEventAsync(vm.WebEvents.First(r => r.Id == decline.Id)), "declining the stranger's order");
        var declined = (await EventsAsync()).First(e => e.Id == decline.Id);
        Check.Equal("rejected", declined.Outcome, "the declined event");
        Check.Equal(StoreText.WebDeclined, declined.Detail, "the declined order's reason for the buyer");
        Check.Equal(SalesText.WebSyncDeclined, vm.Status, "what declining says");

        Check.Equal(SalesText.WebSyncAlreadyBooked, await _sync.ApproveAsync(cheap.Id), "approving an order already booked");
        Check.Equal(SalesText.WebSyncOnlyOrders, await _sync.ApproveAsync(visit.Id), "approving a visit");
        Check.Equal(SalesText.WebSyncEventGone, await _sync.ApproveAsync(-1), "approving an event that does not exist");
        Check.Equal(SalesText.WebSyncRejectBooked, await _sync.RejectAsync(cheap.Id), "declining an order already booked");
        Check.Equal(SalesText.WebSyncEventGone, await _sync.RejectAsync(-1), "declining an event that does not exist");
        Check.Equal(SalesText.WebSyncDeclined, await _sync.RejectAsync(decline.Id, "  Not today.  "), "declining with the owner's own words");
        Check.Equal("Not today.", (await EventsAsync()).First(e => e.Id == decline.Id).Detail, "the owner's own reason, as typed");
    }

    // ── The store's purchase limit ───────────────────────────────────────────

    private async Task LimitAsync()
    {
        await UpdateStoreAsync(s => { s.LimitEnabled = true; s.LimitUnits = 3; s.LimitScope = "type"; s.LimitPeriod = "all"; });
        var over = Site.Raise(Order("w-13", FakeWorld.BravoId, "Pilot Bravo", Line(FakeWorld.Part, 4, PartPrice)));
        var under = Site.Raise(Order("w-14", FakeWorld.BravoId, "Pilot Bravo", Line(FakeWorld.Hull, 1, HullPrice)));
        await _sync.SyncStoreNowAsync(_storeId);
        var events = (await EventsAsync()).ToDictionary(e => e.Seq);
        Check.Equal("review", events.GetValueOrDefault(over)?.Outcome, "four parts over a limit of three (five already bought)");
        Check.That(events.GetValueOrDefault(over)?.Detail.Length > 0, "the limit's reason is empty");
        Check.Equal("booked", events.GetValueOrDefault(under)?.Outcome, "one hull within the limit");
        Check.That(Site.Last!.Store.Limit is { Units: 3, Scope: "type", Period: "all" }, "the site is not told the limit");
        await UpdateStoreAsync(s => s.LimitEnabled = false);
    }

    // ── The banner ───────────────────────────────────────────────────────────

    private async Task BannerAsync()
    {
        var vm = _vm;
        // A picture too wide for the site, so it is scaled before it is kept.
        using var bitmap = new SKBitmap(3600, 600);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(20, 40, 80));
            using var paint = new SKPaint { Color = new SKColor(220, 180, 40) };
            canvas.DrawRect(100, 100, 3400, 400, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        await Ui.Wait(vm.SetWebBannerAsync(data.ToArray(), "made-up-banner.png"), "setting a banner");
        Check.That(vm.HasWebBanner, $"no banner after setting one: {vm.Status}");
        Check.Has(vm.WebBannerText, "made-up-banner.png", "the banner's description");

        await _sync.SyncStoreNowAsync(_storeId);
        string kept;
        await using (var db = await Ui.Db.CreateDbContextAsync())
            kept = (await db.StoreWebAssets.AsNoTracking().FirstAsync(a => a.StoreId == _storeId)).Sha256;
        Check.Equal(kept, Site.Banner?.Sha256, "the banner the site was sent");
        Check.Equal(kept, Site.Last!.Store.Banner?.Sha256, "the banner the sync names");

        // Sent once: the next call names it and sends nothing.
        var uploads = web.Seen.Count(s => s.Route == "api/sync/banner");
        await _sync.SyncStoreNowAsync(_storeId);
        Check.Equal(uploads, web.Seen.Count(s => s.Route == "api/sync/banner"), "banner uploads after the site has it");

        await Ui.Wait(vm.RemoveWebBannerCommand.Execute().ToTask(), "removing the banner");
        Check.That(!vm.HasWebBanner, "the banner is still shown after Remove");
        Check.Equal(SalesText.BannerRemoved, vm.Status, "what removing the banner says");
        await _sync.SyncStoreNowAsync(_storeId);
        Check.That(Site.Last!.Store.Banner is null, "the site is still sent a banner after it was removed");

        await Ui.Wait(vm.SetWebBannerAsync([1, 2, 3, 4], "not-a-picture.png"), "setting something that is not a picture");
        Check.That(!vm.HasWebBanner, "bytes that are no picture became a banner");
        Check.Has(vm.Status, SalesText.BannerUnusable.Split('{')[0].Trim(), "what an unusable banner says");
        AppLog.ByDesign.Add(("a banner that is not a picture", e => e.Source == nameof(StoresViewModel) && e.Context == "SetWebBannerAsync"));
    }

    // ── A new site database, and a site that asks for everything again ───────

    private async Task GenerationAsync()
    {
        var withBuyers = (await OrdersAsync()).Count(o => o.BuyerId != 0);
        Site.Generation = "gen-made-up-2";
        await _sync.SyncStoreNowAsync(_storeId);
        Check.Equal("gen-made-up-2", (await StoreRowAsync()).WebGeneration, "the new site database recorded");
        Check.Equal(withBuyers, Site.Orders.Count, "order rows the new site database holds after the resend");

        Site.NeedsFullOrders = true;
        var before = Site.Requests.Count;
        await _sync.SyncStoreNowAsync(_storeId);
        var resent = Site.Requests.Skip(before).Sum(r => r.Orders.Count);
        Check.Equal(withBuyers, resent, "order rows sent again when the site asks for them all");
    }

    // ── The screen's button, and the loop's own pass ─────────────────────────

    private async Task ScreenAndLoopAsync()
    {
        var vm = _vm;
        await Ui.Wait(vm.SyncWebNowCommand.Execute().ToTask(), "Sync now");
        Check.Equal(string.Format(SalesText.WebSyncNowDone, 0, 0, Site.Sessions), vm.Status, "what Sync now says");
        Check.Has(vm.WebStatusText, "0.3.0", "the screen's line about the site");

        _sync.Nudge();
        await _sync.RunOnceAsync();
        Check.Equal(string.Format(SalesText.WebSyncSessions, 1, Site.Sessions), _sync.StatusText, "the loop's line after a pass");
        Check.That(_sync.NextRunAt > DateTimeOffset.UtcNow, "the loop has no next run");
        // Not due again yet: a pass without a nudge leaves the site alone.
        var calls = Site.Requests.Count;
        await _sync.RunOnceAsync();
        Check.Equal(calls, Site.Requests.Count, "calls to the site from a pass before it is due");
    }

    // ── When the call goes wrong ─────────────────────────────────────────────

    private async Task WebFaultsAsync()
    {
        async Task Expect(string expected, string what, bool prefix = false)
        {
            var line = await _sync.SyncStoreNowAsync(_storeId);
            if (prefix) Check.Has(line, expected, what); else Check.Equal(expected, line, what);
            Check.Equal(line, (await StoreRowAsync()).WebLastError, $"{what}: the error kept on the store");
        }
        static string Lead(string format) => format.Split('{')[0].Trim();

        var secret = Site.Secret;
        Site.Secret = "a-different-made-up-secret";
        await Expect(SalesText.WebSyncBadSignature, "a secret the site does not share");
        Site.Secret = secret;

        web.Arm("api/sync", null, () => FakeResponse.Text("Not Found", status: 404));
        await Expect(SalesText.WebSyncNoEndpoint, "a site with no sync endpoint");
        web.Arm("api/sync", null, () => FakeBackends.Protocol(new { protocol = 2 }, 409));
        await Expect(string.Format(SalesText.WebSyncProtocolUpdateApp, 2, WebStoreProtocol.Version), "a site a protocol ahead");
        web.Arm("api/sync", null, () => FakeResponse.Text("upgrade", status: 426));
        await Expect(SalesText.WebSyncProtocolDisagree, "a site that disagrees without saying how");
        web.Arm("api/sync", null, () => FakeBackends.Protocol(new { error = "made-up outage" }, 500));
        await Expect(string.Format(SalesText.WebSyncAnsweredWhy, 500, "Internal Server Error", "made-up outage"), "a 500 that says why");
        web.Arm("api/sync", null, () => FakeResponse.Text("<html>busy</html>", "text/html", 503));
        await Expect(string.Format(SalesText.WebSyncAnswered, 503, "Service Unavailable"), "a 503 page");
        web.Arm("api/sync", null, () => FakeResponse.Text("{ not json", "application/json"));
        await Expect(Lead(SalesText.WebSyncUnreadable), "a reply that is not JSON", prefix: true);
        web.Arm("api/sync", null, () => FakeResponse.Text("null", "application/json"));
        await Expect(SalesText.WebSyncEmptyReply, "an empty reply");
        Site.Protocol = 0;
        await Expect(string.Format(SalesText.WebSyncProtocolUpdateSite, 0, WebStoreProtocol.Version), "a site a protocol behind");
        Site.Protocol = WebStoreProtocol.Version;

        // The banner's own call, refused.
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.StoreWebAssets.Add(new StoreWebAsset
            {
                StoreId = _storeId, Kind = StoreWebAsset.Banner, ContentType = "image/png", Sha256 = new string('a', 64),
                FileName = "made-up.png", Width = 10, Height = 10, Bytes = [1, 2, 3], UpdatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        web.Arm("api/sync/banner", null, () => FakeResponse.Text("Not Found", status: 404));
        await _sync.SyncStoreNowAsync(_storeId);
        Check.Equal(SalesText.WebSyncBannerSiteTooOld, (await StoreRowAsync()).WebLastError, "a site too old for banners");
        web.Arm("api/sync/banner", null, () => FakeBackends.Protocol(new { error = "too big" }, 413));
        await _sync.SyncStoreNowAsync(_storeId);
        Check.Equal(string.Format(SalesText.WebSyncBannerRefusedWhy, 413, "too big"), (await StoreRowAsync()).WebLastError, "a banner the site refuses");
        Site.BannerSha = new string('a', 64);
        await _sync.SyncStoreNowAsync(_storeId);
        Check.Equal("", (await StoreRowAsync()).WebLastError, "the error after the site has the banner");
        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.StoreWebAssets.Where(a => a.StoreId == _storeId).ExecuteDeleteAsync();

        // Addresses.
        await UpdateStoreAsync(s => s.WebUrl = "https://nowhere.made-up.test");
        await Expect(Lead(SalesText.WebSyncCouldNotReach), "a site that cannot be reached", prefix: true);
        await UpdateStoreAsync(s => s.WebUrl = "ftp://made-up-store.test");
        await Expect(string.Format(SalesText.WebSyncBadAddress, "ftp://made-up-store.test"), "an address that is not https");
        _sync.Nudge();
        await _sync.RunOnceAsync();
        Check.Equal(string.Format(SalesText.WebSyncUnreachable, 1, 1), _sync.StatusText, "the loop's line when a site fails");
        await UpdateStoreAsync(s => { s.WebUrl = SiteUrl; s.WebEnabled = false; });
        Check.Equal(SalesText.WebSyncNotSetUp, await _sync.SyncStoreNowAsync(_storeId), "a store whose web channel is closed");
        await _sync.RunOnceAsync();
        Check.Equal(SalesText.WebSyncNoneOpen, _sync.StatusText, "the loop's line with no web store open");
        await UpdateStoreAsync(s => s.WebEnabled = true);
        Check.Equal(SalesText.WebSyncStoreGone, await _sync.SyncStoreNowAsync(987_654), "a store that does not exist");

        Check.Equal("", await _sync.SyncStoreNowAsync(_storeId) is var ok && ok.StartsWith("Synced", StringComparison.Ordinal) ? "" : ok, "a sync once everything is put back");
        Check.That(Site.BadSignatures >= 1, "the site never saw the wrong signature");

        // The loop itself, started and stopped as the worker lease does.
        _sync.Start();
        _sync.Nudge();
        await Ui.UntilAsync(async () => (await StoreRowAsync()).WebLastSyncAt > DateTimeOffset.UtcNow.AddSeconds(-5), 15);
        await _sync.StopAsync();
        Check.That(_sync.NextRunAt is null, "the loop still has a next run after it stopped");
    }
}
