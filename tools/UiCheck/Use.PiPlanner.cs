using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Pi;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

static partial class Use
{
    // ── Planetary industry: Planner ──────────────────────────────────────────
    // Alloys wanted, with a factory template and one for its biocells: who sets up what and where, what is
    // to be bought when only the factory is planned, and what a saved production plan takes.
    private static async Task PiPlannerAsync(PlanetaryIndustryViewModel vm, Control view)
    {
        var v       = vm.Planner;
        var library = Ui.Services.GetRequiredService<PiTemplateLibrary>();
        var plans   = Ui.Services.GetRequiredService<ProductionPlanStore>();
        string Say() => $"{v.Status} / {v.Summary} / {string.Join(" | ", v.Colonies.Select(c => $"{c.Character} {c.PlanetName} {c.TemplateName} {c.CcLevel} {c.MakesText} {c.RunsText}"))}"
            + $" / {string.Join(" | ", v.Wanted.Select(w => $"{w.Name} {w.PerDay} {w.PlannedText} {w.MissingText} {w.WhyText}"))} / {string.Join(" | ", v.Inputs.Select(n => $"{n.Name} {n.PerDayText} {n.PlannedText} {n.PerVisitText}"))}";
        async Task Done() { await Ui.Settle(50); await Ui.Until(() => v.Settled.IsCompleted, 20); await Ui.Settle(50); }

        // Both pilots may have three colonies, of level 4; one of them has one.
        (int Skill, int Level)[] skills = [(PiSkills.InterplanetaryConsolidationId, 2), (PiSkills.CommandCenterUpgradesId, 4)];
        long[] pilots = [FakeWorld.AlphaId, FakeWorld.BravoId];
        foreach (var p in new[] { W.Alpha, W.Bravo }) p.Skills.AddRange(skills.Select(s => new Skill(s.Skill, 1_000, s.Level, s.Level)));
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            await db.EsiSkills.Where(s => pilots.Contains(s.CharacterId) && (s.SkillId == skills[0].Skill || s.SkillId == skills[1].Skill)).ExecuteDeleteAsync();
            db.EsiSkills.AddRange(pilots.SelectMany(p => skills.Select(s => new StoredSkill { CharacterId = p, SkillId = s.Skill, TrainedSkillLevel = s.Level, ActiveSkillLevel = s.Level, SkillpointsInSkill = 1_000 })));
            await db.SaveChangesAsync();
        }

        vm.SelectedTabIndex = PlanetaryIndustryViewModel.TabPlanner;
        await Ui.Expect(() => v.Products.Count == 4 && v.Status == PiText.PlannerNoTemplates, $"with no templates: {v.Products.Count} products; {Say()}", 30);

        var sd      = await Ui.Services.GetRequiredService<PiService>().StaticDataAsync();
        var factory = PiTemplateEdits.New("Alloys", 11, sd).Build(PiPinKind.Processor, PiProcessorTier.Advanced, 0, sd).Making(1, PiOutput, sd).Rerouted(sd, PiTemplateAssumptions.Default);
        var farm    = PiTemplateEdits.New("Biocells", 11, sd).Build(PiPinKind.ExtractorControlUnit, PiProcessorTier.None, 0, sd).Build(PiPinKind.Processor, PiProcessorTier.Basic, 0, sd)
            .Making(1, PiAlgae, sd).Making(2, PiInput, sd);
        farm = (farm with { Pins = [.. farm.Pins.Select((p, i) => i == 1 ? p with { Heads = 10 } : p)] }).Rerouted(sd, PiTemplateAssumptions.Default);
        await library.SaveAsync(null, factory, null, 72);
        await library.SaveAsync(null, farm, null, 72);
        await Ui.Wait(v.ShownAsync(), "reading the templates again");
        Check.That(v.Status == PiText.PlannerNothing && v.Colonies.Count == 0, $"with nothing wanted: {Say()}");

        // One factory makes 120 alloys a day of 960 biocells.
        v.Product = v.Products.First(p => p.Value == PiOutput);
        v.Amount  = 60;
        await Ui.Click(Ui.ButtonWithText(view, PiText.PlannerAdd), "adding the alloy");
        await Done();
        Check.That(v.Colonies.Count == 2 && v.Colonies[0] is { TemplateName: "Alloys", RunsText: "50%" } && v.Colonies[1] is { TemplateName: "Biocells", PlanetName: "Sys-Alpha I", Character: "Pilot Bravo" },
            $"a factory, and its biocells from the only planet with algae, where Pilot Alpha has a colony already: {Say()}");
        Check.That(v.Wanted is [{ PlannedText: "60", IsShort: false }] && v.Inputs is [{ PerDayText: "480", PerVisitText: "" }], $"nothing is missing: {Say()}");
        Check.That(v.Colonies.All(c => c.CcLevel is > 0 and <= 4), $"levels: {Say()}");
        if (TopLevel.GetTopLevel(view) is { } window)
        {
            Ui.Shot(window, "pi-planner");
            v.Colony = v.Colonies[1];
            await Ui.Click(Ui.ButtonWithText(view, PiText.TemplateCopy), "copying the planned colony");
            await Ui.Settle(200);
            var text = await window.Clipboard!.TryGetTextAsync() ?? "";
            Check.That(text == PiTemplateText.Write(v.Colonies[1].Planned.Layout) && text.Contains("\"Pln\": 11", StringComparison.Ordinal), $"the planned colony's text: {text}");
        }

        // The same again sets it, more takes a second factory, and without the inputs they are bought.
        v.Amount = 240;
        await Ui.Wait(v.AddCommand.Execute().ToTask(), "adding it again");
        await Done();
        Check.That(v.Wanted is [{ PerDay: 240 }] && v.Colonies.Count(c => c.TemplateName == "Alloys") == 2, $"twice what one factory makes: {Say()}");
        v.MakeInputs = false;
        v.Every      = 2;
        await Done();
        Check.That(v.Colonies.Count == 2 && v.Inputs is [{ PerDayText: "1,920", PerVisitText: "3,840" }], $"with its input bought: {Say()}");
        v.Wanted[0].PerDay = 5_000;
        await Done();
        Check.That(v.Wanted[0].IsShort && v.Wanted[0].WhyText is var why && (why == PiText.PlannerNoSlots || why == PiText.PlannerNoPlanet) && v.Colonies.Count is > 2 and <= 5, $"far more than they can make: {Say()}");
        v.Product = v.Products.First(p => p.Value == PiDevice);
        await Ui.Wait(v.AddCommand.Execute().ToTask(), "adding what no template makes");
        await Done();
        Check.That(v.Wanted.Count == 2 && v.Wanted[1].WhyText == PiText.PlannerNoTemplate, $"what no template makes: {Say()}");
        Check.Equal($"2,30,0;{PiOutput}:5000;{PiDevice}:240", UiState.Get(UiState.PiPlanner), "what is asked as it is kept");

        // ── What industry takes ──
        await Ui.Wait(v.ClearCommand.Execute().ToTask(), "clearing the list");
        await Done();
        Check.That(v.Wanted.Count == 0 && v.Colonies.Count == 0 && v.Summary.Length == 0, $"cleared: {Say()}");
        await Ui.Wait(v.WorklistCommand.Execute().ToTask(), "what the Worklist needs", 60);
        await Done();
        Check.That(!v.IsBusy && (v.Wanted.Count > 0 || v.Status == PiText.PlannerNoneNeeded), $"what the Worklist needs: {Say()}");
        await Ui.Wait(v.ClearCommand.Execute().ToTask(), "clearing the list again");

        // A part that takes ten alloys, sixty of them planned: over thirty days twenty a day.
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.SdeBlueprintMaterials.Add(new SdeBlueprintMaterial { TypeId = FakeWorld.PartPrint, Activity = "manufacturing", MaterialTypeId = PiOutput, Quantity = 10 });
            await db.SaveChangesAsync();
        }
        var saved = await plans.SaveAsync(null, null, "Sixty parts", new PlanContent { Items = [new(FakeWorld.Part, "Part", 60, 0)] }, 0, 0);
        try
        {
            await Ui.Wait(v.ShownAsync(), "reading the saved plans");
            v.SavedPlan = v.SavedPlans.FirstOrDefault(p => p.Value == saved?.Id);
            await Ui.Click(Ui.ButtonWithText(view, PiText.PlannerFromPlan), "adding from the plan");
            await Ui.Until(() => !v.IsBusy && v.Wanted.Count > 0, 30);
            await Done();
            Check.That(v.Wanted is [{ TypeId: PiOutput, PerDay: > 15 and <= 20 }], $"what sixty parts take: {Say()}");
        }
        finally
        {
            if (saved is not null) await plans.DeleteAsync(saved.Id);
            await using var db = await Ui.Db.CreateDbContextAsync();
            await db.SdeBlueprintMaterials.Where(m => m.TypeId == FakeWorld.PartPrint && m.MaterialTypeId == PiOutput).ExecuteDeleteAsync();
        }
        if (v.Wanted.Count > 0) v.Remove(v.Wanted[0]);
        await Done();
        Check.That(v.Wanted.Count == 0 && v.Status == PiText.PlannerNothing, $"taken off the list: {Say()}");

        foreach (var t in await library.ListAsync()) await library.DeleteAsync(t.Id);
        foreach (var p in new[] { W.Alpha, W.Bravo }) p.Skills.RemoveAll(s => skills.Any(k => k.Skill == s.SkillId));
        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.EsiSkills.Where(s => pilots.Contains(s.CharacterId) && (s.SkillId == skills[0].Skill || s.SkillId == skills[1].Skill)).ExecuteDeleteAsync();
        UiState.Set(UiState.PiPlanner, null);
    }
}
