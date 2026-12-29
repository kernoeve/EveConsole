using System.Reactive.Threading.Tasks;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Skills;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;

// Skill Plans, over the skills and queues of the two pilots in the fake game. The Test Blaster needs Test Skill Three at V, and that
// one Test Skill Five at III. Both pilots have Three at III: two levels short, and what starting it took isn't asked for again.
static partial class Use
{
    private const int SkillA = FakeWorld.SkillBase, SkillC = FakeWorld.SkillBase + 2, SkillD = FakeWorld.SkillBase + 3, SkillE = FakeWorld.SkillBase + 4;

    private static async Task SkillPlansAsync(Tool t)
    {
        var vm    = (SkillPlansViewModel)t.Vm;
        var store = Ui.Services.GetRequiredService<SkillPlanStore>();
        Ui.Services.GetRequiredService<SkillService>().Forget();
        var (askName, confirm) = (vm.AskName, vm.Confirm);
        try
        {
            await Ui.Wait(vm.LoadAsync(), "reading the characters", 30);
            Check.That(askName is not null && confirm is not null, "the view gives the tool no dialogs");
            if (!Check.That(vm.Characters.Any(c => c.Value == FakeWorld.AlphaId) && vm.Characters.Any(c => c.Value == FakeWorld.BravoId), "the pilots are not offered")) return;
            vm.Character = vm.Characters.First(c => c.Value == FakeWorld.AlphaId);
            await Ui.Expect(() => vm.IsEmpty && !vm.HasPlan, "Pilot Alpha has a plan before one was made");

            vm.AskName = (_, _) => Task.FromResult<string?>("Harness plan");
            await Ui.Wait(vm.NewCommand.Execute().ToTask(), "making a plan");
            if (!await Ui.Expect(() => vm.HasPlan && vm.Plan?.Label == "Harness plan", "the new plan is not shown")) return;

            // The blaster: what is trained already isn't put in.
            for (var i = 0; i < 60 && vm.Target is null; i++) { vm.Target = await Find(vm, "blaster"); if (vm.Target is null) await Ui.Settle(250); }
            Check.That(vm is { Target: { Kind: var kind }, NeedsLevel: false } && kind == CharactersText.PlanTargetItem, "the blaster asks for a level");
            await Ui.Wait(vm.AddCommand.Execute().ToTask(), "adding the blaster");
            Check.Equal($"{SkillC}.4 {SkillC}.5", Plan(vm), "the plan for the blaster");
            Check.That(vm.Notice.Length > 0 && vm.Target is null && vm.TargetText.Length == 0, $"after adding: '{vm.Notice}'");
            vm.TargetText = "Test Blaster";
            await Ui.Wait(vm.AddCommand.Execute().ToTask(), "adding it again, typed out");
            Check.Equal(string.Format(CharactersText.PlanNothingToAdd, "Test Blaster"), vm.Notice, "adding it again");

            vm.Target = await Find(vm, "Test Skill Four");
            vm.Level  = vm.Levels.First(l => l.Value == 5);
            await Ui.Wait(vm.AddCommand.Execute().ToTask(), "adding a skill");
            Check.Equal($"{SkillC}.4 {SkillC}.5 {SkillD}.5", Plan(vm), "the plan with a skill more");

            await Pick(vm, SkillC, 5, vm.TopCommand);
            Check.Equal($"{SkillC}.4 {SkillC}.5 {SkillD}.5", Plan(vm), "a level moved before the one under it");
            Check.Equal(CharactersText.PlanCannotMove, vm.Notice, "why it stays");
            await Pick(vm, SkillD, 5, vm.TopCommand);
            Check.Equal($"{SkillD}.5 {SkillC}.4 {SkillC}.5", Plan(vm), "moved to the start");
            await Pick(vm, SkillD, 5, vm.DownCommand);
            Check.Equal($"{SkillC}.4 {SkillD}.5 {SkillC}.5", Plan(vm), "moved down one");
            Check.That(vm.Row is { Level: 5, Skill.SkillId: SkillD }, "the level moved is no longer the one picked");

            // 16 times 256,000 points, less the 768,000 there are, at perception and half of willpower a minute.
            var alpha = W.Alpha.Attributes;
            var five  = Rows(vm).First(r => r.Skill == new SkillLevel(SkillC, 5));
            var takes = TimeSpan.FromMinutes((4_096_000 - 768_000) / (alpha.Perception + alpha.Willpower / 2.0));
            Check.That(five.Points == 3_328_000 && five.Time is { } time && Math.Abs((time - takes).TotalMinutes) < 2, $"the last level takes {five.PointsText} points and {five.TimeText}, not {takes}");
            Check.That(Rows(vm).Zip(Rows(vm).Skip(1)).All(p => p.First.Done <= p.Second.Done) && vm.Summary.Length > 0, "the levels are not done one after another");
            vm.AfterQueue = true;
            var late = Rows(vm).First(r => r.Skill == five.Skill);
            Check.That(late.Done > five.Done + TimeSpan.FromDays(2), $"after the queue it is done {late.DoneText}, before it {five.DoneText}");
            vm.AfterQueue = false;

            vm.Clone = vm.Clones.First(c => c.Value == CloneState.Alpha);
            await Ui.Expect(() => Rows(vm).First(r => r.Skill == five.Skill).Time is { } slow && Math.Abs(slow / takes - 2) < 0.01, "an Alpha doesn't take twice as long");
            vm.Clone = vm.Clones[0];
            await Ui.Expect(() => vm.CloneText.Length > 0 && Rows(vm).First(r => r.Skill == five.Skill).Time is { } fast && fast < takes * 1.1, "the clone found is not gone by again");

            Check.Equal(W.Alpha.SkillQueue.Count, vm.Queue.Count, "levels in the queue in the game");
            Check.That(vm.Attributes.Count == 5 && vm.Attributes.All(a => a.Best is > 0) && vm.RemapText.Length > 0 && vm.RemapWhen.Length > 0, "nothing is said of a remap");
            Check.That(vm.Implants.Count == 5 && vm.Implants.All(i => i.Time.Length > 0 && i.Saved.Length > 0), "implants save nothing");
            Check.Equal($"Test Skill Three 4{Environment.NewLine}Test Skill Four 5{Environment.NewLine}Test Skill Three 5", vm.ToCopy(), "the list copied");

            // Another plan, put into this one; then a level taken out with the one over it.
            vm.AskName = (_, _) => Task.FromResult<string?>("Another plan");
            await Ui.Wait(vm.NewCommand.Execute().ToTask(), "making a second plan");
            await Ui.Expect(() => vm.Plan?.Label == "Another plan" && Rows(vm).Count == 0, "the second plan is not shown empty");
            vm.Target = await Find(vm, "Test Skill One");
            vm.Level  = vm.Levels.First(l => l.Value == 3);
            await Ui.Wait(vm.AddCommand.Execute().ToTask(), "adding to the second plan");
            vm.Other = vm.Others.Single();
            await Ui.Wait(vm.MergeCommand.Execute().ToTask(), "adding the first plan to it");
            Check.Equal($"{SkillA}.2 {SkillA}.3 {SkillC}.4 {SkillD}.5 {SkillC}.5", Plan(vm), "two plans in one");
            Check.That(Rows(vm)[0] is { IsTraining: false, IsQueued: false } && Rows(vm).All(r => !r.IsTrained), "a level is marked as what it isn't");
            await Ui.Settle(300);
            Ui.Shot(t.Window, "skill-plans");
            await Pick(vm, SkillC, 4, vm.RemoveCommand);
            Check.Equal($"{SkillA}.2 {SkillA}.3 {SkillD}.5", Plan(vm), "a level taken out with the one that needs it");
            Check.That(vm.Notice.Length > 0, "nothing says that another level went too");

            // Changed on another PC, it follows; renamed and deleted here.
            var id = vm.Plan!.Value;
            var there = await store.OpenAsync(id);
            await store.SaveAsync(id, there!.Value.Plan.Revision, [new(SkillA, 2)]);
            await Ui.Expect(() => Plan(vm) == $"{SkillA}.2", $"a change made elsewhere is not shown: {Plan(vm)}", 15);
            vm.AskName = (_, now) => Task.FromResult<string?>(now + ", renamed");
            await Ui.Wait(vm.RenameCommand.Execute().ToTask(), "renaming the plan");
            await Ui.Expect(() => vm.Plan is { Label: "Another plan, renamed" } p && p.Value == id && vm.Plans.Count == 2, $"the plan is called {vm.Plan?.Label}");
            vm.Confirm = (_, _) => Task.FromResult(false);
            await Ui.Wait(vm.DeleteCommand.Execute().ToTask(), "deleting it, not confirmed");
            Check.Equal(2, vm.Plans.Count, "plans after a No");
            vm.Confirm = (_, _) => Task.FromResult(true);
            await Ui.Wait(vm.DeleteCommand.Execute().ToTask(), "deleting it");
            await Ui.Expect(() => vm.Plans.Count == 1 && vm.Plan?.Label == "Harness plan" && Rows(vm).Count == 3, "the other plan is not shown after a delete");

            vm.Character = vm.Characters.First(c => c.Value == FakeWorld.BravoId);
            await Ui.Expect(() => vm.IsEmpty && Rows(vm).Count == 0, "Pilot Bravo is shown Pilot Alpha's plan");
        }
        finally
        {
            (vm.AskName, vm.Confirm) = (askName, confirm);
            await DropPlansAsync(store);
        }
    }

    private static async Task DropPlansAsync(SkillPlanStore store)
    {
        foreach (var pilot in new[] { FakeWorld.AlphaId, FakeWorld.BravoId })
            foreach (var plan in await store.ListAsync(pilot)) await store.DeleteAsync(plan.Id);
    }

    private static List<PlanLevelRow> Rows(SkillPlansViewModel vm) => [.. vm.RowsView.Cast<PlanLevelRow>()];
    private static string Plan(SkillPlansViewModel vm) => string.Join(' ', Rows(vm).Select(r => $"{r.Skill.SkillId}.{r.Level}"));
    private static async Task<SkillTargetVm?> Find(SkillPlansViewModel vm, string name) => (await vm.Populator(name, CancellationToken.None)).OfType<SkillTargetVm>().FirstOrDefault();

    private static async Task Pick(SkillPlansViewModel vm, int skill, int level, ReactiveUI.Reactive.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> then)
    {
        vm.Row = Rows(vm).First(r => r.Skill == new SkillLevel(skill, level));
        await Ui.Wait(then.Execute().ToTask(), $"a click with {skill}.{level} picked");
    }

    /// <summary>The marks on a fit for a pilot who can't use its blaster, and the window that says who can.</summary>
    private static async Task FittingSkillsAsync(FittingViewModel vm, FitTabViewModel tab)
    {
        List<FittingModuleRowVm> Fitted() => [.. tab.SlotGroups.SelectMany(g => g.Rows).Where(r => !r.IsEmpty)];
        var before = tab.SelectedSkillSource;
        await Ui.Expect(() => tab.HasSkillLine && tab.SkillLine == FittingText.SkillsWhoCanFly && !tab.LacksSkills && Fitted().All(r => !r.LacksSkills),
            $"with every skill at one level the fit says '{tab.SkillLine}'");
        Ui.Services.GetRequiredService<SkillService>().Forget();
        tab.SelectedSkillSource = tab.SkillSources.First(s => s.CharacterId == FakeWorld.AlphaId);
        await Ui.Expect(() => tab.LacksSkills && tab.SkillLine.Contains("Pilot Alpha", StringComparison.Ordinal), $"for Pilot Alpha the fit says '{tab.SkillLine}'", 15);
        Check.That(Fitted().Where(r => r.LacksSkills).Select(r => r.TypeId).SequenceEqual([OnData.Blaster]) && !tab.ShipLacksSkills, "it isn't the blaster alone that is marked");
        Check.Equal(string.Format(CharactersText.SkillLack, "Test Skill Three", "V", "III"), Fitted().First(r => r.LacksSkills).SkillLack, "what the blaster is marked with");

        SkillsNeededViewModel? shown = null;
        using (vm.ShowSkills.RegisterHandler(ctx => { shown = ctx.Input; ctx.SetOutput(System.Reactive.Unit.Default); }))
            await Ui.Wait(tab.ShowSkillsCommand.Execute().ToTask(), "asking who can use the fit");
        if (!Check.That(shown is { HasPilots: true, Pilot.Pilot.CharacterId: FakeWorld.AlphaId }, "the window isn't about the fit's pilot")) return;
        Check.That(shown!.Pilots.First(p => p.Pilot.CharacterId == FakeWorld.BravoId) is { IsReady: false, Steps.Count: 2 }, "Pilot Bravo isn't shown two levels short");
        Check.Equal("Test Skill Three IV, Test Skill Three V", string.Join(", ", shown.Rows.Select(r => $"{r.Skill} {r.LevelText}")), "what Pilot Alpha has to train");

        var window = new SkillsNeededWindow { DataContext = shown };
        window.Show();
        await Ui.Settle(300);
        Ui.Shot(window, "skills-needed");
        window.Close();

        var store = Ui.Services.GetRequiredService<SkillPlanStore>();
        try
        {
            await Ui.Wait(shown.AddToPlanCommand.Execute().ToTask(), "making a plan of it");
            await Ui.Expect(() => shown.Plan.Value != 0 && shown.HasNotice, $"after adding to a plan: '{shown.Notice}'");
            Check.That(await store.OpenAsync(shown.Plan.Value) is { Levels: [{ SkillId: SkillC, Level: 4 }, { SkillId: SkillC, Level: 5 }] }, "the plan made isn't what is missing");
            await Ui.Wait(shown.AddToPlanCommand.Execute().ToTask(), "adding it again");
            Check.Equal(1, (await store.ListAsync(FakeWorld.AlphaId)).Count, "plans after adding twice");
        }
        finally { await DropPlansAsync(store); }

        tab.SelectedSkillSource = before;
        await Ui.Expect(() => !tab.LacksSkills && Fitted().All(r => !r.LacksSkills), "the marks stay when nobody in particular is the pilot");
    }

    /// <summary>The Item Browser's Requirements tab: read once it is looked at, for each pilot.</summary>
    private static async Task ItemsSkillsNeededAsync(ItemBrowserViewModel vm)
    {
        Ui.Services.GetRequiredService<SkillService>().Forget();
        await ShowItemAsync(vm, FakeWorld.Hull, "Testhull");
        vm.ShowDetailTab("requirements");
        await Ui.Expect(() => vm is { HasSkills: true, Skills: { Name: "Testhull", HasPilots: true } }, "nothing says who can fly the hull", 15);
        Check.That(vm.Skills.Pilots.Count >= 2 && vm.Skills.Rows is [{ SkillId: FakeWorld.SkillBase + 1, Level: 3 }], $"{vm.Skills.Pilots.Count} pilot(s), {vm.Skills.Rows.Count} level(s) to train");
        await ShowItemAsync(vm, FakeWorld.MinA, "Mineral Alpha");
        await Ui.Expect(() => !vm.HasSkills, "a mineral is said to need skills");
        vm.ShowDetailTab("description");
        await ShowItemAsync(vm, FakeWorld.Hull, "Testhull again");
    }
}
