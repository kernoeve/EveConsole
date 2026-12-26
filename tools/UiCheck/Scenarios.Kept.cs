using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.Extensions.DependencyInjection;

// ── Coming back to a tab ─────────────────────────────────────────────────────
// Guards a tab's view being its own for as long as it is open: every tool is left and come back to
// and must be the same view, one closed and opened again must not be; and one list, filtered,
// sorted, scrolled, with a row chosen and a column widened, must be all of that afterwards, in its
// own window too.
static partial class Scenarios
{
    // The notification-area icon: one that is not the application's never reaches the screen, and nothing says so.
    private static Task TrayIconShown()
    {
        var tray = Ui.Services.GetRequiredService<TrayIconController>();
        int Icons() => TrayIcon.GetIcons(Application.Current!)?.Count(i => i is { IsVisible: true, Icon: not null, Menu: not null }) ?? 0;
        var before = tray.IsVisible;

        tray.Show();
        Check.Equal(1, Icons(), "the application's tray icons once it is shown");
        tray.Hide();
        Check.Equal(0, Icons(), "and once it is hidden");
        tray.Show();
        Check.Equal(1, Icons(), "and shown again");

        if (!before) tray.Hide();
        return Task.CompletedTask;
    }

    private static async Task TabsKept()
    {
        await TabsTidyAsync();
        var overview = TabOf("overview")!;

        foreach (var id in Ui.Vm.NavGroups.SelectMany(g => g.Items).Select(i => i.ToolId).Where(i => i != "overview").ToList())
        {
            Ui.Vm.OpenTool(id);
            if (Ui.Vm.SelectedTab is not { } tab || tab == overview) continue;   // One that opens a window, not a tab.
            await Ui.Until(() => Ui.ViewOf(tab.ViewModel).View is not null);
            await Ui.UntilNotBusy(tab.ViewModel);
            var before = Ui.ViewOf(tab.ViewModel).View;
            Ui.Vm.Show(overview);
            await Ui.Settle(40);
            Check.That(before is not null && !before.IsAttachedToVisualTree() && ReferenceEquals(before.DataContext, tab.ViewModel), $"{id}: what is not showing is still on screen, or has let go of its tool");
            Ui.Vm.Show(tab);
            await Ui.Settle(40);
            Check.That(before is not null && ReferenceEquals(before, Ui.ViewOf(tab.ViewModel).View), $"{id}: the tab was made again when it was come back to");
            Ui.Vm.CloseTab(tab);
            await Ui.Settle(20);
            Check.That(before?.DataContext is null, $"{id}: a closed tab's view kept its tool");
        }

        await TabsTidyAsync();
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            for (var n = 0; n < 200; n++)
                db.EsiIndustryJobs.Add(new IndustryJob
                {
                    JobId = 880_000 + n, OwnerId = 95_000_777, OwnerType = "character", InstallerId = 95_000_777, ActivityId = 1, BlueprintTypeId = 34, ProductTypeId = 34,
                    Runs = n + 1, LicensedRuns = 1, Status = n % 2 == 0 ? "active" : "delivered", Cost = 1000 + n, Duration = 86_400,
                    StartDate = DateTimeOffset.UtcNow.AddDays(-1), EndDate = DateTimeOffset.UtcNow.AddDays(2 + n),
                });
            await db.SaveChangesAsync();
        }

        var (window, view, vmObj) = await Ui.OpenTool("industry");
        if (view is null || window is null || vmObj is not IndustryBrowserViewModel vm) { Check.Fail("Industry Jobs did not open"); return; }
        var jobs = TabOf("industry")!;
        await Ui.Expect(() => vm.Rows.Count >= 100, $"{vm.Rows.Count} job(s) listed, not the 100 active ones");
        var status = Ui.Named<ComboBox>(view, "StatusPicker")!;
        await Ui.Select(status, status.Items.OfType<Choice<string>>().First(c => c.Value == "All Statuses"));
        await Ui.Click(Ui.All<Button>(view).First(b => b.IsEffectivelyVisible && b.Content as string == EveConsole.Localization.IndustryText.Apply), "Apply");
        await Ui.Expect(() => vm.Rows.Count >= 200, $"{vm.Rows.Count} job(s) of every status, not 200");
        var grid = Ui.Named<DataGrid>(view, "JobsGrid")!;
        var row  = vm.Rows[120];
        grid.ScrollIntoView(row, null);
        vm.SelectedRow = row;
        var column = grid.Columns.First(c => c.IsVisible && c.ActualWidth > 0);
        column.Width = new DataGridLength(233);
        await Ui.Settle();
        var bar = Ui.All<ScrollBar>(grid).First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
        var at  = bar.Value;
        Check.That(at > 0, "the list did not scroll");

        async Task Same(string when)
        {
            await Ui.Settle(200);
            Check.That(ReferenceEquals(Ui.ViewOf(vm).View, view), $"{when}: another view");
            Check.Equal("All Statuses", (status.SelectedItem as Choice<string>)?.Value, $"{when}: the filter");
            Check.Equal(200, vm.Rows.Count(r => r["Job Id"].StartsWith("880", StringComparison.Ordinal)), $"{when}: the jobs listed");
            Check.That(ReferenceEquals(vm.SelectedRow, row), $"{when}: the row chosen is not");
            Check.Equal(233.0, column.ActualWidth, $"{when}: the column's width");
            var now = Ui.All<ScrollBar>(grid).First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical).Value;
            Check.That(Math.Abs(now - at) < 2, $"{when}: scrolled to {now:0}, not {at:0}");
        }

        Ui.Vm.Show(overview);
        await Ui.Settle(200);
        Ui.Vm.Show(jobs);
        await Same("back from the Overview");
        Ui.Shot(window, "scenario-tabs-kept");

        // Read again, as after a longer time away: one job delivered, one gone, one new, and the rest untouched.
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var job = (int n) => db.EsiIndustryJobs.Single(j => j.JobId == 880_000 + n);
            job(0).Status = "delivered";
            db.EsiIndustryJobs.Remove(job(1));
            var last = job(2);
            db.EsiIndustryJobs.Add(new IndustryJob
            {
                JobId = 880_900, OwnerId = last.OwnerId, OwnerType = last.OwnerType, InstallerId = last.InstallerId, ActivityId = 1, BlueprintTypeId = 34, ProductTypeId = 34,
                Runs = 7, LicensedRuns = 1, Status = "active", Cost = 1, Duration = 86_400, StartDate = DateTimeOffset.UtcNow, EndDate = DateTimeOffset.UtcNow.AddDays(1),
            });
            await db.SaveChangesAsync();
        }
        string StatusOf(int id) => vm.Rows.FirstOrDefault(r => r["Job Id"] == id.ToString(System.Globalization.CultureInfo.InvariantCulture))?["Status"] ?? "not listed";
        var listed = vm.Rows;
        await vm.ReloadAsync();
        await Ui.Expect(() => StatusOf(880_900) != "not listed", "a new job is not listed after reading again");
        Check.That(ReferenceEquals(listed, vm.Rows) && StatusOf(880_001) == "not listed" && StatusOf(880_000) == StatusOf(880_003), $"read again: {StatusOf(880_000)}, {StatusOf(880_001)}");
        // The new line came in above, so what was in sight is one line further down.
        var line = Ui.All<DataGridRow>(grid).First(r => r.IsVisible).Bounds.Height;
        Check.That(Math.Abs(bar.Value - at) <= line + 2, $"read again: scrolled from {at:0} to {bar.Value:0}");
        at = bar.Value;
        await Same("read again");
        Ui.Vm.MoveTab(jobs, Ui.Vm.RightPane);
        await Same("on the right side");
        await TabsTidyAsync();
        await ChartKept(overview);
        await TabsTidyAsync();
    }

    /// <summary>A chart let go of the tree has to be drawn again when it is back, by itself.</summary>
    private static async Task ChartKept(ToolTab overview)
    {
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            for (var day = 1; day <= 60; day++)
                db.NetWorthSnapshots.Add(new NetWorthSnapshot
                {
                    OwnerId = 95_000_777, OwnerType = "character", Date = DateTime.UtcNow.AddDays(-day).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    AssetValue = 1e9 * (70 - day), WalletBalance = 2e9, Total = 1e9 * (72 - day), ComputedAt = DateTimeOffset.UtcNow,
                });
            await db.SaveChangesAsync();
        }
        var (window, view, vmObj) = await Ui.OpenTool("net_worth");
        if (view is null || window is null || vmObj is not NetWorthViewModel vm) { Check.Fail("Net Worth did not open"); return; }
        await Ui.Expect(() => vm is { IsLoading: false, IsEmpty: false }, "Net Worth has no history");
        var chart = Ui.Find<LiveChartsCore.SkiaSharpView.Avalonia.CartesianChart>(view)!;
        await Ui.Settle(800);
        var from  = chart.TranslatePoint(default, window)!.Value;
        var area  = new Avalonia.PixelRect((int)from.X, (int)from.Y, (int)chart.Bounds.Width, (int)chart.Bounds.Height);
        var drawn = Ui.Brightness(window, area);
        var tab   = TabOf("net_worth")!;
        Ui.Vm.Show(overview);
        await Ui.Settle(300);
        Ui.Vm.Show(tab);
        await Ui.Settle(800);
        Ui.Shot(window, "scenario-tabs-kept-chart");
        var again = Ui.Brightness(window, area);
        Check.That(Math.Abs(again - drawn) < 0.5, $"the chart is not drawn as it was: {again:0.0} for {drawn:0.0}");
    }
}
