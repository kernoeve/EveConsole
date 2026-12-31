using System.Reflection;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The use pass's facts: per tool, what it must show for the made-up world of tools/FakeEsi and
//  what its own controls do with it. Each is checked against the world as the fake served it
//  (OnData.World), never against numbers copied in here, so the world can grow without these
//  going stale. A tool not listed is still walked by Exercise.cs.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    private static FakeWorld W => OnData.World;

    private static Dictionary<string, Func<Tool, Task>> BuildFacts() => new()
    {
        ["characters"]       = CharactersAsync,
        ["wallet"]           = WalletAsync,
        ["assets"]           = AssetsAsync,
        ["industry"]         = IndustryJobsAsync,
        ["eve_mail"]         = MailAsync,
        ["notifications"]    = NotificationsAsync,
        ["killmails"]        = KillmailsAsync,
        ["mercenary_dens"]   = DensAsync,
        ["corp_structures"]  = CorpStructuresAsync,
        ["inv_levels"]       = InvLevelsAsync,
        ["market_levels"]    = MarketLevelsAsync,
        ["indy_parks"]       = IndyParksAsync,
        ["scheduler"]        = SchedulerAsync,
        ["contracts"]        = ContractsAsync,
        ["sale_posting"]     = SalePostingAsync,
        ["stores"]           = StoresAsync,
        ["alarms"]           = AlarmsAsync,
        ["fitting"]          = FittingAsync,
        ["intel"]            = IntelAsync,
        ["item_valuation"]   = ItemValuationAsync,
        ["prod_calc"]        = ProdCalcAsync,
        ["order_tracker"]    = OrderTrackerAsync,
        ["universe"]         = UniverseAsync,
        ["structure_browser"] = StructureBrowserAsync,
        ["worklist"]         = WorklistAsync,
        ["corp_activity"]    = CorpActivityAsync,
        ["planetary_industry"] = PlanetaryIndustryAsync,
        ["market_orders"]    = MarketOrdersAsync,
        ["skill_plans"]      = SkillPlansAsync,
        ["standing_buy_orders"] = StandingBuyOrdersAsync,
        ["items"]            = ItemsAsync,
        ["overview"]         = OverviewAsync,
        ["battle_report"]    = BattleAsync,
        ["market_viewer"]    = MarketSourcesAsync,
        ["sale_list_build"]  = SaleListingAsync,
        ["sale_list_market"] = SaleListingAsync,
        ["lp_market_values"] = LpValuesAsync,
    };

    // ── Sale listings ────────────────────────────────────────────────────────
    private static async Task SaleListingAsync(Tool t)
    {
        var vm = (SaleListingViewModel)t.Vm;
        // Asked for while it is reading, it does nothing.
        async Task Again()
        {
            await Ui.Expect(() => !vm.IsLoading, "the sales are still being read", 20);
            await (Task)typeof(SaleListingViewModel).GetMethod("LoadAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null)!;
        }
        vm.SelectedOwner = vm.OwnerOptions[0];
        vm.DateFrom = "";
        await Ui.Wait(Again(), "reading the sales again", 20);
        if (!await Ui.Expect(() => vm.Rows.Count > 0 && vm.HasHeadline, "no sales listed, or nothing above them", 20)) return;
        Check.That(vm.Headline[0].Caption == SalesText.ColSales && vm.Headline[0].Figure == IskText.Short(vm.Rows.Sum(r => r.AmountRaw)), $"the figures above the sales: {Figures(vm.Headline)}");
        var row = vm.Rows.First();
        vm.SelectedRow = row;
        await Ui.Settle(200);
        Picked(t, () => vm.Details, row.TypeId, SalesText.DetailThisSale);
        Check.Equal(IskText.Exact(row.AmountRaw), DetailSays(vm.Details, SalesText.ColAmount), "the sale picked");
        await Ui.Wait(Again(), "reading the sales with one picked", 20);
        await Ui.Settle(200);
        Check.That(!ReferenceEquals(vm.SelectedRow, row) && vm.SelectedRow?.SaleId == row.SaleId && vm.Details is not null, "reading the sales again let go of the one picked");

        // As a section of the Overview it is the list alone, with a sale picked as well.
        var section = new Window { Width = 700, Height = 400, Content = new SaleListingView { IsSection = true, DataContext = vm } };
        section.Show();
        await Ui.Settle(300);
        Check.That(Ui.All<DataGrid>(section).Single().IsEffectivelyVisible && !Ui.All<RowDetails>(section).Any(d => d.IsEffectivelyVisible) && !Ui.All<HeadlineFigures>(section).Any(h => h.IsEffectivelyVisible),
            "the Overview's section shows the figures or the panel as well");
        section.Close();
        await PanelClosesAsync(t, () => vm.Details);
    }

    // ── LP Market Values ─────────────────────────────────────────────────────
    // Two made-up stores beside whatever was worked out: the fake serves no offers to value.
    private static async Task LpValuesAsync(Tool t)
    {
        var vm = (LpMarketValuesViewModel)t.Vm;
        const int First = 1_999_001, Second = 1_999_002;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            foreach (var (corp, rate) in new[] { (First, 9_900_000d), (Second, 800d) })
                db.LpCorpValues.Add(new EveConsole.Models.LpCorpValue { CorporationId = corp, IskPerLp = rate, MedianIskPerLp = rate / 2, ValuedOffers = 3, TotalOffers = 10, BestIskPerLp = rate * 2, BestTypeId = FakeWorld.Part, ComputedAt = DateTimeOffset.UtcNow });
            db.EsiLoyaltyPoints.Add(new EveConsole.Models.LoyaltyPoint { CharacterId = FakeWorld.AlphaId, CorporationId = First, Points = 1000 });
            await db.SaveChangesAsync();
        }
        await Ui.Wait(vm.LoadAsync(), "reading the values", 20);
        LpCorpValueVm? Row(int corp) => vm.Corps.FirstOrDefault(c => c.CorporationId == corp);
        Check.That(vm.Headline.FirstOrDefault(f => f.Caption == MarketText.LpHeadCorps)?.Figure == $"{vm.Corps.Count:N0}" && vm.Headline.FirstOrDefault(f => f.Caption == MarketText.LpHeadBestUse)?.TypeId == FakeWorld.Part,
            $"the figures above the values: {Figures(vm.Headline)}");
        vm.SelectedCorp = Row(First);
        await Ui.Settle(200);
        Picked(t, () => vm.Details, 0, MarketText.LpDetailRates, MarketText.LpDetailHolding);
        Check.Equal($"{1000:N0}", DetailSays(vm.Details, MarketText.ColYourLp), "the LP held with the corporation picked");
        vm.SelectedHistoryCorp = Row(Second);
        await Ui.Wait(vm.LoadAsync(), "reading the values again", 20);
        await Ui.Settle(200);
        Check.That(vm.SelectedCorp?.CorporationId == First && vm.Details is not null, "reading the values again let go of the corporation picked");
        Check.That(vm.SelectedHistoryCorp?.CorporationId == Second, "reading the values again moved the History tab to another corporation");
        vm.Details!.OpenOwn!();
        await Ui.Settle(200);
        Check.That(vm.SelectedTabIndex == 1 && vm.SelectedHistoryCorp?.CorporationId == First, "the panel's button did not open the corporation's history");
        vm.SelectedTabIndex = 0;
        await Ui.Settle(200);
        await PanelClosesAsync(t, () => vm.Details);
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            await db.LpCorpValues.Where(v => v.CorporationId == First || v.CorporationId == Second).ExecuteDeleteAsync();
            await db.EsiLoyaltyPoints.Where(v => v.CorporationId == First).ExecuteDeleteAsync();
        }
        await Ui.Wait(vm.LoadAsync(), "reading the values without the made-up stores", 20);
    }

    // ── Characters ───────────────────────────────────────────────────────────
    // The summary lists every signed-in pilot with their skill points as served; picking one
    // fills its detail from what the app stored: skills, queue, implants, clones.
    private static async Task CharactersAsync(Tool t)
    {
        var vm = (CharacterViewerViewModel)t.Vm;
        await Ui.Wait(vm.RefreshSummaryCommand.Execute().ToTask(), "refreshing the summary", 20);
        await Ui.Expect(() => vm.SummaryRows.Any(r => r.CharacterId == FakeWorld.AlphaId) && !vm.SummaryLoading,
            "the summary does not list Pilot Alpha", 20);
        foreach (var p in new[] { W.Alpha, W.Bravo })
        {
            var row = vm.SummaryRows.FirstOrDefault(r => r.CharacterId == p.Id);
            if (!Check.That(row is not null, $"the summary does not list {p.Name}")) continue;
            Check.Equal(p.Skills.Sum(s => (long)s.SkillpointsInSkill), row!.TotalSpRaw, $"{p.Name}: skill points on the summary");
        }

        Check.That(vm.HasHeadline && vm.Headline[0].Caption == CharactersText.HeadCharacters && vm.Headline[0].Figure == $"{vm.SummaryRows.Count:N0}", $"the figures above the characters: {Figures(vm.Headline)}");
        vm.SelectedSummary = vm.SummaryRows.FirstOrDefault(r => r.CharacterId == FakeWorld.AlphaId);
        await Ui.Settle(200);
        Picked(t, () => vm.Details, 0, CharactersText.DetailNow, CharactersText.TabSkills, CharactersText.DetailWorth);
        Check.That(vm.Details is { HasPortrait: true, CanOpen: true } && vm.Details.OpenText == CharactersText.OpenDetail, "the character picked has no portrait or no way to its Detail tab");
        await Ui.Wait(vm.RefreshSummaryCommand.Execute().ToTask(), "refreshing the summary again", 20);
        await Ui.Expect(() => !vm.SummaryLoading && vm.SelectedSummary?.CharacterId == FakeWorld.AlphaId && vm.Details is not null, "refreshing the summary let go of the character picked");
        await PanelClosesAsync(t, () => vm.Details);

        vm.SelectedCharacter = vm.Characters.First(c => c.Id == FakeWorld.AlphaId);
        await Ui.Expect(() => vm.Queue.Count == W.Alpha.SkillQueue.Count, $"Pilot Alpha's queue shows {vm.Queue.Count}, not {W.Alpha.SkillQueue.Count}", 15);
        await Ui.Expect(() => vm.ActiveImplants.Count == W.Alpha.Implants.Count, $"Pilot Alpha's implants show {vm.ActiveImplants.Count}, not {W.Alpha.Implants.Count}");
        await Ui.Expect(() => vm.JumpClones.Count == W.Alpha.Clones.JumpClones.Count, $"Pilot Alpha's jump clones show {vm.JumpClones.Count}, not {W.Alpha.Clones.JumpClones.Count}");
        await Ui.Expect(() => vm.Titles.Count == W.Alpha.Titles.Count, $"Pilot Alpha's titles show {vm.Titles.Count}, not {W.Alpha.Titles.Count}");
        await Ui.Expect(() => vm.Medals.Count == W.Alpha.Medals.Count, $"Pilot Alpha's medals show {vm.Medals.Count}, not {W.Alpha.Medals.Count}");

        vm.SelectedCharacter = vm.Characters.First(c => c.Id == FakeWorld.BravoId);
        await Ui.Expect(() => vm.Queue.Count == W.Bravo.SkillQueue.Count, $"Pilot Bravo's queue shows {vm.Queue.Count}, not {W.Bravo.SkillQueue.Count}", 15);
        Check.Equal(0, vm.Medals.Count, "Pilot Bravo's medals (the sign-in has no scope for them)");
    }

    // ── Wallet ───────────────────────────────────────────────────────────────
    // Each owner's balance and journal as served: a pilot's lines, the corporation's divisions.
    private static async Task WalletAsync(Tool t)
    {
        var vm = (WalletViewModel)t.Vm;
        await Ui.Expect(() => vm.Owners.Any(o => o.OwnerId == FakeWorld.AlphaId), "the wallet offers no Pilot Alpha", 15);

        vm.SelectedOwner = vm.Owners.First(o => o.OwnerId == FakeWorld.AlphaId);
        await Ui.Expect(() => vm.JournalRows.Count == W.Alpha.Journal.Count,
            $"Pilot Alpha's journal shows {vm.JournalRows.Count} line(s), not {W.Alpha.Journal.Count}", 15);
        string Figure(string caption) => vm.Headline.FirstOrDefault(f => f.Caption == caption)?.Figure ?? "";
        Check.That(Figure(FinanceText.ColBalance).StartsWith($"{W.Alpha.WalletBalance / 1_000_000:F2}M", StringComparison.Ordinal),
            $"Pilot Alpha's balance reads '{Figure(FinanceText.ColBalance)}'");
        Check.That(vm.Headline.Count == 4 && vm.Headline[3].Caption == FinanceText.HeadNet && $"{Figure(FinanceText.Income)} ISK" == vm.IncomeTotalText, $"the figures above the wallet: {string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure}"))}, income {vm.IncomeTotalText}");
        await Ui.Expect(() => vm.TransactionRows.Count == W.Alpha.Transactions.Count,
            $"Pilot Alpha's transactions show {vm.TransactionRows.Count}, not {W.Alpha.Transactions.Count}");
        await WalletPickedAsync(t, vm);

        var corp = vm.Owners.FirstOrDefault(o => o.IsCorp && o.OwnerId == FakeWorld.CorpId);
        if (!Check.That(corp is not null, "the wallet offers no corporation")) return;
        vm.SelectedOwner = corp;
        await Ui.Expect(() => vm.DivisionRows.Count == W.Corp.Wallets.Count,
            $"the corporation shows {vm.DivisionRows.Count} division(s), not {W.Corp.Wallets.Count}", 15);
        Check.That(vm.ShowDivisions, "the corporation's divisions are not shown");
    }

    // The entry and the transaction picked, each in the panel beside its table, through another page of rows and closed again;
    // and the filters under More filters counted.
    private static async Task WalletPickedAsync(Tool t, WalletViewModel vm)
    {
        await Ui.SelectTab(t.View, FinanceText.TabJournal);
        var entry = W.Alpha.Journal.First(j => j.Reason is not null);
        vm.SelectedJournal = vm.JournalRows.First(r => r.Reason.Length > 0);
        await Ui.Settle(200);
        Picked(t, () => vm.JournalDetails, 0, FinanceText.DetailThisEntry);
        Check.That(vm.JournalDetails is { HasPicture: false, CanOpen: false } d && d.Text == entry.Description && DetailSays(d, FinanceText.DetailReason) == entry.Reason
                   && DetailSays(d, FinanceText.ColAmount) == $"{entry.Amount:+#,0.00} ISK", $"the entry picked: '{vm.JournalDetails?.Text}', {DetailSays(vm.JournalDetails, FinanceText.ColAmount)}");
        var before = vm.JournalRows[0];
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the wallet again", 20);
        Check.That(!ReferenceEquals(before, vm.JournalRows[0]) && vm.SelectedJournal is { Reason.Length: > 0 } && vm.JournalDetails is not null, "the entry picked is let go when the journal is read again");
        await PanelClosesAsync(t, () => vm.JournalDetails);

        Check.Equal(0, vm.JournalMoreInUse, "filters in use under More filters with none set");
        (vm.JournalDivFilter, vm.JournalFromDate) = ("no such division", new DateTime(2020, 1, 1));
        await Ui.Expect(() => vm.JournalRows.Count == 0 && vm.JournalMoreInUse == 2, $"filtered by a division there is not: {vm.JournalRows.Count} line(s), {vm.JournalMoreInUse} filter(s) in use", 10);
        await Ui.Wait(vm.ClearJournalFiltersCommand.Execute().ToTask(), "clearing the filters");
        await Ui.Expect(() => vm.JournalRows.Count == W.Alpha.Journal.Count && vm.JournalMoreInUse == 0, "clearing the filters did not bring the journal back", 10);

        await Ui.SelectTab(t.View, FinanceText.TabMarketTransactions);
        var bought = W.Alpha.Transactions[0];
        vm.SelectedTxn = vm.TransactionRows.First(r => r.TypeId == bought.TypeId && r.QuantityRaw == bought.Quantity);
        await Ui.Settle(200);
        Picked(t, () => vm.TxnDetails, bought.TypeId, FinanceText.DetailThisTransaction);
        Check.That(DetailSays(vm.TxnDetails, MarketText.HeadBought) == $"{bought.Quantity:N0}" && DetailSays(vm.TxnDetails, FinanceText.ColTotal) == $"{bought.Quantity * bought.UnitPrice:N2} ISK",
            $"the transaction picked: {DetailSays(vm.TxnDetails, MarketText.HeadBought)}, {DetailSays(vm.TxnDetails, FinanceText.ColTotal)}");
        await PanelClosesAsync(t, () => vm.TxnDetails);
    }

    // ── Mail ─────────────────────────────────────────────────────────────────
    // Every mail of Alpha's listed with its subject; opening one shows the body fetched for it.
    private static async Task MailAsync(Tool t)
    {
        var vm = (EveMailViewModel)t.Vm;
        await Ui.Expect(() => vm.Characters.Any(c => c.Id == FakeWorld.AlphaId), "mail offers no Pilot Alpha", 15);
        vm.SelectedChar = vm.Characters.First(c => c.Id == FakeWorld.AlphaId);
        await Ui.Expect(() => !vm.IsLoading && W.Alpha.Mail.All(m => vm.Mails.Any(r => r.MailId == m.MailId)),
            $"Pilot Alpha's mail lists {vm.Mails.Count} mail(s), not all {W.Alpha.Mail.Count}", 15);
        var mail = W.Alpha.Mail[0];
        vm.SelectedMail = vm.Mails.FirstOrDefault(r => r.MailId == mail.MailId);
        await Ui.Expect(() => vm.BodyMarkup.Contains("Body 0", StringComparison.Ordinal), $"the first mail's body reads '{vm.BodyMarkup}'", 10);
        Check.That(vm.Mails.First(r => r.MailId == mail.MailId).Subject == mail.Subject, "a mail's subject is not the one served");
    }

    // ── Notifications ────────────────────────────────────────────────────────
    // Every notification of Alpha's listed; each one selected in turn draws its body, so every
    // kind the made-up world sends (OnData.AddNotifications) goes through the body builder.
    private static async Task NotificationsAsync(Tool t)
    {
        var vm = (NotificationsViewModel)t.Vm;
        await Ui.Expect(() => vm.Characters.Any(c => c.Id == FakeWorld.AlphaId), "notifications offer no Pilot Alpha", 15);
        vm.SelectedCharacter = vm.Characters.First(c => c.Id == FakeWorld.AlphaId);
        await Ui.UntilNotBusy(vm, 15);
        var wanted = W.Alpha.Notifications.Count;
        await Ui.Expect(() => vm.Rows.Count >= Math.Min(wanted, 25), $"Pilot Alpha's notifications list {vm.Rows.Count} row(s), not {wanted}", 15);
        foreach (var row in vm.Rows.ToList())
        {
            vm.SelectedRow = row;
            await Ui.Settle(150);
        }
        Check.Note($"{vm.Rows.Count} notification bodies drawn");
    }

    // ── Killmails ────────────────────────────────────────────────────────────
    // Alpha's kill, once its body is fetched (its own loop, after the polls): listed, and opened.
    // Fetched while the list is open, it joins it by itself, and the kill picked stays picked.
    private static async Task KillmailsAsync(Tool t)
    {
        var vm = (KillmailBrowserViewModel)t.Vm;
        var id = W.Kill.KillmailId;
        // Read again: the list was read when the app started, before the kill was fetched.
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the killmails again", 20);
        await Ui.Expect(() => vm.KillmailRows.Any(r => r.KillMailId == id), $"Pilot Alpha's kill is not listed ({vm.KillmailRows.Count} listed)", 15);
        vm.SelectedKillmail = vm.KillmailRows.FirstOrDefault(r => r.KillMailId == id);
        await Ui.Settle(300);
        Check.That(vm.SelectedKillmail?.SystemId == FakeWorld.SysBravo, "the kill is not in Sys-Bravo");

        // An earlier kill beside it, and Alpha's own not fetched yet.
        const int Earlier = 990_901;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var kill = await db.KillMailDetails.AsNoTracking().SingleAsync(d => d.KillMailId == id);
            var attackers = await db.KillMailAttackers.AsNoTracking().Where(a => a.KillMailId == id).ToListAsync();
            (kill.KillMailId, kill.KillMailTime) = (Earlier, kill.KillMailTime.AddHours(-1));
            db.KillMailDetails.Add(kill);
            foreach (var a in attackers) { (a.Id, a.KillMailId) = (0, Earlier); db.KillMailAttackers.Add(a); }
            await db.SaveChangesAsync();
            await db.KillMailAttackers.Where(a => a.KillMailId == id).ExecuteDeleteAsync();
            await db.KillMailItems.Where(i => i.KillMailId == id).ExecuteDeleteAsync();
            await db.KillMailDetails.Where(d => d.KillMailId == id).ExecuteDeleteAsync();
        }
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the killmails without Alpha's", 20);
        if (await Ui.Expect(() => vm.KillmailRows.Any(r => r.KillMailId == Earlier) && vm.KillmailRows.All(r => r.KillMailId != id), "the earlier kill alone is not listed", 15))
        {
            var picked = vm.SelectedKillmail = vm.KillmailRows.First(r => r.KillMailId == Earlier);
            await Ui.Wait(Ui.Services.GetRequiredService<KillMailService>().FetchMissingAsync(), "fetching the kill while the list is open", 60);
            await Ui.Expect(() => vm.KillmailRows.Any(r => r.KillMailId == id), "a kill fetched while the list is open did not join it", 15);
            Check.That(vm.KillmailRows.Select(r => r.KillMailId).ToList() is var order && order.IndexOf(id) == order.IndexOf(Earlier) - 1, "the kill that joined the list is not above the earlier one");
            Check.That(ReferenceEquals(vm.SelectedKillmail, picked), "a kill joining the list changed the one picked");
        }
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            await db.KillMailAttackers.Where(a => a.KillMailId == Earlier).ExecuteDeleteAsync();
            await db.KillMailDetails.Where(d => d.KillMailId == Earlier).ExecuteDeleteAsync();
        }
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the killmails at the end", 20);
    }

    // ── Mercenary dens ───────────────────────────────────────────────────────
    private static async Task DensAsync(Tool t)
    {
        var vm = (MercenaryDensViewModel)t.Vm;
        // Read again: the sweep opened it first, on the empty database.
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the dens again", 20);
        await Ui.Expect(() => vm.Rows.Count == W.Alpha.Dens.Count + W.Bravo.Dens.Count,
            $"the dens list shows {vm.Rows.Count}, not {W.Alpha.Dens.Count + W.Bravo.Dens.Count}", 15);
        vm.Selected = vm.Rows.FirstOrDefault();
        await Ui.Expect(() => vm.DetailFields.Count > 0, "picking a den shows no detail");
        await Ui.Expect(() => vm.OperationRows.Count == W.Alpha.Operations.Count, $"the den's operations show {vm.OperationRows.Count}, not {W.Alpha.Operations.Count}");
        Check.That(vm.HasHeadline && vm.Headline[0].Figure == $"{vm.Rows.Count:N0}", $"the figures above the dens: {Figures(vm.Headline)}");
        await Ui.Settle(200);
        var panel = Ui.All<SidePanel>(t.View).Single();
        Check.That(panel.IsEffectivelyVisible, "the den picked has no panel");
        vm.CloseDetail();
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the dens after closing the panel", 20);
        await Ui.Settle(200);
        Check.That(!panel.IsVisible && vm.Selected is null, "the panel closed came back when the dens were read again");
        vm.Selected = vm.Rows.FirstOrDefault();
        await Ui.Settle(200);
        Check.That(panel.IsEffectivelyVisible, "picking a den did not bring the panel back");
    }

    // ── Corporation structures ───────────────────────────────────────────────
    private static async Task CorpStructuresAsync(Tool t)
    {
        var vm = (CorpStructuresViewModel)t.Vm;
        await Ui.Expect(() => vm.Rows.Any(r => r.Info.Id == FakeWorld.Citadel), "the corporation's citadel is not listed", 15);
        vm.Selected = vm.Rows.First(r => r.Info.Id == FakeWorld.Citadel);
        await Ui.Settle(300);
        Check.That(vm.Rows.First(r => r.Info.Id == FakeWorld.Citadel).Info.Name == FakeWorld.CitadelName, "the citadel's name");
        await Ui.Expect(() => vm.Services.Count == W.Corp.Structures[0].Services.Count,
            $"the citadel shows {vm.Services.Count} service(s), not {W.Corp.Structures[0].Services.Count}");
        for (var i = 0; i < 6; i++) { vm.SelectedTabIndex = i; await Ui.Settle(120); }
        vm.SelectedTabIndex = 0;

        await Ui.Settle(200);
        var panel = Ui.All<SidePanel>(t.View).Single();
        Check.That(vm.HasHeadline && vm.Headline[0].Caption == CorpText.CsShowUpwell && panel.IsEffectivelyVisible, $"above and beside the structures: {string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure}"))}");
        vm.CloseDetail();
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the structures again", 20);
        await Ui.Settle(200);
        Check.That(!panel.IsVisible && vm.Selected is null, "the panel closed came back when the structures were read again");
        vm.Selected = vm.Rows.First(r => r.Info.Id == FakeWorld.Citadel);
        await Ui.Settle(200);
        Check.That(panel.IsEffectivelyVisible, "picking a structure did not bring the panel back");

        // Dragged wider, it is that wide the next time as well.
        var edge = panel.Children.OfType<Avalonia.Controls.Primitives.Thumb>().Single();
        edge.RaiseEvent(new Avalonia.Input.VectorEventArgs { RoutedEvent = Avalonia.Controls.Primitives.Thumb.DragDeltaEvent, Vector = new Avalonia.Vector(-60, 0) });
        edge.RaiseEvent(new Avalonia.Input.VectorEventArgs { RoutedEvent = Avalonia.Controls.Primitives.Thumb.DragCompletedEvent, Vector = default });
        Ui.CloseTool("corp_structures");
        var (_, again, _) = await Ui.OpenTool("corp_structures");
        await Ui.Settle(300);
        var width = again is null ? 0 : Ui.All<SidePanel>(again).Single().Width;
        Check.That(panel.Width == 520 && width == 520, $"the panel dragged to 520 is {panel.Width} wide, and {width} once the tool is opened again");
        UiState.Set("side_panel.corp_structures.width", null);
    }

    // ── Inventory levels ─────────────────────────────────────────────────────
    // A group made through the tool's own Add (its dialog answered), items added to it, and what
    // they say is on hand: every unit of the type in the made-up world's assets, everywhere.
    private static async Task InvLevelsAsync(Tool t)
    {
        var vm = (InvLevelViewModel)t.Vm;
        vm.ShowAddCollectionDialog = () => Task.FromResult<string?>("Harness collection");
        await Ui.Wait(vm.AddCollectionCommand.Execute().ToTask(), "adding a collection");
        InvCollectionRow? Collection() => vm.GridRows.OfType<InvCollectionRow>().FirstOrDefault(c => c.CollectionName == "Harness collection");
        if (!await Ui.Expect(() => Collection() is not null, "the new collection is not listed")) return;
        var collectionId = Collection()!.CollectionId;

        vm.ShowAddGroupDialog = _ => Task.FromResult<InvGroupDialogResult?>(new(
            "Harness stock", "Everywhere", null, "", IncludeAssets: true, IncludeIndustryJobs: true, IncludeMarketBuyOrders: true,
            IncludeContractsBuying: false, PackagedOnly: false, Multiplier: 1, collectionId, IncludeMarketSellOrders: true));
        await Ui.Wait(vm.AddGroupCommand.Execute().ToTask(), "adding a group");
        var group = await GroupRowAsync(vm, "Harness stock");
        if (group is null) return;

        foreach (var (type, name, qty) in new[] { (FakeWorld.MinA, "Mineral Alpha", 5_000), (FakeWorld.Part, "Test Component", 100), (FakeWorld.Hauler, "Testhauler", 3) })
        {
            vm.ShowAddItemDialog = () => Task.FromResult<AddItemDialogResult?>(new(type, name, qty));
            await Ui.Wait(group.AddItemCommand.Execute().ToTask(), $"adding {name}");
        }
        await Ui.Expect(() => group.AllItems.Count == 3, $"the group holds {group.AllItems.Count} item(s), not 3");

        // The pilots' own: a corporation's stock counts only once it is marked personal, and the
        // made-up one is not.
        long Owned(int type) =>
            W.Alpha.Assets.Concat(W.Bravo.Assets).Where(a => a.TypeId == type).Sum(a => (long)a.Quantity);
        foreach (var type in new[] { FakeWorld.MinA, FakeWorld.Hauler })
        {
            var row = group.AllItems.FirstOrDefault(i => i.TypeId == type);
            await Ui.Expect(() => row?.AssetsQty == Owned(type), $"type {type}: on hand in assets {row?.AssetsQty}, not {Owned(type)}", 15);
        }

        // The figures above it: what is short over every group.
        await Ui.Expect(() =>
        {
            var items = vm.GridRows.OfType<InvGroupRow>().SelectMany(g => g.AllItems).ToList();
            return vm.HasHeadline && vm.Headline[0].Figure == $"{items.Count(i => i.Diff < 0):N0}" && vm.Headline[0].Detail!.Contains($"{items.Count:N0}")
                && vm.Headline[0].IsGood == items.All(i => i.Diff >= 0);
        }, $"the figures above the levels: {string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure} {f.Detail}"))}", 15);

        await InvPickedAsync(t, vm, group, Owned(FakeWorld.MinA));
        await InvMissingAsync(vm, group, Collection()!);

        // Exported, as Export does once the view has a file.
        using var exported = new MemoryStream();
        if (collectionId is int cid)
        {
            await vm.ExportCollectionAsync(cid, exported);
            Check.That(exported.Length > 0, "exporting the collection wrote nothing");
        }
        Check.That(group.ShoppingList().Contains("Mineral Alpha", StringComparison.Ordinal) || group.ShoppingList().Length == 0,
            "the shopping list does not name what is short");

        // A second group, filled from the component's blueprint (ten runs at ME 0: 1,000 Mineral
        // Alpha and 400 Mineral Bravo) and the made-up ships' market group (two of each), then
        // deleted: only Harness stock is left for the Worklist.
        vm.ShowAddGroupDialog = _ => Task.FromResult<InvGroupDialogResult?>(new(
            "Harness build stock", "Everywhere", null, "", IncludeAssets: true, IncludeIndustryJobs: false, IncludeMarketBuyOrders: false,
            IncludeContractsBuying: false, PackagedOnly: false, Multiplier: 1, collectionId, IncludeMarketSellOrders: false));
        await Ui.Wait(vm.AddGroupCommand.Execute().ToTask(), "adding a second group");
        var build = await GroupRowAsync(vm, "Harness build stock");
        if (build is null) return;
        vm.SelectedRow = build;
        vm.ShowBlueprintPickerDialog = () => Task.FromResult<BlueprintPickerResult?>(new(FakeWorld.PartPrint, FakeWorld.Part, "Test Component", 0, 10, false, null));
        await Ui.Wait(vm.AddFromBlueprintCommand.Execute().ToTask(), "adding the blueprint's materials", 30);
        vm.ShowMarketGroupPickerDialog = () => Task.FromResult<MarketGroupPickerResult?>(new(OnData.MarketShips, "Test Ships", 2));
        await Ui.Wait(vm.AddFromMarketGroupCommand.Execute().ToTask(), "adding the ships' market group", 30);
        long? Target(int type) => build.AllItems.FirstOrDefault(i => i.TypeId == type)?.TargetTotal;
        await Ui.Expect(() => Target(FakeWorld.MinA) == 1_000 && Target(FakeWorld.MinB) == 400,
            $"the blueprint gave {Target(FakeWorld.MinA)} Mineral Alpha and {Target(FakeWorld.MinB)} Mineral Bravo, not 1,000 and 400: {vm.StatusText}", 15);
        await Ui.Expect(() => Target(FakeWorld.Hull) == 2 && Target(FakeWorld.Hauler) == 2,
            $"the ships' market group gave {Target(FakeWorld.Hull)} Testhull and {Target(FakeWorld.Hauler)} Testhauler, not 2 each: {vm.StatusText}", 15);
        vm.ShowConfirm = _ => Task.FromResult(true);
        await Ui.Wait(build.DeleteCommand.Execute().ToTask(), "deleting the second group");
        await Ui.Expect(() => vm.GridRows.OfType<InvGroupRow>().All(g => g.GroupName != "Harness build stock"), "the deleted group is still listed");

        await InvCollectionsAsync(vm, group);
    }

    /// <summary>An item picked is beside the levels, with where its units are; a header is not, and a new target is followed.</summary>
    private static async Task InvPickedAsync(Tool t, InvLevelViewModel vm, InvGroupRow group, long owned)
    {
        var panel = Ui.All<RowDetails>(t.View).Single();
        var item  = group.AllItems.First(i => i.TypeId == FakeWorld.MinA);
        string Said() => string.Join(" | ", vm.Details?.Groups.SelectMany(g => g.Lines).Select(l => $"{l.Label} {l.Value}") ?? []);
        string? Line(string label) => vm.Details?.Groups.SelectMany(g => g.Lines).FirstOrDefault(l => l.Label == label)?.Value;

        vm.SelectedRow = group;
        await Ui.Settle(200);
        Check.That(!panel.IsVisible && vm.Details is null, "a group picked shows an item's details");
        vm.SelectedRow = item;
        await Ui.Settle(200);
        Check.That(panel.IsEffectivelyVisible && Line(AssetsText.InvDetailWanted) == $"{5_000:N0}" && Line(AssetsText.Assets) == $"{owned:N0}" && Line(AssetsText.IncludeContractsShort) is null,
            $"the item picked: {Said()}");
        await Ui.Expect(() => vm.Details?.Groups.FirstOrDefault(g => g.Title == AssetsText.InvDetailWhere) is { Lines.Count: > 0 } where
            && where.Lines.Sum(l => long.Parse(l.Value, System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.CurrentCulture)) == owned, $"where its {owned} units are: {Said()}", 15);
        item.TargetQty = 6_000;
        await Ui.Expect(() => Line(AssetsText.InvDetailWanted) == $"{6_000:N0}" && vm.Details!.Groups.Any(g => g.Title == AssetsText.InvDetailWhere), $"after a new target: {Said()}");
        item.TargetQty = 5_000;
        vm.Details?.Close();
        await Ui.Settle(200);
        Check.That(!panel.IsVisible && vm.SelectedRow is null, "closing the item's details leaves them, or the item picked");
    }

    // Add Missing to Production Calc Queue: from the highlighted rows, a group and a collection. The component is 35
    // short, the hauler exactly at its level, and the mineral short but nothing makes it. Sent twice it is still 35, and
    // short in a second group as well it is both together.
    private static async Task InvMissingAsync(InvLevelViewModel vm, InvGroupRow group, InvCollectionRow collection)
    {
        var calc = ((MainWindowViewModel)Ui.Main.DataContext!).ProductionCalcVm;
        await Ui.Wait(calc.ClearQueueCommand.Execute().ToTask(), "clearing the production queue");
        InvItemRow Row(int type) => group.AllItems.First(i => i.TypeId == type);
        var before = group.AllItems.ToDictionary(i => i.TypeId, i => i.TargetQty);
        static string Toast() => Ui.Named<TextBlock>(Ui.Main, "AppToastText")?.Text ?? "";
        string Queued() => string.Join(", ", calc.Queue.Select(q => $"{q.TypeId}x{q.Quantity}"));

        Row(FakeWorld.Hauler).TargetQty = 1;
        Row(FakeWorld.Hauler).TargetQty = (int)Math.Max(1, Row(FakeWorld.Hauler).Available);
        Row(FakeWorld.Part).TargetQty = (int)Row(FakeWorld.Part).Available + 35;
        Row(FakeWorld.MinA).TargetQty = (int)Row(FakeWorld.MinA).Available + 10;
        var haulers = Math.Max(0, -Row(FakeWorld.Hauler).Diff);   // none, or the one a level can't go below

        var wanted = $"{FakeWorld.Part}x35" + (haulers > 0 ? $", {FakeWorld.Hauler}x{haulers}" : "");
        vm.QueueMissing(group);
        await Ui.Expect(() => Queued() == wanted, $"what the group is short of was queued as {Queued()}, not {wanted}");
        await Ui.Expect(() => Toast().Contains(Plurals.Format(IndustryText.ResourceManager, nameof(IndustryText.ToastNotBuildableOther), 1), StringComparison.Ordinal),
            $"the message does not say one was left out: '{Toast()}'");

        calc.Queue[0].Quantity = 7;
        vm.SelectedHeaderRows = [];
        vm.SelectedItemRows   = [Row(FakeWorld.Part)];
        await Ui.Wait(vm.AddMissingToProductionQueueCommand.Execute().ToTask(), "adding what the highlighted item is missing");
        await Ui.Expect(() => Queued() == wanted, $"an item already queued became {Queued()}, not {wanted}");
        await Ui.Expect(() => Toast() == Plurals.Format(IndustryText.ResourceManager, nameof(IndustryText.ToastQueuedResetOther), 1), $"the message for one already queued: '{Toast()}'");

        vm.ShowAddGroupDialog = _ => Task.FromResult<InvGroupDialogResult?>(new(
            "Harness second place", "Everywhere", null, "", IncludeAssets: true, IncludeIndustryJobs: false, IncludeMarketBuyOrders: false,
            IncludeContractsBuying: false, PackagedOnly: false, Multiplier: 1, collection.CollectionId, IncludeMarketSellOrders: false));
        await Ui.Wait(vm.AddGroupCommand.Execute().ToTask(), "adding a group for a second place");
        if (await GroupRowAsync(vm, "Harness second place") is not { } second) return;
        vm.ShowAddItemDialog = () => Task.FromResult<AddItemDialogResult?>(new(FakeWorld.Part, "Test Component", 1));
        await Ui.Wait(second.AddItemCommand.Execute().ToTask(), "adding the component to the second place");
        await Ui.Expect(() => second.AllItems.Count == 1, "the second place has no item");
        second.AllItems[0].TargetQty = (int)second.AllItems[0].Available + 5;
        // The group and one of its own rows highlighted together: the row counts once.
        vm.SelectedItemRows   = [Row(FakeWorld.Part)];
        vm.SelectedHeaderRows = [group, second];
        await Ui.Wait(vm.AddMissingToProductionQueueCommand.Execute().ToTask(), "adding what both groups are missing");
        await Ui.Expect(() => calc.Queue.FirstOrDefault(q => q.TypeId == FakeWorld.Part)?.Quantity == 40, $"35 and 5 missing in two groups were queued as {Queued()}");
        calc.Queue[0].Quantity = 1;
        vm.QueueMissing(collection);
        await Ui.Expect(() => calc.Queue.FirstOrDefault(q => q.TypeId == FakeWorld.Part)?.Quantity == 40, $"35 and 5 missing in a collection were queued as {Queued()}");

        second.AllItems[0].TargetQty = (int)Math.Max(1, second.AllItems[0].Available);
        if (second.AllItems[0].Diff >= 0)
        {
            var kept = Queued();
            vm.QueueMissing(second);
            await Ui.Expect(() => Toast() == IndustryText.ToastNothingMissing, $"with nothing missing the message is '{Toast()}'");
            Check.Equal(kept, Queued(), "the queue after a group with nothing missing");
        }

        vm.ShowConfirm = _ => Task.FromResult(true);
        await Ui.Wait(second.DeleteCommand.Execute().ToTask(), "deleting the second place");
        foreach (var (type, target) in before) Row(type).TargetQty = target;
        vm.SelectedItemRows = [];
        vm.SelectedHeaderRows = [];
        await Ui.Wait(calc.ClearQueueCommand.Execute().ToTask(), "clearing the production queue again");
    }

    // A second collection: renamed, exported, a group made in it, opened and closed whole, the
    // group moved out to Default and back, every column sorted both ways, then the collection
    // deleted (asked first, refused once) with its group kept under Default, and that deleted
    // too: only Harness stock is left for the Worklist.
    private static async Task InvCollectionsAsync(InvLevelViewModel vm, InvGroupRow stock)
    {
        vm.ShowAddCollectionDialog = () => Task.FromResult<string?>("Spare collection");
        await Ui.Wait(vm.AddCollectionCommand.Execute().ToTask(), "adding a second collection");
        InvCollectionRow? Spare() => vm.GridRows.OfType<InvCollectionRow>().FirstOrDefault(c => c.CollectionName.StartsWith("Spare collection", StringComparison.Ordinal));
        if (!await Ui.Expect(() => Spare() is not null, "the second collection is not listed")) return;
        var spare = Spare()!;

        string? renamedFrom = null;
        vm.ShowRenameCollectionDialog = old => { renamedFrom = old; return Task.FromResult<string?>(null); };
        await Ui.Wait(spare.RenameCommand.Execute().ToTask(), "renaming the collection, cancelled");
        Check.That(renamedFrom == "Spare collection" && spare.CollectionName == "Spare collection", $"a cancelled rename: asked with '{renamedFrom}', now '{spare.CollectionName}'");
        vm.ShowRenameCollectionDialog = old => Task.FromResult<string?>(old + " renamed");
        await Ui.Wait(spare.RenameCommand.Execute().ToTask(), "renaming the collection");
        Check.Equal("Spare collection renamed", spare.CollectionName, "the collection renamed");
        string? exported = null;
        vm.ExportCollection = (id, name) => { exported = $"{id} {name}"; return Task.CompletedTask; };
        await Ui.Wait(spare.ExportCommand.Execute().ToTask(), "exporting the collection");
        Check.Equal($"{spare.CollectionId} Spare collection renamed", exported, "the collection handed to the export");

        IReadOnlyList<CollectionOption> offered = [];
        InvGroupDialogResult Spec(int? collection) => new("Spare group", "Everywhere", null, "", IncludeAssets: true, IncludeIndustryJobs: false,
            IncludeMarketBuyOrders: false, IncludeContractsBuying: false, PackagedOnly: false, Multiplier: 1, collection);
        vm.ShowAddGroupDialog = options => { offered = options; return Task.FromResult<InvGroupDialogResult?>(Spec(spare.CollectionId)); };
        await Ui.Wait(vm.AddGroupCommand.Execute().ToTask(), "adding a group to the second collection");
        Check.That(offered.Select(o => o.CollectionId).Contains(null) && offered.Any(o => o.CollectionId == spare.CollectionId && o.ToString() == "Spare collection renamed"),
            $"the collections offered: {string.Join(", ", offered)}");
        var group = await GroupRowAsync(vm, "Spare group");
        if (group is null) return;
        vm.ShowAddItemDialog = () => Task.FromResult<AddItemDialogResult?>(new(FakeWorld.MinB, "Mineral Bravo", 10));
        await Ui.Wait(group.AddItemCommand.Execute().ToTask(), "adding an item to the spare group");

        await Ui.Wait(spare.CollapseAllCommand.Execute().ToTask(), "closing every group in the collection");
        Check.That(!group.IsExpanded, "closing the collection's groups left its group open");
        await Ui.Wait(spare.ExpandAllCommand.Execute().ToTask(), "opening every group in the collection");
        Check.That(group.IsExpanded && vm.GridRows.OfType<InvItemRow>().Any(i => i.GroupId == group.GroupId), "opening the collection's groups did not show the item");
        var open = spare.IsExpanded;
        await Ui.Wait(spare.ToggleCommand.Execute().ToTask(), "folding the collection");
        Check.That(spare.IsExpanded != open && (spare.IsExpanded || !vm.GridRows.Contains(group)), "folding the collection left its group listed");
        await Ui.Wait(spare.ToggleCommand.Execute().ToTask(), "unfolding the collection");

        // Moved out to Default, which appears for it, and back.
        vm.ShowEditGroupDialog = (_, _) => Task.FromResult<InvGroupDialogResult?>(Spec(null));
        await Ui.Wait(group.EditCommand.Execute().ToTask(), "moving the group to Default");
        await Ui.Expect(() => group.CollectionId is null && vm.GridRows.OfType<InvCollectionRow>().Any(c => c.CollectionName == EveConsole.Localization.AssetsText.DefaultCollection),
            "the group moved out is not under Default");
        vm.ShowEditGroupDialog = (_, _) => Task.FromResult<InvGroupDialogResult?>(Spec(spare.CollectionId));
        await Ui.Wait(group.EditCommand.Execute().ToTask(), "moving the group back");
        await Ui.Expect(() => group.CollectionId == spare.CollectionId && vm.GridRows.OfType<InvCollectionRow>().All(c => c.CollectionName != EveConsole.Localization.AssetsText.DefaultCollection),
            "Default is still listed with nothing in it");

        // Every column sorts, ascending first and then descending.
        foreach (var column in new[] { "TypeName", "TargetQty", "TargetTotal", "Available", "Diff", "DiffPct", "VolumeTarget", "VolumeAvailable", "VolumeDiff",
                                       "MarketTarget", "MarketAvailable", "MarketDiff", "BuildDiff", "AssetsQty", "IndustryJobs", "BuyOrders", "Contracts",
                                       "SellOrders", "ContractsSelling" })
        {
            vm.SortByProperty(column);
            vm.SortByProperty(column);
        }
        vm.SortByProperty("TargetQty");
        Check.That(stock.AllItems.Select(i => i.TargetQty).SequenceEqual(stock.AllItems.Select(i => i.TargetQty).Order()), "sorted by target: not ascending");
        vm.SortByProperty("TargetQty");
        Check.That(stock.AllItems.Select(i => i.TargetQty).SequenceEqual(stock.AllItems.Select(i => i.TargetQty).OrderDescending()), "sorted by target again: not descending");
        var before = string.Join(",", stock.AllItems.Select(i => i.TypeId));
        vm.SortByProperty("NoSuchColumn");
        Check.Equal(before, string.Join(",", stock.AllItems.Select(i => i.TypeId)), "the order after asking for a column there is not");

        // Deleted: asked first, with the group it holds named as kept.
        var name = spare.CollectionName;
        string? asked = null;
        vm.ShowConfirm = q => { asked = q; return Task.FromResult(false); };
        await Ui.Wait(spare.DeleteCommand.Execute().ToTask(), "deleting the collection, refused");
        Check.Equal(EveConsole.Localization.Plurals.Format(EveConsole.Localization.AssetsText.ResourceManager, nameof(EveConsole.Localization.AssetsText.ConfirmDeleteCollectionGroupsOther),
            1, name, EveConsole.Localization.AssetsText.DefaultCollection), asked, "the question before deleting a collection");
        Check.That(vm.GridRows.Contains(spare), "a refused delete removed the collection");
        vm.ShowConfirm = _ => Task.FromResult(true);
        await Ui.Wait(spare.DeleteCommand.Execute().ToTask(), "deleting the collection");
        await Ui.Expect(() => !vm.GridRows.Contains(spare) && group.CollectionId is null && vm.GridRows.Contains(group), "the deleted collection's group was not kept under Default");
        Check.Equal(string.Format(EveConsole.Localization.AssetsText.StatusCollectionDeleted, name), vm.StatusText, "what deleting the collection says");
        await Ui.Wait(group.DeleteCommand.Execute().ToTask(), "deleting the spare group");
        await Ui.Expect(() => vm.GridRows.OfType<InvGroupRow>().All(g => g.GroupName != "Spare group"), "the spare group is still listed");
        vm.ExportCollection = null;
    }

    private static async Task<InvGroupRow?> GroupRowAsync(InvLevelViewModel vm, string name)
    {
        InvGroupRow? Find() => vm.GridRows.OfType<InvGroupRow>().FirstOrDefault(g => g.GroupName == name);
        await Ui.Expect(() => Find() is not null, $"the group '{name}' did not appear", 10);
        return Find();
    }

    // ── Market levels ────────────────────────────────────────────────────────
    // A group at the hub made through the tool's own Add, items added, and what each says is up
    // for sale there: every unit the made-up owners still have on sell orders at the hub.
    private static async Task MarketLevelsAsync(Tool t)
    {
        var vm = (MarketLevelViewModel)t.Vm;
        vm.ShowAddGroupDialog = _ => Task.FromResult<GroupDialogResult?>(new("Harness hub stock", FakeWorld.Hub, "Sys-Alpha I - Hub", null, 20));
        await Ui.Wait(vm.AddGroupCommand.Execute().ToTask(), "adding a group");
        MarketGroupRow? Group() => vm.GridRows.OfType<MarketGroupRow>().FirstOrDefault(g => g.GroupName == "Harness hub stock");
        if (!await Ui.Expect(() => Group() is not null, "the group did not appear")) return;
        var group = Group()!;

        foreach (var (type, name, qty) in new[] { (FakeWorld.Part, "Test Component", 500), (FakeWorld.MinA, "Mineral Alpha", 10) })
        {
            vm.ShowAddItemDialog = _ => Task.FromResult<AddItemDialogResult?>(new(type, name, qty));
            await Ui.Wait(group.AddItemCommand.Execute().ToTask(), $"adding {name}");
        }
        if (!group.IsExpanded) await Ui.Wait(group.ToggleCommand.Execute().ToTask(), "opening the group");
        MarketItemRow? Item(int type) => vm.GridRows.OfType<MarketItemRow>().FirstOrDefault(i => i.GroupId == group.GroupId && i.TypeId == type);
        await Ui.Expect(() => Item(FakeWorld.Part) is not null && Item(FakeWorld.MinA) is not null, "the items added are not listed under the group");

        // The fake serves one book, the same for every region asked: a thousand on sale at the hub
        // at 5% over the type's price, which is then the station's lowest.
        var sell = EveConsole.Tools.FakeEsi.FakeEsi.Prices[FakeWorld.Part] * 1.05;
        await Ui.Expect(() => Item(FakeWorld.Part) is { Available: > 0 } i && i.Available % 1_000 == 0,
            $"Test Component: {Item(FakeWorld.Part)?.Available} for sale at the hub, not the book's thousands", 15);
        await Ui.Expect(() => Item(FakeWorld.Part)?.StationMin is { } m && Math.Abs(m - sell) < 0.01,
            $"Test Component's lowest at the hub is {Item(FakeWorld.Part)?.StationMin}, not {sell:0.00}", 15);
        Check.That(Item(FakeWorld.Part)!.TargetTotal == 500, "Test Component's target is not the 500 added");
        await MarketPickedAsync(t, vm, group, Item);

        // A second group, filled from the component's blueprint (ten runs at ME 0: 1,000 Mineral
        // Alpha and 400 Mineral Bravo) and the made-up ships' market group (two of each), edited
        // to double it, then deleted.
        vm.ShowAddGroupDialog = _ => Task.FromResult<GroupDialogResult?>(new("Harness build stock", FakeWorld.Hub, "Sys-Alpha I - Hub", null, null));
        await Ui.Wait(vm.AddGroupCommand.Execute().ToTask(), "adding a second group");
        MarketGroupRow? Build() => vm.GridRows.OfType<MarketGroupRow>().FirstOrDefault(g => g.GroupName == "Harness build stock");
        if (!await Ui.Expect(() => Build() is not null, "the second group did not appear")) return;
        vm.SelectedRow = Build();
        vm.ShowBlueprintPickerDialog = () => Task.FromResult<BlueprintPickerResult?>(new(FakeWorld.PartPrint, FakeWorld.Part, "Test Component", 0, 10, false, null));
        await Ui.Wait(vm.AddFromBlueprintCommand.Execute().ToTask(), "adding the blueprint's materials", 30);
        await Ui.Expect(() => Build()?.AllItems.Count == 2, $"the blueprint added {Build()?.AllItems.Count} item(s), not its two materials: {vm.StatusText}", 15);
        Check.That(ReferenceEquals(vm.SelectedRow, Build()), "adding to the group let go of it");
        vm.ShowMarketGroupPickerDialog = () => Task.FromResult<MarketGroupPickerResult?>(new(OnData.MarketShips, "Test Ships", 2));
        await Ui.Wait(vm.AddFromMarketGroupCommand.Execute().ToTask(), "adding the ships' market group", 30);
        int? Target(int type) => Build()?.AllItems.FirstOrDefault(i => i.TypeId == type)?.TargetTotal;
        await Ui.Expect(() => Target(FakeWorld.MinA) == 1_000 && Target(FakeWorld.MinB) == 400,
            $"the blueprint gave {Target(FakeWorld.MinA)} Mineral Alpha and {Target(FakeWorld.MinB)} Mineral Bravo, not 1,000 and 400: {vm.StatusText}", 15);
        await Ui.Expect(() => Target(FakeWorld.Hull) == 2 && Target(FakeWorld.Hauler) == 2,
            $"the ships' market group gave {Target(FakeWorld.Hull)} Testhull and {Target(FakeWorld.Hauler)} Testhauler, not 2 each: {vm.StatusText}", 15);
        vm.ShowEditGroupDialog = (g, _) => Task.FromResult<GroupDialogResult?>(new(g.GroupName, g.StationId, g.StationName, g.SourceId, 10, Multiplier: 2));
        await Ui.Wait(Build()!.EditCommand.Execute().ToTask(), "doubling the second group");
        await Ui.Expect(() => Target(FakeWorld.MinA) == 2_000, $"doubled, Mineral Alpha's target is {Target(FakeWorld.MinA)}, not 2,000", 15);
        await Ui.Wait(Build()!.DeleteCommand.Execute().ToTask(), "deleting the second group");
        await Ui.Expect(() => Build() is null, "the deleted group is still listed");

        // A collection, added and renamed.
        vm.ShowAddCollectionDialog = () => Task.FromResult<string?>("Harness market collection");
        await Ui.Wait(vm.AddCollectionCommand.Execute().ToTask(), "adding a collection");
        MarketCollectionRow? Coll(string name) => vm.GridRows.OfType<MarketCollectionRow>().FirstOrDefault(c => c.CollectionName == name);
        if (await Ui.Expect(() => Coll("Harness market collection") is not null, "the collection did not appear"))
        {
            vm.ShowRenameCollectionDialog = _ => Task.FromResult<string?>("Harness market shelf");
            await Ui.Wait(Coll("Harness market collection")!.RenameCommand.Execute().ToTask(), "renaming the collection");
            await Ui.Expect(() => Coll("Harness market shelf") is not null, "the renamed collection is not listed by its new name");
            await Ui.Wait(Coll("Harness market shelf")!.ExpandAllCommand.Execute().ToTask(), "expanding the collection");
            await Ui.Wait(Coll("Harness market shelf")!.CollapseAllCommand.Execute().ToTask(), "collapsing the collection");
        }
    }

    // What is short above the levels, and the item picked in the panel beside them, through a new target and a sort.
    private static async Task MarketPickedAsync(Tool t, MarketLevelViewModel vm, MarketGroupRow group, Func<int, MarketItemRow?> item)
    {
        bool Counted() { var all = vm.GridRows.OfType<MarketGroupRow>().SelectMany(g => g.AllItems).ToList(); return vm.HasHeadline && vm.Headline[0].Figure == $"{all.Count(i => i.Diff < 0):N0}" && vm.Headline[0].Detail!.Contains($"{all.Count:N0}"); }
        await Ui.Expect(Counted, $"the figures above the levels: {string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure} {f.Detail}"))}", 15);

        vm.SelectedRow = group;
        await Ui.Settle(200);
        Check.That(vm.Details is null, "a group picked shows an item's details");
        var part = item(FakeWorld.Part)!;
        vm.SelectedRow = part;
        await Ui.Settle(200);
        Picked(t, () => vm.Details, FakeWorld.Part, AssetsText.InvDetailLevel, MarketText.MlDetailPrices);
        Check.That(DetailSays(vm.Details, AssetsText.InvDetailWanted) == $"{500:N0}" && DetailSays(vm.Details, MarketText.MlDetailOnSale) == $"{part.Available:N0}", $"the item picked: {DetailSays(vm.Details, AssetsText.InvDetailWanted)} wanted, {DetailSays(vm.Details, MarketText.MlDetailOnSale)} on sale");

        var over = (int)part.Available + 40;
        part.TargetQty = over;
        await Ui.Expect(() => DetailSays(vm.Details, AssetsText.InvDetailMissing) == $"{40:N0}" && Counted(), $"40 short after a new target: {DetailSays(vm.Details, AssetsText.InvDetailMissing)}");
        vm.SortByProperty("TypeName");
        vm.SortByProperty("TypeName");
        await Ui.Settle(200);
        Check.That(ReferenceEquals(vm.SelectedRow, part) && vm.Details is not null, "sorting let go of the item picked");
        part.TargetQty = 500;
        await PanelClosesAsync(t, () => vm.Details);
    }

    // ── Industry parks ───────────────────────────────────────────────────────
    // A park added with three structures: one linked to the made-up citadel through the facility
    // search, one linked to the hub and unlinked again, one removed. A system's own structures
    // added in bulk, every category put on the citadel (so the Worklist plans its jobs somewhere
    // real), an item exception found by search, and the park exported, imported as a copy and
    // that copy deleted.
    private static async Task IndyParksAsync(Tool t)
    {
        var vm = (IndyParksViewModel)t.Vm;
        vm.ConfirmDelete = _ => Task.FromResult(true);
        var before = vm.Parks.Count;
        await Ui.Wait(vm.AddParkCommand.Execute().ToTask(), "adding a park");
        await Ui.Expect(() => vm.Parks.Count == before + 1 && vm.SelectedPark is not null, "the new park is not listed and picked");
        // Its details are read after it is picked; a structure added before they land is drawn
        // over by them.
        await Ui.Expect(() => vm.Assignments.Count > 0 && vm.ParkName == vm.SelectedPark!.Name, "the new park's details did not load");
        var park = vm.SelectedPark!;
        for (var i = 0; i < 3; i++)
            await Ui.Wait(vm.AddStructureCommand.Execute().ToTask(), $"adding structure {i + 1}");
        await Ui.Expect(() => vm.Structures.Count == 3, $"the park holds {vm.Structures.Count} structure(s), not 3");
        Check.That(vm.Assignments.Count > 0, "the park has no production categories to assign");

        // A new structure says what it is missing, the list marks its park, and both follow the fields.
        static bool Has(StructureVm s, ParkGapKind kind) => s.Gaps.Any(g => g.Gap.Kind == kind);
        var bare = vm.Structures[2];
        Check.That(Has(bare, ParkGapKind.NoSystem) && Has(bare, ParkGapKind.NoServices) && Has(bare, ParkGapKind.EmptyRigs),
            $"a new structure is missing: {string.Join(", ", bare.Gaps.Select(g => g.Gap.Kind))}");
        Check.That(park.HasGap, "the park with an unfinished structure has no mark in the list");
        bare.SystemName = "Sys-Bravo";
        await Ui.Expect(() => !Has(bare, ParkGapKind.NoSystem), "the missing system is still listed after filling it in");
        Check.That(!Has(bare, ParkGapKind.NoTax), "a tax of 1 % is listed as none");
        bare.FacilityTax = 0;
        Check.That(Has(bare, ParkGapKind.NoTax), "a tax of 0 is not listed");
        bare.FacilityTax = 1;
        await Ui.Wait(vm.AutoAssignCommand.Execute().ToTask(), "auto-assigning");
        Check.That(vm.AutoAssignStatus.Length > 0, "auto-assigning said nothing");

        // Linked by the facility search: the citadel, by part of its name.
        async Task<bool> LinkAsync(StructureVm s, string search, long id)
        {
            s.FacilitySearch = search;
            await Ui.Wait(vm.SearchFacilityCommand.Execute(s).ToTask(), $"searching facilities for '{search}'");
            var hit = s.FacilityResults.FirstOrDefault(r => r.Pick.StationId == id);
            if (!Check.That(hit is not null, $"searching '{search}' did not offer {id}: {string.Join(", ", s.FacilityResults.Select(r => r.Pick.Name))}")) return false;
            await Ui.Wait(vm.LinkFacilityCommand.Execute(hit!.Pick).ToTask(), $"linking {hit.Pick.Name}");
            return await Ui.Expect(() => vm.Structures.Any(x => x.RealStructureId == id), $"{hit.Pick.Name} is not linked after picking it");
        }
        StructureVm? Citadel() => vm.Structures.FirstOrDefault(s => s.RealStructureId == FakeWorld.Citadel);
        if (await LinkAsync(vm.Structures[0], "Made-Up", FakeWorld.Citadel))
        {
            Check.Equal(FakeWorld.CitadelName, Citadel()!.NameText, "the linked citadel's name");
            Check.That(!Citadel()!.NameEditable && !Citadel()!.SystemEditable, "a linked structure's name and system are still editable");
        }
        var second = vm.Structures.FirstOrDefault(s => s.RealStructureId is null);
        if (second is not null && await LinkAsync(second, "Hub", FakeWorld.Hub))
        {
            var hub = vm.Structures.First(s => s.RealStructureId == FakeWorld.Hub);
            await Ui.Wait(vm.UnlinkFacilityCommand.Execute(hub).ToTask(), "unlinking the hub");
            Check.That(hub.RealStructureId is null && hub.NameEditable, "the hub is still linked after unlinking it");
        }
        if (vm.Structures.LastOrDefault(s => s.RealStructureId is null) is { } spare)
        {
            await Ui.Wait(vm.RemoveStructureCommand.Execute(spare).ToTask(), "removing a structure");
            await Ui.Expect(() => vm.Structures.Count == 2, $"the park holds {vm.Structures.Count} structure(s) after removing one, not 2");
        }

        // Sys-Alpha has no structure of a kind a park holds (the citadel's hull is made up): said so.
        vm.BulkSystem = new EveConsole.Services.SdeSystemResult(FakeWorld.SysAlpha, "Sys-Alpha", FakeWorld.Region, "Reg-Alpha");
        await Ui.Wait(vm.AddAllInSystemCommand.Execute().ToTask(), "adding every structure in Sys-Alpha");
        Check.That(vm.BulkStatus.Length > 0 && vm.Structures.Count == 2, $"adding Sys-Alpha's structures: '{vm.BulkStatus}', {vm.Structures.Count} structure(s)");

        if (Citadel() is { } citadel)
        {
            foreach (var a in vm.Assignments) a.Selected = citadel;
            await Ui.Settle(300);
            await Ui.Wait(vm.SaveStructureCommand.Execute(citadel).ToTask(), "saving the citadel");
        }

        vm.ItemSearchText = "Test Comp";
        await Ui.Expect(() => vm.ItemSearchResults.Any(r => r.TypeId == FakeWorld.Part), "searching 'Test Comp' did not find the component", 10);
        var hit = vm.ItemSearchResults.FirstOrDefault(r => r.TypeId == FakeWorld.Part);
        if (hit is not null)
        {
            await Ui.Wait(vm.AddItemExceptionCommand.Execute(hit).ToTask(), "adding an item exception");
            await Ui.Expect(() => vm.ItemExceptions.Any(e => e.TypeId == FakeWorld.Part), "the item exception is not listed");
        }

        await ParkAssignmentsKeptAsync(vm, park.Id);

        // Exported and imported back: a second park with the same structures, the link kept.
        using var exported = new MemoryStream();
        await vm.ExportCurrentParkAsync(exported);
        var json = System.Text.Encoding.UTF8.GetString(exported.ToArray());
        Check.That(json.Contains(FakeWorld.CitadelName, StringComparison.Ordinal) && json.Contains(FakeWorld.Citadel.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal),
            "the exported park does not carry the citadel's link");
        exported.Position = 0;
        var parks = vm.Parks.Count;
        await vm.ImportParkAsync(exported);
        await Ui.Expect(() => vm.Parks.Count == parks + 1, $"importing the park listed {vm.Parks.Count} park(s), not {parks + 1}");
        var copy = vm.Parks.Where(p => p.Id != park.Id).OrderByDescending(p => p.Id).FirstOrDefault();
        if (copy is not null)
        {
            vm.SelectedPark = copy;
            await Ui.Expect(() => vm.Structures.Count == 2 && vm.Structures.Any(s => s.RealStructureId == FakeWorld.Citadel),
                $"the imported park holds {vm.Structures.Count} structure(s), not the 2 exported with the citadel's link");
            await Ui.Wait(vm.DeleteParkCommand.Execute().ToTask(), "deleting the imported park");
            await Ui.Expect(() => vm.Parks.All(p => p.Id != copy.Id), "the imported park is still listed after deleting it");
        }
        vm.SelectedPark = vm.Parks.FirstOrDefault(p => p.Id == park.Id);
        await Ui.Wait(vm.SetDefaultParkCommand.Execute().ToTask(), "making the park the default");
        await Ui.Expect(() => vm.Parks.FirstOrDefault(p => p.Id == park.Id)?.IsDefault == true, "the park is not the default after setting it");

        // The mark each park gets when the list is read is the one it gets when it is opened.
        await Ui.Expect(() => vm.Structures.Count > 0 && vm.Structures.All(s => s.ParkId == park.Id), "the park did not open again");
        var unfinished = await Ui.Services.GetRequiredService<IndyParkStore>().IncompleteAsync();
        Check.Equal(vm.Parks.First(p => p.Id == park.Id).HasGap, unfinished.Contains(park.Id), "the park's mark when the list is read");
    }

    // A structure added and removed takes with it only what was sent to it. ⚠️ The drop-downs empty
    // themselves when their list is replaced, and that was saved over every other choice in the park. It
    // depends on timing whether such a save outlives the one after it, so what is looked for is the save.
    private static async Task ParkAssignmentsKeptAsync(IndyParksViewModel vm, int parkId)
    {
        if (vm.Structures.FirstOrDefault(s => s.RealStructureId == FakeWorld.Citadel) is not { } citadel || vm.ItemExceptions.Count == 0) return;
        var going = vm.Assignments[0];
        var exception = vm.ItemExceptions[0];
        exception.Selected = citadel;
        await Ui.Settle(300);

        await SqlAsync("""CREATE TABLE "HarnessBlanked" ("What" TEXT)""");
        await SqlAsync("""CREATE TRIGGER "HarnessCategory" AFTER UPDATE ON "IndyCategoryAssignments" WHEN NEW."StructureId" IS NULL AND OLD."StructureId" IS NOT NULL BEGIN INSERT INTO "HarnessBlanked" VALUES (NEW."CategoryKey"); END""");
        await SqlAsync("""CREATE TRIGGER "HarnessException" AFTER UPDATE ON "IndyItemExceptions" WHEN NEW."StructureId" IS NULL AND OLD."StructureId" IS NOT NULL BEGIN INSERT INTO "HarnessBlanked" VALUES (NEW."TypeName"); END""");
        try
        {
            var old = await AddAsync();
            going.Selected = old;
            await Ui.Settle(300);
            await RemoveAsync(old);
            Check.Equal(going.CategoryKey, await BlankedAsync(), "saved as not assigned when a structure one category used was removed");
            Check.That(going.Selected is null && vm.Assignments.Skip(1).All(a => a.Selected == citadel) && exception.Selected == citadel,
                "the park's other choices do not show the citadel any more");

            old = await AddAsync();
            exception.Selected = old;
            await Ui.Settle(300);
            await RemoveAsync(old);
            Check.Equal(exception.TypeName, await BlankedAsync(), "saved as not assigned when a structure one item used was removed");
            Check.That(exception.Selected is null, "the item still shows the structure removed");

            // As a drop-down in quick hands: what is stored is the last choice.
            going.Selected = citadel;
            going.Selected = null;
            going.Selected = citadel;
            exception.Selected = citadel;
            await Ui.Settle(300);
            await using var db = await Ui.Db.CreateDbContextAsync();
            Check.That(await db.IndyCategoryAssignments.Where(a => a.ParkId == parkId).AllAsync(a => a.StructureId == citadel.Id)
                       && await db.IndyItemExceptions.Where(e => e.ParkId == parkId).AllAsync(e => e.StructureId == citadel.Id),
                "what is stored is not what was chosen last");
        }
        finally
        {
            await SqlAsync("""DROP TRIGGER "HarnessCategory"; DROP TRIGGER "HarnessException"; DROP TABLE "HarnessBlanked" """);
        }

        async Task<StructureVm> AddAsync()
        {
            await Ui.Wait(vm.AddStructureCommand.Execute().ToTask(), "adding a structure to remove again");
            await Ui.Settle(300);
            return vm.Structures[^1];
        }

        async Task RemoveAsync(StructureVm structure)
        {
            await Ui.Wait(vm.RemoveStructureCommand.Execute(structure).ToTask(), "removing the structure again");
            await Ui.Settle(300);
        }

        async Task SqlAsync(string sql)
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            await db.Database.ExecuteSqlRawAsync(sql);
        }

        async Task<string> BlankedAsync()
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            var blanked = await db.Database.SqlQueryRaw<string>("""SELECT DISTINCT "What" AS "Value" FROM "HarnessBlanked" ORDER BY 1""").ToListAsync();
            await db.Database.ExecuteSqlRawAsync("""DELETE FROM "HarnessBlanked" """);
            return string.Join(", ", blanked);
        }
    }

    // ── Scheduler ────────────────────────────────────────────────────────────
    // A new task built in the editor with one section of every kind, previewed (rendered, not
    // sent), every schedule kind tried, and saved: it is listed, and opens again with its sections.
    private static async Task SchedulerAsync(Tool t)
    {
        var vm = (SchedulerViewModel)t.Vm;
        await Ui.Wait(vm.NewCommand.Execute().ToTask(), "a new task");
        if (!await Ui.Expect(() => vm.HasEditor, "New opened no editor")) return;
        vm.Name = "Harness weekly report";

        // A topic and a webhook added in Settings while the editor is open: each offers what it takes.
        var ntfy    = Ui.Services.GetRequiredService<NtfyService>();
        var discord = Ui.Services.GetRequiredService<DiscordService>();
        var topic   = await ntfy.AddAsync("Harness phone", "https://ntfy.example.test", "made-up-topic", "");
        var hook    = await discord.AddWebhookAsync("Harness server", "https://discord.com/api/webhooks/123456/made-up-token");
        if (await Ui.Expect(() => vm.Destinations.Any(d => d.IsNtfy) && vm.Destinations.Any(d => d.IsDiscord), "the new destinations are not offered"))
        {
            vm.Destination = vm.Destinations.First(d => d.IsDiscord);
            await Ui.Settle(150);
            Check.That(vm is { OffersMention: true, CanMention: false, IsNtfy: false }, "a webhook without the user's ID does not say so");
            Ui.Shot(t.Window, "use-scheduler-discord");
            await discord.SetMentionAsync(hook.Id, "123456789012345678");
            await Ui.Expect(() => vm.CanMention && vm.Destination?.IsDiscord == true, "the mention cannot be ticked once Settings has the ID");
            vm.Destination = vm.Destinations.First(d => d.IsNtfy);
            await Ui.Settle(150);
            Check.That(vm is { OffersMention: false, IsNtfy: true }, "an ntfy topic does not offer its urgency");
            Ui.Shot(t.Window, "use-scheduler-ntfy");
        }
        await ntfy.RemoveAsync(topic.Id);
        await discord.RemoveWebhookAsync(hook.Id);
        await Ui.Expect(() => vm.Destinations.Count == 0 && vm.Destination is null, "a removed destination is still offered");
        foreach (var type in vm.SectionTypes)
        {
            vm.SelectedSectionType = type;
            await Ui.Wait(vm.AddSectionCommand.Execute().ToTask(), $"adding a {type.Label} section");
        }
        Check.Equal(vm.SectionTypes.Count, vm.Blocks.Count, "sections in the editor");
        await Ui.Settle(300);

        await Ui.Wait(vm.PreviewCommand.Execute().ToTask(), "previewing", 30);
        Check.That(vm.HasPreview, $"the preview is empty: {vm.StatusText}");
        foreach (var kind in vm.Kinds)
        {
            vm.SelectedKind = kind;
            await Ui.Settle(80);
            Check.That(vm.ScheduleHint.Length > 0, $"schedule kind {kind.Label} gives no hint");
        }
        vm.SelectedKind = vm.Kinds.First(k => k.Key == EveConsole.Models.ScheduleKind.Weekly);
        vm.TimeOfDay = "18:30";
        // Saved as an alert raised in the app, which needs no Slack or Discord channel (there is
        // none here), and switched off so it never runs.
        vm.SelectedTaskType = vm.TaskTypes.First(k => k.Key == EveConsole.Models.ScheduledTaskType.RaiseAlert);
        vm.AlertTitle = "Harness alert";
        vm.AlertText  = "Made-up text";
        vm.Enabled    = false;
        if (vm.Blocks.Count > 1) await Ui.Wait(vm.MoveDownCommand.Execute(vm.Blocks[0]).ToTask(), "moving a section down");
        await Ui.Wait(vm.SaveCommand.Execute().ToTask(), "saving the task");
        await Ui.Expect(() => vm.Tasks.Any(r => r.Name == "Harness weekly report"), $"the saved task is not listed: {vm.StatusText}", 10);
    }

    // ── Contracts ────────────────────────────────────────────────────────────
    // Every contract the signed-in owners have, with every status shown; one owner's narrows to
    // its own; a contract opened by id shows its detail and its items.
    private static async Task ContractsAsync(Tool t)
    {
        var vm = ((ContractsViewModel)t.Vm).Owned;
        // Read again: the copy of the tool made at start-up read the database before the polls.
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the contracts again", 30);
        if (!await Ui.Expect(() => vm.Scopes.Count > 0 && vm.Statuses.Count > 0 && !vm.IsLoading, "the owned contracts did not load", 30)) return;
        vm.SelectedScope  = vm.Scopes[0];
        vm.SelectedStatus = vm.Statuses.First(s => s.Value == "*all");
        var served = W.Alpha.Contracts.Concat(W.Bravo.Contracts).Concat(W.Corp.Contracts).Select(c => c.ContractId).Distinct().ToList();
        await Ui.Expect(() => served.All(id => vm.Rows.Any(r => r.ContractId == id)),
            $"{served.Count(id => vm.Rows.All(r => r.ContractId != id))} of the {served.Count} contracts served are not listed", 15);

        var alpha = vm.Scopes.FirstOrDefault(s => s.Ids is { Count: 1 } ids && ids.Contains(FakeWorld.AlphaId));
        if (Check.That(alpha is not null, "Pilot Alpha is not a scope"))
        {
            vm.SelectedScope = alpha;
            await Ui.Settle(100);
            Check.That(vm.Rows.Count > 0 && vm.Rows.Count < served.Count && vm.Rows.All(alpha!.Covers),
                $"Pilot Alpha's scope shows {vm.Rows.Count} row(s), not only Alpha's");
            // The figures above it: Alpha's, the ended ones the list shows as well left out.
            var open  = vm.Rows.Where(r => r.IsActive && r.Record.Status == "outstanding").ToList();
            var made  = open.Where(r => EveConsole.Services.ContractWords.From(r.Record) == FakeWorld.AlphaId).ToList();
            var given = open.Except(made).Count(r => r.AssigneeId == FakeWorld.AlphaId);
            Check.That(vm.HasHeadline && vm.Headline[0].Figure == $"{given:N0}" && vm.Headline[0].IsWarn == given > 0 && vm.Headline[1].Figure == $"{made.Count:N0}",
                $"with {given} to accept and {made.Count} not taken, the figures above the contracts: {string.Join(" | ", vm.Headline.Select(f => $"{f.Caption}: {f.Figure} {f.Detail}"))}");
            vm.SelectedScope = vm.Scopes[0];
        }

        // What is left of an open one's time, and no bar on one that is over.
        Check.That(vm.Rows.All(r => r.TimeLeft is null == !(r.IsActive && r.Record.Status == "outstanding") && r.TimeLeft is null or >= 0 and <= 100),
            $"the time left of the contracts: {string.Join(", ", vm.Rows.Select(r => $"{r.Record.Status} {r.TimeLeft:0}"))}");
        var parties = Ui.All<MoreFilters>(t.View).First();
        Check.That(parties.IsChecked != true && vm.MoreInUse == 0, $"{vm.MoreInUse} contract filter(s) in use behind the button to begin with");
        if (vm.Assignees.FirstOrDefault(a => a.Id is not null) is { } party)
        {
            vm.SelectedAssignee = party;
            Check.Equal(1, vm.MoreInUse, "contract filters in use behind the button");
            vm.SelectedAssignee = vm.Assignees[0];
        }

        var first = W.Alpha.Contracts[0];
        ((ContractsViewModel)t.Vm).SelectById(first.ContractId);
        await Ui.Expect(() => vm.Detail?.ContractId == first.ContractId, "opening a contract by id did not show its detail", 15);
        // Its items come on a loop of their own after the contract; not here yet, they are pulled
        // as the detail's Pull button does.
        if (vm.Detail is { CanPull: true } detail) await Ui.Wait(detail.PullItemsAsync(), "pulling the contract's items", 20);
        await Ui.Expect(() => vm.Detail?.Items.Count == W.Alpha.ContractItems[first.ContractId].Count,
            $"the contract shows {vm.Detail?.Items.Count} item(s), not {W.Alpha.ContractItems[first.ContractId].Count}", 15);
        await ContractsPolledAsync(vm, first.ContractId);
        Check.That(vm.Rows.First(r => r.ContractId == first.ContractId).PictureTypeId > 0, "a contract with a title has no picture of what is in it");
        ((ContractsViewModel)t.Vm).TabIndex = 1;
        await Ui.Settle(300);
        ((ContractsViewModel)t.Vm).TabIndex = 0;
    }

    /// <summary>
    /// A poll while the tool is open: another contract's new status shows by itself, and the filters,
    /// the contract picked and its open detail stay. A poll that changed nothing touches nothing.
    /// </summary>
    private static async Task ContractsPolledAsync(OwnedContractsViewModel vm, int picked)
    {
        // What the app does after every contracts poll that worked.
        var polling = Ui.Services.GetRequiredService<EsiPollingService>();
        void Polled() => ((Action<string>)typeof(EsiPollingService)
            .GetField(nameof(EsiPollingService.EndpointPolled), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(polling)!)("char.contracts");

        vm.SelectedStatus = vm.Statuses.First(s => s.Value == "*all");   // opening one by id shows the active ones
        await Ui.Settle(300);
        vm.SelectedRow = vm.Rows.First(r => r.ContractId == picked);
        await Ui.Settle(3_000);   // a poll of the app's own, if one has just been
        var (rows, detail, scope, status) = (vm.Rows, vm.Detail, vm.SelectedScope, vm.SelectedStatus);
        Polled();
        await Ui.Settle(3_500);
        Check.That(ReferenceEquals(vm.Rows, rows) && ReferenceEquals(vm.Detail, detail), "a poll that changed nothing rebuilt the contracts");

        var other = vm.Rows.First(r => r.ContractId != picked).ContractId;
        var shown = EveConsole.Localization.MarketText.ContractStatusReversed;
        string before;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            before = (await db.EsiContracts.AsNoTracking().FirstAsync(c => c.ContractId == other)).Status;
            await db.EsiContracts.Where(c => c.ContractId == other).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, "reversed"));
        }
        Polled();
        await Ui.Expect(() => vm.Rows.FirstOrDefault(r => r.ContractId == other)?.Status == shown, "a contract's new status did not show after a poll", 15);
        Check.That(vm.Statuses.Any(s => s.Value == shown), "the new status is not offered as a filter");
        Check.That(vm.SelectedScope?.Label == scope?.Label && vm.SelectedStatus?.Value == status?.Value, $"the poll changed the filters to {vm.SelectedScope?.Label}, {vm.SelectedStatus?.Value}");
        Check.That(vm.SelectedRow?.ContractId == picked && vm.Rows.Contains(vm.SelectedRow), "the poll changed the contract picked");
        Check.That(detail is not null && ReferenceEquals(vm.Detail, detail), "the poll rebuilt the open contract's detail");

        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.EsiContracts.Where(c => c.ContractId == other).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, before));
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the contracts at the end", 30);
        vm.SelectedScope  = vm.Scopes[0];
        vm.SelectedStatus = vm.Statuses.First(s => s.Value == "*all");
    }

    // ── Sale postings ────────────────────────────────────────────────────────
    // A posting at the hub with a section and two items in it, made through the tool's own Add
    // buttons, and drawn in every output format: each draw names the items it holds.
    private static async Task SalePostingAsync(Tool t)
    {
        var vm = (SalePostingViewModel)t.Vm;
        vm.ShowAddPostingDialog = () => Task.FromResult<PostingDialogResult?>(new(
            "Harness sale", "Station", FakeWorld.Hub, "Sys-Alpha I - Hub", "Market", 110, FakeWorld.Hub, "Sys-Alpha I - Hub", "Sell",
            true, true, true, true, false, true, "", "", "",
            [new("Summary", "Summary", null, "Header", "Footer"), new("Detail", "Detail", null, "", ""),
             new("Static", "Note", "Ask in the made-up channel", "", "")]));
        await Ui.Wait(vm.AddPostingCommand.Execute().ToTask(), "adding a posting");
        SalePostingRow? Posting() => vm.Postings.FirstOrDefault(p => p.PostingName == "Harness sale");
        if (!await Ui.Expect(() => Posting() is not null, "the posting did not appear")) return;

        vm.ShowAddSectionDialog = () => Task.FromResult<SectionDialogResult?>(new(
            "Harness parts", "PARTS", "", "", false, "Everywhere", null, "", true, "Build", 100, null, "", "Sell", false, false));
        await Ui.Wait(Posting()!.AddSectionCommand.Execute().ToTask(), "adding a section");
        SalePostingSectionRow? Section() => Posting()?.Sections.FirstOrDefault(s => s.SectionName == "Harness parts");
        if (!await Ui.Expect(() => Section() is not null, "the section did not appear")) return;
        foreach (var (type, name) in new[] { (FakeWorld.Part, "Test Component"), (FakeWorld.Hull, "Testhull") })
        {
            vm.ShowAddItemDialog = () => Task.FromResult<AddItemDialogResult?>(new(type, name, 1));
            await Ui.Wait(Section()!.AddItemCommand.Execute().ToTask(), $"adding {name}");
        }
        await Ui.Expect(() => Section()!.AllItems.Count == 2, $"the section holds {Section()!.AllItems.Count} item(s), not 2");

        vm.SelectedPostingForTab = Posting();
        foreach (var format in vm.FormatOptions)
        {
            vm.SelectedFormat = format;
            await Ui.Wait(vm.RenderRefreshCommand.Execute().ToTask(), $"drawing the posting as {format.Label}", 30);
            var text = string.Join("\n", vm.RenderedBlocks.Select(b => b.RawText));
            Check.That(text.Contains("Test Component", StringComparison.Ordinal),
                $"the posting drawn as {format.Label} does not name Test Component: {text[..Math.Min(text.Length, 200)]}");
        }
        vm.SelectedFormat = vm.FormatOptions[0];

        // The hull's line renamed and given a stock figure of its own: the posting says so.
        var hull = Section()!.AllItems.FirstOrDefault(i => i.TypeId == FakeWorld.Hull);
        if (hull is not null)
        {
            hull.NameOverride = "Harness hull";
            hull.InStockOverrideText = "7";
            await Ui.Settle(300);
            await Ui.Wait(vm.RenderRefreshCommand.Execute().ToTask(), "drawing the posting again", 30);
            Check.That(vm.RenderedBlocks.Any(b => b.RawText.Contains("Harness hull", StringComparison.Ordinal)), "the renamed hull is not in the posting");
        }

        // What the postings come to above them, and the item picked in the panel beside them.
        Check.That(vm.Headline.FirstOrDefault(f => f.Caption == SalesText.PostHeadInStock)?.Detail?.Contains($"{vm.Postings.Sum(p => p.Sections.Sum(s => s.AllItems.Count)):N0}", StringComparison.Ordinal) == true, $"the figures above the postings: {Figures(vm.Headline)}");
        vm.SelectedRow = Section();
        await Ui.Settle(200);
        Check.That(vm.Details is null, "a section picked shows an item's details");
        if (hull is not null)
        {
            vm.SelectedRow = hull;
            await Ui.Settle(200);
            Picked(t, () => vm.Details, FakeWorld.Hull, SalesText.ColStock);
            Check.That(DetailSays(vm.Details, SalesText.PostDetailInStock) == string.Format(SalesText.PostDetailByHand, $"{7:N0}"), $"the hull picked, in stock: {DetailSays(vm.Details, SalesText.PostDetailInStock)}");
            hull.InStockOverrideText = "8";
            await Ui.Expect(() => DetailSays(vm.Details, SalesText.PostDetailInStock) == string.Format(SalesText.PostDetailByHand, $"{8:N0}"), $"the hull picked after its stock was changed: {DetailSays(vm.Details, SalesText.PostDetailInStock)}");
            Check.That(ReferenceEquals(vm.SelectedRow, hull), "changing the hull's stock let go of it");
            await PanelClosesAsync(t, () => vm.Details);
        }

        // The section's materials from the market tree: the four made-up materials join it, then
        // the ore is taken out again.
        vm.SelectedRow = Section();
        var items = Section()!.AllItems.Count;
        vm.ShowMarketGroupPickerDialog = () => Task.FromResult<MarketGroupPickerResult?>(new(OnData.MarketMaterials, "Test Materials", 1));
        await Ui.Wait(vm.AddFromMarketGroupCommand.Execute().ToTask(), "adding the materials' market group", 30);
        await Ui.Expect(() => Section()!.AllItems.Count == items + 4, $"the section holds {Section()!.AllItems.Count} item(s) after adding the materials, not {items + 4}");
        vm.ConfirmDelete = _ => Task.FromResult(true);
        vm.SelectedRow = Section()!.AllItems.FirstOrDefault(i => i.TypeId == FakeWorld.Ore);
        await Ui.Wait(vm.DeleteSelectedItemCommand.Execute().ToTask(), "taking the ore out");
        await Ui.Expect(() => Section()!.AllItems.All(i => i.TypeId != FakeWorld.Ore), "the ore is still in the section");

        // The section's prefix edited.
        vm.ShowEditSectionDialog = _ => Task.FromResult<SectionDialogResult?>(new(
            "Harness parts", "PART", "", "", false, "Everywhere", null, "", true, "Build", 110, null, "", "Sell", false, false));
        await Ui.Wait(Section()!.EditCommand.Execute().ToTask(), "editing the section");
        await Ui.Expect(() => Section() is not null, "the edited section is gone");

        // Exported and imported back as a copy, its places set, then the copy deleted.
        using var exported = new MemoryStream();
        await vm.ExportPostingAsync(Posting()!.PostingId, exported);
        exported.Position = 0;
        var postings = vm.Postings.Count;
        await vm.ImportPostingAsync(exported);
        if (await Ui.Expect(() => vm.Postings.Count == postings + 1, $"importing the posting listed {vm.Postings.Count} posting(s), not {postings + 1}"))
        {
            var copy = vm.Postings.Where(p => p.PostingName.StartsWith("Harness sale", StringComparison.Ordinal)).OrderByDescending(p => p.PostingId).First();
            Check.That(copy.PostingId != Posting()!.PostingId, "the import did not make a copy");
            Check.That(copy.Sections.Sum(x => x.AllItems.Count) == Posting()!.Sections.Sum(x => x.AllItems.Count),
                "the imported copy does not hold the posting's items");
            vm.ShowPlacesDialog = _ => Task.FromResult<List<SalePostingLocation>?>(
                [new SalePostingLocation { StationId = FakeWorld.Hub, OwnerType = "character", OwnerId = FakeWorld.AlphaId, Flag = "Hangar" }]);
            await Ui.Wait(copy.PlacesCommand.Execute().ToTask(), "setting the copy's places");
            await Ui.Expect(() => copy.Locations.Count == 1, $"the copy has {copy.Locations.Count} place(s), not the hub");
            vm.ShowEditPostingDialog = _ => Task.FromResult<PostingDialogResult?>(new(
                "Harness sale copy", "Station", FakeWorld.Hub, "Sys-Alpha I - Hub", "Market", 105, FakeWorld.Hub, "Sys-Alpha I - Hub", "Sell",
                true, true, true, true, false, true, "", "", "", [new("Summary", "Summary", null, "", "")]));
            await Ui.Wait(copy.EditCommand.Execute().ToTask(), "renaming the copy");
            await Ui.Expect(() => vm.Postings.Any(p => p.PostingName == "Harness sale copy"), "the renamed copy is not listed");
            await Ui.Wait(vm.Postings.First(p => p.PostingName == "Harness sale copy").DeleteCommand.Execute().ToTask(), "deleting the copy");
            await Ui.Expect(() => vm.Postings.Count == postings, "the deleted copy is still listed");
        }
        vm.ConfirmDelete = null;
        await PostingsFirstAsync(vm, Posting()!);
    }

    // The postings and their prices show while the production plan, for what is still needed, is being worked out.
    private static async Task PostingsFirstAsync(SalePostingViewModel vm, SalePostingRow posting)
    {
        // By market price: nothing here has a build cost. A second section at another price: sections that price alike are worked out together, and these two are not.
        vm.ShowAddSectionDialog = () => Task.FromResult<SectionDialogResult?>(new(
            "Harness more", "MORE", "", "", false, "Everywhere", null, "", true, "Market", 200, FakeWorld.Hub, "Sys-Alpha I - Hub", "Sell", false, false));
        vm.ShowEditSectionDialog = _ => Task.FromResult<SectionDialogResult?>(new(
            "Harness parts", "PART", "", "", false, "Everywhere", null, "", true, "Market", 110, FakeWorld.Hub, "Sys-Alpha I - Hub", "Sell", false, false));
        await Ui.Wait(posting.Sections.First(s => s.SectionName == "Harness parts").EditCommand.Execute().ToTask(), "pricing the section by the market");
        await Ui.Wait(posting.AddSectionCommand.Execute().ToTask(), "adding a second section");
        vm.ShowAddItemDialog = () => Task.FromResult<AddItemDialogResult?>(new(FakeWorld.Hull, "Testhull", 1));
        await Ui.Wait(posting.Sections.First(s => s.SectionName == "Harness more").AddItemCommand.Execute().ToTask(), "adding the hull to it");

        SalePostingItemRow? Hull(string section) => vm.GridRows.OfType<SalePostingRow>().FirstOrDefault(p => p.PostingId == posting.PostingId)?
            .Sections.FirstOrDefault(s => s.SectionName == section)?.AllItems.FirstOrDefault(i => i.TypeId == FakeWorld.Hull);
        var gate = (SemaphoreSlim)typeof(StoreNeedService).GetField("_gate", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Ui.Services.GetRequiredService<StoreNeedService>())!;
        await using var db = await Ui.Db.CreateDbContextAsync();
        var buys = new StorePosting { StoreId = 990001, PostingId = posting.PostingId, Side = StorePosting.Buy, TrackNeed = true };
        db.StorePostings.Add(buys);
        await db.SaveChangesAsync();
        await gate.WaitAsync();
        Task read;
        try
        {
            read = (Task)typeof(SalePostingViewModel).GetMethod("InitAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null)!;
            await Ui.Expect(() => Hull("Harness parts")?.SalePriceValue is > 0 && vm.HasHeadline && vm.Postings.Any(p => p.PostingId == posting.PostingId),
                "the postings wait for the production plan", 20);
            await Ui.Expect(() => !read.IsCompleted && Hull("Harness parts")?.NeededText == "…", "the production plan was not held up: this shows nothing");
            Check.That(Hull("Harness parts")?.SalePriceValue is { } at110 && Hull("Harness more")?.SalePriceValue is { } at200 && Math.Abs(at200 / at110 - 200.0 / 110) < 1e-6,
                $"the hull at 110 % and at 200 % of the market: {Hull("Harness parts")?.SalePriceValue}, {Hull("Harness more")?.SalePriceValue}");
        }
        finally { gate.Release(); }
        await Ui.Wait(read, "working out what is still needed", 60);
        Check.That(Hull("Harness parts")?.NeededText.Length > 0, "what is still needed did not follow");
        Check.That(vm.StatusText == "", $"after reading the postings: {vm.StatusText}");
        Check.That(Hull("Harness parts")?.NeededText != "…", "what is still needed is still said to be on its way");

        // Everything is asked once for all the sections: more of them ask no more.
        Task Again() => (Task)typeof(SalePostingViewModel).GetMethod("PriceAllAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null)!;
        var two = await Asked.CountAsync(Again);
        vm.GridRows.OfType<SalePostingRow>().First(p => p.PostingId == posting.PostingId).Sections = [.. vm.GridRows.OfType<SalePostingRow>().First(p => p.PostingId == posting.PostingId).Sections.Where(s => s.SectionName != "Harness more")];
        var one = await Asked.CountAsync(Again);
        Check.That(one > 0 && two <= one, $"a second section makes it {two} questions to the database, not {one}");
        await Ui.Wait((Task)typeof(SalePostingViewModel).GetMethod("InitAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null)!, "reading the postings again", 60);
        db.StorePostings.Remove(buys);
        await db.SaveChangesAsync();
        vm.ConfirmDelete = _ => Task.FromResult(true);
        await Ui.Wait(vm.GridRows.OfType<SalePostingRow>().First(p => p.PostingId == posting.PostingId).Sections.First(s => s.SectionName == "Harness more").DeleteCommand.Execute().ToTask(), "deleting the second section");
        vm.ConfirmDelete = null;
        vm.ShowEditSectionDialog = _ => Task.FromResult<SectionDialogResult?>(new(
            "Harness parts", "PART", "", "", false, "Everywhere", null, "", true, "Build", 110, null, "", "Sell", false, false));
        await Ui.Wait(vm.Postings.First(p => p.PostingId == posting.PostingId).Sections.First(s => s.SectionName == "Harness parts").EditCommand.Execute().ToTask(), "pricing the section as it was");
    }

    // ── Stores ───────────────────────────────────────────────────────────────
    // A store added (closed, as every new one is), the sale posting above listed in it, a pilot
    // allowed to buy by name, the store's editor walked while it is open.
    private static async Task StoresAsync(Tool t)
    {
        var vm = (StoresViewModel)t.Vm;
        await Ui.Wait(vm.AddStoreCommand.Execute().ToTask(), "adding a store");
        if (!await Ui.Expect(() => vm.SelectedStore is not null, "the new store is not picked")) return;
        if (vm.PostingOptions.Count > 0)
        {
            var before = vm.Listings.Count;
            await Ui.Wait(vm.AddListingCommand.Execute().ToTask(), "listing a posting");
            Check.Equal(before + 1, vm.Listings.Count, "listings after adding one");
        }
        vm.SenderKind = vm.SenderKinds[0];
        vm.SenderName = "Pilot Bravo";
        await Ui.Wait(vm.AddSenderCommand.Execute().ToTask(), "allowing Pilot Bravo", 20);
        await Ui.Expect(() => vm.Senders.Count == 1, $"the store allows {vm.Senders.Count} sender(s), not Pilot Bravo");
    }

    // ── Alarms ───────────────────────────────────────────────────────────────
    // A new alarm tried on every condition there is (each draws its own fields), then saved on
    // the first: it is listed. Never test-fired: that would play its sound.
    private static async Task AlarmsAsync(Tool t)
    {
        var vm = (AlarmsViewModel)t.Vm;
        await Ui.Wait(vm.NewCommand.Execute().ToTask(), "a new alarm");
        if (!await Ui.Expect(() => vm.HasEditor, "New opened no editor")) return;
        foreach (var condition in vm.Conditions)
        {
            vm.SelectedCondition = condition;
            await Ui.Settle(40);
        }
        vm.SelectedCondition = vm.Conditions[0];
        await Ui.Settle(100);
        vm.Name = "Harness alarm";
        vm.Enabled = false;   // saved, never running: its actions would play and pop up
        await Ui.Wait(vm.SaveCommand.Execute().ToTask(), "saving the alarm");
        await Ui.Expect(() => vm.Alarms.Any(a => a.Name == "Harness alarm"), $"the saved alarm is not listed: {vm.StatusText}", 10);
    }

    // ── Fitting ──────────────────────────────────────────────────────────────
    // The made-up hull fitted with one module in each kind of slot (OnData.FittingSdeAsync): CPU and
    // grid used are the modules' own, the plate's bonus raises the CPU there is. Then the same
    // fit as EFT text, pasted and copied back out, and Pilot Alpha's fitting from the game
    // opened from the picker.
    private static async Task FittingAsync(Tool t)
    {
        var vm = (FittingViewModel)t.Vm;
        await Ui.Wait(vm.ReloadGameDataAsync(), "reading the game data", 30);
        // Asked for while it is still reading, it reads again afterwards, and that isn't waited for above.
        await Ui.Until(() => vm.IsReady, 30);
        if (!Check.That(vm.IsReady && vm.Catalog is not null, $"the fitting tool is not ready: {vm.Status}")) return;
        var hull = vm.Hulls.FirstOrDefault(h => h.TypeId == FakeWorld.Hull);
        if (!Check.That(hull is not null, $"Testhull is not among the {vm.Hulls.Count} hull(s)")) return;

        await Ui.Wait(vm.AddAsync(hull!), "starting a fit of Testhull");
        if (!await Ui.Expect(() => vm.SelectedTab is { HasShip: true }, "no fit of Testhull was opened")) return;
        var tab = vm.SelectedTab!;
        await Ui.Expect(() => tab.HasStats, $"the new fit has no figures: {vm.Status}");
        foreach (var type in new[] { OnData.Blaster, OnData.ShieldExtender, OnData.ArmorPlate })
        {
            var entry = vm.Catalog!.Entries.FirstOrDefault(e => e.TypeId == type);
            if (!Check.That(entry is { Kind: EveConsole.Services.Fitting.CatalogKind.Module }, $"module {type} is not in the catalog as a module")) continue;
            await Ui.Wait(vm.AddAsync(entry!), $"fitting {entry!.Name}");
        }
        var fitted = tab.SlotGroups.SelectMany(g => g.Rows).Where(r => !r.IsEmpty).Select(r => r.TypeId).ToHashSet();
        await Ui.Expect(() => tab.SlotGroups.SelectMany(g => g.Rows).Count(r => !r.IsEmpty) == 3,
            $"the fit holds {tab.SlotGroups.SelectMany(g => g.Rows).Count(r => !r.IsEmpty)} module(s), not 3", 10);
        // CPU 20 + 25 + 5 of 150 raised 10% by the plate; grid 10 + 15 + 12 of 50.
        await Ui.Expect(() => tab.CpuText == "50 / 165" && tab.PowerText == "37 / 50",
            $"CPU '{tab.CpuText}' and grid '{tab.PowerText}', not '50 / 165' and '37 / 50' ({vm.Status})", 10);
        await FittingSkillsAsync(vm, tab);

        var pasted = "[Testhull, Harness EFT]\nTest Armor Plate\nTest Armor Plate\n\nTest Shield Extender\n\nTest Blaster\nTest Blaster\n";
        var tabs = vm.AllTabs.Count();
        using (vm.AskEft.RegisterHandler(ctx => ctx.SetOutput(pasted)))
            await Ui.Wait(vm.ImportEftCommand.Execute().ToTask(), "pasting an EFT fit");
        await Ui.Expect(() => vm.AllTabs.Count() == tabs + 1 && vm.SelectedTab?.TabTitle == "Harness EFT",
            $"the pasted fit did not open as 'Harness EFT' ({vm.Status})");

        string? copied = null;
        using (vm.CopyText.RegisterHandler(ctx => { copied = ctx.Input; ctx.SetOutput(System.Reactive.Unit.Default); }))
            await Ui.Wait(vm.SelectedTab!.CopyEftCommand.Execute().ToTask(), "copying the fit as EFT");
        Check.That(copied?.StartsWith("[Testhull, Harness EFT]", StringComparison.Ordinal) == true && copied.Contains("Test Blaster", StringComparison.Ordinal),
            $"the EFT copied is not the fit: {copied}");

        using (vm.PickFit.RegisterHandler(async ctx =>
        {
            EveConsole.Services.FitEntry? Find(IEnumerable<FitTreeNode> nodes) =>
                nodes.Select(n => n.Entry is { } e && e.Data.Name == "Pilot Alpha fit" ? e : Find(n.Children)).FirstOrDefault(e => e is not null);
            await Ui.Until(() => Find(ctx.Input.RootNodes) is not null, 15);
            ctx.SetOutput(Find(ctx.Input.RootNodes));
        }))
            await Ui.Wait(vm.OpenFitCommand.Execute().ToTask(), "opening Pilot Alpha's fitting", 30);
        await Ui.Expect(() => vm.SelectedTab?.TabTitle == "Pilot Alpha fit", $"Pilot Alpha's fitting did not open ({vm.Status})", 15);
        Check.That(fitted.Count == 3, "the three modules fitted are not three kinds");
    }

    // ── Intel ────────────────────────────────────────────────────────────────
    // A Local pasted (three names the fake knows), then a d-scan of two made-up hulls: each is
    // read as what it is, and saved against Sys-Alpha.
    private static async Task IntelAsync(Tool t)
    {
        var p = ((IntelViewModel)t.Vm).Paste;
        foreach (var (text, kind, mustSave) in new[]
                 {
                     // A Local is kept only for the standing tiers chosen in the settings, which a
                     // fresh profile has none of: read and counted, saved when it can be.
                     ("Pilot Alpha\nTrader Zulu\nPilot Bravo\n", EveConsole.Localization.IntelText.PasteDetectedLocal, false),
                     ($"{FakeWorld.Hull}\tA Testhull\tTesthull\t1,200 km\n{FakeWorld.Hauler}\tA Testhauler\tTesthauler\t3,400 km\n",
                      EveConsole.Localization.IntelText.PasteDetectedDscan, true),
                 })
        {
            p.Text = text;
            if (!await Ui.Expect(() => p.DetectedText == kind && p.CountsText.Length > 0, $"the paste was read as '{p.DetectedText}', not '{kind}'", 10)) continue;
            if (p.SystemChoices.FirstOrDefault(c => c.Value == FakeWorld.SysAlpha) is { } here) p.SelectedSystem = here;
            else
            {
                p.OtherSystemText = "Sys-Alpha";
                if (await Ui.Expect(() => p.OtherPlaces.Count > 0, "no system found for 'Sys-Alpha'", 10)) p.OtherPlace = p.OtherPlaces[0];
            }
            if (!mustSave && !await Ui.Until(() => p.CanSave, 5)) continue;
            if (!await Ui.Expect(() => p.CanSave, $"the d-scan cannot be saved: {p.StatusText}", 10)) continue;
            await Ui.Wait(p.SaveCommand.Execute().ToTask(), "saving the paste");
            Check.That(p.StatusText.Length > 0, "saving the paste said nothing");
        }
        await Ui.Wait(p.ClearCommand.Execute().ToTask(), "clearing the paste");
    }

    // ── Item valuation ───────────────────────────────────────────────────────
    // A list of made-up items valued at the hub: each line is a row with the fake book's price.
    private static async Task ItemValuationAsync(Tool t)
    {
        var vm = (ItemValuationViewModel)t.Vm;
        // The station list is kept ten minutes, by design: a pass over every order. The sweep
        // and the scenarios opened this tool before polling filled the books, so it is dropped.
        var service = typeof(ItemValuationViewModel).GetField("_service", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
        service.GetType().GetField("_stations", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(service, null);
        var hub = (await vm.StationPopulator("Hub", CancellationToken.None)).OfType<EveConsole.Services.MarketStation>()
            .FirstOrDefault(s => s.LocationId == FakeWorld.Hub);
        if (!Check.That(hub is not null, "the hub is not offered as a station to value at")) return;
        vm.SelectedStation = hub;
        vm.InputText = "Test Component\t10\nMineral Alpha\t500\nTesthull\t1\n";
        await Ui.Wait(vm.AppraiseAsync(), "valuing the list", 30);
        await Ui.Expect(() => !vm.IsBusy && vm.ValueRows.Count == 3,
            $"the list valued as {vm.ValueRows.Count} row(s), not 3: {vm.Status}", 15);
        foreach (var basis in vm.Bases)
        {
            vm.SelectedBasis = basis;
            await Ui.Wait(vm.AppraiseAsync(), $"valuing at {basis}", 30);
        }
        await Ui.Settle(200);
        Check.That(vm.Headline.FirstOrDefault(f => f.Caption == AssetsText.ValHeadItems) is { Figure: "3" } items && items.Detail == string.Format(AssetsText.ValHeadUnits, $"{511:N0}"), $"the figures above the values: {Figures(vm.Headline)}");
        vm.SelectedValue = vm.ValueRows.First(r => r.TypeId == FakeWorld.Part);
        await Ui.Settle(200);
        Picked(t, () => vm.Details, FakeWorld.Part, AssetsText.ValDetailEach, string.Format(AssetsText.ValDetailAll, $"{10:N0}"));
        await Ui.Wait(vm.AppraiseAsync(), "valuing with an item picked", 30);
        await Ui.Settle(200);
        Check.That(vm.SelectedValue?.TypeId == FakeWorld.Part && vm.Details is not null, "valuing the list again let go of the item picked");
        vm.Filter = "Testhull";
        await Ui.Expect(() => vm.ValueRows.Count == 1 && vm.Details is null, "an item filtered out keeps its panel");
        vm.Filter = "";
        await Ui.Expect(() => vm.ValueRows.Count == 3, "clearing the filter did not bring the items back");
        vm.SelectedValue = vm.ValueRows[0];
        await Ui.Settle(200);
        await PanelClosesAsync(t, () => vm.Details);
    }

    // ── Production calculator ────────────────────────────────────────────────
    // Ten Test Components queued, found by name, and planned: the plan builds them from the print.
    private static async Task ProdCalcAsync(Tool t)
    {
        var vm = (ProductionCalculatorViewModel)t.Vm;
        // A plan is for a park; Indy Parks (used before this) made one, and a run of this tool on
        // its own makes one there.
        if (vm.Parks.Count == 0) await Ui.Wait(Ui.Vm.IndyParksVm.AddParkCommand.Execute().ToTask(), "adding a park");
        if (!await Ui.Expect(() => vm.Parks.Count > 0, "the calculator offers no park")) return;
        vm.SelectedPark ??= vm.Parks[0];
        vm.SearchText = "Test Comp";
        if (!await Ui.Expect(() => vm.SearchResults.Any(r => r.TypeId == FakeWorld.Part), "searching 'Test Comp' did not find the component", 10)) return;
        await Ui.Wait(vm.SelectResultCommand.Execute(vm.SearchResults.First(r => r.TypeId == FakeWorld.Part)).ToTask(), "picking the component");
        vm.NewQuantity = 10;
        await Ui.Wait(vm.AddToQueueCommand.Execute().ToTask(), "queueing ten");
        await Ui.Expect(() => vm.Queue.Any(q => q.TypeId == FakeWorld.Part), "the component is not queued");
        await Ui.Wait(vm.CalculateCommand.Execute().ToTask(), "planning", 30);
        await Ui.Expect(() => vm.Plan is not null, $"no plan: {vm.Status}", 15);
        await ProductionPlansAsync(t);
    }

    // ── Order tracker ────────────────────────────────────────────────────────
    // Two orders of haulers (nothing in the made-up world delivers one) taken for Trader Zulu through the tool's own Add, one still to fill and one
    // done; each status filter shows its own, the buyer filter both, and an edit changes the
    // units shown.
    /// <summary>The panel beside a table is there, for the item picked and with these groups.</summary>
    private static void Picked(Tool t, Func<RowDetailsViewModel?> details, int typeId, params string[] groups)
    {
        var panel = Ui.All<RowDetails>(t.View).Single();
        var said  = string.Join(" | ", details()?.Groups.Select(g => g.Title) ?? []);
        Check.That(panel.IsEffectivelyVisible && details()?.TypeId == typeId && groups.All(g => details()!.Groups.Any(d => d.Title == g)), $"the panel for the row picked: item {details()?.TypeId}, {said}");
    }

    private static string Figures(IEnumerable<HeadlineFigure> figures) => string.Join(" | ", figures.Select(f => $"{f.Caption}: {f.Figure} {f.Detail}"));

    private static string? DetailSays(RowDetailsViewModel? details, string label) => details?.Groups.SelectMany(g => g.Lines).FirstOrDefault(l => l.Label == label)?.Value;

    private static async Task PanelClosesAsync(Tool t, Func<RowDetailsViewModel?> details)
    {
        Ui.Shot(t.Window, $"picked-{t.Vm.GetType().Name}");
        details()?.Close();
        await Ui.Settle(200);
        Check.That(!Ui.All<RowDetails>(t.View).Single().IsVisible && details() is null, "the panel's ✕ leaves it open");
    }

    private static async Task IndustryJobsAsync(Tool t)
    {
        var vm   = (IndustryBrowserViewModel)t.Vm;
        var grid = Ui.Named<DataGrid>(t.View, "JobsGrid")!;
        if (!await Ui.Expect(() => vm.Rows.Count > 0 && vm.HasHeadline, "no jobs listed, or nothing above them", 20)) return;
        int open;
        await using (var db = await Ui.Db.CreateDbContextAsync())
            open = await db.EsiIndustryJobs.Where(j => j.Status == "active" || j.Status == "paused" || j.Status == "ready").Select(j => j.JobId).Distinct().CountAsync();
        int Figure(string caption) => int.Parse(vm.Headline.FirstOrDefault(f => f.Caption == caption)?.Figure ?? "-1", System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.CurrentCulture);
        Check.Equal(open, Figure(IndustryText.JobsHeadRunning) + Figure(IndustryText.JobsHeadReady), "jobs running and ready, above the list");

        // A job with time left has a bar under its countdown, as long as the time left is.
        if (vm.Rows.FirstOrDefault(r => TimeRemainingHelper.Left(r) is not null) is { } running)
        {
            grid.ScrollIntoView(running, null);
            await Ui.Settle(300);
            Check.That(Ui.All<ProgressBar>(grid).Any(b => b.IsEffectivelyVisible && Math.Abs(b.Value - TimeRemainingHelper.Left(running)!.Value) < 1), "no bar for the time a running job has left");
        }
        else Check.Fail("no running job to look at");

        var row = vm.Rows[0];
        vm.SelectedRow = row;
        await Ui.Settle(300);
        Picked(t, () => vm.Details, (int)IndustryBrowserViewModel.Id(row, IndustryBrowserViewModel.ColProductTypeId), IndustryText.JobDetailJob, IndustryText.JobDetailWhere);
        Check.Equal(row["Product"], Ui.Named<TextBlock>(t.View, "DetailProduct")?.Text, "what the job picked makes");
        Check.That(vm.Details!.Groups.SelectMany(g => g.Lines).Any(l => l.Label == IndustryText.ColFacility && l.IsLink), "the facility is no link");
        await PanelClosesAsync(t, () => vm.Details);
        Check.That(vm.SelectedRow is null, "the job is still picked once its panel is closed");
    }

    private static async Task OrderTrackerAsync(Tool t)
    {
        var vm = (OrderTrackerViewModel)t.Vm;
        foreach (var (units, status) in new[] { (12, "pending"), (3, "completed") })
        {
            vm.ShowOrderDialog = _ => Task.FromResult<OrderDialogResult?>(new(FakeWorld.Hauler, "Testhauler", units, "Trader Zulu",
                null, 1_500, status, BuyerId: FakeWorld.ZuluId, BuyerType: "character", Labels: ["harness"]));
            await Ui.Wait(vm.AddCommand.Execute().ToTask(), $"taking an order for {units}");
        }
        vm.StatusFilter = vm.StatusFilters.Last();   // all
        await Ui.Expect(() => vm.Rows.Count(r => r.Buyer == "Trader Zulu") == 2, $"{vm.Rows.Count(r => r.Buyer == "Trader Zulu")} of the 2 orders taken are listed", 10);
        vm.StatusFilter = vm.StatusFilters[0];       // still to fill
        await Ui.Settle(100);
        Check.That(vm.Rows.Any(r => r.Units == 12) && vm.Rows.All(r => r.Units != 3), "the Active filter does not show only the order still to fill");
        vm.StatusFilter = vm.StatusFilters.Last();
        vm.BuyerFilter = "Zulu";
        await Ui.Settle(100);
        Check.Equal(2, vm.Rows.Count, "orders for a buyer named like 'Zulu'");
        vm.BuyerFilter = "";

        vm.Selected = vm.Rows.FirstOrDefault(r => r.Units == 12);
        Picked(t, () => vm.Details, FakeWorld.Hauler, SalesText.OrdersDetailOrder, SalesText.OrdersDetailMoney);
        Check.Equal("12", DetailSays(vm.Details, SalesText.ColUnits), "the units of the order picked");
        Check.Equal($"{vm.Rows.Count(r => r.StatusRaw == "pending"):N0}", vm.Headline.FirstOrDefault(f => f.Caption == SalesText.OrdersHeadOpen)?.Figure, "open orders above the list");
        var headline = string.Join("|", vm.Headline.Select(f => f.Figure));
        vm.BuyerFilter = "nobody";
        await Ui.Settle(100);
        Check.That(vm.Rows.Count == 0 && vm.Selected is null && vm.Details is null, "an order filtered away is still beside the list");
        Check.Equal(headline, string.Join("|", vm.Headline.Select(f => f.Figure)), "what the open orders come to, with a filter on");
        Check.Equal(1, vm.MoreInUse, "filters counted on the More filters button");
        vm.BuyerFilter = "";
        await Ui.Settle(100);
        vm.Selected = vm.Rows.FirstOrDefault(r => r.Units == 12);

        vm.ShowOrderDialog = r => Task.FromResult(r is null ? null : r with { Units = 14 });
        await Ui.Wait(vm.EditCommand.Execute().ToTask(), "editing an order");
        await Ui.Expect(() => vm.Rows.Any(r => r.Units == 14), "the edit did not change the units shown", 10);
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the orders again", 20);
        Check.Equal("14", DetailSays(vm.Details, SalesText.ColUnits), "the panel, once the order picked is changed");
        await PanelClosesAsync(t, () => vm.Details);

        // The label box, filled again now that an order has a label, still says what it filters by.
        var box = Ui.All<ComboBox>(t.View).FirstOrDefault(c => ReferenceEquals(c.ItemsSource, vm.LabelOptions));
        Check.That(vm.LabelOptions.Contains("harness") && Equals(box?.SelectedItem, OrderTrackerViewModel.AnyLabel), $"the label box shows '{box?.SelectedItem}', not '{OrderTrackerViewModel.AnyLabel}'");
    }

    // ── Universe map ─────────────────────────────────────────────────────────
    // Every overlay drawn over the whole map and then over the made-up region, and the one
    // chosen before put back (it is remembered).
    private static async Task UniverseAsync(Tool t)
    {
        await SetDestinationAsync();
        await JumpPlannerAsync();
        var tool = (MapToolViewModel)t.Vm;
        await RouteStopsAsync(tool);
        var tab = tool.AllTabs.OfType<UniverseTabViewModel>().FirstOrDefault();
        if (!Check.That(tab is not null, "the map tool has no universe tab")) return;
        var map = tab!.Map;
        var was = map.SelectedOverlay;
        async Task EveryOverlayAsync(string where)
        {
            foreach (var mode in map.OverlayModes)
            {
                map.SelectedOverlay = mode;
                await Ui.Settle(150);
                await Ui.UntilNotBusy(map, 10);
            }
            var failed = string.Format(System.Globalization.CultureInfo.CurrentCulture, EveConsole.Localization.CommonText.ErrorWithMessage, "");
            Check.That(!(map.Status ?? "").StartsWith(failed, StringComparison.Ordinal), $"drawing the overlays over {where} ended in '{map.Status}'");
        }
        await EveryOverlayAsync("the universe");
        await Ui.Wait(tool.FocusRegionAsync(FakeWorld.Region), "framing the made-up region", 20);
        await EveryOverlayAsync("the made-up region");
        map.SelectedOverlay = was;
        await Ui.Expect(() => map.VisibleSkyhooks?.GetValueOrDefault(FakeWorld.SysAlpha) is { Open: true } && map.VisibleSkyhooks.GetValueOrDefault(FakeWorld.SysBravo) is { Open: false },
            "the map does not mark the skyhook that can be raided now and the one that can later", 15);
        var (window, view) = Ui.ViewOf(tool);
        if (Ui.All<TextBlock>(view!).FirstOrDefault(b => b.Text == map.SkyhookSummary) is { } counted)
        {
            counted.BringIntoView();
            await Ui.Settle(150);
            if (window is not null) Ui.Shot(window, "universe-skyhook-legend");
        }
        else Check.Fail("the legend does not say how many skyhooks can be raided");
        await Ui.Settle(150);
    }

    // ── Structure browser ────────────────────────────────────────────────────
    // The corporation's citadel, once resolved, is listed and, picked, asked of ESI again. Adding by id: the
    // citadel is refused as listed already, a structure nobody here may see is refused by ESI.
    private static async Task StructureBrowserAsync(Tool t)
    {
        var vm = (StructureBrowserViewModel)t.Vm;
        // Resolve copies what ESI named into the browser's own table, which the daily pass
        // would otherwise do later.
        await Ui.Wait(vm.ResolveCommand.Execute().ToTask(), "resolving the structures", 60);
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the structures again", 20);
        var row = vm.Rows.FirstOrDefault(r => r.StructureId == FakeWorld.Citadel);
        if (Check.That(row is not null, $"the citadel is not among the {vm.Rows.Count} structure(s)"))
        {
            vm.Selected = row;
            await Ui.Settle(200);
            await Ui.Wait(vm.PullFromEsiCommand.Execute().ToTask(), "asking ESI for the citadel", 20);
            await Ui.Expect(() => vm.DetailStatus == EveConsole.Localization.MapText.PullResolved,
                $"asking ESI for the citadel ended in '{vm.DetailStatus}', not that it was resolved", 15);
        }
        Check.That(vm.Headline.FirstOrDefault(f => f.Caption == MapText.StrHeadKnown)?.Figure is { Length: > 0 } known && known != "0", $"the figures above the structures: {Figures(vm.Headline)}");
        var viewer = Ui.Named<Border>(t.View, "Viewer")!;
        var list   = Ui.Named<DataGrid>(t.View, "StructuresGrid")!;
        await Ui.Settle(200);
        var half = list.Bounds.Height;
        Check.That(viewer.IsEffectivelyVisible && vm.Selected?.StructureId == FakeWorld.Citadel, "the citadel picked has no viewer below the list");
        Check.Equal(0, vm.MoreInUse, "filters in use under More filters with none set");
        vm.AllianceText = "no such alliance";
        await Ui.Settle(200);
        Check.That(vm.Rows.Count == 0 && vm.MoreInUse == 1 && vm.Selected is null, $"filtered by an alliance there is not: {vm.Rows.Count} structure(s), {vm.MoreInUse} filter(s) in use");
        Check.That(!viewer.IsVisible && list.Bounds.Height > half * 1.5, $"with none picked the list is {list.Bounds.Height:0} high, and it was {half:0} with one");
        vm.AllianceText = "";
        vm.Selected = vm.Rows.FirstOrDefault(r => r.StructureId == FakeWorld.Citadel);
        await Ui.Settle(200);
        // What is being typed about a structure stays while the list around it is filtered.
        vm.EditNotes = "half typed";
        vm.RegionText = " ";
        await Ui.Settle(200);
        Check.That(vm.EditNotes == "half typed" && list.SelectedItem is StructureRow { StructureId: FakeWorld.Citadel }, "filtering the list let go of the structure picked, or of what was typed about it");
        vm.RegionText = "";
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the structures with one picked", 20);
        await Ui.Settle(200);
        Check.That(vm.Selected?.StructureId == FakeWorld.Citadel && viewer.IsEffectivelyVisible, "reading the structures again let go of the one picked");
        vm.CloseViewer();
        await Ui.Settle(200);
        Check.That(!viewer.IsVisible && list.SelectedItem is null, "the viewer's ✕ leaves it open");
        vm.Selected = vm.Rows.FirstOrDefault(r => r.StructureId == FakeWorld.Citadel);

        await Ui.Wait(vm.OpenAddCommand.Execute().ToTask(), "opening Add");
        foreach (var id in new[] { FakeWorld.Citadel, FakeWorld.Citadel + 1 })
        {
            vm.AddIdText = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await Ui.Wait(vm.LookupAddCommand.Execute().ToTask(), $"looking up {id}", 20);
            Check.That(vm.AddStatus.Length > 0, $"looking up {id} said nothing");
        }
        await Ui.Wait(vm.CancelAddCommand.Execute().ToTask(), "closing Add");
    }
}
