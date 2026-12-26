using Avalonia.Controls;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;

// ── Assets: filters saved under a name ───────────────────────────────────────
// Guards saving the filter rows on screen, picking a saved filter, and the changes shown, updated,
// renamed and deleted; that what is stored names columns and comparisons without the interface's
// words; and that a row this version has no column for is said to be left out, never passed over.
static partial class Scenarios
{
    private static async Task AssetsSavedFilters()
    {
        var store = Ui.Services.GetRequiredService<SavedFilterStore>();
        foreach (var f in await store.ListAsync("assets")) await store.DeleteAsync(f.Id);
        await store.SaveAsync(null, "assets", "From another version",
            [new SavedFilterRow("Region Name", "=", "Harness Region"), new SavedFilterRow("Gone Column", ">", "5")]);

        var (window, view, found) = await Ui.OpenTool("assets");
        if (found is not AssetBrowserViewModel vm || view is not AssetBrowserView || window is null) { Check.Fail("Assets did not open"); return; }
        // Saved by another PC while this one had Assets open: opening the list finds it.
        var picker = Ui.Named<ComboBox>(view, "SavedFilterPicker")!;
        picker.IsDropDownOpen = true;
        await Ui.Expect(() => vm.Saved.Filters.Count == 1, "the filter saved elsewhere is not offered");
        picker.IsDropDownOpen = false;

        List<TextBox> Values() => [.. Ui.All<TextBox>(view).Where(t => t.IsEffectivelyVisible && t.PlaceholderText == AssetsText.HintValue)];

        // Type a filter and save it: the box is filled, the name typed, Save as new pressed.
        await Ui.Type(Values()[0], "harness widget");
        vm.Saved.Name = "Widgets";
        vm.Saved.SaveNewCommand.Execute().Subscribe();
        await Ui.Expect(() => vm.Saved.Selected?.Name == "Widgets" && vm.Saved.Filters.Count == 2, $"Save as new did not save: {vm.Saved.Notice}");
        Check.That(!vm.Saved.IsChanged, "a filter just saved counts as changed");
        var kept = (await store.ListAsync("assets")).Single(f => f.Name == "Widgets").Rows;
        Check.Equal("Type Name LIKE harness widget", string.Join("|", kept.Select(r => $"{r.Column} {r.Op} {r.Value}")), "what is stored");
        Ui.Shot(window, "scenario-assets-saved-filter");

        // The same name again is refused, whatever its case.
        vm.Saved.Name = "widgets";
        vm.Saved.SaveNewCommand.Execute().Subscribe();
        await Ui.Expect(() => vm.Saved.HasNotice, "a second filter of the same name was not refused");
        Check.Equal(2, vm.Saved.Filters.Count, "filters after the refusal");

        // Another value, applied: the change is shown, and saving it takes the mark away.
        await Ui.Type(Values()[0], "gizmo", pressEnter: true);
        await Ui.Expect(() => vm.Saved.IsChanged, "a changed filter is not marked");
        await Ui.Click(Ui.Named<Button>(view, "UpdateSavedFilterButton"), "Save changes");
        await Ui.Expect(() => !vm.Saved.IsChanged, "Save changes left the filter marked as changed");
        Check.Equal("gizmo", (await store.ListAsync("assets")).Single(f => f.Name == "Widgets").Rows.Single().Value, "the value after Save changes");

        // Picking the other one puts its row in place, and says what this version cannot use.
        await Ui.Select(Ui.Named<ComboBox>(view, "SavedFilterPicker")!, vm.Saved.Filters.Single(f => f.Name == "From another version"));
        await Ui.Expect(() => Values() is [{ Text: "Harness Region" }], $"picking a saved filter shows {string.Join("|", Values().Select(v => v.Text))}");
        await Ui.Expect(() => vm.Saved.Notice.Contains("Gone Column", StringComparison.Ordinal), "the row left out is not said");
        Check.That(vm.Saved.IsChanged, "a filter opened without one of its rows counts as unchanged");

        await Ui.Select(Ui.Named<ComboBox>(view, "SavedFilterPicker")!, vm.Saved.Filters.Single(f => f.Name == "Widgets"));
        await Ui.Expect(() => Values() is [{ Text: "gizmo" }], "going back to the first filter did not show its row");

        vm.Saved.Name = "Gizmos";
        vm.Saved.RenameCommand.Execute().Subscribe();
        await Ui.Expect(() => vm.Saved.Selected?.Name == "Gizmos" && vm.Saved.Filters.All(f => f.Name != "Widgets"), "Rename did not rename");

        // Clearing the rows forgets which was in use, and deletes nothing.
        await Ui.Click(Ui.ButtonWithText(view, AssetsText.Clear), "Clear");
        await Ui.Expect(() => vm.Saved.Selected is null && Values() is [{ Text: null or "" }], "Clear left the saved filter in use");
        Check.Equal(2, vm.Saved.Filters.Count, "filters after Clear");

        // Deleting asks first, and a no keeps it.
        await Ui.Select(Ui.Named<ComboBox>(view, "SavedFilterPicker")!, vm.Saved.Filters.Single(f => f.Name == "Gizmos"));
        var answer = false;
        vm.Saved.ConfirmDelete = _ => Task.FromResult(answer);
        vm.Saved.DeleteCommand.Execute().Subscribe();
        await Ui.Settle();
        Check.Equal(2, vm.Saved.Filters.Count, "filters after a no");
        answer = true;
        vm.Saved.DeleteCommand.Execute().Subscribe();
        await Ui.Expect(() => vm.Saved.Filters.Count == 1 && vm.Saved.Selected is null, "Delete did not delete");

        foreach (var f in await store.ListAsync("assets")) await store.DeleteAsync(f.Id);
        Ui.CloseTool("assets");
    }
}
