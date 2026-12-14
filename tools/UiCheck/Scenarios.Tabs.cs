using EveConsole.Services.ClientLayouts;
using EveConsole.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  Scenarios: tabs, windows of tabs, copies, and Tool Containers, on the main window's own view
//  model: what goes where when a tool is opened, moved, taken out, copied, closed, or asked for
//  from a panel's menu.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Scenarios
{
    private static string TitleOf(string toolId) =>
        Ui.Vm.NavGroups.SelectMany(g => g.Items).First(i => i.ToolId == toolId).Title;

    private static ToolTab? TabOf(string id) => Ui.Vm.AllTabs.FirstOrDefault(t => t.Id == id);

    private static bool NavOpen(string toolId) =>
        Ui.Vm.NavGroups.SelectMany(g => g.Items).First(i => i.ToolId == toolId).IsOpen;

    /// <summary>Back to the main window holding the Overview alone.</summary>
    private static async Task TabsTidyAsync()
    {
        var vm = Ui.Vm;
        foreach (var ws in vm.Hosts.ToList()) vm.CloseWorkspace(ws);
        foreach (var tab in vm.AllTabs.Where(t => t.Id != "overview").ToList()) vm.CloseTab(tab);
        await Ui.Settle(200);
    }

    // Guards where tabs go: taken out into a window of their own and back, moved between the
    // main window's two sides, the Overview kept in the main window, a window of tabs closed with
    // its tools; copies of a tool numbered, and a tool that has none moved rather than copied.
    private static async Task TabsAndWindows()
    {
        var vm = Ui.Vm;
        await TabsTidyAsync();
        var shown = new List<TabWorkspace>();
        vm.ShowWorkspaceRequested += shown.Add;
        try
        {
            var overview = TabOf("overview");
            Check.That(overview is not null && vm.Main.Contains(overview), "the Overview is not in the main window");

            vm.OpenTool("contracts");
            vm.OpenTool("wallet");
            await Ui.Settle();
            var contracts = TabOf("contracts")!;
            var wallet = TabOf("wallet")!;
            Check.That(vm.Main.Contains(contracts) && vm.Main.Contains(wallet), "opened tools are not in the main window");
            Check.Equal(wallet, vm.SelectedTab, "the tool opened last is not the one shown");
            Check.That(NavOpen("contracts"), "the navigation does not mark Contracts open");

            // Taken out, and back onto the main window's right side.
            var window = vm.DetachTab(contracts);
            Check.That(window is { IsFloating: true } && vm.Hosts.Contains(window) && window.Contains(contracts) && !vm.Main.Contains(contracts),
                "Contracts did not go to a window of its own");
            Check.That(vm.DetachTab(overview!) is null && vm.Main.Contains(overview!), "the Overview left the main window");
            vm.MoveTab(contracts, vm.RightPane);
            Check.That(vm.RightPane.Tabs.Contains(contracts) && vm.IsSplit, "Contracts did not move to the main window's right side");
            Check.That(window is null || !vm.Hosts.Contains(window), "the emptied window of tabs stayed");
            vm.MoveTab(contracts, vm.LeftPane, 0);
            Check.That(vm.LeftPane.Tabs.FirstOrDefault() == contracts && !vm.IsSplit, "Contracts did not move to the front of the left side");

            // The Overview goes nowhere but the main window; a window closed takes its tools with it.
            var other = vm.DetachTab(wallet)!;
            vm.MoveTab(overview!, other.LeftPane);
            Check.That(vm.Main.Contains(overview!), "the Overview moved out of the main window");
            vm.MoveTab(contracts, other.LeftPane);
            Check.That(other.Contains(contracts) && other.OpenTabs.Count() == 2, "Contracts did not join the other window");
            vm.Show(contracts);
            Check.That(other.SelectedTab == contracts && shown.Contains(other), "showing a tab in another window did not bring that window forward");
            vm.CloseWorkspace(vm.Main);
            Check.That(vm.Main.Contains(overview!), "closing the main window as a window of tabs closed its tabs");
            vm.CloseWorkspace(other);
            Check.That(TabOf("contracts") is null && TabOf("wallet") is null && !vm.Hosts.Contains(other), "closing a window left its tools open");
            Check.That(!NavOpen("contracts") && !NavOpen("wallet"), "the navigation still marks closed tools open");

            // Copies: numbered, in the window used last, or one of their own.
            Check.That(vm.CanCopy("contracts") && vm.CanCopy("overview") && !vm.CanCopy("background"), "which tools can be copied is wrong");
            var first = vm.OpenCopy("contracts");
            Check.That(first is { IsCopy: false, Id: "contracts" }, "a copy of a tool not open yet was not the tool itself");
            var copy = vm.OpenCopy("contracts");
            Check.That(copy is { IsCopy: true } && copy.Title == TitleOf("contracts") + " 2" && vm.Main.Contains(copy), $"the copy is not 'Contracts 2' in the main window ({copy?.Title})");
            var copy3 = vm.OpenCopy("contracts", ownWindow: true);
            Check.That(copy3 is { Title: var t3 } && t3 == TitleOf("contracts") + " 3" && vm.WorkspaceOf(copy3) is { IsFloating: true }, "the third copy is not in a window of its own");
            vm.CloseTab(copy!);
            var again = vm.OpenCopy("contracts");
            Check.Equal(TitleOf("contracts") + " 2", again?.Title, "a closed copy's number is not used again");
            var overviewCopy = vm.OpenCopy("overview");
            Check.That(overviewCopy is { IsCopy: true } && overviewCopy.ViewModel != overview!.ViewModel, "another Overview is not one of its own");

            // One that has no copies moves where the copy would have gone.
            vm.OpenTool("background");
            await Ui.Settle();
            var background = TabOf("background");
            if (background is not null)
            {
                var moved = vm.OpenCopy("background", ownWindow: true);
                Check.That(moved == background && vm.WorkspaceOf(background) is { IsFloating: true }, "a tool with no copies did not move to a window of its own");
            }

            // With the main window hidden, a new tool goes to another window of tabs.
            var floating = vm.WorkspaceOf(copy3!)!;
            vm.IsMainHidden = true;
            Check.That(vm.LastUsedWorkspace != vm.Main, "the hidden main window still takes new tools");
            vm.OpenTool("income_expense");
            await Ui.Settle();
            Check.That(TabOf("income_expense") is { } incomeExpense && !vm.Main.Contains(incomeExpense), "a tool opened with the main window hidden went into it");
            vm.IsMainHidden = false;
            vm.LastUsedWorkspace = floating;
            Check.Equal(floating, vm.LastUsedWorkspace, "the window worked in last");
            vm.LastUsedWorkspace = null;
            Check.Equal(floating, vm.LastUsedWorkspace, "nothing set is no choice");
        }
        finally
        {
            vm.ShowWorkspaceRequested -= shown.Add;
            vm.IsMainHidden = false;
            await TabsTidyAsync();
        }
    }

    // Guards the Tool Containers a layout's panels hold: made with their starting tools, an
    // Overview of their own, a tool pinned; a menu opening tools in one, in the window used last
    // or a window of their own; a hidden panel's tools going elsewhere and coming back; a container
    // closed with its tools when its panel goes, kept when the panel is only built again.
    private static async Task ToolContainers()
    {
        var vm = Ui.Vm;
        await TabsTidyAsync();
        try
        {
            vm.OpenTool("net_worth");
            await Ui.Settle();
            var netWorth = TabOf("net_worth")!;
            var options = new ControlOptions
            {
                ContainerTabs = true,
                ContainerTools =
                [
                    new ContainerTool { ToolId = "overview" },
                    new ContainerTool { ToolId = "net_worth", CanClose = false },
                    new ContainerTool { ToolId = "contracts" },
                    new ContainerTool { ToolId = "jabber" },
                ],
            };
            var ws = vm.ClaimContainer("HARNESS-MONITOR", "harness-control", options);
            await Ui.Settle();
            Check.That(vm.Containers.Contains(ws) && ws.IsContainer && ws.ShowsTabs, "the container of tabs was not made");
            var own = ws.OpenTabs.FirstOrDefault(t => t.ToolId == "overview");
            Check.That(own is { IsCopy: true } && ws.SelectedTab == own && vm.Main.Contains(TabOf("overview")!), "the container has no Overview of its own, first");
            Check.That(ws.Contains(netWorth) && netWorth.PinnedIn == ws && !netWorth.CanClose, "Net Worth did not move into the container, pinned");
            Check.That(TabOf("contracts") is { } contracts && ws.Contains(contracts), "Contracts did not open in the container");
            Check.That(ws.OpenTabs.All(t => t.ToolId != "jabber"), "a tool that opens elsewhere went into the container");
            Check.That(!TabWorkspace.CanMove(netWorth, ws, vm.Main) && vm.DetachTab(netWorth) is null, "a pinned tab can leave its container");
            Check.That(vm.ContainerToolChoices.All(i => i.ToolId is not ("jump_planner" or "route_planner" or "jabber" or "mumble")), "tools that open elsewhere are offered to containers");

            // Built again with the same tools: the same container.
            Check.Equal(ws, vm.ClaimContainer("HARNESS-MONITOR", "harness-control", options), "a panel built again did not get its container back");
            vm.ReleaseContainer(ws);
            await Ui.Settle(300);
            Check.That(vm.Containers.Contains(ws), "the container closed while still claimed");

            // A menu: into the container, the window used last, a window of its own; copies.
            vm.OpenTool("wallet");
            await Ui.Settle();
            vm.OpenToolAt("wallet", "harness-control", "HARNESS-MONITOR");
            Check.That(TabOf("wallet") is { } wallet && ws.Contains(wallet) && ws.SelectedTab == wallet, "the menu did not move Wallet into the container");
            vm.OpenToolAt("characters", "harness-control", "OTHER-MONITOR");
            await Ui.Settle();
            Check.That(TabOf("characters") is { } chars && ws.Contains(chars), "the menu on another monitor did not find the container by its control");
            vm.OpenToolAt("characters", ToolTargets.NewWindow, null);
            Check.That(TabOf("characters") is { } c2 && vm.WorkspaceOf(c2) is { IsFloating: true }, "the menu did not take Characters out to a window of its own");
            vm.OpenToolAt("assets", ToolTargets.NewWindow, null);
            await Ui.Settle();
            Check.That(TabOf("assets") is { } assets && vm.WorkspaceOf(assets) is { IsFloating: true }, "the menu did not open Assets in a window of its own");
            vm.LastUsedWorkspace = ws;
            vm.OpenToolAt("assets", ToolTargets.LastUsed, null);
            Check.That(TabOf("assets") is { } a2 && ws.Contains(a2), "the menu did not bring Assets to the window used last");
            vm.OpenToolAt("assets", ToolTargets.LastUsed, null, copy: true);
            Check.That(ws.OpenTabs.Count(t => t.ToolId == "assets") == 2, "Shift on the menu did not open another Assets there");
            vm.OpenToolAt("assets", ToolTargets.NewWindow, null, copy: true);
            Check.That(vm.AllTabs.Count(t => t.ToolId == "assets") == 3, "Shift on the menu did not open another Assets in a window of its own");
            vm.OpenToolAt("market_viewer", "no-such-control", null);
            await Ui.Settle();
            Check.That(TabOf("market_viewer") is { } mv && ws.Contains(mv), "a container not on screen did not fall back to the window used last");

            // The container's own menu.
            vm.OpenToolInContainer("contracts", ws, copy: false);
            Check.Equal("contracts", ws.SelectedTab?.Id, "the container's menu did not show the Contracts already there");
            vm.OpenToolInContainer("contracts", ws, copy: true);
            Check.That(ws.OpenTabs.Count(t => t.ToolId == "contracts") == 2, "the container's menu did not open another Contracts");
            vm.OpenToolInContainer("jump_planner", ws, copy: false);
            await Ui.Settle();
            Check.That(TabOf("universe") is not null, "the jump planner did not open in the map");

            // Hidden: a tool asked for leaves it; shown again, it comes back, pinned as it was.
            vm.SetContainerShown(ws, shown: false);
            Check.That(ws.IsHidden && vm.LastUsedWorkspace != ws, "a hidden container still takes tools");
            vm.Show(netWorth);
            Check.That(!ws.Contains(netWorth) && vm.WorkspaceOf(netWorth) is { IsHidden: false } && netWorth.PinnedIn is null, "Net Worth stayed in the hidden container");
            vm.SetContainerShown(ws, shown: false);
            vm.SetContainerShown(ws, shown: true);
            Check.That(!ws.IsHidden && ws.Contains(netWorth) && netWorth.PinnedIn == ws, "Net Worth did not come back to its container, pinned");
            vm.OpenToolAt("net_worth", ToolTargets.NewWindow, null);
            Check.That(ws.Contains(netWorth), "a pinned tool left its container for a window of its own");
            vm.ShowTool("net_worth");
            vm.BringForwardLastOpened();

            // A single-tool container takes no more.
            var single = vm.ClaimContainer("HARNESS-MONITOR", "harness-single", new ControlOptions { ContainerTools = [new ContainerTool { ToolId = "wallet" }] });
            await Ui.Settle();
            Check.That(!single.ShowsTabs && single.OpenTabs.Select(t => t.Id).SequenceEqual(["wallet"]) && !ws.Contains(TabOf("wallet")!), "the single-tool container did not take Wallet");
            vm.OpenToolAt("contracts", "harness-single", "HARNESS-MONITOR");
            Check.That(!single.OpenTabs.Any(t => t.ToolId == "contracts"), "a single-tool container took another tool");

            // Set to hold something else: made again. Its panel gone: closed with its tools.
            options.ContainerTools.RemoveAt(2);
            var remade = vm.ClaimContainer("HARNESS-MONITOR", "harness-control", options);
            Check.That(remade != ws && !vm.Containers.Contains(ws) && vm.Containers.Contains(remade), "a container set to hold other tools was not made again");
            vm.ReleaseContainer(remade);
            vm.ReleaseContainer(single);
            vm.ReleaseContainer(single);
            await Ui.Until(() => !vm.Containers.Contains(remade) && !vm.Containers.Contains(single), 5);
            Check.That(vm.Containers.Count == 0, "containers stayed after their panels went");
            Check.That(TabOf("wallet") is null && !NavOpen("wallet"), "tools stayed open after their containers closed");
        }
        finally
        {
            foreach (var c in vm.Containers.ToList()) { vm.ReleaseContainer(c); vm.ReleaseContainer(c); }
            await Ui.Settle(300);
            await TabsTidyAsync();
        }
    }
}
