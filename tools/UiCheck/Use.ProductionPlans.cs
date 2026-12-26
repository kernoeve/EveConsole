using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// The Production Calculator's own choices and saved plans, on its screen: a made-up gadget invented from a simpler one, which is built from
// Test Components. What each choice does to the figures is IndustryCheck's.
static partial class Use
{
    internal const int GadgetI = 900_501, GadgetII = 900_503;
    private const int GadgetIPrint = 900_502, GadgetIIPrint = 900_504, TestDecryptor = 900_505, DecryptorGroup = 1304;

    private static async Task SeedGadgetsAsync()
    {
        await using var db = await Ui.Db.CreateDbContextAsync();
        if (await db.SdeTypes.AnyAsync(t => t.TypeId == GadgetI)) return;
        var part  = await db.SdeTypes.AsNoTracking().FirstAsync(t => t.TypeId == FakeWorld.Part);
        var print = await db.SdeTypes.AsNoTracking().FirstAsync(t => t.TypeId == FakeWorld.PartPrint);
        if (!await db.SdeGroups.AnyAsync(g => g.GroupId == DecryptorGroup)) db.SdeGroups.Add(new SdeGroup { GroupId = DecryptorGroup, CategoryId = 17, Name = "Generic Decryptor", Published = true });
        SdeType T(int id, int group, string name, int? meta = null, int? market = null) =>
            new() { TypeId = id, GroupId = group, Name = name, Volume = 5, Published = true, PortionSize = 1, MetaGroupId = meta, MarketGroupId = market };
        db.SdeTypes.AddRange(T(GadgetI, part.GroupId, "Test Gadget I", 1), T(GadgetIPrint, print.GroupId, "Test Gadget I Blueprint", market: 2),
                             T(GadgetII, part.GroupId, "Test Gadget II", 2), T(GadgetIIPrint, print.GroupId, "Test Gadget II Blueprint"), T(TestDecryptor, DecryptorGroup, "Test Decryptor"));
        db.SdeBlueprintProducts.AddRange(
            new SdeBlueprintProduct { TypeId = GadgetIPrint,  Activity = "manufacturing", ProductTypeId = GadgetI, Quantity = 1, Probability = 1 },
            new SdeBlueprintProduct { TypeId = GadgetIIPrint, Activity = "manufacturing", ProductTypeId = GadgetII, Quantity = 1, Probability = 1 },
            new SdeBlueprintProduct { TypeId = GadgetIPrint,  Activity = "invention", ProductTypeId = GadgetIIPrint, Quantity = 10, Probability = 0.34 });
        db.SdeBlueprintMaterials.AddRange(
            new SdeBlueprintMaterial { TypeId = GadgetIPrint,  Activity = "manufacturing", MaterialTypeId = FakeWorld.Part, Quantity = 2 },
            new SdeBlueprintMaterial { TypeId = GadgetIIPrint, Activity = "manufacturing", MaterialTypeId = GadgetI, Quantity = 1 },
            new SdeBlueprintMaterial { TypeId = GadgetIIPrint, Activity = "manufacturing", MaterialTypeId = FakeWorld.MinB, Quantity = 30 },
            new SdeBlueprintMaterial { TypeId = GadgetIPrint,  Activity = "invention", MaterialTypeId = FakeWorld.MinB, Quantity = 2 });
        db.SdeBlueprints.AddRange(new SdeBlueprint { TypeId = GadgetIPrint, MaxProductionLimit = 300 }, new SdeBlueprint { TypeId = GadgetIIPrint, MaxProductionLimit = 10 });
        foreach (var (type, activity) in new[] { (GadgetIPrint, "manufacturing"), (GadgetIIPrint, "manufacturing"), (GadgetIPrint, "copying"), (GadgetIPrint, "invention") })
            if (!await db.HoboBlueprintActivities.AnyAsync(a => a.TypeId == type && a.Activity == activity))
                db.HoboBlueprintActivities.Add(new HoboBlueprintActivity { TypeId = type, Activity = activity, Time = 1_800 });
        foreach (var (attribute, value) in new[] { (1112, 1.9), (1113, 2.0), (1114, 10.0), (1124, 1.0) })
            db.SdeTypeDogmaAttributes.Add(new SdeTypeDogmaAttribute { TypeId = TestDecryptor, AttributeId = attribute, Value = value });
        await db.SaveChangesAsync();
    }

    private static async Task ProductionPlansAsync(Tool t)
    {
        var vm = (ProductionCalculatorViewModel)t.Vm;
        var (window, view) = Ui.ViewOf(vm);
        if (!Check.That(window is not null && view is not null, "the calculator is not on screen")) return;
        await SeedGadgetsAsync();
        async Task CalculateAsync() => await Ui.Wait(vm.CalculateCommand.Execute().ToTask(), "planning", 30);
        async Task TabAsync(string header) => await Ui.SelectTab(view!, header);
        PlanJob? Job(int typeId) => vm.Plan?.AllJobs.FirstOrDefault(j => j.OutputTypeId == typeId);
        PlanComponentRow Row(int typeId) => vm.Components.First(c => c.TypeId == typeId);
        // The control of one kind in an item's row of the grid on screen.
        C? InRow<C>(string grid, Func<object?, bool> isRow) where C : Control => Ui.Find<C>(view!, c => c.IsEffectivelyVisible && isRow(c.DataContext) && c.FindAncestorOfType<DataGrid>()?.Name == grid);
        Control Popup() => Ui.OpenPopups().Select(p => p.Child).OfType<Control>().Last();

        await Ui.Wait(vm.ClearQueueCommand.Execute().ToTask(), "clearing the queue");
        await Ui.Wait(vm.QueueTypeIdsAsync([GadgetII]), "queueing the gadget");
        vm.Queue[0].Quantity = 20;
        await CalculateAsync();
        if (!await Ui.Expect(() => vm.Components.Count >= 3, $"{vm.Components.Count} component(s) listed: {vm.Status}")) return;
        var usual = vm.Plan!.NetCost;

        // ── Build or buy, and ME ──
        await TabAsync(IndustryText.TabComponents);
        await Ui.Settle();
        Ui.Shot(window!, "use-plans-components");
        var pick = InRow<ComboBox>("ComponentsGrid", d => d is PlanComponentRow { TypeId: FakeWorld.Part });
        if (Check.That(pick is not null, "no build-or-buy picker beside the component"))
        {
            await Ui.Select(pick!, PlanComponentRow.BuildOptions[2]);
            Check.That(vm.IsStale, "choosing to buy leaves the results as if up to date");
            await CalculateAsync();
            Check.That(Job(FakeWorld.Part) is null && vm.Plan!.RawMaterials.Any(r => r.TypeId == FakeWorld.Part), "the component chosen to be bought is still built");
            Check.Equal(IndustryText.SourceBuy, Row(FakeWorld.Part).Build.Label, "the choice, kept on its row");
        }
        vm.ChooseBuild(FakeWorld.Part, true);
        await Ui.Settle();
        var me = InRow<NumericUpDown>("ComponentsGrid", d => d is PlanComponentRow { TypeId: FakeWorld.Part });
        if (Check.That(me is not null, "no ME box beside the component"))
        {
            me!.Value = 3;
            await Ui.Settle();
            await CalculateAsync();
            Check.Equal(3, Job(FakeWorld.Part)?.MeLevel, "the component's ME");
        }

        // ── The decryptor ──
        await Ui.Settle();
        var button = Ui.All<Button>(view!).FirstOrDefault(b => b is { IsEffectivelyVisible: true, Flyout: not null, DataContext: PlanComponentRow { TypeId: GadgetII } });
        if (await Ui.PointerClick(button, "the decryptor of the gadget"))
        {
            await Ui.Expect(() => Row(GadgetII).Decryptors.Count == 2 && Ui.OpenPopups().Count > 0, $"{Row(GadgetII).Decryptors.Count} decryptors compared, not two", 15);
            await Ui.Settle();
            Ui.Shot(window!, "use-plans-decryptors");
            var use = Ui.All<Button>(Popup()).FirstOrDefault(b => b.DataContext is PlanDecryptorRow { Name: "Test Decryptor" });
            await Ui.Click(use, "using the decryptor");
            await Ui.Expect(() => Ui.OpenPopups().Count == 0, "the comparison stays open after a pick");
            Check.Equal((4, true), (vm.Queue[0].MeLevel, vm.IncludeBpcCost), "the queued item's ME, and its copy paid for");
            await CalculateAsync();
            Check.That(vm.Plan!.RawMaterials.Any(r => r.TypeId == TestDecryptor), "the decryptor is not on the shopping list");
        }

        // ── What was paid ──
        await TabAsync(IndustryText.TabRawMaterials);
        await Ui.Settle();
        var from = Ui.All<Button>(view!).FirstOrDefault(b => b is { IsEffectivelyVisible: true, Flyout: not null, DataContext: PlanRawMaterial { TypeId: FakeWorld.MinB } });
        if (await Ui.PointerClick(from, "where the mineral's price came from"))
        {
            await Ui.Settle();
            Ui.Shot(window!, "use-plans-price");
            Ui.Find<NumericUpDown>(Popup())!.Value = 77;
            await Ui.Click(Ui.ButtonWithText(Popup(), IndustryText.PaidUse), "using the price typed in");
            await CalculateAsync();
            Check.Equal((77m, PriceFrom.Typed), vm.Plan!.RawMaterials.Where(r => r.TypeId == FakeWorld.MinB).Select(r => (r.UnitPrice, r.PriceFrom)).FirstOrDefault(), "the mineral's price");
        }
        await Ui.Toggle(Ui.Named<CheckBox>(view!, "LockPricesBox")!);
        await Ui.Expect(() => vm is { PricesLocked: true, IsBusy: false, IsStale: false, Plan: not null }, "locking the prices did not leave a fresh plan", 20);
        await Ui.Settle();
        Ui.Shot(window!, "use-plans-raw-materials");

        // ── Saved, changed, cleared and opened again ──
        var store = Ui.Services.GetRequiredService<ProductionPlanStore>();
        try
        {
            var saved = vm.Saved;
            await Ui.Wait(saved.SaveNewCommand.Execute().ToTask(), "saving without a name");
            Check.Equal(IndustryText.SavedPlanNoName, saved.Notice, "what saving without a name says");
            saved.Name = "Harness plan";
            await Ui.Wait(saved.SaveNewCommand.Execute().ToTask(), "saving the plan");
            if (!await Ui.Expect(() => saved.Selected?.Name == "Harness plan", $"not saved: {saved.Notice}")) return;
            var (cost, content) = (vm.Plan!.NetCost, vm.Content());
            await Ui.Expect(() => UiState.GetLong(UiState.ProdCalcPlan, 0) == saved.Selected!.Id && ProductionPlanStore.Decode(UiState.Get(UiState.ProdCalcQueue)) is { } kept
                                  && ProductionPlanStore.IsSame(kept, content), "the queue is not kept for the next start");
            vm.Queue[0].Quantity = 21;
            await Ui.Expect(() => Ui.Named<Button>(view!, "UpdateSavedPlanButton")!.IsVisible, "a changed plan offers no Save changes");
            var asked = new List<string>();
            var real  = saved.Confirm;
            saved.Confirm = (_, question) => { asked.Add(question); return Task.FromResult(false); };
            var picker = Ui.Named<ComboBox>(view!, "SavedPlanPicker")!;
            await saved.OpenByIdAsync(saved.Selected!.Id);
            Check.That(asked.Count == 1 && vm.Queue[0].Quantity == 21, "changes not saved are thrown away without asking");

            // Given another name by another PC: saving here keeps that name.
            await store.RenameAsync(saved.Selected!.Id, "Harness renamed");
            await Ui.Wait(saved.UpdateCommand.Execute().ToTask(), "saving a plan renamed elsewhere", 30);
            Check.Equal("Harness renamed", saved.Selected?.Name, "the name another PC gave the plan");
            saved.Name = "Harness plan";
            await Ui.Wait(saved.RenameCommand.Execute().ToTask(), "naming it back");

            // Changed while it is worked out, the result is out of date from the start.
            var running = vm.CalculateCommand.Execute().ToTask();
            vm.Queue[0].Quantity = 22;
            await Ui.Wait(running, "calculating while the queue changes", 30);
            Check.That(vm.IsStale && vm.Plan is not null, "a change made during a calculation passes for calculated");

            // Saved by another PC meanwhile: asked, and left alone at a no.
            var other = await store.SaveAsync(saved.InUse!.Listed.Id, null, "Harness plan", content with { FeePct = 5 }, 1, 2);
            await Ui.Wait(saved.UpdateCommand.Execute().ToTask(), "saving over another PC's changes", 30);
            Check.That(asked.Count == 2 && asked[1] == string.Format(IndustryText.ConfirmSavedPlanChanged, "Harness plan"), "another PC's changes are not asked about");
            Check.Equal(5m, (await store.OpenAsync(other!.Id))!.Content.FeePct, "the other PC's plan, after a no");
            await store.SaveAsync(other.Id, null, "Harness plan", content, cost + 1_000, 0);

            running = vm.CalculateCommand.Execute().ToTask();
            await Ui.Wait(vm.ClearQueueCommand.Execute().ToTask(), "clearing");
            await Ui.Wait(running, "a calculation nobody waits for any more", 30);
            Check.That(vm is { Plan: null, IsBusy: false, IsStale: false }, "a calculation begun before clearing still shows its result");
            Check.That(!vm.HasChoices && !vm.PricesLocked && saved.Selected is null, "clearing keeps the choices of the plan that was open");
            await saved.RefreshAsync();
            picker.SelectedIndex = 0;
            await Ui.Expect(() => vm is { IsBusy: false, Plan: not null } && vm.Queue.Count == 1, $"picking the plan does not open it: {vm.Status}", 20);
            Check.Equal(cost, vm.Plan?.NetCost, "the net cost of the plan opened again");
            Check.That(ProductionPlanStore.IsSame(content, vm.Content()) && !saved.IsChanged, "the plan opened is not the plan saved");
            await TabAsync(IndustryText.TabSummary);
            await Ui.Settle();
            Check.That(Ui.VisibleText(view!).Contains(string.Format(IndustryText.FmtWhenSaved, string.Format(IndustryText.FmtIskAmount, cost + 1_000)), StringComparison.Ordinal), "what it cost when saved is not shown");
            Ui.Shot(window!, "use-plans-opened");

            // ── Side by side ──
            await TabAsync(IndustryText.TabCompare);
            await Ui.Wait(vm.Compare.RefreshAsync(), "reading what to compare with");
            vm.Compare.SelectedWith = vm.Compare.With[1];
            await Ui.Click(Ui.Named<Button>(view!, "ComparePlansButton"), "comparing");
            await Ui.Expect(() => vm.Compare is { HasRows: true, IsBusy: false }, $"nothing compared: {vm.Compare.Notice}", 20);
            Check.That(vm.Compare.Rows.Any(r => r.IsGood || r.IsBad), "buying every component makes no difference");
            await Ui.Settle();
            Ui.Shot(window!, "use-plans-compare");
            vm.Compare.SelectedWith = vm.Compare.With.First(c => c.Label == "Harness plan");
            await Ui.Wait(vm.Compare.CompareCommand.Execute().ToTask(), "comparing with the saved one");
            Check.That(vm.Compare.Rows.All(r => r.Difference == "—"), "the plan differs from itself");

            // ── A plan from a park since deleted, with an item nothing makes any more ──
            var old = await store.SaveAsync(null, null, "Harness old plan", new PlanContent
            {
                Items = [new(GadgetI, "Test Gadget I", 2, 10), new(999_999_998, "Test Relic", 1, 0)], ParkId = 987_654, ParkName = "Harness Old Park",
            }, 0, 0);
            await Ui.Wait(vm.OpenPlanAsync(old!.Id), "opening an old plan", 30);
            Check.Equal(string.Format(IndustryText.PlanParkGone, "Harness Old Park", vm.SelectedPark?.Name), vm.ParkNotice, "what it says of the park");
            Check.Equal((2, true, "Test Relic"), (vm.Queue.Count, vm.HasCantBuild, vm.Queue.FirstOrDefault(q => q.CantBuild)?.TypeName), "the item nothing makes any more");
            Check.That(vm.Plan is { FinalProducts.Count: 1 }, "the rest of the old plan is not worked out");
            await TabAsync(IndustryText.TabSummary);
            await Ui.Settle();
            Ui.Shot(window!, "use-plans-old");
            saved.Confirm = real;
        }
        finally
        {
            await Ui.Wait(vm.ClearQueueCommand.Execute().ToTask(), "clearing");
            await using (var db = await Ui.Db.CreateDbContextAsync()) await db.SavedProductionPlans.ExecuteDeleteAsync();
            await vm.Saved.RefreshAsync();
        }
        Check.That(usual > 0, "the gadget costs nothing");
        await PlansAfterRestartAsync(vm);
    }

    // The queue, its choices and which saved plan it is come back with the next start; a second calculator beside the first starts empty.
    private static async Task PlansAfterRestartAsync(ProductionCalculatorViewModel tool)
    {
        // One calculator of the app keeps its queue: the tool's own makes room for the ones made here.
        var keeper = typeof(ProductionCalculatorViewModel).GetField("s_keeper", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var was    = keeper.GetValue(null);
        keeper.SetValue(null, null);
        UiState.Set(UiState.ProdCalcQueue, null);
        UiState.Set(UiState.ProdCalcPlan, null);
        static ProductionCalculatorViewModel New() => ActivatorUtilities.CreateInstance<ProductionCalculatorViewModel>(Ui.Services);
        try
        {
            var first = New();
            await Ui.Expect(() => first.SelectedPark is not null && first.TimesForChoices.Count > 1, "a new calculator has no park or no characters to pick");
            await Ui.Wait(first.QueueTypeIdsAsync([GadgetI]), "queueing");
            first.ChooseBuild(FakeWorld.Part, false);
            first.Saved.Name = "Harness kept plan";
            await Ui.Wait(first.Saved.SaveNewCommand.Execute().ToTask(), "saving", 30);
            first.Queue[0].Quantity = 4;
            Check.That(first.Saved is { HasSelected: true, IsChanged: true }, $"not changed since it was saved: {first.Saved.Notice}");
            var beside = New();
            await Ui.Expect(() => beside.SelectedPark is not null, "the second calculator has no park");
            await Ui.Settle(300);
            Check.Equal(0, beside.Queue.Count, "items in a second calculator, opened beside the first");
            beside.Dispose();
            first.Dispose();

            var again = New();
            await Ui.Expect(() => again.Queue.Count == 1 && again.Saved.HasSelected, "the queue is not back after a restart");
            Check.That(again.Queue.FirstOrDefault() is { TypeId: GadgetI, Quantity: 4 } && again.Choices.Build.ContainsKey(FakeWorld.Part), "what came back is not what was queued");
            Check.Equal(("Harness kept plan", true), (again.Saved.InUse?.Listed.Name, again.Saved.IsChanged), "the saved plan it is, changed");

            // Its park deleted while it is on screen: the default one instead, and said so.
            await using (var db = await Ui.Db.CreateDbContextAsync())
            {
                db.IndyParks.Add(new IndyPark { Id = 7_077, Name = "Harness Spare Park" });
                await db.SaveChangesAsync();
            }
            await again.LoadParksAsync();
            again.SelectedPark = again.Parks.Single(p => p.Id == 7_077);
            await using (var db = await Ui.Db.CreateDbContextAsync()) await db.IndyParks.Where(p => p.Id == 7_077).ExecuteDeleteAsync();
            await again.LoadParksAsync();
            Check.Equal(string.Format(IndustryText.PlanParkGone, "Harness Spare Park", again.SelectedPark?.Name), again.ParkNotice, "what it says of a park deleted meanwhile");
            await Ui.Wait(again.ClearQueueCommand.Execute().ToTask(), "clearing");
            again.Dispose();
            Check.That(UiState.Get(UiState.ProdCalcQueue) is null && UiState.Get(UiState.ProdCalcPlan) is null, "a cleared queue is kept all the same");
        }
        finally { keeper.SetValue(null, was ?? tool); }
    }
}
