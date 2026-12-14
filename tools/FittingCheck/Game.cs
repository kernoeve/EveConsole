using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services.Fitting;
using EveConsole.Tools.FakeEsi;
using Microsoft.EntityFrameworkCore;
using static EveConsole.Tools.FittingCheck.Checks;
using S = EveConsole.Tools.FittingCheck.Sde;

namespace EveConsole.Tools.FittingCheck;

/// <summary>
/// The fitting tool and the game: a fit saved as a fitting, listed and deleted through the
/// made-up ESI; the assembled ships in the stored asset lists, named by ESI and valued at the
/// asset price basis; and those ships opened as fits.
/// </summary>
internal static class GameChecks
{
    private const int System = 30_970_001;
    private const long ShipA = 9_700_001, ShipB = 9_700_011, ShipCorp = 9_700_020, Packaged = 9_700_010;

    public static async Task RunAsync(World w)
    {
        await FittingsAsync(w);
        await ExistingShipsAsync(w);
    }

    private static async Task FittingsAsync(World w)
    {
        var esi = w.Get<EsiClient>();
        var alpha = FakeWorld.AlphaId;
        var fit = FormatChecks.RoundTrip();
        await w.Data.LoadTypesAsync(fit.AllTypeIds());
        var before = (await GameFittings.ListAsync(esi, alpha))?.Count ?? -1;
        Check("game: the pilot's fittings are read", before >= 1, $"{before}");

        var (id, error) = await GameFittings.CreateAsync(esi, alpha, fit, w.Data, new string('d', 600));
        Check("game: a fit saved in the game", id is not null && error is null, error ?? "");
        var list = await GameFittings.ListAsync(esi, alpha) ?? [];
        var saved = list.FirstOrDefault(f => f.FittingId == id);
        Check("game: and listed there", saved is not null && list.Count == before + 1);
        if (saved is not null)
        {
            Equal("game: under its name", "Round Trip", saved.Name);
            Equal("game: the description held to the game's limit", 500, saved.Description.Length);
            Equal("game: its hull", S.Hull, saved.ShipTypeId);
            Same("game: its items, as the game keeps them", GameFittings.ToItems(fit, w.Data, out _).Select(i => $"{i.TypeId} {i.Flag} {i.Quantity}"),
                saved.Items.Select(i => $"{i.TypeId} {i.Flag} {i.Quantity}"));
        }

        fit.Name = "  ";
        var (unnamed, _) = await GameFittings.CreateAsync(esi, alpha, fit, w.Data, "");
        fit.Name = new string('n', 80);
        var (longName, _) = await GameFittings.CreateAsync(esi, alpha, fit, w.Data, "");
        list = await GameFittings.ListAsync(esi, alpha) ?? [];
        Equal("game: a fit with no name, named for the game", FittingText.GameFitNoName, list.FirstOrDefault(f => f.FittingId == unnamed)?.Name);
        Equal("game: a long name held to the game's limit", 50, list.FirstOrDefault(f => f.FittingId == longName)?.Name.Length);

        Equal("game: deleted", null, await GameFittings.DeleteAsync(esi, alpha, id ?? 0));
        Check("game: and gone", (await GameFittings.ListAsync(esi, alpha) ?? []).All(f => f.FittingId != id));
        Equal("game: deleting what is gone is done", null, await GameFittings.DeleteAsync(esi, alpha, id ?? 0));

        // A pilot the app has no sign-in for: nothing reached.
        var (none, why) = await GameFittings.CreateAsync(esi, 1_234_567, fit, w.Data, "");
        Check("game: no sign-in, not saved", none is null && why == FittingText.GameErrUnreachable, why ?? "");
        Equal("game: no sign-in, nothing listed", null, await GameFittings.ListAsync(esi, 1_234_567));
        Equal("game: no sign-in, nothing deleted", 0, await GameFittings.DeleteAsync(esi, 1_234_567, 1));
    }

    private static async Task ExistingShipsAsync(World w)
    {
        var alpha = FakeWorld.AlphaId;
        var corp = FakeWorld.CorpId;
        await w.WithAsync(db =>
        {
            db.SdeRegions.Add(new SdeRegion { RegionId = 10_970_001, Name = "Reg-Fit" });
            db.SdeConstellations.Add(new SdeConstellation { ConstellationId = 20_970_001, RegionId = 10_970_001, Name = "Con-Fit" });
            db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = System, ConstellationId = 20_970_001, RegionId = 10_970_001, Name = "Fit-Home", Security = 0.5 });
            CharacterAsset Asset(long item, long owner, string ownerType, int type, long location, string flag, int qty, bool singleton) => new()
            {
                ItemId = item, OwnerId = owner, OwnerType = ownerType, TypeId = type, LocationId = location, LocationFlag = flag,
                Quantity = qty, IsSingleton = singleton, SolarSystemId = location == 60_970_001 ? System : null,
            };
            db.EsiAssets.AddRange(
                Asset(ShipA, alpha, "character", S.Hull, 60_970_001, "Hangar", 1, true),
                Asset(ShipA + 1, alpha, "character", S.Gun, ShipA, "HiSlot0", 1, true),
                Asset(ShipA + 2, alpha, "character", S.Slug, ShipA, "HiSlot0", 100, false),
                Asset(ShipA + 3, alpha, "character", S.Hardener, ShipA, "MedSlot0", 1, true),
                Asset(ShipA + 4, alpha, "character", S.Drone, ShipA, "DroneBay", 3, false),
                Asset(ShipA + 5, alpha, "character", S.Fighter, ShipA, "FighterTube0", 9, false),
                Asset(ShipA + 6, alpha, "character", S.Ore, ShipA, "Cargo", 50, false),
                Asset(Packaged, alpha, "character", S.Hull, 60_970_001, "Hangar", 1, false),
                Asset(ShipB, alpha, "character", S.Destroyer, 70_000_001, "Hangar", 1, true),
                Asset(ShipCorp, corp, "corporation", S.Strategic, 60_970_001, "CorpSAG1", 1, true),
                Asset(ShipCorp + 1, corp, "corporation", S.SubA, ShipCorp, "SubSystemSlot0", 1, true),
                Asset(9_700_030, 99, "character", S.Hull, 60_970_001, "Hangar", 1, true));
        });
        w.Fake.Alpha.ItemNames[ShipA] = "Alpha's Testbed";
        w.Fake.Corp.ItemNames[ShipCorp] = "  Corp Strategic  ";

        // Not a personal corporation yet: its ships are not the user's own.
        var list = await ExistingShips.LoadAsync(w.Db, w.Get<EsiClient>());
        Same("ships: the pilot's assembled ships, not a packaged one or a stranger's", [ShipA, ShipB], list.Ships.Select(s => s.ItemId).Order());
        Equal("ships: no prices chosen, no basis", "", list.PriceBasis);
        Check("ships: no prices, no values", list.Ships.All(s => s.TotalValue == 0));

        await using (var db = await w.Db.CreateDbContextAsync())
        {
            await db.Corporations.Where(c => c.Id == corp).ExecuteUpdateAsync(u => u.SetProperty(c => c.IsPersonal, true));
            var config = new MarketPricingConfig { LocationName = "Test Market", Method = MarketMethod.EsiRegion, LocationId = 10_970_001 };
            db.MarketPricingConfigs.Add(config);
            await db.SaveChangesAsync();
            var settings = await db.MarketDefaultSettings.FirstOrDefaultAsync(s => s.Id == 1);
            if (settings is null) db.MarketDefaultSettings.Add(settings = new MarketDefaultSettings { Id = 1 });
            settings.AssetValueConfigId = config.Id;
            settings.AssetValuePriceType = MarketPriceType.Midpoint;
            foreach (var (type, buy, mid) in new[] { (S.Hull, 900_000.0, 1_000_000.0), (S.Gun, 9_000.0, 10_000.0), (S.Slug, 9.0, 10.0), (S.Drone, 4_000.0, 5_000.0) })
                db.MarketItemPrices.Add(new MarketItemPrice { ConfigId = config.Id, TypeId = type, BuyPrice = buy, SellPrice = mid * 1.1, Midpoint = mid, FromMarketData = true });
            await db.SaveChangesAsync();
        }

        list = await ExistingShips.LoadAsync(w.Db, w.Get<EsiClient>());
        Same("ships: a personal corporation's too", [ShipA, ShipB, ShipCorp], list.Ships.Select(s => s.ItemId).Order());
        Equal("ships: valued on the asset basis, with its market",
            string.Format(FittingText.PriceBasisWithMarket, MarketPriceType.Label(MarketPriceType.Midpoint), "Test Market"), list.PriceBasis);
        Check("ships: every name asked", !list.NamesMissing);
        var a = list.Ships.Single(s => s.ItemId == ShipA);
        Equal("ships: the name its owner gave it", "Alpha's Testbed", a.Name);
        Equal("ships: its hull", "Testbed Cruiser", a.HullName);
        Equal("ships: its owner", w.Fake.Alpha.Name, a.OwnerName);
        Check("ships: a pilot's", !a.OwnedByCorporation && a.OwnerId == alpha);
        Equal("ships: where", "Fit-Home", a.SystemName);
        Same("ships: what is fitted, the tube's squadron in the bay, the hold left out",
            ["970300 HiSlot0 1", "970400 MedSlot0 1", "970900 DroneBay 3", "970950 FighterBay 9"],
            a.Fitted.Select(i => $"{i.TypeId} {i.Flag} {i.Quantity}").Order(StringComparer.Ordinal));
        Check("ships: the loaded charge, by slot", a.Charges.Count == 1 && a.Charges["HiSlot0"] == S.Slug);
        Equal("ships: the hull's value", 1_000_000d, a.HullValue);
        Equal("ships: the fit's value (gun, 100 slugs, 3 drones)", 10_000 + 10 * 100 + 5_000 * 3d, a.FitValue);
        Equal("ships: in all", 1_026_000d, a.TotalValue);
        var b = list.Ships.Single(s => s.ItemId == ShipB);
        Check("ships: never named, nowhere known", b.Name is null && b.SystemName == "" && b.SolarSystemId is null && b.Fitted.Count == 0);
        var c = list.Ships.Single(s => s.ItemId == ShipCorp);
        Check("ships: the corporation's, named", c.OwnedByCorporation && c.Name == "Corp Strategic" && c.OwnerName == w.Fake.Corp.Name);

        // Names are asked once a session: renamed in the game, the name kept is still the first.
        w.Fake.Alpha.ItemNames[ShipA] = "Renamed";
        list = await ExistingShips.LoadAsync(w.Db, w.Get<EsiClient>());
        Equal("ships: a name asked once a session", "Alpha's Testbed", list.Ships.Single(s => s.ItemId == ShipA).Name);
        list = await ExistingShips.LoadAsync(w.Db, null);
        Equal("ships: no ESI, the names already known", "Alpha's Testbed", list.Ships.Single(s => s.ItemId == ShipA).Name);

        // The buy price, when the asset basis says so.
        await using (var db = await w.Db.CreateDbContextAsync())
            await db.MarketDefaultSettings.Where(s => s.Id == 1).ExecuteUpdateAsync(u => u.SetProperty(s => s.AssetValuePriceType, MarketPriceType.Buy));
        var prices = await FitPricing.LoadAsync(w.Db, [S.Hull, S.Gun, S.Ore]);
        Equal("prices: at the buy price", 900_000d, prices.Of(S.Hull));
        Equal("prices: none for an item without one", null, prices.Of(S.Ore));
        Equal("prices: none at all", null, FitPrices.None.Of(S.Hull));

        // Opened as a fit: the gun with its slug back in it.
        var catalog = await FittingCatalog.LoadAsync(w.Data, w.Db);
        var fit = await ExistingShips.ToFitAsync(a, "Testbed Cruiser", w.Data, catalog);
        Equal("ships: opened under its name", "Alpha's Testbed", fit.Name);
        Same("ships: its modules", [S.Gun, S.Hardener], fit.Modules.Select(m => m.TypeId));
        Equal("ships: the slug back in the gun", S.Slug, fit.Modules[0].ChargeTypeId);
        Same("ships: its drones and squadron", ["970900 3", "970950 9"], fit.Drones.Select(d => $"{d.TypeId} {d.Count}"));
        var unnamed = await ExistingShips.ToFitAsync(b, "Testbed Destroyer", w.Data, catalog);
        Equal("ships: never named, opened under its hull", "Testbed Destroyer", unnamed.Name);
    }
}
