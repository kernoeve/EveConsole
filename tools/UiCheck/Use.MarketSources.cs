using System.Reactive.Threading.Tasks;
using EveConsole.Api;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  Settings → Market, on a screen of its own beside the market viewer: price sources added, a
//  place looked up by id (a station the game data has, one it has not, the citadel with and
//  without a pilot to ask), found by name and used, edited and saved as typed; the citadel's own
//  market and a region's read from the made-up ESI; the defaults saved; the sources removed again.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    private static async Task MarketSourcesAsync(Tool t)
    {
        var s = Ui.Services;
        var before = await IdsOfPriceSourcesAsync();
        // ⚠️ Without the build costs a refresh starts after it: on the made-up world (its parks set up
        // earlier in the pass) they log what that world lacks, which is not what is checked here.
        var pricing = s.GetRequiredService<MarketPricingService>();
        var afterRefresh = pricing.AfterRefresh;
        pricing.AfterRefresh = null;
        var vm = new MarketSettingsViewModel(s.GetRequiredService<MarketSources>(), s.GetRequiredService<GameData>(),
            s.GetRequiredService<IndyParkStore>(), pricing, s.GetRequiredService<EsiClient>(),
            Ui.Vm.CharacterVm.Characters, s.GetService<BuildCostService>(), s.GetService<AppPreferencesService>());
        var markupBefore = 0m;
        try
        {
            await Ui.Expect(() => vm.CharacterOptions.Count > 0 && vm.RegionOptions.Count > 0, "no pilots or regions to choose from", 20);
            markupBefore = vm.MissingPriceMarkupPct;
            Check.That(MarketPricingConfigVm.MethodChoices.Count == 3 && vm.PriceTypes.Count > 0, "the methods and price types");

            // A citadel's market, read by a pilot that may dock there.
            await vm.AddCommand.Execute().ToTask();
            var citadel = vm.Selected!;
            Check.That(vm.Configs.Contains(citadel) && vm.Status == SettingsText.MarketSourceAdded && citadel.IsEsiRegion, "a new source");
            citadel.Method = MarketPricingConfigVm.MethodChoices.First(c => c.Value == MarketMethod.PlayerStructure);
            Check.That(citadel.MethodKey == MarketMethod.PlayerStructure && citadel.MethodBadge == "ESI" && citadel.HasRawOrders, "the source made a structure's");
            citadel.Method = null!;   // a drop-down refilling says nothing
            Check.Equal(MarketMethod.PlayerStructure, citadel.MethodKey, "a method of null");

            await MarketLookupsAsync(vm, citadel);
            await MarketSearchAsync(vm, citadel);

            citadel.SelectedAuthChar = vm.CharacterOptions.First(o => o.CharId == FakeWorld.AlphaId);
            await vm.FlushAsync();
            await ExpectStoredAsync(async () => (await StoredSourceAsync(citadel.Id)) is { Method: MarketMethod.PlayerStructure, LocationId: FakeWorld.Citadel } c && c.AuthCharId == FakeWorld.AlphaId,
                "the source as edited was not saved", 10);
            Check.That(vm.Status == string.Format(SettingsText.MarketSourceSaved, citadel.DisplayName), $"saving said: {vm.Status}");

            await vm.RefreshSelectedCommand.Execute().ToTask();
            Check.That(vm.Status == string.Format(SettingsText.MarketRefreshComplete, citadel.LastRefreshedText, citadel.LastStatus) && !vm.IsBusy,
                $"refreshing the citadel's market: {vm.Status}");
            var citadelOrders = await CountRawOrdersAsync(citadel.Id);
            Check.That(citadelOrders > 0 && vm.StationFilterOptions.Count > 0, $"{citadelOrders} order(s) read from the citadel's market");

            // A region's market, then every source at once.
            await vm.AddCommand.Execute().ToTask();
            var region = vm.Selected!;
            region.SelectedRegion = vm.RegionOptions.First(r => r.RegionId == FakeWorld.Region);
            Check.That(region.LocationIdText == FakeWorld.Region.ToString() && region.LocationName == region.SelectedRegion!.Name && !region.HasErrors,
                "picking the region did not set the source to it");
            await vm.FlushAsync();
            await vm.RefreshAllCommand.Execute().ToTask();
            Check.That(vm.Status == SettingsText.MarketRefreshedAll && !vm.IsBusy, $"refreshing every source: {vm.Status}");
            Check.That(await CountRawOrdersAsync(vm.Configs.First(c => c.LocationIdText == FakeWorld.Region.ToString()).Id) > 0, "nothing read from the region's market");

            // The defaults: the citadel's prices for the assets, a markup; saved.
            vm.SelectedAssetConfig = vm.Configs.First(c => c.LocationIdText == FakeWorld.Citadel.ToString());
            vm.MissingPriceMarkupPct = markupBefore + 7;
            await vm.FlushAsync();
            await ExpectStoredAsync(async () => (await StoredDefaultsAsync()) is { } d && d.MissingPriceMarkupPct == markupBefore + 7, "the defaults were not saved", 10);

            await BuildCostHaulAsync(vm);

            // Removed: the source shown last, and the citadel the assets were priced by, which lets go of it.
            while (vm.Configs.FirstOrDefault(c => !before.Contains(c.Id)) is { } mine)
            {
                vm.Selected = mine;
                var count = vm.Configs.Count;
                await vm.RemoveCommand.Execute().ToTask();
                Check.That(vm.Configs.Count == count - 1 && vm.Status == SettingsText.MarketSourceRemoved, "a source was not removed");
            }
            Check.That(vm.SelectedAssetConfig is null || before.Contains(vm.SelectedAssetConfig.Id), "the assets are still priced by a source removed");
            Check.That(await CountRawOrdersAsync(citadel.Id) == 0, "a removed source's orders were kept");
        }
        finally
        {
            pricing.AfterRefresh = afterRefresh;
            vm.MissingPriceMarkupPct = markupBefore;
            await vm.FlushAsync();
            foreach (var id in (await IdsOfPriceSourcesAsync()).Except(before))
            {
                await using var db = await Ui.Db.CreateDbContextAsync();
                await db.MarketRawOrders.Where(o => o.ConfigId == id).ExecuteDeleteAsync();
                await db.MarketItemPrices.Where(o => o.ConfigId == id).ExecuteDeleteAsync();
                await db.MarketPricingConfigs.Where(c => c.Id == id).ExecuteDeleteAsync();
            }
        }
    }

    // The hauling rate on bought materials: 0 with nothing stored, saved as typed with the stored costs
    // worked out again, and no row left behind by 0 or an emptied box.
    private static async Task BuildCostHaulAsync(MarketSettingsViewModel vm)
    {
        var prefs = Ui.Services.GetRequiredService<AppPreferencesService>();
        await vm.LoadBuildCostParksAsync();
        Check.That(vm.BuildCostHaulIskPerM3 == 0m && prefs.Get(BuildCostService.HaulKey) is null, $"hauling starts at {vm.BuildCostHaulIskPerM3}");
        await vm.FlushAsync();
        Check.That(vm.BuildCostStatus == "", $"loading the hauling rate started a recalculation: {vm.BuildCostStatus}");

        vm.BuildCostHaulIskPerM3 = 412.5m;
        await vm.FlushAsync();
        Check.Equal("412.5", prefs.Get(BuildCostService.HaulKey) ?? "", "the hauling rate stored");
        Check.That(vm.BuildCostStatus != "", "a changed hauling rate did not start a recalculation");
        await Ui.Expect(() => vm.BuildCostStatus != SettingsText.MarketRecalculating, "the recalculation did not finish", 60);
        await vm.LoadBuildCostParksAsync();
        Check.That(vm.BuildCostHaulIskPerM3 == 412.5m, $"the hauling rate read back: {vm.BuildCostHaulIskPerM3}");

        vm.BuildCostHaulIskPerM3 = null;   // the box emptied
        await vm.FlushAsync();
        Check.That(prefs.Get(BuildCostService.HaulKey) is null, "an emptied hauling box left a rate behind");
        await Ui.Expect(() => vm.BuildCostStatus != SettingsText.MarketRecalculating, "the recalculation back to none did not finish", 60);
    }

    // A place looked up by its id: wrong, a station the game data knows, one it does not, the citadel.
    private static async Task MarketLookupsAsync(MarketSettingsViewModel vm, MarketPricingConfigVm source)
    {
        source.LocationIdText = "not an id";
        await Ui.Expect(() => source.ResolvedLocationName == SettingsText.MarketInvalidId && source.HasErrors, $"an id that is none: {source.ResolvedLocationName}");
        Check.That(source.GetErrors(nameof(MarketPricingConfigVm.LocationIdText)).Cast<object>().Any(), "no error shown for an id that is none");
        source.LocationIdText = FakeWorld.Hub.ToString();
        await Ui.Expect(() => source.ResolvedLocationName == "Sys-Alpha I - Hub" && source.PlaceName == "Sys-Alpha I - Hub", $"a station in the game data: {source.ResolvedLocationName}");
        source.LocationIdText = "60999999";
        await Ui.Expect(() => source.ResolvedLocationName == SettingsText.MarketStationNotFound, $"a station nowhere: {source.ResolvedLocationName}");
        source.SelectedAuthChar = null;
        source.LocationIdText = FakeWorld.Citadel.ToString();
        await Ui.Expect(() => source.ResolvedLocationName == SettingsText.MarketSelectAuthChar, $"a structure with no pilot to ask: {source.ResolvedLocationName}");
        source.SelectedAuthChar = vm.CharacterOptions.First(o => o.CharId == FakeWorld.AlphaId);
        source.LocationIdText = "";
        source.LocationIdText = FakeWorld.Citadel.ToString();
        await Ui.Expect(() => source.ResolvedLocationName == FakeWorld.CitadelName && !source.IsResolvingLocation, $"the citadel: {source.ResolvedLocationName}");
        source.LocationIdText = "1099999999999";
        await Ui.Expect(() => source.ResolvedLocationName == SettingsText.MarketStructureNotFound, $"a structure nowhere: {source.ResolvedLocationName}");
    }

    // A place found by name and used.
    private static async Task MarketSearchAsync(MarketSettingsViewModel vm, MarketPricingConfigVm source)
    {
        vm.LocationSearch = "";
        await vm.SearchLocationsCommand.Execute().ToTask();
        Check.That(vm.LocationResults.Count == 0, "searching for nothing found something");
        vm.LocationSearch = "Sys-Alpha";
        await vm.SearchLocationsCommand.Execute().ToTask();
        Check.That(vm.LocationResults.Any(r => r.Id == FakeWorld.Hub && r.Category == SettingsText.MarketResultStation)
                   && vm.LocationResults.Any(r => r.Id == FakeWorld.Citadel && r.Name == FakeWorld.CitadelName)
                   && vm.SearchStatus == string.Format(SettingsText.MarketResultCount, vm.LocationResults.Count),
            $"found: {string.Join(", ", vm.LocationResults.Select(r => r.DisplayName))} ({vm.SearchStatus})");
        Check.That(vm.LocationResults.Select(r => r.DisplayName).SequenceEqual(vm.LocationResults.Select(r => r.DisplayName).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)),
            "the places found are not in order");
        vm.SelectedLocationResult = vm.LocationResults.First(r => r.Id == FakeWorld.Citadel);
        Check.That(vm.HasLocationResult, "a place picked is not marked");
        vm.UseSelectedLocationCommand.Execute().Subscribe();
        Check.That(source.LocationIdText == FakeWorld.Citadel.ToString() && source.LocationName == FakeWorld.CitadelName && vm.LocationSearch == ""
                   && vm.LocationResults.Count == 0 && vm.SearchStatus == SettingsText.MarketLocationApplied && vm.SelectedLocationResult is null,
            "the place found was not used");
        vm.UseSelectedLocationCommand.Execute().Subscribe();   // nothing picked: nothing changes
        Check.Equal(FakeWorld.Citadel.ToString(), source.LocationIdText, "using nothing");

        vm.LocationSearch = "Nowhere Of That Name";
        await vm.SearchLocationsCommand.Execute().ToTask();
        Check.That(vm.LocationResults.Count == 0 && vm.SearchStatus == SettingsText.MarketNoResults, $"a search finding nothing: {vm.SearchStatus}");
        vm.LocationSearch = "";
    }

    /// <summary>Ui.Expect for what is read back from the database.</summary>
    private static async Task ExpectStoredAsync(Func<Task<bool>> condition, string what, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) { Check.Fail(what); return; }
            await Ui.Settle(100);
        }
        Check.That(true, what);
    }

    private static async Task<HashSet<int>> IdsOfPriceSourcesAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return [.. await db.MarketPricingConfigs.Select(c => c.Id).ToListAsync()];
    }

    private static async Task<MarketPricingConfig?> StoredSourceAsync(int id)
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.MarketPricingConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
    }

    private static async Task<int> CountRawOrdersAsync(int configId)
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.MarketRawOrders.CountAsync(o => o.ConfigId == configId);
    }

    private static async Task<MarketDefaultSettings?> StoredDefaultsAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        return await db.MarketDefaultSettings.AsNoTracking().FirstOrDefaultAsync();
    }
}
