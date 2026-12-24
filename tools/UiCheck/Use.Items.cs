using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The use pass's facts for the Item Browser (Use.Facts.cs). The made-up world is given what the
//  browser reads besides ESI: attributes in every unit it formats, a skill the hull needs, a
//  blueprint with more than one activity, reprocessing, loyalty store offers, market orders at
//  stations and structures, contracts on both sides, price history. A browser of its own is then
//  opened on it and read tab by tab: back and forward, the quickbar, the filters. Every row the
//  facts add is taken out again at the end, so the tools after this one see the world as served.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    private const int ItemsConfig = 990_501;
    private const int OfferA = 990_601, OfferB = 990_602;
    private const int ContractOpen = 990_701, ContractWanted = 990_702, ContractDone = 990_703, ContractOwn = 990_704;
    private const long UnknownStructure = 1_090_000_000_099, PrivateStructure = 1_090_000_000_098;
    private const int AttrBase = 990_800, AttrCategory = 990_80;

    /// <summary>Attributes on the hull, one per unit the browser formats its own way, with the
    /// text each must show.</summary>
    private static readonly (int Unit, double Value, string Shown)[] ItemAttrs =
    [
        (101, 2500, "2.5 s"), (108, 0.6, "40 %"), (109, 1.1, "10 %"), (111, 0.85, "15 %"), (127, 0.25, "25 %"),
        (115, 900_334, "Test Group 900334"), (116, FakeWorld.MinA, "Mineral Alpha"), (119, AttrBase + 1, "Harness Attr 01"),
        (117, 2, AssetsText.AttrSizeMedium), (117, 7, "7"), (137, 1, CommonText.Yes), (137, 0, CommonText.No),
        (142, 3, AssetsText.AttrSexFemale), (142, 9, "9"), (139, 2, "+2"), (139, -1, "-1"),
        (129, 4, string.Format(AssetsText.AttrHours, "4")), (143, 0, DateTime.UnixEpoch.ToString(CommonText.DateMonthDayYear)),
        (136, 3, "3"), (140, 5, "5"), (1, 12, "12 m"),
    ];

    // ── Item Browser ─────────────────────────────────────────────────────────
    private static async Task ItemsAsync(Tool t)
    {
        var prefs   = Ui.Services.GetRequiredService<AppPreferencesService>();
        var history = Ui.Services.GetRequiredService<MarketHistoryService>();
        var before  = await ItemsSeedAsync();
        var started = Ui.Db.CreateDbContext();
        var vm = new ItemBrowserViewModel(started, history, Ui.Db, prefs);
        var opened = new List<(string Kind, long Id)>();
        var nav = EntityNavigator.Instance;
        var (oldItem, oldEntity, oldStructure, oldContract, oldPublic) = (nav.OpenItem, nav.OpenEntity, nav.OpenStructure, nav.OpenContract, nav.OpenPublicContract);
        nav.OpenEntity = (k, id) => opened.Add((k.ToString(), id));
        nav.OpenStructure = id => opened.Add(("structure", id));
        nav.OpenContract = id => opened.Add(("contract", id));
        nav.OpenPublicContract = id => opened.Add(("public contract", id));
        try
        {
            await Ui.Expect(() => vm.RootGroups.Count > 0 || vm.MarketConfigs.Count > 0, "the browser's tree and sources did not load", 20);
            await Ui.Expect(() => vm.MarketConfigs.Any(c => c.Id == ItemsConfig), "the seeded market source is not offered", 20);
            await ItemsAttributesAsync(vm);
            await ItemsLpAsync(vm);
            await ItemsOrdersAsync(vm, opened);
            await ItemsContractsAsync(vm, opened);
            await ItemsHistoryAsync(vm);
            await ItemsBlueprintAsync(vm);
            await ItemsSkillAsync(vm);
            await ItemsReprocessAsync(vm);
            await ItemsAssetsAsync(vm);
            await ItemsNavigationAsync(vm);
            await ItemsQuickbarAsync(vm);
            await ItemsQuickPicksAsync(vm, started);
        }
        finally
        {
            (nav.OpenItem, nav.OpenEntity, nav.OpenStructure, nav.OpenContract, nav.OpenPublicContract) = (oldItem, oldEntity, oldStructure, oldContract, oldPublic);
            vm.Dispose();
            await ItemsUnseedAsync(before);
        }
    }

    /// <summary>
    /// Items picked faster than they load: the last one shows, with no error. And none of them reads
    /// over the connection the browser was started with, which the one before may still be using:
    /// that one is closed here, so a load that wants it fails.
    /// </summary>
    private static async Task ItemsQuickPicksAsync(ItemBrowserViewModel vm, IDisposable started)
    {
        started.Dispose();
        await ShowItemAsync(vm, FakeWorld.PartPrint, "the component's print");
        var picks = new[] { FakeWorld.Hull, FakeWorld.MinA, FakeWorld.Part, FakeWorld.SkillBase + 1, FakeWorld.Ore, FakeWorld.Hauler };
        await Ui.Wait(Task.WhenAll(picks.Select(vm.SelectTypeAsync)), "picking six items at once", 30);
        await Ui.Expect(() => vm.SelectedItem?.TypeId == FakeWorld.Hauler, $"the last item picked is not the one shown: {vm.SelectedItem?.Name}, '{vm.Status}'", 20);
        await ShowItemAsync(vm, FakeWorld.Hull, "Testhull, after the quick picks");
        Check.That(vm.SelectedItem?.Name == "Testhull", $"the hull's page after the quick picks: {vm.SelectedItem?.Name}");
    }

    private static async Task ShowItemAsync(ItemBrowserViewModel vm, int typeId, string what)
    {
        await vm.SelectTypeAsync(typeId);
        await Ui.Expect(() => vm.SelectedItem?.TypeId == typeId, $"{what} is not the item shown: {vm.SelectedItem?.Name} shown, '{vm.Status}'", 20);
    }

    /// <summary>What the browser reads, added for the facts; the market defaults as they were, to put back.</summary>
    private static async Task<MarketDefaultSettings?> ItemsSeedAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        var now = DateTimeOffset.UtcNow;
        var defaults = await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1);

        // Attributes in each unit, under one category, and the skill the hull needs at level 3.
        db.SdeDogmaAttributeCategories.Add(new SdeDogmaAttributeCategory { CategoryId = AttrCategory, Name = "Harness Category" });
        foreach (var unit in ItemAttrs.Select(a => a.Unit).Distinct())
            if (!await db.SdeDogmaUnits.AnyAsync(u => u.UnitId == unit))
                db.SdeDogmaUnits.Add(new SdeDogmaUnit { UnitId = unit, Name = $"unit{unit}", DisplayName = unit switch { 101 => "s", 1 => "m", _ => "" } });
        for (var i = 0; i < ItemAttrs.Length; i++)
        {
            var (unit, value, _) = ItemAttrs[i];
            db.SdeDogmaAttributes.Add(new SdeDogmaAttribute
            {
                AttributeId = AttrBase + i, Name = $"harnessAttr{i:00}", DisplayName = $"Harness Attr {i:00}", CategoryId = AttrCategory,
                UnitId = unit, Published = true, Description = "", TooltipTitle = "", TooltipDescription = "",
            });
            db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = FakeWorld.Hull, AttributeId = AttrBase + i, Value = value });
        }
        db.SdeTypeDogmaAttributes.AddRange(
            new SdeTypeDogmaAttribute { TypeId = FakeWorld.Hull, AttributeId = 182, Value = FakeWorld.SkillBase + 1 },
            new SdeTypeDogmaAttribute { TypeId = FakeWorld.Hull, AttributeId = 277, Value = 3 });

        // The print also copies and invents; the ore and the component reprocess into minerals.
        db.SdeBlueprintProducts.AddRange(
            new SdeBlueprintProduct { TypeId = FakeWorld.PartPrint, Activity = "invention", ProductTypeId = FakeWorld.PartPrint, Quantity = 2, Probability = 0.3 },
            new SdeBlueprintProduct { TypeId = FakeWorld.PartPrint, Activity = "copying", ProductTypeId = FakeWorld.PartPrint, Quantity = 1, Probability = 1 });
        db.SdeBlueprintSkills.AddRange(
            new SdeBlueprintSkill { TypeId = FakeWorld.PartPrint, Activity = "copying", SkillTypeId = FakeWorld.SkillBase + 1, Level = 2 },
            new SdeBlueprintSkill { TypeId = FakeWorld.PartPrint, Activity = "research_time", SkillTypeId = FakeWorld.SkillBase + 1, Level = 4 });
        db.SdeBlueprintMaterials.Add(new SdeBlueprintMaterial { TypeId = FakeWorld.PartPrint, Activity = "invention", MaterialTypeId = FakeWorld.MinB, Quantity = 5 });
        db.SdeTypeMaterials.AddRange(
            new SdeTypeMaterial { TypeId = FakeWorld.Ore, MaterialTypeId = FakeWorld.MinA, Quantity = 400 },
            new SdeTypeMaterial { TypeId = FakeWorld.Ore, MaterialTypeId = FakeWorld.MinB, Quantity = 1 },
            new SdeTypeMaterial { TypeId = FakeWorld.Part, MaterialTypeId = FakeWorld.MinA, Quantity = 50 });

        // A market source of the browser's own, priced, with orders at a station, a structure it
        // has a name for, one it may not see into, and one it knows nothing of.
        db.MarketPricingConfigs.Add(new MarketPricingConfig
        {
            Id = ItemsConfig, Method = MarketMethod.EsiRegion, LocationName = "Harness Market", LocationId = FakeWorld.Region, PriceType = "Sell",
            IsEnabled = true, SortOrder = 99, LastStatus = "",
        });
        db.MarketItemPrices.AddRange(
            new MarketItemPrice { ConfigId = ItemsConfig, TypeId = FakeWorld.Hull, BuyPrice = 900_000, SellPrice = 1_000_000, Midpoint = 950_000, FetchedAt = now },
            new MarketItemPrice { ConfigId = ItemsConfig, TypeId = FakeWorld.MinA, BuyPrice = 4, SellPrice = 5, Midpoint = 4.5, FetchedAt = now });
        if (defaults is null) db.MarketDefaultSettings.Add(new MarketDefaultSettings { Id = 1, AssetValueConfigId = ItemsConfig, AssetValuePriceType = "Sell" });
        else
        {
            var d = await db.MarketDefaultSettings.FirstAsync(s => s.Id == 1);
            d.AssetValueConfigId = ItemsConfig; d.AssetValuePriceType = "Sell";
        }
        db.EsiStructureNames.AddRange(
            new StructureName { StructureId = PrivateStructure, Name = "", SolarSystemId = FakeWorld.SysBravo, Status = (int)StructureStatus.NoAccess, NearestCelestial = "", PulledAt = now });
        MarketRawOrder Order(long id, bool buy, double price, long location, int system, string range, double hoursLeft) => new()
        {
            ConfigId = ItemsConfig, OrderId = id, TypeId = FakeWorld.Hull, IsBuyOrder = buy, Price = price, VolumeRemain = 3, VolumeTotal = 5,
            MinVolume = 1, LocationId = location, SystemId = system, Range = range, Issued = now.AddHours(hoursLeft - 24), Duration = 1, FetchedAt = now,
        };
        db.MarketRawOrders.AddRange(
            Order(9_901, false, 1_000_000, FakeWorld.Hub, FakeWorld.SysAlpha, "region", 24 * 3 + 2),
            Order(9_902, false, 1_100_000, FakeWorld.Citadel, FakeWorld.SysAlpha, "region", 5),
            Order(9_903, true, 900_000, PrivateStructure, FakeWorld.SysBravo, "solarsystem", -1),
            Order(9_904, true, 800_000, UnknownStructure, FakeWorld.SysBravo, "5", 30),
            Order(9_905, true, 700_000, 60_999_999, 0, "station", 30));

        // Two loyalty stores: one the pilots can afford, one asking for minerals as well.
        if (!await db.SdeNpcCorporations.AnyAsync(c => c.CorporationId == FakeWorld.NpcCorp))
            db.SdeNpcCorporations.Add(new SdeNpcCorporation { CorporationId = FakeWorld.NpcCorp, Name = "Test Navy", Ticker = "TN", Description = "", Size = "", Extent = "" });
        db.EsiLpStoreOffers.AddRange(
            new LpStoreOffer { OfferId = OfferA, CorporationId = FakeWorld.NpcCorp, TypeId = FakeWorld.Hull, Quantity = 1, LpCost = 2_000, IskCost = 200_000, UpdatedAt = now.UtcDateTime },
            new LpStoreOffer { OfferId = OfferB, CorporationId = 1_000_902, TypeId = FakeWorld.Hull, Quantity = 2, LpCost = 50_000, IskCost = 0, AkCost = 40, UpdatedAt = now.UtcDateTime });
        db.EsiLpStoreOfferItems.Add(new LpStoreOfferItem { CorporationId = 1_000_902, OfferId = OfferB, TypeId = FakeWorld.MinA, Quantity = 1_000 });

        // Contracts with the hull: offered alone, wanted, done, and offered with three other things.
        ContractRecord C(int id, string owner, string status, decimal price, decimal reward, long? at, DateTimeOffset? expires) => new()
        {
            ContractId = id, OwnerId = owner == "public" ? 0 : FakeWorld.AlphaId, OwnerType = owner, IssuerId = FakeWorld.ZuluId, Type = "item_exchange",
            Status = status, Title = id == ContractOpen ? "Harness hull" : "", Availability = "public", DateIssued = now.AddDays(-2), DateExpired = expires,
            DateCompleted = status == "finished" ? now.AddDays(-1) : null, Price = price, Reward = reward, StartLocationId = at, RegionId = FakeWorld.Region,
        };
        db.EsiContracts.AddRange(
            C(ContractOpen, "public", "outstanding", 2_000_000, 0, FakeWorld.Hub, now.AddDays(5)),
            C(ContractWanted, "public", "outstanding", 0, 1_500_000, UnknownStructure, now.AddDays(5)),
            C(ContractDone, "character", "finished", 900_000, 0, 60_999_999, now.AddDays(-1)),
            C(ContractOwn, "character", "outstanding", 5_000_000, 0, FakeWorld.Citadel, now.AddDays(3)));
        EveConsole.Models.ContractItem I(int contract, long record, int type, long qty, bool included) => new()
        {
            ContractId = contract, RecordId = record, TypeId = type, Quantity = qty, IsIncluded = included, IsSingleton = false,
        };
        db.EsiContractItems.AddRange(
            I(ContractOpen, 1, FakeWorld.Hull, 2, true),
            I(ContractWanted, 2, FakeWorld.Hull, 1, false),
            I(ContractDone, 3, FakeWorld.Hull, 1, true),
            I(ContractOwn, 4, FakeWorld.Hull, 1, true), I(ContractOwn, 5, FakeWorld.MinA, 10, true),
            I(ContractOwn, 6, FakeWorld.MinB, 10, true), I(ContractOwn, 7, FakeWorld.Ore, 10, true));

        // Price history for the hull, some of it more than a month old.
        if (!await db.PriceHistoryRegions.AnyAsync(r => r.RegionId == FakeWorld.Region))
            db.PriceHistoryRegions.Add(new PriceHistoryRegion { RegionId = FakeWorld.Region, RegionName = "Reg-Alpha" });
        foreach (var daysAgo in new[] { 2, 10, 40, 100 })
            db.MarketTypeHistories.Add(new MarketTypeHistory
            {
                RegionId = FakeWorld.Region, TypeId = FakeWorld.Hull, Date = DateTime.UtcNow.AddDays(-daysAgo).ToString("yyyy-MM-dd"),
                Average = 1_000_000 + daysAgo, Highest = 1_100_000, Lowest = 900_000, Volume = 3 + daysAgo, OrderCount = 4,
            });
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException ex) { throw new InvalidOperationException($"seeding the Item Browser: {ex.InnerException?.Message}", ex); }
        return defaults;
    }

    private static async Task ItemsUnseedAsync(MarketDefaultSettings? before)
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        int[] contracts = [ContractOpen, ContractWanted, ContractDone, ContractOwn];
        await db.EsiContractItems.Where(i => contracts.Contains(i.ContractId)).ExecuteDeleteAsync();
        await db.EsiContracts.Where(c => contracts.Contains(c.ContractId)).ExecuteDeleteAsync();
        await db.MarketRawOrders.Where(o => o.ConfigId == ItemsConfig).ExecuteDeleteAsync();
        await db.MarketItemPrices.Where(o => o.ConfigId == ItemsConfig).ExecuteDeleteAsync();
        await db.MarketPricingConfigs.Where(c => c.Id == ItemsConfig).ExecuteDeleteAsync();
        await db.EsiLpStoreOfferItems.Where(o => o.OfferId == OfferB).ExecuteDeleteAsync();
        await db.EsiLpStoreOffers.Where(o => o.OfferId == OfferA || o.OfferId == OfferB).ExecuteDeleteAsync();
        await db.EsiStructureNames.Where(s => s.StructureId == PrivateStructure).ExecuteDeleteAsync();
        await db.MarketTypeHistories.Where(h => h.TypeId == FakeWorld.Hull).ExecuteDeleteAsync();
        var d = await db.MarketDefaultSettings.FirstOrDefaultAsync(s => s.Id == 1);
        if (d is not null)
        {
            if (before is null) db.MarketDefaultSettings.Remove(d);
            else { d.AssetValueConfigId = before.AssetValueConfigId; d.AssetValuePriceType = before.AssetValuePriceType; }
        }
        await db.SaveChangesAsync();
    }

    // The hull's attributes, each unit in its own words; the skill it needs.
    private static async Task ItemsAttributesAsync(ItemBrowserViewModel vm)
    {
        await ShowItemAsync(vm, FakeWorld.Hull, "Testhull");
        var item = vm.SelectedItem!;
        var group = item.DogmaAttrs.FirstOrDefault(g => g.CategoryName == "Harness Category");
        if (Check.That(group is not null, $"no Harness Category among the attribute groups: {string.Join(", ", item.DogmaAttrs.Select(g => g.CategoryName))}"))
            for (var i = 0; i < ItemAttrs.Length; i++)
            {
                var attr = group!.Attrs.FirstOrDefault(a => a.Name == $"Harness Attr {i:00}");
                Check.Equal(ItemAttrs[i].Shown, attr?.ValueText, $"attribute in unit {ItemAttrs[i].Unit} ({ItemAttrs[i].Value})");
            }
        Check.That(item.Requirements is [{ SkillTypeId: FakeWorld.SkillBase + 1, Level: 3, LevelRoman: "III" }],
            $"the hull's skills: {string.Join(", ", item.Requirements.Select(r => $"{r.SkillName} {r.Level}"))}");
        Check.That(!item.IsSkill && !item.IsBlueprint, "the hull reads as a skill or a blueprint");
        Check.Equal("The Required For tab is only available when the loaded item is a skill.", vm.ShowDetailTab("required for"), "Required For on a hull");
        Check.Equal("Unknown Item Browser tab 'nowhere'.", vm.ShowDetailTab("nowhere"), "an unknown tab");
        foreach (var (key, index) in new[] { ("Description", 0), ("attributes", 1), ("requirements", 2), ("industry", 4), ("assets", 5), ("orders", 7), ("contracts", 8), ("derived", 10) })
        {
            Check.Equal($"Showing the {key.ToLowerInvariant().Replace('_', ' ')} tab.", vm.ShowDetailTab(key), $"the {key} tab");
            Check.Equal(index, vm.SelectedDetailTabIndex, $"the {key} tab's place");
        }
    }

    // Two stores: the one the pilots can afford first, valued from the market; the other asking
    // for minerals besides, valued with them.
    private static async Task ItemsLpAsync(ItemBrowserViewModel vm)
    {
        await Ui.Expect(() => vm.LpOffers.Count == 2, $"{vm.LpOffers.Count} loyalty offer(s) for the hull, not 2", 15);
        if (vm.LpOffers.Count != 2) return;
        var (a, b) = (vm.LpOffers[0], vm.LpOffers[1]);
        var held = W.Alpha.Loyalty.Concat(W.Bravo.Loyalty).Where(l => l.CorporationId == FakeWorld.NpcCorp).Max(l => l.LoyaltyPoints);
        Check.That(a is { CorporationId: FakeWorld.NpcCorp, CorporationName: "Test Navy", CanAfford: true } && a.LpHeld == held && a.HeldText == $"{held:N0} LP",
            $"first offer: {a.CorporationName} held {a.HeldText}");
        Check.Equal(LpValueService.IskPerLp(1_000_000, 200_000, 1, 2_000, 0), a.IskPerLp, "the affordable offer's ISK per LP");
        Check.Equal($"{a.IskPerLp:N0} ISK/LP", a.IskPerLpText, "its ISK per LP, as shown");
        Check.That(a.LpText == "2,000 LP" && a.IskText == "200,000 ISK" && a.AkText == "" && a.RequiredText == "—" && a.QuantityText == "1",
            $"{a.LpText} {a.IskText} {a.AkText} {a.RequiredText}");
        Check.That(ReferenceEquals(a.HeldColor, Palette.Good) && ReferenceEquals(a.IskPerLpColor, Palette.Good), "the affordable offer's colours");
        Check.That(b is { CanAfford: false, LpHeld: 0 } && b.HeldText == AssetsText.LpHeldNone && b.AkText == "40 AK" && b.IskText == "—"
                   && b.RequiredText == "1,000 × Mineral Alpha" && b.CorporationName == string.Format(AssetsText.FallbackCorpName, 1_000_902),
            $"second offer: {b.CorporationName} {b.HeldText} {b.AkText} {b.RequiredText}");
        Check.Equal(LpValueService.IskPerLp(1_000_000, 0, 2, 50_000, 5_000.0), b.IskPerLp, "the second offer's ISK per LP, the minerals counted");
        Check.That(b.IskPerLpText.EndsWith(" ISK/LP", StringComparison.Ordinal) && ReferenceEquals(b.HeldColor, Palette.TextFaint), b.IskPerLpText);
        Check.Equal("Showing the lp store tab.", vm.ShowDetailTab("lp_store"), "the LP Store tab, offers there");
        var opened = 0;
        var old = EntityNavigator.Instance.OpenEntity;
        EntityNavigator.Instance.OpenEntity = (k, id) => { if (k == EntityKind.NpcCorp && id == FakeWorld.NpcCorp) opened++; };
        a.OpenCorporation();
        EntityNavigator.Instance.OpenEntity = old;
        Check.Equal(1, opened, "the store's corporation opened");
    }

    // The orders at each kind of place, priced in order, and what their places and expiry say.
    private static async Task ItemsOrdersAsync(ItemBrowserViewModel vm, List<(string Kind, long Id)> opened)
    {
        Check.That(vm.TrySelectMarketSource("Harness").StartsWith("Market source set to Harness Market", StringComparison.Ordinal), "the source picked by name");
        Check.That(vm.TrySelectMarketSource("Nowhere at all").StartsWith("No market source matching 'Nowhere at all'", StringComparison.Ordinal), "a source no name matches");
        Check.That(vm.SelectedMarketConfig?.Id == ItemsConfig, "the seeded source is not the one chosen");
        if (!await Ui.Expect(() => vm.SellOrders.Count == 2 && vm.BuyOrders.Count == 3, $"{vm.SellOrders.Count} sell and {vm.BuyOrders.Count} buy order(s), not 2 and 3", 15)) return;
        var (hub, citadel) = (vm.SellOrders[0], vm.SellOrders[1]);
        Check.That(hub.Price < citadel.Price && hub.IsStation && hub.LocationName == "Sys-Alpha I - Hub" && hub.HasLocationLink && hub.PriceText == "1,000,000.00",
            $"{hub.LocationName} {hub.PriceText}");
        Check.That(hub.ExpiresText.Contains('d') && citadel.ExpiresText == string.Format(AssetsText.ExpiresHoursMinutes, 4, 59) || citadel.ExpiresText == string.Format(AssetsText.ExpiresHoursMinutes, 5, 0),
            $"expiry: {hub.ExpiresText} / {citadel.ExpiresText}");
        Check.Equal(AssetsText.RangeRegion, hub.RangeDisplay, "a region-wide order's range");
        Check.That(hub.SecurityText.Length > 0 && hub.SecurityColor.StartsWith('#') && hub.SecurityTip.Length > 0 && hub.VolumeRemainText == "3" && hub.MinVolumeText == "1",
            $"{hub.SecurityText} {hub.SecurityColor}");
        Check.That(!citadel.IsStation && citadel.LocationName == FakeWorld.CitadelName, $"the citadel's order at '{citadel.LocationName}'");
        var (priv, unknown, station) = (vm.BuyOrders[0], vm.BuyOrders[1], vm.BuyOrders[2]);
        Check.Equal($"Sys-Bravo - {AssetsText.LocPrivateStructure}", priv.LocationName, "an order in a structure we may not see into");
        Check.Equal(AssetsText.OrderExpired, priv.ExpiresText, "an order past its time");
        Check.Equal(AssetsText.RangeSolarSystem, priv.RangeDisplay, "a system-wide order's range");
        Check.Equal($"Sys-Bravo - {AssetsText.LocPlayerStructure}", unknown.LocationName, "an order in a structure known of only by its system");
        Check.That(unknown.RangeDisplay.Contains('5'), $"a five-jump range: {unknown.RangeDisplay}");
        Check.Equal(string.Format(AssetsText.FallbackStationName, 60_999_999), station.LocationName, "an order at a station the map lacks");
        Check.Equal(AssetsText.RangeStation, station.RangeDisplay, "a station order's range");
        Check.That(station.SecurityText == "" && station.SecurityColor == "#8a8a99" && station.SecurityTip == "",
            $"a place of unknown security: '{station.SecurityText}' {station.SecurityColor}");
        opened.Clear();
        hub.OpenLocation(); citadel.OpenLocation();
        Check.That(opened.SequenceEqual([(EntityKind.Station.ToString(), FakeWorld.Hub), ("structure", FakeWorld.Citadel)]),
            $"opened: {string.Join(", ", opened)}");

        // All sources at once.
        vm.SelectedMarketConfig = vm.MarketConfigs.First(c => c.Id == ItemBrowserViewModel.AllSourcesId);
        await Ui.Expect(() => vm.SellOrders.Count >= 2 && vm.BuyOrders.Count >= 3, "all sources together lost the seeded orders", 15);
        Check.That(vm.TrySelectMarketSource("All Sources").StartsWith("Market source set to All Sources", StringComparison.Ordinal), "All Sources by name");
    }

    // The contracts with the hull: the open offer and the wanted one; then each filter.
    private static async Task ItemsContractsAsync(ItemBrowserViewModel vm, List<(string Kind, long Id)> opened)
    {
        if (!await Ui.Expect(() => !vm.IsLoadingContracts && vm.Contracts.Any(c => c.ContractId == ContractOpen), "the hull's open contract is not listed", 15)) return;
        string Ids() => string.Join(", ", vm.Contracts.Select(c => c.ContractId));
        var open = vm.Contracts.First(c => c.ContractId == ContractOpen);
        Check.That(open is { Offered: true, IsPublic: true, Quantity: 2, PerUnit: 1_000_000m } && open.ContractLabel == "Harness hull"
                   && open.SideText == AssetsText.ContractSideOffered && open.PriceText == "2,000,000" && open.RewardText == "—" && open.PerUnitText == "1,000,000.00"
                   && open.QuantityText == "2" && open.LocationName == "Sys-Alpha I - Hub" && open.HasLocationLink,
            $"the open offer: {open.ContractLabel} {open.SideText} {open.PriceText} {open.PerUnitText} at {open.LocationName}");
        Check.That(open.ExpiresText.StartsWith(string.Format(AssetsText.ExpiresDaysHours, 4, 23)[..2], StringComparison.Ordinal)
                   && open.SecurityText.Length > 0 && open.SecurityColor.StartsWith('#') && open.SecurityTip.Length > 0,
            $"the open offer's expiry and security: {open.ExpiresText} {open.SecurityText}");
        var wanted = vm.Contracts.FirstOrDefault(c => c.ContractId == ContractWanted);
        Check.That(wanted is { Offered: false } && wanted.Rest == AssetsText.ContractRestNothing && wanted.SideText == AssetsText.ContractSideWanted && wanted.RewardText == "1,500,000"
                   && wanted.ContractLabel == $"#{ContractWanted}" && wanted.LocationName == AssetsText.LocPlayerStructure,
            $"the wanted one: {wanted?.SideText} {wanted?.RewardText} {wanted?.LocationName} '{wanted?.Rest}' {wanted?.ContractLabel}");
        var own = vm.Contracts.FirstOrDefault(c => c.ContractId == ContractOwn);
        Check.That(own is { PerUnit: null, IsPublic: false } && own.PerUnitText == ""
                   && own.Rest.Contains(string.Format(MarketText.ContractContentsAndMore, "Mineral Alpha ×10, Mineral Bravo ×10", 1), StringComparison.Ordinal),
            $"the bundle: {own?.Rest}");
        Check.That(vm.Contracts.All(c => c.ContractId != ContractDone), $"a finished contract among the active ones: {Ids()}");
        Check.That(vm.Contracts[0].ContractId == ContractOpen, $"the open offer, cheapest by the unit, is not first: {Ids()}");

        vm.SelectedContractStatus = vm.ContractStatusOptions.First(o => o.Value == "Historical");
        Check.That(vm.Contracts.Select(c => c.ContractId).SequenceEqual([ContractDone]), $"historical: {Ids()}");
        var done = vm.Contracts.FirstOrDefault();
        Check.That(done is { IsActive: false } && done.ExpiresText == "—" && done.LocationName == string.Format(AssetsText.FallbackStationName, 60_999_999),
            $"the finished one: {done?.ExpiresText} {done?.LocationName}");
        vm.SelectedContractStatus = vm.ContractStatusOptions.First(o => o.Value == "All");
        Check.That(vm.Contracts.Count == 4, $"every contract: {Ids()}");
        vm.SelectedContractOwner = vm.ContractOwnerOptions.First(o => o.Value == "Public");
        Check.That(vm.Contracts.All(c => c.IsPublic) && vm.Contracts.Count == 2, $"public: {Ids()}");
        vm.SelectedContractOwner = vm.ContractOwnerOptions.First(o => o.Value == "Owned");
        Check.That(vm.Contracts.All(c => !c.IsPublic) && vm.Contracts.Count == 2, $"owned: {Ids()}");
        vm.SelectedContractOwner = null!;
        vm.SelectedContractStatus = null!;
        Check.That(vm.SelectedContractOwner.Value == "Owned" && vm.SelectedContractStatus.Value == "All", "a pick list letting go changed the filter");
        opened.Clear();
        foreach (var c in vm.Contracts) { c.OpenContract(); c.OpenLocation(); }
        Check.That(opened.Contains(("contract", ContractOwn)) && opened.Contains(("structure", FakeWorld.Citadel)), $"opened: {string.Join(", ", opened)}");
        opened.Clear();
        open.OpenContract(); open.OpenLocation();
        Check.That(opened.SequenceEqual([("public contract", (long)ContractOpen), (EntityKind.Station.ToString(), FakeWorld.Hub)]), $"opened: {string.Join(", ", opened)}");
        vm.SelectedContractOwner = vm.ContractOwnerOptions[0];
        vm.SelectedContractStatus = vm.ContractStatusOptions[0];
    }

    // Price history for the region, narrowed by period.
    private static async Task ItemsHistoryAsync(ItemBrowserViewModel vm)
    {
        if (!Check.That(vm.HasPriceHistoryRegions && vm.HistoryRegions.Any(r => r.RegionId == FakeWorld.Region), "no price-history region offered")) return;
        Check.That(vm.TrySelectHistoryRegion("alpha").StartsWith("Price-history region set to Reg-Alpha", StringComparison.Ordinal), "the region picked by name");
        Check.That(vm.TrySelectHistoryRegion("Nowhere").StartsWith("No price-history region matching 'Nowhere'", StringComparison.Ordinal), "a region no name matches");
        Check.Equal("Showing the price history tab.", vm.ShowDetailTab("price history"), "the Price History tab");
        await vm.LoadPriceHistoryAsync();
        if (!await Ui.Expect(() => !vm.IsLoadingHistory && vm.HistoryRows.Count >= 4, $"{vm.HistoryRows.Count} day(s) of history, not the 4 seeded", 15)) return;
        Check.That(vm.HistorySeries.Length > 0 && vm.HistoryXAxes.Length > 0 && vm.HistoryYAxes.Length > 0 && !vm.HistoryIsEmpty, "no chart drawn");
        var days = vm.HistoryRows.Select(r => r.Date).ToList();
        foreach (var period in vm.PeriodOptions.Where(p => p.Days > 0))
        {
            vm.SelectedPeriod = period;
            var cutoff = DateTime.UtcNow.AddDays(-period.Days).ToString("yyyy-MM-dd");
            Check.Equal(days.Count(d => string.CompareOrdinal(d, cutoff) >= 0), vm.HistoryRows.Count, $"days of history in the last {period.Days}");
        }
        vm.SelectedPeriod = vm.PeriodOptions[0];

        await vm.LoadDerivedHistoryAsync();
        vm.SelectedDerivedPeriod = vm.PeriodOptions.First(p => p.Days == 90);
        Check.That(!vm.IsLoadingDerived, "the derived history still loading");
        vm.SelectedDerivedPeriod = vm.PeriodOptions[0];
    }

    // The print's activities, in the game's order, each with what it makes, uses and needs.
    private static async Task ItemsBlueprintAsync(ItemBrowserViewModel vm)
    {
        await ShowItemAsync(vm, FakeWorld.PartPrint, "the component blueprint");
        var bp = vm.SelectedItem!.BlueprintDetail;
        if (!Check.That(bp is not null && vm.SelectedItem.IsBlueprint, "the print shows no blueprint detail")) return;
        Check.That(bp!.Activities.Select(a => a.ActivityKey).SequenceEqual(["manufacturing", "invention", "copying", "research_time"]) && bp.HasMultipleActivities && bp.MaxProductionLimit == 100,
            $"activities: {string.Join(", ", bp.Activities.Select(a => a.ActivityKey))}");
        var make = bp.Activities[0];
        Check.That(make.ActivityLabel == AssetsText.ActivityManufacturing && make.HasProducts && make.HasMaterials && make.HasSkills
                   && make.Products[0] is { ProductTypeId: FakeWorld.Part, HasProbability: false, QuantityText: "1" },
            $"manufacturing: {make.ActivityLabel}");
        var invent = bp.Activities[1];
        Check.That(invent.ActivityLabel == AssetsText.ActivityInvention && invent.Products[0] is { HasProbability: true, ProbabilityText: var p, QuantityText: "2" } && p == $"{0.3:P0}"
                   && invent.HasMaterials && !invent.HasSkills, $"invention: {invent.ActivityLabel}");
        Check.That(bp.Activities[2].ActivityLabel == AssetsText.ActivityCopying && bp.Activities[2].Skills[0].LevelRoman == "II", "copying");
        Check.That(bp.Activities[3] is { HasProducts: false, HasMaterials: false } && bp.Activities[3].ActivityLabel == AssetsText.ActivityTeResearch
                   && bp.Activities[3].Skills[0].LevelRoman == "IV", "time research");
        vm.SelectedBpActivity = bp.Activities[1];
        Check.That(vm.SelectedBpActivity == bp.Activities[1], "the invention activity not kept");
    }

    // A skill: what it is needed for, level by level, the hull at 3 and the print's jobs at 1, 2 and 4.
    private static async Task ItemsSkillAsync(ItemBrowserViewModel vm)
    {
        await ShowItemAsync(vm, FakeWorld.SkillBase + 1, "Test Skill Two");
        Check.That(vm.SelectedItem!.IsSkill, "the skill does not read as one");
        Check.That(vm.HasItemsAtLevel2 && vm.HasItemsAtLevel3 && vm.HasItemsAtLevel4 && !vm.HasItemsAtLevel1 && !vm.HasItemsAtLevel5,
            $"levels with something: {string.Join(", ", vm.SelectedItem.RequiredForByLevel.Keys)}");
        await vm.SetRequiredForLevelCommand.Execute("3").ToTask();
        Check.That(vm.IsRequiredForLevel3 && vm.RequiredForGroups.SelectMany(g => g.Items).Any(i => i is { TypeId: FakeWorld.Hull, LevelRoman: "III" }) && vm.HasRequiredForGroups,
            $"level 3: {string.Join(", ", vm.RequiredForGroups.SelectMany(g => g.Items).Select(i => i.ItemName))}");
        await vm.SetRequiredForLevelCommand.Execute("2").ToTask();
        Check.That(vm.IsRequiredForLevel2 && vm.RequiredForGroups.Any(g => g.CategoryName == AssetsText.ActivityCopying), $"level 2: {string.Join(", ", vm.RequiredForGroups.Select(g => g.CategoryName))}");
        await vm.SetRequiredForLevelCommand.Execute("4").ToTask();
        Check.That(vm.IsRequiredForLevel4 && vm.RequiredForGroups.Any(g => g.CategoryName == AssetsText.ActivityTimeResearch), $"level 4: {string.Join(", ", vm.RequiredForGroups.Select(g => g.CategoryName))}");
        await vm.SetRequiredForLevelCommand.Execute("five").ToTask();
        Check.That(vm.IsRequiredForLevel4, "a level that is no number changed it");
        await vm.SetRequiredForLevelCommand.Execute("1").ToTask();
        Check.That(vm.IsRequiredForLevel1 && !vm.HasRequiredForGroups, "level 1, nothing");
        Check.Equal("Showing the required for tab.", vm.ShowDetailTab("required_for"), "Required For on a skill");
    }

    // Reprocessing: the ore into minerals, and a mineral from both the ore and the component, filtered.
    private static async Task ItemsReprocessAsync(ItemBrowserViewModel vm)
    {
        await ShowItemAsync(vm, FakeWorld.Ore, "Test Ore");
        var to = vm.SelectedItem!.ReprocessedTo;
        Check.That(to.Count == 2 && to[0].OutputTypeId == FakeWorld.MinA && to[0].Yield == RefineYield.Apply(400, to[0].Rate) && to[0].YieldText == to[0].Yield.ToString("N0"),
            $"the ore gives: {string.Join(", ", to.Select(o => $"{o.OutputName} {o.YieldText}"))}");
        Check.That(to.Any(o => o.OutputTypeId == FakeWorld.MinB && (o.Yield > 0 || o.YieldText == "<1")), "the one unit of Mineral Bravo");
        Check.That(vm.SelectedItem.HasReprocessedTo && vm.SelectedItem.HasIndustry && vm.SelectedItem.RefineRateText.Length > 0, "the ore's industry tab is empty");

        await ShowItemAsync(vm, FakeWorld.MinA, "Mineral Alpha");
        var from = vm.ReprocessedFromShown;
        Check.That(from.Count == 2 && from[0].Yield >= from[1].Yield && from.All(s => s.RateText.EndsWith('%') && s.BatchText.Length > 0),
            $"Mineral Alpha from: {string.Join(", ", from.Select(s => $"{s.SourceName} {s.YieldText} {s.RateText}"))}");
        vm.SelectedReprocessSourceFilter = vm.ReprocessSourceFilters.First(f => f.Value == "Ore");
        Check.That(vm.ReprocessedFromShown.Count == 1 && vm.ReprocessedFromShown[0].IsOre, "only the ore");
        vm.SelectedReprocessSourceFilter = vm.ReprocessSourceFilters.First(f => f.Value == "Non Ore");
        Check.That(vm.ReprocessedFromShown.Count == 1 && !vm.ReprocessedFromShown[0].IsOre && !vm.ReprocessedFromFilteredEmpty, "only the component");
        vm.SelectedReprocessSourceFilter = vm.ReprocessSourceFilters.First(f => f.Value == "Non Ore");
        vm.SelectedReprocessSourceFilter = null!;
        Check.That(vm.SelectedReprocessSourceFilter.Value == "Non Ore", "a pick list letting go changed the reprocessing filter");
        vm.SelectedReprocessSourceFilter = vm.ReprocessSourceFilters[0];
        Check.That(vm.ReprocessedFromShown.Count == 2, "every source again");
    }

    // The item's stacks: the pilots' own, or every owner's; grouped three ways.
    private static async Task ItemsAssetsAsync(ItemBrowserViewModel vm)
    {
        await ShowItemAsync(vm, FakeWorld.Part, "Test Component");
        await Ui.Expect(() => vm.HasAssets, "no stacks of the component", 15);
        var personal = vm.AssetsSummary;
        vm.SelectedAssetScope = vm.AssetScopeOptions.First(o => o.Key == "all");
        await Ui.Expect(() => vm.AssetsSummary != personal || vm.HasAssets, "every owner's stacks not loaded", 15);
        Check.Equal("all", vm.SelectedAssetScope.Key, "the scope picked");
        vm.SelectedAssetScope = null!;
        Check.Equal("all", vm.SelectedAssetScope.Key, "a pick list letting go changed the scope");
        foreach (var g in vm.AssetGroupOptions.Reverse())
        {
            vm.SelectedAssetGroup = g;
            Check.Equal(g.Value, vm.SelectedAssetGroup.Value, $"grouped by {g.Value}");
            Check.Equal(g.Value == "None" ? 0 : 1, vm.AssetsView.GroupDescriptions.Count, $"grouping by {g.Value}");
        }
        vm.SelectedAssetGroup = null!;
        Check.Equal("Location", vm.SelectedAssetGroup.Value, "a pick list letting go changed the grouping");
        // Sorting by a column keeps the group first.
        vm.SelectedAssetGroup = vm.AssetGroupOptions.First(o => o.Value == "Owner");
        // A header click replaces the sort: cleared, then the column.
        var sorts = vm.AssetsView.SortDescriptions;
        sorts.Clear();
        sorts.Add(Avalonia.Collections.DataGridSortDescription.FromPath("Quantity"));
        Check.That(sorts.Select(d => d.PropertyPath).SequenceEqual(["Owner", "Quantity"]),
            $"the group not kept first under a sort: {string.Join(", ", sorts.Select(d => d.PropertyPath))}");
        vm.SelectedAssetScope = vm.AssetScopeOptions[1];
        vm.SelectedAssetGroup = vm.AssetGroupOptions[0];
    }

    // Back and forward through what was shown; the tree and the search follow.
    private static async Task ItemsNavigationAsync(ItemBrowserViewModel vm)
    {
        await ShowItemAsync(vm, FakeWorld.Hull, "Testhull");
        await ShowItemAsync(vm, FakeWorld.Part, "Test Component");
        Check.That(vm.CanGoBack && !vm.CanGoForward, "back, not forward, after two items");
        await vm.GoBackCommand.Execute().ToTask();
        await Ui.Expect(() => vm.SelectedItem?.TypeId == FakeWorld.Hull, "back did not show the hull", 15);
        Check.That(vm.CanGoForward, "nothing to go forward to");
        await vm.GoForwardCommand.Execute().ToTask();
        await Ui.Expect(() => vm.SelectedItem?.TypeId == FakeWorld.Part, "forward did not show the component", 15);
        // Two more, two back, and somewhere new: forward is forgotten.
        await vm.NavigateToItemCommand.Execute(FakeWorld.MinA).ToTask();
        await vm.NavigateToItemCommand.Execute(FakeWorld.MinB).ToTask();
        await vm.NavigateToItemCommand.Execute(FakeWorld.MinB).ToTask();   // already shown: no step
        await vm.GoBackCommand.Execute().ToTask();
        await vm.GoBackCommand.Execute().ToTask();
        await Ui.Expect(() => vm.SelectedItem?.TypeId == FakeWorld.Part, $"two back from Mineral Bravo is not the component: {vm.SelectedItem?.Name}", 15);
        await vm.NavigateToItemCommand.Execute(FakeWorld.Ore).ToTask();
        Check.That(!vm.CanGoForward && vm.CanGoBack, "forward kept after going somewhere new");

        // Picked from the tree or the search.
        vm.SelectedNode = new TypeNode { TypeId = FakeWorld.Hauler, Name = "Testhauler" };
        await Ui.Expect(() => vm.SelectedItem?.TypeId == FakeWorld.Hauler, "picking the hauler from the tree did not show it", 15);
        vm.SearchText = "Testha";
        await Ui.Expect(() => vm.SearchResults.Any(r => r.TypeId == FakeWorld.Hauler) && vm.IsSearching, "searching 'Testha' found no hauler", 10);
        vm.SearchText = "";
        await vm.NavigateToTypeAsync(FakeWorld.Hull, "Testhull");
        await Ui.Expect(() => vm.SelectedItem?.TypeId == FakeWorld.Hull, "the hull by name", 15);
    }

    // The quickbar: items added, into folders made, renamed, moved, and taken out again.
    private static async Task ItemsQuickbarAsync(ItemBrowserViewModel vm)
    {
        vm.LeftTabIndex = ItemBrowserViewModel.LeftTabQuickbar;
        await vm.LoadQuickbarAsync();
        var startCount = vm.Quickbar.Count;
        Check.That(!vm.IsInQuickbar && vm.QuickbarButtonText == AssetsText.BtnAddToQuickbar && vm.QuickbarButtonTip == AssetsText.TipAddToQuickbar, "the hull already on the quickbar");
        await vm.ToggleQuickbarCommand.Execute().ToTask();
        Check.That(vm.IsInQuickbar && vm.QuickbarHas(FakeWorld.Hull) && vm.QuickbarButtonText == AssetsText.BtnInQuickbar
                   && vm.Status == string.Format(AssetsText.StatusAddedToQuickbar, "Testhull"), $"the hull not added: {vm.Status}");
        // Nothing to change: the quickbar's transaction is let go uncommitted, and is not reported
        // as still open (the checkpoint pass logged that thirty seconds later as a lock held).
        var asked = DateTimeOffset.UtcNow;
        await vm.AddToQuickbarAsync(FakeWorld.Hull);
        Check.Equal(string.Format(AssetsText.StatusAlreadyInQuickbar, "Testhull"), vm.Status, "the hull added twice");
        await Ui.Expect(() => EveConsole.Data.WriteContentionInterceptor.OldestOpenTransaction() < DateTimeOffset.UtcNow - asked,
            "a transaction let go without a commit is still counted as open", 5);

        await vm.NewQuickbarFolderAsync("Harness Ships", null);
        var folder = vm.Quickbar.FirstOrDefault(n => n is { IsFolder: true, Name: "Harness Ships" });
        if (!Check.That(folder?.FolderId is not null, "the new folder is not on the quickbar")) return;
        var folderId = folder!.FolderId!;
        await vm.NewQuickbarFolderAsync("Harness Inner", folderId);
        var inner = vm.Quickbar.First(n => n.FolderId == folderId).Children.FirstOrDefault(n => n.IsFolder);
        Check.That(inner?.Name == "Harness Inner", "the folder inside it");
        await vm.MoveQuickbarItemAsync(FakeWorld.Hull, folderId);
        var moved = vm.Quickbar.First(n => n.FolderId == folderId);
        Check.That(moved.IsExpanded && moved.Children.Any(c => c.TypeId == FakeWorld.Hull) && vm.Quickbar.All(n => n.TypeId != FakeWorld.Hull),
            "the hull not moved into the folder, or the folder not opened");
        Check.That(moved.Children[0].IsFolder, "folders not listed before items");
        moved.IsExpanded = false;
        await vm.AddToQuickbarAsync(FakeWorld.Part, folderId);
        Check.That(vm.Quickbar.First(n => n.FolderId == folderId).IsExpanded, "adding into a closed folder did not open it");

        var destinations = vm.QuickbarDestinations();
        Check.That(destinations[0] == (null, AssetsText.QuickbarTopLevel) && destinations.Any(d => d.Label == "Harness Ships")
                   && destinations.Any(d => d.Label == "Harness Ships › Harness Inner"), string.Join(" | ", destinations.Select(d => d.Label)));
        var forFolder = vm.QuickbarDestinations(folderId);
        Check.That(forFolder.All(d => d.FolderId != folderId && d.Label != "Harness Ships › Harness Inner"), "a folder may be moved into itself");

        await vm.RenameQuickbarFolderAsync(folderId, "Harness Hulls");
        Check.That(vm.Quickbar.Any(n => n.Name == "Harness Hulls"), "not renamed");
        await vm.MoveQuickbarFolderAsync(inner!.FolderId!, null);
        Check.That(vm.Quickbar.Any(n => n is { IsFolder: true, Name: "Harness Inner" }), "the inner folder not moved to the top");

        vm.SelectedQuickbarNode = vm.Quickbar.First(n => n.FolderId == folderId).Children.First(c => c.TypeId == FakeWorld.Part);
        await Ui.Expect(() => vm.SelectedItem?.TypeId == FakeWorld.Part, "picking from the quickbar did not show the component", 15);
        await vm.RemoveFromQuickbarAsync(FakeWorld.Part);
        Check.Equal(string.Format(AssetsText.StatusRemovedFromQuickbar, "Test Component"), vm.Status, "the component taken off");
        await vm.ToggleQuickbarCommand.Execute().ToTask();   // the component is shown, and now off: on again
        await vm.RemoveFromQuickbarAsync(FakeWorld.Part);
        await vm.RemoveFromQuickbarAsync(FakeWorld.Hull);
        await vm.DeleteQuickbarFolderAsync(folderId);
        await vm.DeleteQuickbarFolderAsync(inner.FolderId!);
        Check.Equal(startCount, vm.Quickbar.Count, "the quickbar not as it was");
        vm.LeftTabIndex = ItemBrowserViewModel.LeftTabBrowse;
    }
}
