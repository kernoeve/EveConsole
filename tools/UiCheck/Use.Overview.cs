using System.Globalization;
using System.Reactive.Threading.Tasks;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The Overview with every section on and every alert asked for, on a layout file of its own:
//  the activity figures against the database, the tracked orders, the news read from a made-up
//  feed and turned from HTML into text, the alerts each going where they say and the dismissible
//  ones staying gone, and the layouts: made, shown, renamed, deleted, and one section alone.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    private const string HarnessNewsBody =
        "<h2>Patch <b>notes</b></h2><p>First  paragraph &amp; more.</p><hr/><p>Read <a href=\"x\">the post</a><br>now</p>";

    /// <summary>A feed of thirteen items, of which the screen shows the first twelve; the dates in
    /// each form the feed has been seen to use, one it cannot read, and one item with nothing but a date.</summary>
    internal static string HarnessNewsFeed()
    {
        var items = new List<string>
        {
            $"<item><title>Harness news one</title><link>https://example.invalid/1</link><pubDate>Thu, 19 Jun 2025 15:00:00 GMT</pubDate><description><![CDATA[{HarnessNewsBody}]]></description></item>",
            "<item><title>Harness news two</title><pubDate>Thu, 19 Jun 2025 15:00:00 +02:00</pubDate></item>",
            "<item><pubDate>not a date</pubDate></item>",
            "<item><title>Harness news four</title><pubDate>2025-06-19T15:00:00Z</pubDate></item>",
        };
        for (var i = 5; i <= 13; i++) items.Add($"<item><title>Harness news {i}</title></item>");
        return $"<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Harness</title>{string.Concat(items)}</channel></rss>";
    }

    private static async Task OverviewAsync(Tool t)
    {
        OverviewNews();

        var layoutsFile = Path.Combine(Ui.OutDir, "overview-layouts-check.json");
        if (File.Exists(layoutsFile)) File.Delete(layoutsFile);
        string? defaultJson = null;
        var store = new OverviewLayoutStore(layoutsFile, () => defaultJson, json => defaultJson = json);
        // Every section on, in a grid big enough for them.
        var every = new OverviewLayout
        {
            Rows = 4, Cols = 5,
            Sections = [.. OverviewLayout.KnownSections.Select((s, i) => new OverviewPlacement { Key = s.Key, Enabled = true, Row = i / 5 + 1, Col = i % 5 + 1 })],
        };
        defaultJson = every.ToJson();

        var (settingsBefore, hadSettings) = await AllAlertsOnAsync();
        var seeded = await OverviewSeedAsync();
        var s = Ui.Services;
        var alertSettings = new AlertSettingsViewModel(new AlertSettingsStore(Ui.Db));
        var vm = ActivatorUtilities.CreateInstance<OverviewViewModel>(s, alertSettings, store, false);
        var went = new List<string>();
        try
        {
            vm.WireLike(Ui.Vm.OverviewVm);
            Check.That(vm.Pi == Ui.Vm.OverviewVm.Pi && vm.Embedded == Ui.Vm.OverviewVm.Embedded, "a second Overview does not take the main one's tools");
            Check.That(vm.Worklist is null && vm.SaleListingBuild is null, "an Overview asked for its sections' tools before it was loaded");
            vm.NavigateToCharacterSkills = n => went.Add("skills");
            vm.NavigateToStandingProjects = () => went.Add("projects");
            vm.NavigateToStandingBuyOrders = () => went.Add("buy orders");
            vm.NavigateToIndustryJobs = () => went.Add("jobs");
            vm.NavigateToActiveContracts = () => went.Add("contracts");
            vm.NavigateToEveMail = () => went.Add("mail");
            vm.NavigateToGroupChat = () => went.Add("group chat");
            vm.NavigateToMessages = () => went.Add("messages");
            vm.NavigateToPi = (c, p) => went.Add("pi");
            vm.NavigateToPiCharacters = () => went.Add("pi characters");
            vm.NavigateToCorpStructures = (c, st) => went.Add("structures");
            vm.NavigateToMercenaryDens = d => went.Add("dens");
            Check.That(vm.Layout.Sections.Count == OverviewLayout.KnownSections.Length && vm.LayoutChoices.Count == 1, "the Overview's layout is not the one with every section");

            await vm.LoadAsync();
            Check.That(vm.Worklist == Ui.Vm.WorklistVm && vm.SaleListingBuild == Ui.Vm.SaleListingBuildVm
                       && vm.SaleListingMarket == Ui.Vm.SaleListingMarketVm && vm.IncomeExpense == Ui.Vm.IncomeExpenseVm,
                       "an Overview showing every section does not have the app's own tools in them");
            Check.That(!vm.HasLoadError && vm.LoadStatus.Length > 0 && vm.HasLoadStatus, $"the Overview did not load: {vm.LoadStatus}");
            Check.That(!vm.LoadStatus.Contains(OverviewText.StatusPanelsFailed.Split("{0}")[^1], StringComparison.Ordinal), $"a panel failed: {vm.LoadStatus}");
            await OverviewFiguresAsync(vm);
            await OverviewAlertsAsync(vm, went);
            OverviewLayouts(vm, store);

            // Asking for the alerts of a panel when this Overview showed none loads them; letting go is counted.
            using (vm.WantAlerts()) { }
        }
        finally
        {
            vm.Dispose();
            await vm.LoadAsync();   // after Dispose: nothing
            await OverviewUnseedAsync(seeded, settingsBefore, hadSettings);
            if (File.Exists(layoutsFile)) File.Delete(layoutsFile);
            if (File.Exists(layoutsFile + ".bak")) File.Delete(layoutsFile + ".bak");
        }
    }

    // A news item's body from HTML to text, and the preview cut at a paragraph, a sentence or a length.
    private static void OverviewNews()
    {
        var item = new NewsItemVm(new NewsItem("Harness news", "", default, HarnessNewsBody));
        Check.Equal("PATCH NOTES\n\nFirst paragraph & more.\n\n──────────────\n\nRead the post\nnow", item.FullText, "a news body as text");
        Check.That(item is { HasBody: true, CanExpand: false, IsExpanded: false, IsCollapsed: true, PubDateText: "" } && item.PreviewText == item.FullText,
            "a short body is its own preview");
        Check.Equal(OverviewText.NewsMore, item.ExpandLabel, "a closed item's button");
        item.ToggleCommand.Execute().Subscribe();
        Check.That(item is { IsExpanded: true, IsCollapsed: false } && item.ExpandLabel == OverviewText.NewsLess, "the button does not open the item");
        item.OpenCommand.Execute().Subscribe();   // no link: nothing opens

        var first = new string('a', 40);
        var para = new NewsItemVm(new NewsItem("p", "", default, $"<p>{first}</p><p>{new string('b', 400)}</p>"));
        Check.Equal(first + "…", para.PreviewText, "the preview cut at the first paragraph");
        Check.That(para.CanExpand, "a long body cannot open");
        var sentence = new NewsItemVm(new NewsItem("s", "", default, new string('c', 100) + ". " + new string('d', 400)));
        Check.Equal(new string('c', 100) + ".…", sentence.PreviewText, "the preview cut at the last sentence that fits");
        var hard = new NewsItemVm(new NewsItem("h", "", default, new string('e', 400)));
        Check.Equal(new string('e', 300) + "…", hard.PreviewText, "the preview cut at its length");
        var empty = new NewsItemVm(new NewsItem("e", "", default, "  "));
        Check.That(empty is { HasBody: false, CanExpand: false, FullText: "", PreviewText: "" }, "an item with no body");
    }

    // The figures, each worked out here from the database the way it reads.
    private static async Task OverviewFiguresAsync(OverviewViewModel vm)
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        var chars = await db.Characters.Where(c => c.RefreshToken != "").Select(c => c.Id).ToListAsync();
        var corps = await db.Corporations.Where(c => c.IsPersonal).Select(c => (long)c.Id).ToListAsync();
        bool Ours(string type, long id) => type == "character" ? chars.Contains(id) : type == "corporation" && corps.Contains(id);
        var cutoff = DateTimeOffset.UtcNow.AddHours(-vm.SelectedPeriod.Hours);

        var txns = (await db.EsiWalletTransactions.AsNoTracking().ToListAsync()).Where(x => Ours(x.OwnerType, x.OwnerId) && x.Date >= cutoff).ToList();
        Check.Equal(txns.Count(x => !x.IsBuy).ToString("N0"), vm.MktSellCount, "sales in the period");
        Check.Equal(txns.Count(x => x.IsBuy).ToString("N0"), vm.MktBuyCount, "purchases in the period");
        var orders = (await db.EsiMarketOrders.AsNoTracking().Where(o => !o.IsHistory).ToListAsync()).Where(o => Ours(o.OwnerType, o.OwnerId)).ToList();
        Check.Equal(orders.Count(o => !o.IsBuyOrder).ToString("N0"), vm.SellOrderCount, "open sell orders");
        Check.Equal(orders.Count(o => o.IsBuyOrder).ToString("N0"), vm.BuyOrderCount, "open buy orders");
        var jobs = (await db.EsiIndustryJobs.AsNoTracking().ToListAsync()).Where(j => Ours(j.OwnerType, j.OwnerId)).ToList();
        Check.Equal(jobs.Count(j => j.Status == "active").ToString("N0"), vm.ActiveJobCount, "industry jobs running");
        Check.Equal(jobs.Count(j => j.Status == "delivered" && j.CompletedDate >= cutoff).ToString("N0"), vm.CompletedJobCount, "jobs delivered in the period");
        var contracts = (await db.EsiContracts.AsNoTracking().Where(c => c.Status == "outstanding").ToListAsync())
            .Where(c => Ours(c.OwnerType, c.OwnerId) && (c.OwnerType == "character" ? c.IssuerId == c.OwnerId : c.ForCorporation && c.IssuerCorporationId == c.OwnerId))
            .Select(c => c.ContractId).Distinct().Count();
        Check.Equal(contracts.ToString("N0"), vm.CtrActiveCount, "contracts outstanding");
        Check.That(vm.ShipKillCount != "—" && vm.ShipLossCount != "—", "the kills and losses were not counted");

        var tracked = await db.TrackedOrders.AsNoTracking().Where(o => o.Status == "pending").CountAsync();
        Check.Equal(tracked, vm.Orders.Count, "tracked orders listed");
        Check.That(vm.HasOrders == tracked > 0 && vm.NoOrders == !vm.HasOrders, "the orders' empty sign");
        Check.That(vm.Orders.Select(o => o.CreatedSort).SequenceEqual(vm.Orders.Select(o => o.CreatedSort).OrderByDescending(x => x)), "tracked orders are not newest first");
        Check.That(vm.Orders.Any(o => o.Ref == "HARNESS-OV"), "the tracked order made here is not listed");
        Check.That(vm.HasStandingProjects == vm.StandingProjects.Count > 0 && vm.NoStandingProjects == !vm.HasStandingProjects, "the standing projects' empty sign");
        Check.That(vm.StandingProjects.Select(p => p.SeverityRank).SequenceEqual(vm.StandingProjects.Select(p => p.SeverityRank).Order()), "standing projects are not worst first");
        Check.That(vm.HasStandingBuyOrders == vm.StandingBuyOrders.Count > 0 && vm.NoStandingBuyOrders == !vm.HasStandingBuyOrders, "the standing buy orders' empty sign");
        Check.That(vm.HasPersonalKills == vm.PersonalKills.Count > 0 && vm.NoPersonalKills == !vm.HasPersonalKills, "the kills' empty sign");

        // The news, from the made-up feed: twelve of its thirteen, the dates read as they could be.
        Check.Equal(12, vm.NewsItems.Count, "news items shown");
        Check.That(vm.HasNews && !vm.NoNews, "the news' empty sign");
        if (vm.NewsItems.Count >= 4)
        {
            Check.That(vm.NewsItems[0] is { Title: "Harness news one", Link: "https://example.invalid/1", HasBody: true } && vm.NewsItems[0].PubDateText.Length > 0,
                "the first news item");
            Check.That(vm.NewsItems[1].PubDateText.Length > 0 && vm.NewsItems[3].PubDateText.Length > 0, "a date with an offset, or in ISO form, was not read");
            Check.That(vm.NewsItems[2] is { Title: "(no title)", Link: "", PubDateText: "", HasBody: false }, "an item with nothing readable");
        }
        Check.That(vm.WorklistAllView is not null && vm.WorklistNeedsView is not null && vm.WorklistNeeds is not null, "the Worklist sections have no list");
        Check.That(vm.HasWorklistNeeds == vm.WorklistNeeds?.Count > 0, "the station needs' empty sign");

        // Another period reloads the figures.
        var before = vm.SelectedPeriod;
        vm.SelectedPeriod = vm.Periods[0];
        await Ui.Expect(() => !vm.IsLoading && vm.LoadStatus.Contains(vm.Periods[0].Label, StringComparison.Ordinal), $"another period did not reload: {vm.LoadStatus}", 30);
        vm.SelectedPeriod = before;
        await Ui.Expect(() => !vm.IsLoading, "the period put back did not reload", 30);
    }

    // Every alert goes where it says; the dismissible ones go, and stay gone on the next load.
    private static async Task OverviewAlertsAsync(OverviewViewModel vm, List<string> went)
    {
        Check.That(vm.HasAlerts && !vm.NoAlerts && vm.Alerts.Count > 0, "no alert with every alert asked for");
        Check.That(vm.Alerts.FirstOrDefault()?.Message == "Harness alarm — it went off", $"the alarm's alert is not first: {vm.Alerts.FirstOrDefault()?.Message}");
        foreach (var a in vm.Alerts.Where(a => a.NavigateCommand is not null).ToList())
        {
            went.Clear();
            await a.NavigateCommand!.Execute().ToTask();
            Check.That(went.Count == 1 && a.IsClickable, $"'{a.Message}' went nowhere");
        }
        Check.That(vm.Alerts.All(a => a.Message.Length > 0 && a.HasIcon != a.NoIcon), "an alert without words");
        var dismissible = vm.Alerts.Where(a => a.IsDismissible && a.DismissCommand is not null).ToList();
        Check.That(dismissible.Count >= 1, "nothing to dismiss");
        foreach (var a in dismissible)
        {
            await a.DismissCommand!.Execute().ToTask();
            Check.That(!vm.Alerts.Contains(a), $"'{a.Message}' dismissed is still listed");
        }
        await vm.LoadAsync();
        var keys = dismissible.Select(a => a.DismissKey).ToHashSet();
        Check.That(!vm.Alerts.Any(a => keys.Contains(a.DismissKey)), "a dismissed alert came back on the next load");
    }

    // Layouts: one made and shown, renamed while shown, another picked, deleted; one section alone.
    private static void OverviewLayouts(OverviewViewModel vm, OverviewLayoutStore store)
    {
        var only = new OverviewLayout { Rows = 1, Cols = 1, Sections = [new OverviewPlacement { Key = "Orders" }] };
        var defaultLayout = vm.Layout;
        vm.ApplyLayoutEdits(new OverviewLayoutEdits([(OverviewLayoutStore.DefaultKey, OverviewLayoutStore.DefaultKey, defaultLayout), (null, "Harness layout", only)], 1));
        Check.That(vm.LayoutKey == "Harness layout" && vm.Layout.Sections.Count(s => s.Enabled) == 1 && vm.LayoutChoices.Count == 2 && vm.SelectedLayoutChoice?.Key == "Harness layout",
            $"the new layout is not shown: '{vm.LayoutKey}', {vm.LayoutChoices.Count} choice(s)");
        Check.That(vm.Layouts == store, "the Overview's store");

        // Renamed from another screen: this one follows the rename.
        store.Apply(new OverviewLayoutEdits([(OverviewLayoutStore.DefaultKey, "", defaultLayout), ("Harness layout", "Harness renamed", only)], 0));
        Check.That(vm.LayoutKey == "Harness renamed" && vm.LayoutChoices.Any(c => c.Key == "Harness renamed") && vm.LayoutChoices.All(c => c.Key != "Harness layout"),
            $"a rename elsewhere was not followed: '{vm.LayoutKey}'");
        // The same again: nothing moved, nothing reloaded.
        store.Apply(new OverviewLayoutEdits([(OverviewLayoutStore.DefaultKey, "", defaultLayout), ("Harness renamed", "Harness renamed", only)], 0));
        Check.Equal("Harness renamed", vm.LayoutKey, "a layout saved unchanged");

        vm.SelectedLayoutChoice = vm.LayoutChoices.First(c => c.Key == OverviewLayoutStore.DefaultKey);
        Check.That(vm.LayoutKey == OverviewLayoutStore.DefaultKey && vm.Layout.Sections.Count == OverviewLayout.KnownSections.Length, "picking Default did not show it");
        vm.SelectedLayoutChoice = null;
        Check.Equal(OverviewLayoutStore.DefaultKey, vm.LayoutKey, "picking nothing");

        vm.ShowLayout("Harness renamed");
        store.Apply(new OverviewLayoutEdits([(OverviewLayoutStore.DefaultKey, "", defaultLayout)], 0));
        Check.That(vm.LayoutKey == OverviewLayoutStore.DefaultKey && vm.LayoutChoices.Count == 1, $"a layout deleted elsewhere is still shown: '{vm.LayoutKey}'");

        vm.ShowOnlySection("News", load: false);
        Check.That(vm.Layout.Sections is [{ Key: "News" }], "one section alone");
        vm.ShowLayout(OverviewLayoutStore.DefaultKey);
        store.Apply(new OverviewLayoutEdits([(OverviewLayoutStore.DefaultKey, "", defaultLayout), (null, "Harness other", only)], 0));
        Check.That(vm.Layout.Sections is [{ Key: "News" }], "a panel's one section changed with the layouts");
    }

    private sealed record OverviewSeed(int TrackedOrderId, long AlarmAlertId, HashSet<(long, long)> Dismissed);

    private static async Task<OverviewSeed> OverviewSeedAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        var order = new TrackedOrder { TypeId = EveConsole.Tools.FakeEsi.FakeWorld.Hull, Units = 2, Status = "pending", OrderRef = "HARNESS-OV", CreatedAt = DateTimeOffset.UtcNow };
        var alarm = new AlarmAlert { AlarmId = 990_901, AlarmEventId = 990_902, CreatedAt = DateTimeOffset.UtcNow, Title = "Harness alarm", Body = "it went off" };
        db.TrackedOrders.Add(order);
        db.AlarmAlerts.Add(alarm);
        await db.SaveChangesAsync();
        var dismissed = (await db.DismissedAlerts.AsNoTracking().ToListAsync()).Select(d => (d.CharacterId, d.NotificationId)).ToHashSet();
        return new OverviewSeed(order.Id, alarm.Id, dismissed);
    }

    private static async Task OverviewUnseedAsync(OverviewSeed seed, AlertSettings? before, bool had)
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        await db.TrackedOrders.Where(o => o.Id == seed.TrackedOrderId).ExecuteDeleteAsync();
        await db.AlarmAlerts.Where(a => a.Id == seed.AlarmAlertId).ExecuteDeleteAsync();
        // The dismissals made here, and only those.
        foreach (var d in await db.DismissedAlerts.ToListAsync())
            if (!seed.Dismissed.Contains((d.CharacterId, d.NotificationId))) db.DismissedAlerts.Remove(d);
        if (await db.AlertSettings.FirstOrDefaultAsync(x => x.Id == 1) is { } row)
        {
            if (had && before is not null) db.Entry(row).CurrentValues.SetValues(before);
            else db.AlertSettings.Remove(row);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Every alert asked for, in the saved settings the Overview reads; what was there, to put back.</summary>
    private static async Task<(AlertSettings? Before, bool Had)> AllAlertsOnAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        var row = await db.AlertSettings.FirstOrDefaultAsync(x => x.Id == 1);
        var had = row is not null;
        AlertSettings? before = null;
        if (row is null) db.AlertSettings.Add(row = new AlertSettings { Id = 1 });
        else before = (AlertSettings)db.Entry(row).CurrentValues.ToObject();
        foreach (var p in typeof(AlertSettings).GetProperties().Where(p => p.PropertyType == typeof(bool) && p.CanWrite))
            p.SetValue(row, true);
        await db.SaveChangesAsync();
        return (before, had);
    }
}
