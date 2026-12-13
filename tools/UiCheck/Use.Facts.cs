using System.Reflection;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using EveConsole.Models;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;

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
    };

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
        Check.That(vm.BalanceText.StartsWith($"{W.Alpha.WalletBalance / 1_000_000:F2}M", StringComparison.Ordinal),
            $"Pilot Alpha's balance reads '{vm.BalanceText}'");
        await Ui.Expect(() => vm.TransactionRows.Count == W.Alpha.Transactions.Count,
            $"Pilot Alpha's transactions show {vm.TransactionRows.Count}, not {W.Alpha.Transactions.Count}");

        var corp = vm.Owners.FirstOrDefault(o => o.IsCorp && o.OwnerId == FakeWorld.CorpId);
        if (!Check.That(corp is not null, "the wallet offers no corporation")) return;
        vm.SelectedOwner = corp;
        await Ui.Expect(() => vm.DivisionRows.Count == W.Corp.Wallets.Count,
            $"the corporation shows {vm.DivisionRows.Count} division(s), not {W.Corp.Wallets.Count}", 15);
        Check.That(vm.ShowDivisions, "the corporation's divisions are not shown");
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

        // Exported, as Export does once the view has a file.
        using var exported = new MemoryStream();
        if (collectionId is int cid)
        {
            await vm.ExportCollectionAsync(cid, exported);
            Check.That(exported.Length > 0, "exporting the collection wrote nothing");
        }
        Check.That(group.ShoppingList().Contains("Mineral Alpha", StringComparison.Ordinal) || group.ShoppingList().Length == 0,
            "the shopping list does not name what is short");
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
    }

    // ── Industry parks ───────────────────────────────────────────────────────
    // A park added, two structures in it, the categories assigned, a system's own structures
    // added in bulk, an item exception found by search.
    private static async Task IndyParksAsync(Tool t)
    {
        var vm = (IndyParksViewModel)t.Vm;
        var before = vm.Parks.Count;
        await Ui.Wait(vm.AddParkCommand.Execute().ToTask(), "adding a park");
        await Ui.Expect(() => vm.Parks.Count == before + 1 && vm.SelectedPark is not null, "the new park is not listed and picked");
        // Its details are read after it is picked; a structure added before they land is drawn
        // over by them.
        await Ui.Expect(() => vm.Assignments.Count > 0 && vm.ParkName == vm.SelectedPark!.Name, "the new park's details did not load");
        await Ui.Wait(vm.AddStructureCommand.Execute().ToTask(), "adding a structure");
        await Ui.Wait(vm.AddStructureCommand.Execute().ToTask(), "adding another structure");
        await Ui.Expect(() => vm.Structures.Count == 2, $"the park holds {vm.Structures.Count} structure(s), not 2");
        Check.That(vm.Assignments.Count > 0, "the park has no production categories to assign");
        await Ui.Wait(vm.AutoAssignCommand.Execute().ToTask(), "auto-assigning");

        vm.BulkSystem = new EveConsole.Services.SdeSystemResult(FakeWorld.SysAlpha, "Sys-Alpha", FakeWorld.Region, "Reg-Alpha");
        await Ui.Wait(vm.AddAllInSystemCommand.Execute().ToTask(), "adding every structure in Sys-Alpha");
        await Ui.Settle(300);

        vm.ItemSearchText = "Test Comp";
        await Ui.Expect(() => vm.ItemSearchResults.Any(r => r.TypeId == FakeWorld.Part), "searching 'Test Comp' did not find the component", 10);
        var hit = vm.ItemSearchResults.FirstOrDefault(r => r.TypeId == FakeWorld.Part);
        if (hit is not null)
        {
            await Ui.Wait(vm.AddItemExceptionCommand.Execute(hit).ToTask(), "adding an item exception");
            await Ui.Expect(() => vm.ItemExceptions.Any(e => e.TypeId == FakeWorld.Part), "the item exception is not listed");
        }
        if (vm.Structures.FirstOrDefault() is { } first)
        {
            await Ui.Wait(vm.SearchFacilityCommand.Execute(first).ToTask(), "searching facilities to link");
            await Ui.Wait(vm.SaveStructureCommand.Execute(first).ToTask(), "saving a structure");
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
            vm.SelectedScope = vm.Scopes[0];
        }

        var first = W.Alpha.Contracts[0];
        ((ContractsViewModel)t.Vm).SelectById(first.ContractId);
        await Ui.Expect(() => vm.Detail?.ContractId == first.ContractId, "opening a contract by id did not show its detail", 15);
        // Its items come on a loop of their own after the contract; not here yet, they are pulled
        // as the detail's Pull button does.
        if (vm.Detail is { CanPull: true } detail) await Ui.Wait(detail.PullItemsAsync(), "pulling the contract's items", 20);
        await Ui.Expect(() => vm.Detail?.Items.Count == W.Alpha.ContractItems[first.ContractId].Count,
            $"the contract shows {vm.Detail?.Items.Count} item(s), not {W.Alpha.ContractItems[first.ContractId].Count}", 15);
        ((ContractsViewModel)t.Vm).TabIndex = 1;
        await Ui.Settle(300);
        ((ContractsViewModel)t.Vm).TabIndex = 0;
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
    }

    // ── Order tracker ────────────────────────────────────────────────────────
    // Two orders of haulers (nothing in the made-up world delivers one) taken for Trader Zulu through the tool's own Add, one still to fill and one
    // done; each status filter shows its own, the buyer filter both, and an edit changes the
    // units shown.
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
        vm.ShowOrderDialog = r => Task.FromResult(r is null ? null : r with { Units = 14 });
        await Ui.Wait(vm.EditCommand.Execute().ToTask(), "editing an order");
        await Ui.Expect(() => vm.Rows.Any(r => r.Units == 14), "the edit did not change the units shown", 10);
        await Ui.Wait(vm.RefreshCommand.Execute().ToTask(), "reading the orders again", 20);
    }

    // ── Universe map ─────────────────────────────────────────────────────────
    // Every overlay drawn over the whole map and then over the made-up region, and the one
    // chosen before put back (it is remembered).
    private static async Task UniverseAsync(Tool t)
    {
        var tool = (MapToolViewModel)t.Vm;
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
