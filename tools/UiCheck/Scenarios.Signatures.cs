using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// The Signatures tab of a system's page: a pasted scan listed, a hole's far end typed into its row and kept, and a header
// clicked twice turning the order round.
static partial class Scenarios
{
    private static async Task ScannedSignatures()
    {
        const int system = 31_990_351;
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            db.SdeSolarSystems.Add(new SdeSolarSystem { SolarSystemId = system, Name = "Harness Hole", IsWormhole = true, WormholeClassId = 4, Security = -1 });
            await db.SaveChangesAsync();
        }
        var store = Ui.Services.GetRequiredService<SignatureStore>();
        Ui.CloseTool("universe");
        EntityNavigator.Instance.System(system);
        await Ui.Expect(() => Ui.Vm.AllTabs.Any(t => t is { Id: "universe", ViewModel: MapToolViewModel { SelectedTab: SystemTabViewModel { Page.Name: "Harness Hole" } } }), "the system's page did not open", 30);
        var tool = (MapToolViewModel)Ui.Vm.AllTabs.Single(t => t.Id == "universe").ViewModel!;
        var page = ((SystemTabViewModel)tool.SelectedTab!).Page;
        var (window, view) = Ui.ViewOf(tool);
        if (window is null || view is null) { Check.Fail("the map tool has no view"); return; }

        await Ui.Expect(() => Ui.All<TabItem>(view).Any(t => Equals(t.Header, MapText.TabSignatures)), "no Signatures tab");
        var tab = Ui.All<TabItem>(view).First(t => Equals(t.Header, MapText.TabSignatures));
        tab.IsSelected = true;
        await Ui.Expect(() => Ui.All<SystemSignaturesView>(view).Any(v => v.IsEffectivelyVisible), "the Signatures tab does not show");
        var list = Ui.All<SystemSignaturesView>(view).First(v => v.IsEffectivelyVisible);
        Check.That(Ui.All<TextBlock>(list).Any(t => t.Text == MapText.SigNone && t.IsEffectivelyVisible), "an empty list does not say how to fill it");

        await page.Signatures.PasteAsync("ABC-123\tCosmic Signature\tWormhole\tUnstable Wormhole\t100.0%\t4.2 AU\nDEF-456\tCosmic Signature\t\t\t3.1%\t9 AU\nGHI-789\tCosmic Signature\tGas Site\tMade-up Cloud\t100.0%\t1 AU");
        await page.Signatures.PasteAsync("ABC-123\tCosmic Signature\tWormhole\tUnstable Wormhole\t100.0%\t4.2 AU\nJKL-012\tCosmic Signature\tData Site\tMade-up Archive\t100.0%\t2 AU");
        await Ui.Expect(() => Ui.All<DataGridRow>(list).Count(r => r.IsEffectivelyVisible) == 4, "the four signatures are not listed");

        // The hole's two boxes, left to right; what is typed is stored once the box is left.
        List<TextBox> Boxes() => [.. Ui.All<TextBox>(list).Where(b => b.IsEffectivelyVisible && b.DataContext is SignatureRowVm { Code: "ABC-123" })];
        await Ui.Expect(() => Boxes().Count == 2, "a wormhole's row has no two boxes to type in");
        await Ui.Type(Boxes()[0], "K162");
        await Ui.Type(Boxes()[1], "Harness Reach");
        Ui.All<Button>(list).First().Focus();
        await Ui.Settle();
        var kept = (await store.ListAsync(system)).Single(s => s.Code == "ABC-123");
        Check.Equal("K162 to Harness Reach", $"{kept.WormholeType} to {kept.LeadsTo}", "what was typed for the hole");
        Ui.Shot(window, "scenario-scanned-signatures");

        string Order() => string.Join(' ', Ui.All<DataGridRow>(list).Where(r => r.IsEffectivelyVisible).OrderBy(r => r.Bounds.Y).Select(r => ((SignatureRowVm)r.DataContext!).Code));
        // Pressed where it is drawn, as the mouse would.
        async Task PressIdHeader()
        {
            var header = Ui.GridHeader(Ui.All<DataGrid>(list).First(), MapText.SigColId)!;
            var at = header.TranslatePoint(new Point(20, header.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            await Ui.Settle();
        }
        await PressIdHeader();
        await Ui.Expect(() => Order() == "ABC-123 DEF-456 GHI-789 JKL-012", $"the first click on a header: {Order()}");
        await PressIdHeader();
        await Ui.Expect(() => Order() == "JKL-012 GHI-789 DEF-456 ABC-123", $"the second click on a header: {Order()}");
        await page.Signatures.LoadAsync(system);
        await Ui.Settle();
        Check.Equal("JKL-012 GHI-789 DEF-456 ABC-123", Order(), "the order after a refresh");

        await store.DeleteAsync([.. (await store.ListAsync(system)).Select(s => s.Id)]);
        Ui.CloseTool("universe");
        await using (var db = await Ui.Db.CreateDbContextAsync())
            await db.SdeSolarSystems.Where(s => s.SolarSystemId == system).ExecuteDeleteAsync();
    }
}
