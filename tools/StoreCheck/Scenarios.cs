using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.WebStore;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The run: a store set up on the made-up world, then its web channel, its deploy, its mail and the
/// EVE Mail screen, each in a file of its own. The store's own loops (mail and web) are stopped
/// first, so every pass here is one the check asked for and each answer is the one it armed; the
/// passes are the services' own RunOnceAsync and the Stores screen's buttons.
/// </summary>
sealed partial class Scenarios(FakeWorld world, FakeWeb web, FakeBackends backends)
{
    /// <summary>Where the store's site lives before any deploy: an address typed in by hand.</summary>
    private const string SiteHost = "made-up-store.test";
    private const string SiteUrl  = "https://" + SiteHost;

    /// <summary>The market at the hub the price lists read: best sells for the Sell listing, a best buy for the Buy one.</summary>
    private const double HullPrice = 1_250_000, PartPrice = 1_000, MineralBuy = 5.5;

    private readonly WebStoreSyncService _sync = Ui.Services.GetRequiredService<WebStoreSyncService>();
    private readonly StoreMailService _storeMail = Ui.Services.GetRequiredService<StoreMailService>();
    private readonly CloudflareDeployService _deploy = Ui.Services.GetRequiredService<CloudflareDeployService>();
    private readonly SalePostingService _postings = Ui.Services.GetRequiredService<SalePostingService>();

    private int _storeId;
    private int _sellPosting, _buyPosting;
    private StoresViewModel _vm = null!;

    private FakeSite Site => backends.Site;

    public async Task RunAsync()
    {
        Check.Where = "set-up";
        await _sync.StopAsync();
        await _storeMail.StopAsync();
        world.MailCacheSeconds = 0;
        _deploy.VerifyAttempts = 1;
        Site.Install(SiteHost);

        await MarketAsync();
        await PostingsAsync();
        await StoreAsync();
        if (Check.Failures.Count > 0) return;

        await Section("web sync", WebAsync);
        await Section("web faults", WebFaultsAsync);
        await Section("deploy", DeployAsync);
        await Section("store mail", MailAsync);
        await Section("eve mail", EveMailAsync);
    }

    private static async Task Section(string name, Func<Task> run)
    {
        Check.Where = name;
        var before = Check.Count;
        var failed = Check.Failures.Count;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await AppLog.MarkAsync();
        try { await run(); }
        catch (Exception ex) { Check.Fail($"threw: {ex}"); }
        await Ui.Settle(200);
        await AppLog.ExpectNoneAsync(name);
        Console.WriteLine($"  {name,-14} {Check.Count - before,4} checks  {(Check.Failures.Count == failed ? "ok" : $"{Check.Failures.Count - failed} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s");
    }

    // ── The world the store sells from ───────────────────────────────────────

    /// <summary>The hub's order book, as the market poll leaves it: what the price lists are priced from.</summary>
    private async Task MarketAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        var now = DateTimeOffset.UtcNow;
        var n = 0L;
        MarketRawOrder Order(int type, bool buy, double price) => new()
        {
            ConfigId = 1, OrderId = 7_700_000 + ++n, TypeId = type, IsBuyOrder = buy, Price = price, VolumeRemain = 100, VolumeTotal = 100,
            MinVolume = 1, LocationId = FakeWorld.Hub, SystemId = FakeWorld.SysAlpha, Range = "station", Issued = now.AddDays(-1), Duration = 90, FetchedAt = now,
        };
        db.MarketRawOrders.AddRange(
            Order(FakeWorld.Hull, false, HullPrice), Order(FakeWorld.Hull, false, HullPrice * 1.2), Order(FakeWorld.Hull, true, HullPrice * 0.8),
            Order(FakeWorld.Part, false, PartPrice),
            Order(FakeWorld.MinA, true, MineralBuy), Order(FakeWorld.MinA, false, MineralBuy * 2));
        await db.SaveChangesAsync();
    }

    /// <summary>A Sell posting (the hull and the part at the hub's best sell) and a Buy posting (the
    /// mineral at its best buy), made through the posting service as the Sale Posting tool makes them.</summary>
    private async Task PostingsAsync()
    {
        PostBlockDraft[] Posts = [new("Summary", "Summary", null, "", ""), new("Detail", "Detail", null, "", "")];
        SectionDialogResult Section(string name) =>
            new(name, "", "", "", false, "Everywhere", null, "", false, "Market", 100, null, "", "Sell", false, false);

        var sell = await _postings.AddPostingAsync(new PostingDialogResult(
            "Made-Up Wares", "Station", FakeWorld.Hub, "Sys-Alpha I - Hub", "Market", 100, FakeWorld.Hub, "Sys-Alpha I - Hub", "Sell",
            true, true, true, false, false, false, "", "", "", [new("Summary", "Summary", null, "", "")]));
        var ships = await _postings.AddSectionAsync(sell.Id, Section("Ships and parts"));
        await _postings.AddItemAsync(ships.Id, FakeWorld.Hull);
        await _postings.AddItemAsync(ships.Id, FakeWorld.Part);
        await _postings.ReplacePostsAsync(sell.Id, Posts);
        _sellPosting = sell.Id;

        var buy = await _postings.AddPostingAsync(new PostingDialogResult(
            "Made-Up Wants", "Station", FakeWorld.Hub, "Sys-Alpha I - Hub", "Market", 100, FakeWorld.Hub, "Sys-Alpha I - Hub", "Buy",
            true, true, true, false, false, false, "", "", "", [new("Summary", "Summary", null, "", "")]));
        var minerals = await _postings.AddSectionAsync(buy.Id, Section("Minerals") with { MarketPriceType = "Buy" });
        await _postings.AddItemAsync(minerals.Id, FakeWorld.MinA);
        await _postings.ReplacePostsAsync(buy.Id, Posts);
        _buyPosting = buy.Id;
    }

    /// <summary>
    /// The store: Pilot Alpha's, open on mail and on the web at an address typed in by hand, serving
    /// Pilot Bravo by name and the corporation, a Sell listing and a Buy listing that contracts to
    /// Alpha. Written as the Stores screen writes it, then the screen opened on it.
    /// </summary>
    private async Task StoreAsync()
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var store = new Store
            {
                Name = "Made-Up Emporium", CharacterId = FakeWorld.AlphaId, CharacterName = "Pilot Alpha",
                Language = "en", SenderPolicy = "List", Enabled = true, ListenFrom = DateTimeOffset.UtcNow.AddMinutes(-1),
                WebEnabled = true, WebUrl = SiteUrl, WebSecret = WebStoreSigner.NewSecret(), WebBlurb = "Made-up goods, made-up prices.",
                WebThemes = "dark,light", WebMailUpdates = true,
                BuyAssigneeId = FakeWorld.AlphaId, BuyAssigneeType = "character", BuyAssigneeName = "Pilot Alpha",
                BuyLocationId = FakeWorld.Hub, BuyLocationName = "Sys-Alpha I - Hub",
                Info = "Open every made-up day.", CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Stores.Add(store);
            await db.SaveChangesAsync();
            _storeId = store.Id;
            db.StoreSenders.AddRange(
                new StoreSender { StoreId = store.Id, EntityId = FakeWorld.BravoId, EntityType = "character", Name = "Pilot Bravo" },
                new StoreSender { StoreId = store.Id, EntityId = FakeWorld.AllianceId, EntityType = "alliance", Name = "Fictional Alliance" });
            await db.SaveChangesAsync();
            await StorePostings.ReplaceAsync(db, store,
            [
                new StorePosting { PostingId = _sellPosting, Side = StorePosting.Sell, Title = "For sale" },
                new StorePosting { PostingId = _buyPosting, Side = StorePosting.Buy, Title = "Wanted", TrackNeed = false },
            ]);
            Site.Secret = store.WebSecret;
        }

        var vm = await Ui.OpenTool<StoresViewModel>("stores");
        if (vm is null) return;
        _vm = vm;
        await Ui.Wait(vm.LoadAsync(), "reading the stores");
        if (!await Ui.Expect(() => vm.Stores.Any(s => s.Id == _storeId), "the store is not on the Stores screen")) return;
        vm.SelectedStore = vm.Stores.First(s => s.Id == _storeId);
        await Ui.Expect(() => vm.StoreName == "Made-Up Emporium", $"the screen shows '{vm.StoreName}' for the store");
        await Ui.Settle(300);
    }

    // ── Reading back ─────────────────────────────────────────────────────────

    private async Task<Store> StoreRowAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.Stores.AsNoTracking().FirstAsync(s => s.Id == _storeId);
    }

    private async Task<List<StoreWebEvent>> EventsAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.StoreWebEvents.AsNoTracking().Where(e => e.StoreId == _storeId).OrderBy(e => e.Seq).ToListAsync();
    }

    private async Task<List<TrackedOrder>> OrdersAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.TrackedOrders.AsNoTracking().Where(o => o.StoreId == _storeId).OrderBy(o => o.Id).ToListAsync();
    }

    private async Task UpdateStoreAsync(Action<Store> change)
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        var s = await db.Stores.FirstAsync(x => x.Id == _storeId);
        change(s);
        await db.SaveChangesAsync();
    }
}
