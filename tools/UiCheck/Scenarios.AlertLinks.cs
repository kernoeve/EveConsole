using Avalonia.Controls;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ── An Overview alert opens on what it counted ───────────────────────────────
// Guards the five alerts whose tool lists exactly their rows: as many as the alert says, whatever the tool's own filters were
// and whether or not it was open; that it says so, and one click brings the own filters back; and that an alert seen to by the
// time it is opened says that instead of showing an empty list.
static partial class Scenarios
{
    private const long LinkPilot = 990_000_361, LinkCorp = 990_362, LinkOther = 990_000_363, LinkStation = 60_990_361, LinkPlant = 1_099_000_000_361;
    private const int  LinkItem = 990_361;   // to 990_366, one for each standing order

    private static async Task AlertLinks()
    {
        await AlertLinksUnseedAsync();
        await AlertLinksSeedAsync();
        try
        {
            // Closed: the tool is made by the click.
            foreach (var id in new[] { "industry", "contracts", "standing_buy_orders" }) Ui.CloseTool(id);
            await JobsLinksAsync();
            await StandingLinksAsync();
            await ContractLinksAsync();
        }
        finally { await AlertLinksUnseedAsync(); }
    }

    /// <summary>The alert as the Overview has it now; null when there is none.</summary>
    private static async Task<OverviewAlert?> AlertAsync(AlertSubject subject)
    {
        var all = new AlertSettings();
        foreach (var p in typeof(AlertSettings).GetProperties().Where(p => p.PropertyType == typeof(bool) && p.CanWrite)) p.SetValue(all, true);
        var failed = false;
        var alerts = await Task.Run(() => Ui.Services.GetRequiredService<OverviewAlerts>().EvaluateAsync([LinkPilot], all, () => failed = true));
        Check.That(!failed, "an alert could not be worked out");
        return alerts.SingleOrDefault(a => a.Subject == subject);
    }

    /// <summary>
    /// Clicks the alert, and checks the list against its count and against the rows known to be behind it. Then the bar that says
    /// so, that the own filters are out of reach meanwhile, and Show everything.
    /// </summary>
    private static async Task<T?> FollowAsync<T>(AlertSubject subject, string tool, long[] wanted, Func<T, IEnumerable<long>> rows, Func<T, AlertFilterVm> filter,
                                                 string? filters, string shot) where T : class
    {
        var alert = await AlertAsync(subject);
        if (!Check.That(alert is not null, $"{subject}: no alert")) return null;
        Check.Equal(wanted.Length, (int)alert!.Count, $"{subject}: what the alert counts");
        var open = Ui.Vm.AllTabs.FirstOrDefault(t => t.Id == tool)?.ViewModel as T;
        var before = open is null ? null : rows(open).Order().ToList();

        Ui.Vm.OverviewVm.NavigateToAlertRows!(subject);
        var (window, view, made) = await Ui.OpenTool(tool);
        if (made is not T vm || view is null || window is null) { Check.Fail($"{subject}: {tool} did not open"); return null; }
        string Ids() => string.Join(",", rows(vm).Order());
        await Ui.Expect(() => Ids() == string.Join(",", wanted.Order()), $"{subject}: the list does not show what the alert counted: {string.Join(",", wanted.Order())} expected");
        Check.Equal(string.Join(",", wanted.Order()), Ids(), $"{subject}: the rows listed");
        await Ui.Settle(300);
        Check.Equal((int)alert.Count, rows(vm).Count(), $"{subject}: as many rows as the alert says, a moment later too");

        var bar = Ui.All<AlertFilterBar>(view).Single();
        Check.That(bar.IsEffectivelyVisible && filter(vm).IsOn, $"{subject}: nothing says that the list is cut down");
        Check.Equal(string.Format(OverviewText.AlertFilterShowing, alert.Message), filter(vm).Text, $"{subject}: what the bar says");
        if (filters is not null) Check.That(Ui.Named<Control>(view, filters) is { IsEffectivelyEnabled: false }, $"{subject}: the own filters can be changed under the alert's");
        Ui.Shot(window, shot);

        await Ui.Click(Ui.Named<Button>(bar, "ShowAllButton"), "Show everything");
        await Ui.Settle(300);
        Check.That(!bar.IsVisible && filter(vm).IsOff, $"{subject}: the bar stays after Show everything");
        if (filters is not null) Check.That(Ui.Named<Control>(view, filters) is { IsEffectivelyEnabled: true }, $"{subject}: the own filters do not come back");
        if (before is not null) await Ui.Expect(() => rows(vm).Order().SequenceEqual(before), $"{subject}: the list is not as it was before the alert");
        return vm;
    }

    /// <summary>An alert clicked after what it was about has been seen to.</summary>
    private static async Task DealtWithAsync(AlertSubject subject, Func<int> rows, AlertFilterVm filter)
    {
        Check.That(await AlertAsync(subject) is null, $"{subject}: still an alert once all of it is seen to");
        Ui.Vm.OverviewVm.NavigateToAlertRows!(subject);
        await Ui.Expect(() => filter.Text == OverviewText.AlertFilterDone && rows() == 0, $"{subject}: seen to, it shows {rows()} row(s) and '{filter.Text}'");
        filter.ShowAllCommand.Execute().Subscribe();
        await Ui.Settle(200);
    }

    private static async Task JobsLinksAsync()
    {
        static IEnumerable<long> Rows(IndustryBrowserViewModel vm) => vm.Rows.Select(r => long.Parse(r["Job Id"], System.Globalization.CultureInfo.InvariantCulture));
        long[] ready = [990_361_01, 990_361_02, 990_361_03], unrigged = [990_361_04, 990_361_05];

        // Not open yet: the view asks for the running jobs as it appears, which must not win.
        if (await FollowAsync<IndustryBrowserViewModel>(AlertSubject.JobsReady, "industry", ready, Rows, v => v.AlertFilter, "Filters", "scenario-alert-jobs-ready") is not { } vm) return;
        await Ui.Expect(() => Rows(vm).Any() && vm.Rows.All(r => r["Status"] == "Active"), "without the alert, the list is not of the running jobs");

        // Open, with filters of the user's own.
        var view   = Ui.ViewOf(vm).View!;
        var status = Ui.Named<ComboBox>(view, "StatusPicker")!;
        await Ui.Select(status, status.Items.OfType<Choice<string>>().First(c => c.Value == "delivered"));
        await Ui.Click(Ui.All<Button>(view).First(b => b.IsEffectivelyVisible && b.Content as string == IndustryText.Apply), "Apply");
        await Ui.Expect(() => Rows(vm).SequenceEqual([990_361_08L]), "the delivered job is not the one listed");
        await FollowAsync<IndustryBrowserViewModel>(AlertSubject.JobsUnrigged, "industry", unrigged, Rows, v => v.AlertFilter, "Filters", "scenario-alert-jobs-unrigged");
        Check.Equal("delivered", (status.SelectedItem as Choice<string>)?.Value, "the status filter after the alert");

        // One alert after another, without going back in between; and read again as after a longer time away.
        Ui.Vm.OverviewVm.NavigateToAlertRows!(AlertSubject.JobsUnrigged);
        Ui.Vm.OverviewVm.NavigateToAlertRows!(AlertSubject.JobsReady);
        await Ui.Expect(() => Rows(vm).Order().SequenceEqual(ready), $"a second alert over the first shows {string.Join(",", Rows(vm))}");
        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.EsiIndustryJobs.Where(j => j.JobId == 990_361_01).ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, "delivered"));
        await vm.ReloadAsync();
        await Ui.Expect(() => Rows(vm).Order().SequenceEqual(ready.Skip(1)), $"with one delivered, the alert's list shows {string.Join(",", Rows(vm))}");
        await Ui.Expect(() => vm.AlertFilter.Text.Contains('2', StringComparison.Ordinal), $"with one delivered, the bar says '{vm.AlertFilter.Text}'");

        // The agent's filter is asked for by the user: it takes the alert's place.
        await vm.ApplyAgentFilterAsync(null, "delivered", null, null);
        await Ui.Expect(() => vm.AlertFilter.IsOff && Rows(vm).Order().SequenceEqual([990_361_01L, 990_361_08L]), $"a filter set by the agent shows {string.Join(",", Rows(vm))}");

        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.EsiIndustryJobs.Where(j => j.OwnerId == LinkPilot || j.OwnerId == LinkCorp).ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, "delivered"));
        await DealtWithAsync(AlertSubject.JobsReady, () => vm.Rows.Count, vm.AlertFilter);
        await DealtWithAsync(AlertSubject.JobsUnrigged, () => vm.Rows.Count, vm.AlertFilter);
    }

    private static async Task StandingLinksAsync()
    {
        static IEnumerable<long> Rows(StandingBuyOrdersViewModel vm) => vm.Rows.Select(r => (long)r.TypeId);
        var (window, first, opened) = await Ui.OpenTool("standing_buy_orders");
        if (opened is not StandingBuyOrdersViewModel vm || first is not StandingBuyOrdersView view || window is null) { Check.Fail("Standing Buy Orders did not open"); return; }
        // Read again: opened before by another check, it holds what there was then.
        await Ui.Wait(System.Reactive.Threading.Tasks.TaskObservableExtensions.ToTask(vm.RefreshCommand.Execute()), "reading the standing orders");
        await Ui.Expect(() => vm.Rows.Count == 6, $"{vm.Rows.Count} standing order(s) listed, not 6");
        await FollowAsync<StandingBuyOrdersViewModel>(AlertSubject.StandingBuyOrders, "standing_buy_orders", [LinkItem, LinkItem + 1, LinkItem + 2, LinkItem + 3], Rows, v => v.AlertFilter, null, "scenario-alert-standing");

        Ui.Vm.OverviewVm.NavigateToAlertRows!(AlertSubject.StandingBuyOrders);
        await Ui.Expect(() => vm.Rows.Count == 4 && vm.StatusText != CommonText.Loading, "the alert's orders are not listed the second time");
        Check.That(vm.Rows.All(r => r.Note.Length > 0), "an order the alert counts does not say what is the matter with it");
        var outbid = vm.Rows.FirstOrDefault(r => r.TypeId == LinkItem + 1);
        Check.That(outbid is { HasPriceToSet: true, PriceToSet: 12_350m, PriceToCopy: "12350" }, $"the price to set over 12,340: '{outbid?.PriceToCopy}'");
        var grid = Ui.Named<DataGrid>(view, "OrdersGrid")!;
        Check.That(grid.Columns.All(c => c.ActualWidth >= 50) && grid.Columns.First(c => c.Header as string == MarketText.ColNote).ActualWidth >= 250,
            $"columns too narrow to read: {string.Join(", ", grid.Columns.Select(c => $"{c.Header} {c.ActualWidth:0}"))}");
        Check.That(vm.Rows.Count(r => r.HasPriceToSet) == 1, "an order that is not outbid has a price to set");
        if (outbid is not null) Check.Equal(string.Format(MarketText.MenuCopyPriceToSet, outbid.PriceToSetText), (view.MenuFor(outbid).Items.Single() as MenuItem)?.Header as string, "the right-click menu");

        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.StandingBuyOrders.Where(o => o.TypeId >= LinkItem && o.TypeId <= LinkItem + 3).ExecuteDeleteAsync();
        await DealtWithAsync(AlertSubject.StandingBuyOrders, () => vm.Rows.Count, vm.AlertFilter);
        Check.Equal(2, vm.Rows.Count, "the orders with nothing the matter, all of them again");
    }

    private static async Task ContractLinksAsync()
    {
        static IEnumerable<long> Rows(ContractsViewModel vm) => vm.Owned.Rows.Select(r => (long)r.ContractId);
        long[] toYou = [990_361_21, 990_361_22], expiring = [990_361_22, 990_361_23, 990_361_24];
        if (await FollowAsync<ContractsViewModel>(AlertSubject.ContractsToYou, "contracts", toYou, Rows, v => v.Owned.AlertFilter, "OwnedFilters", "scenario-alert-contracts-to-you") is not { } vm) return;
        var owned = vm.Owned;

        // On the other tab, with filters of the user's own that hide every one of them.
        owned.SelectedScope  = owned.Scopes[0];
        owned.SelectedStatus = owned.Statuses.First(s => s.Value == MarketText.ContractStatusFinished);
        await Ui.Settle(100);
        Check.That(Rows(vm).SequenceEqual([990_361_26L]), $"finished contracts: {string.Join(",", Rows(vm))}");
        vm.TabIndex = 1;
        await FollowAsync<ContractsViewModel>(AlertSubject.ContractsExpiring, "contracts", expiring, Rows, v => v.Owned.AlertFilter, "OwnedFilters", "scenario-alert-contracts-expiring");
        Check.That(vm.TabIndex == 0 && owned.SelectedScope == owned.Scopes[0] && owned.SelectedStatus?.Value == MarketText.ContractStatusFinished, "the alert changed the user's own filters");

        // Two alerts clicked one after the other while the tool reads: the second one's.
        var reading = System.Reactive.Threading.Tasks.TaskObservableExtensions.ToTask(owned.RefreshCommand.Execute());
        Ui.Vm.OverviewVm.NavigateToAlertRows!(AlertSubject.ContractsToYou);
        Ui.Vm.OverviewVm.NavigateToAlertRows!(AlertSubject.ContractsExpiring);
        await Ui.Wait(reading, "reading the contracts under two alerts");
        await Ui.Expect(() => Rows(vm).Order().SequenceEqual(expiring), $"two alerts clicked while reading: {string.Join(",", Rows(vm))} and '{owned.AlertFilter.Text}'");
        owned.SelectedStatus = owned.Statuses.First(x => x.Value == MarketText.ContractStatusFinished);   // a refresh with no alert on starts the filters afresh

        // Refresh under the alert keeps both; one stored since the last read is there at the click.
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.EsiContracts.Add(LinkContract(990_361_27, LinkOther, LinkPilot, -1, 10));
            await db.SaveChangesAsync();
        }
        Ui.Vm.OverviewVm.NavigateToAlertRows!(AlertSubject.ContractsToYou);
        await Ui.Expect(() => Rows(vm).Order().SequenceEqual([.. toYou, 990_361_27L]), $"with one more stored, the alert's list shows {string.Join(",", Rows(vm))}");
        await Ui.Wait(System.Reactive.Threading.Tasks.TaskObservableExtensions.ToTask(owned.RefreshCommand.Execute()), "refreshing under the alert");
        Check.That(owned.AlertFilter.IsOn && Rows(vm).Count() == 3 && owned.SelectedStatus?.Value == MarketText.ContractStatusFinished, "a refresh under the alert dropped it, or the own filters");

        // A contract opened by its number is shown, though the alert's filter hides it.
        vm.SelectById(990_361_26);
        await Ui.Expect(() => owned.AlertFilter.IsOff && owned.SelectedRow?.ContractId == 990_361_26, "a contract the alert's filter hides did not open by its number");

        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.EsiContracts.Where(c => c.OwnerId == LinkPilot).ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, "finished"));
        await DealtWithAsync(AlertSubject.ContractsToYou, () => owned.Rows.Count, owned.AlertFilter);
        await DealtWithAsync(AlertSubject.ContractsExpiring, () => owned.Rows.Count, owned.AlertFilter);
    }

    private static ContractRecord LinkContract(int id, long from, long to, double issuedDays, double expiresDays, string status = "outstanding") => new()
    {
        ContractId = id, OwnerId = LinkPilot, OwnerType = "character", IssuerId = from, AssigneeId = to, Type = "item_exchange", Status = status,
        Availability = "personal", Price = 1_000m, ItemsPulled = true, DateIssued = DateTimeOffset.UtcNow.AddDays(issuedDays), DateExpired = DateTimeOffset.UtcNow.AddDays(expiresDays),
    };

    private static async Task AlertLinksSeedAsync()
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = await Ui.Db.CreateDbContextAsync();
        db.Characters.Add(new Character { Id = LinkPilot, Name = "Harness Alerted", RefreshToken = "made-up" });
        db.UniverseNames.Add(new UniverseName { EntityId = LinkOther, Name = "Harness Other Side", Category = "character" });
        db.SdeGroups.Add(new SdeGroup { GroupId = LinkItem, CategoryId = 6, Name = "Cruiser" });
        for (var n = 0; n < 6; n++)
            db.SdeTypes.Add(new SdeType { TypeId = LinkItem + n, GroupId = LinkItem, Name = $"Harness Cruiser {n + 1}", Published = true, PortionSize = 1, Volume = 5 });

        // Three finished, one of them still "active" to ESI and one stored for two owners; two running at a plant with no rig; the rest elsewhere.
        IndustryJob Job(int id, string status, double endsInHours, long facility, long owner = LinkPilot) => new()
        {
            JobId = id, OwnerId = owner, OwnerType = owner == LinkPilot ? "character" : "corporation", InstallerId = LinkPilot, ActivityId = 1, BlueprintTypeId = LinkItem,
            ProductTypeId = LinkItem, FacilityId = facility, Runs = 1, LicensedRuns = 1, Status = status, Cost = 1, Duration = 3_600, StartDate = now.AddDays(-2), EndDate = now.AddHours(endsInHours),
        };
        db.EsiIndustryJobs.AddRange(
            Job(990_361_01, "ready", -5, LinkStation), Job(990_361_02, "active", -1, LinkStation), Job(990_361_03, "ready", -3, LinkStation), Job(990_361_03, "ready", -3, LinkStation, LinkCorp),
            Job(990_361_04, "active", 9, LinkPlant), Job(990_361_05, "active", 8, LinkPlant), Job(990_361_06, "active", 7, LinkStation), Job(990_361_07, "active", 6, LinkStation),
            Job(990_361_08, "delivered", -30, LinkPlant));
        db.IndyStructures.Add(new IndyStructure { Id = LinkItem, ParkId = LinkItem, DisplayName = "Harness Plant", StructureTypeKey = "azbel", RealStructureId = LinkPlant });

        // One order missing, one outbid and low, one low, one near its end, and two that are well.
        for (var n = 0; n < 6; n++)
        {
            db.StandingBuyOrders.Add(new StandingBuyOrder { TypeId = LinkItem + n, TypeName = $"Harness Cruiser {n + 1}", LocationId = LinkStation, LocationName = "Harness Station", CreatedAt = now });
            if (n == 0) continue;
            db.EsiMarketOrders.Add(new MarketOrder
            {
                OrderId = 990_361_30 + n, OwnerId = LinkPilot, OwnerType = "character", TypeId = LinkItem + n, LocationId = LinkStation, IsBuyOrder = true, Price = 10_000, VolumeTotal = 100,
                VolumeRemain = n is 1 or 2 ? 5 : 80, MinVolume = 1, Duration = 90, Issued = now.AddDays(n == 3 ? -85 : -5), Range = "station",
            });
        }
        db.MarketRawOrders.Add(new MarketRawOrder
        {
            ConfigId = LinkItem, OrderId = 990_361_40, TypeId = LinkItem + 1, IsBuyOrder = true, Price = 12_340, VolumeRemain = 5, VolumeTotal = 5, MinVolume = 1,
            LocationId = LinkStation, Range = "station", Issued = now, Duration = 90, FetchedAt = now,
        });

        // Two to the pilot, the second about to expire like two of the pilot's own; one of the pilot's with time left, one finished.
        // One is long expired, though ESI still has it as outstanding, and one is between others.
        db.EsiContracts.AddRange(
            LinkContract(990_361_21, LinkOther, LinkPilot, -1, 13), LinkContract(990_361_22, LinkOther, LinkPilot, -13, 1), LinkContract(990_361_23, LinkPilot, LinkOther, -13, 0.5),
            LinkContract(990_361_24, LinkPilot, 0, -27, 1), LinkContract(990_361_25, LinkPilot, LinkOther, -1, 13), LinkContract(990_361_26, LinkPilot, LinkOther, -13, 1, "finished"),
            LinkContract(990_361_28, LinkOther, LinkPilot, -20, -6), LinkContract(990_361_29, LinkOther, LinkOther, -13, 1));
        await db.SaveChangesAsync();
    }

    private static async Task AlertLinksUnseedAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        await db.EsiContracts.Where(c => c.OwnerId == LinkPilot).ExecuteDeleteAsync();
        await db.MarketRawOrders.Where(o => o.ConfigId == LinkItem).ExecuteDeleteAsync();
        await db.EsiMarketOrders.Where(o => o.OwnerId == LinkPilot).ExecuteDeleteAsync();
        await db.StandingBuyOrders.Where(o => o.LocationId == LinkStation).ExecuteDeleteAsync();
        await db.IndyStructures.Where(s => s.Id == LinkItem).ExecuteDeleteAsync();
        await db.EsiIndustryJobs.Where(j => j.OwnerId == LinkPilot || j.OwnerId == LinkCorp).ExecuteDeleteAsync();
        await db.SdeTypes.Where(t => t.GroupId == LinkItem).ExecuteDeleteAsync();
        await db.SdeGroups.Where(g => g.GroupId == LinkItem).ExecuteDeleteAsync();
        await db.UniverseNames.Where(n => n.EntityId == LinkOther).ExecuteDeleteAsync();
        await db.Characters.Where(c => c.Id == LinkPilot).ExecuteDeleteAsync();
    }
}
