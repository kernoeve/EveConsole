using Avalonia.Controls;
using Avalonia.VisualTree;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// Settings → Industry → Reprocessing: the three choices one after the other, saved, with the yields each comes to listed, and the
// Item Browser saying which are in use. Left on the best yields, as it started.
static partial class Use
{
    private static async Task ReprocessingSettingsAsync(ItemBrowserViewModel items)
    {
        const int refinery = 990_501;
        var yields = Ui.Services.GetRequiredService<ReprocessingYields>();
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            if (!await db.IndyParks.AnyAsync(p => p.Id == refinery)) db.IndyParks.Add(new IndyPark { Id = refinery, Name = "Harness Works" });
            db.IndyStructures.Add(new IndyStructure { Id = refinery, ParkId = refinery, DisplayName = "Harness Refinery", StructureTypeKey = "tatara", SecurityClass = "nullsec" });
            await db.SaveChangesAsync();
        }

        Ui.Vm.OpenSettingsTab?.Invoke(SettingsText.TabIndustry);
        if (!await Ui.Expect(() => Ui.Windows.OfType<SettingsWindow>().Any(w => w.IsVisible), "Settings did not open at Industry", 20)) return;
        var window = Ui.Windows.OfType<SettingsWindow>().First();
        try
        {
            window.Width = 900; window.Height = 900;
            var vm = ((SettingsViewModel)window.DataContext!).ReprocessingVm;
            await Ui.Expect(() => vm.Characters.Count > 0 && vm.Facilities.Any(f => f.Value == YieldFacility.KeyOf(refinery)) && vm.Lines.Count == 5, "nothing to pick from");
            Check.That(vm is { IsFixed: false, IsCharacter: false, Problem: "" } && vm.Lines[0] == new YieldLineVm(SettingsText.YieldOre, YieldText.Percent(0.9063)),
                $"it doesn't start at the best yields: {string.Join(", ", vm.Lines)}");

            vm.Source = vm.Sources.First(s => s.Value == YieldSource.Fixed);
            vm.Ore = 72.5m;
            await vm.FlushAsync();
            Check.That(vm.IsFixed && yields.Choice is { Source: YieldSource.Fixed, Ore: 72.5m } && vm.Lines[0].PercentText == YieldText.Percent(0.725), $"the percentage typed in: {vm.Lines[0]}");
            await ShowItemAsync(items, FakeWorld.Ore, "Test Ore");
            Check.That(items.SelectedItem!.ReprocessedTo[0].Rate is > 0.7249 and < 0.7251 && items.SelectedItem.ReprocessedToNote.Contains(AssetsText.YieldsFixed)
                       && items.SelectedItem.YieldsText.Contains(AssetsText.YieldsFixed), $"the Item Browser: {items.SelectedItem.ReprocessedToNote}");

            vm.Source = vm.Sources.First(s => s.Value == YieldSource.Character);
            await Ui.Expect(() => vm.Problem == SettingsText.YieldProblemNoCharacter, "no word about picking a character");
            vm.Character = vm.Characters.First(c => c.Value == FakeWorld.AlphaId);
            await Ui.Expect(() => vm.Problem == SettingsText.YieldProblemNoFacility, $"no word about picking a facility: {vm.Problem}");
            vm.Facility = vm.Facilities.First(f => f.Value == YieldFacility.KeyOf(refinery));
            await Ui.Expect(() => vm.Problem == "" && vm.Lines.Any(l => l.PercentText != YieldText.Percent(0.9063)), $"the character's yields aren't listed: {vm.Problem}");
            Check.That(vm.IsCharacter && yields.Choice is { Source: YieldSource.Character, CharacterId: FakeWorld.AlphaId }, "the character isn't kept");

            var section = window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == SettingsText.ReprocessingTitle);
            Check.That(section is not null, "no Reprocessing heading on the Industry tab");
            section?.BringIntoView();
            await Ui.Settle(400);
            Ui.Shot(window, "use-reprocessing-settings");

            // The refinery is taken out of the park: said when the window is opened again, and the best yields until then.
            await using (var db = await Ui.Db.CreateDbContextAsync())
            {
                await db.IndyStructures.Where(s => s.Id == refinery).ExecuteDeleteAsync();
                await db.IndyParks.Where(p => p.Id == refinery).ExecuteDeleteAsync();
            }
            await vm.LoadAsync();
            Check.That(vm.Problem == SettingsText.YieldProblemFacilityGone && vm.Facility is null && vm.Lines.Count == 5, $"the refinery gone: {vm.Problem}");

            vm.Source = vm.Sources[0];
            await vm.FlushAsync();
            Check.That(yields.Source == YieldSource.Max && vm.Problem == "", "not back at the best yields");
        }
        finally
        {
            window.Close();
            await Ui.Expect(() => !Ui.Windows.OfType<SettingsWindow>().Any(), "Settings did not close");
            await yields.SaveAsync(yields.Choice with { Source = YieldSource.Max });
        }
    }
}
