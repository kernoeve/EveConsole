using System.Diagnostics;
using Avalonia.Controls;
using EveConsole.Services;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  The per-item pages, opened the way every link in the app opens them (EntityNavigator): a
//  system, an item, a pilot, a corporation, an alliance, an NPC corporation and faction, a
//  killmail, the battle around it, a contract, a structure, a notification, a region. Each must
//  land on its tool showing that thing, and is then walked like a tool (Exercise.cs).
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    private sealed record Page(string Name, string ToolId, Action Open, Func<object, bool> Shows);

    public static async Task PagesAsync()
    {
        var nav = EntityNavigator.Instance;
        var w = W;
        Page[] pages =
        [
            new("system Sys-Alpha", "universe", () => nav.System(FakeWorld.SysAlpha),
                vm => vm is MapToolViewModel m && m.SelectedTab is SystemTabViewModel s && s.Page.Name == "Sys-Alpha"),
            new("system Sys-Bravo", "universe", () => nav.System(FakeWorld.SysBravo),
                vm => vm is MapToolViewModel m && m.SelectedTab is SystemTabViewModel s && s.Page.Name == "Sys-Bravo"),
            new("region Reg-Alpha", "universe", () => nav.Region(FakeWorld.Region), vm => vm is MapToolViewModel),
            new("item Test Component", "items", () => nav.Item(FakeWorld.Part),
                vm => vm is ItemBrowserViewModel i && i.SelectedItem?.TypeId == FakeWorld.Part),
            new("item Testhull", "items", () => nav.Item(FakeWorld.Hull),
                vm => vm is ItemBrowserViewModel i && i.SelectedItem?.TypeId == FakeWorld.Hull),
            new("pilot Alpha", "player_entities", () => nav.Entity(EntityKind.Pilot, FakeWorld.AlphaId), vm => vm is PlayerEntitiesViewModel),
            new("corporation", "player_entities", () => nav.Entity(EntityKind.PlayerCorp, FakeWorld.CorpId), vm => vm is PlayerEntitiesViewModel),
            new("alliance", "player_entities", () => nav.Entity(EntityKind.Alliance, FakeWorld.AllianceId), vm => vm is PlayerEntitiesViewModel),
            new("NPC corporation", "npc_entities", () => nav.Entity(EntityKind.NpcCorp, FakeWorld.NpcCorp), vm => vm is NpcEntitiesViewModel),
            new("faction", "npc_entities", () => nav.Entity(EntityKind.Faction, FakeWorld.Faction), vm => vm is NpcEntitiesViewModel),
            new("killmail", "killmails", () => nav.Killmail(w.Kill.KillmailId),
                vm => vm is KillmailBrowserViewModel k && k.SelectedKillmail?.KillMailId == w.Kill.KillmailId),
            new("battle around the kill", "battle_report", () => nav.BattleReport(w.Kill.KillmailId),
                vm => vm is BattleReportViewModel b && b.Selected is not null),
            new("contract", "contracts", () => nav.Contract(w.Alpha.Contracts[0].ContractId),
                vm => vm is ContractsViewModel c && c.Owned.SelectedRow?.ContractId == w.Alpha.Contracts[0].ContractId),
            new("structure", "structure_browser", () => nav.Structure(FakeWorld.Citadel), vm => vm is StructureBrowserViewModel),
            new("notification", "notifications", () => nav.Notification(w.Alpha.Notifications[0].NotificationId),
                vm => vm is NotificationsViewModel n && n.SelectedRow?.NotificationId == w.Alpha.Notifications[0].NotificationId),
        ];

        Console.WriteLine();
        Console.WriteLine($"pages        {pages.Length} per-item pages");
        foreach (var page in pages)
        {
            Check.Where = $"page {page.Name}";
            var clock = Stopwatch.StartNew();
            var checksBefore = Check.Count;
            var failuresBefore = Check.Failures.Count;
            var tally = "";
            try
            {
                await AppLog.MarkAsync();
                page.Open();
                var tab = await TabAsync(page.ToolId);
                if (tab is not null)
                {
                    if (await Ui.Expect(() => page.Shows(tab.ViewModel), $"'{page.Name}' did not land on it in {page.ToolId}", 30))
                    {
                        await Ui.UntilNotBusy(tab.ViewModel, 15);
                        await Ui.Settle(300);
                        var (window, view) = Ui.ViewOf(tab.ViewModel);
                        if (view is not null)
                        {
                            tally = (await Exercise.ViewAsync(view, tab.ViewModel, TimeSpan.FromSeconds(8))).ToString();
                            if (window is not null) Ui.Shot(window, $"page-{page.Name}");
                        }
                    }
                }
                await AppLog.ExpectNoneAsync($"page {page.Name}");
            }
            catch (Exception ex)
            {
                Check.Fail($"threw: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            }
            await CloseExtraWindowsAsync();
            Ui.CloseTool(page.ToolId);
            await Ui.Settle(60);
            await AppLog.ExpectNoneAsync($"closing {page.ToolId}");
            var bad = Check.Failures.Count - failuresBefore;
            Console.WriteLine($"  {page.Name,-24} {Check.Count - checksBefore,3} checks  {(bad == 0 ? "ok" : $"{bad} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s  {tally}");
        }
    }

    /// <summary>The tab a link opened, its view drawn.</summary>
    private static async Task<ToolTab?> TabAsync(string toolId)
    {
        ToolTab? Tab() => Ui.Vm.AllTabs.FirstOrDefault(t => t.Id == toolId);
        if (!await Ui.Expect(() => Tab() is { } t && Ui.ViewOf(t.ViewModel).View is not null, $"no '{toolId}' tab was opened", 15)) return null;
        return Tab();
    }
}
