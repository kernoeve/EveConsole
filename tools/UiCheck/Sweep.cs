using System.Diagnostics;
using Avalonia.Controls;

// ─────────────────────────────────────────────────────────────────────────────
//  The sweep: every tool, opened on an empty database.
//
//  Guards the start-up of every view and view model in the app: a tool whose view throws while
//  it is built, whose first load logs an error, or whose tab shows the wrong thing (or nothing)
//  fails here before anybody opens it by hand. Every tool on the navigation is taken from the
//  app itself, so a new one is swept without being listed; the few reached from elsewhere (the
//  alarm light, the scheduler button, the chat icon, the sale listings) are listed below.
// ─────────────────────────────────────────────────────────────────────────────

static class Sweep
{
    /// <summary>Tools not on the navigation, opened from buttons or other tools.</summary>
    private static readonly string[] OffNav =
        ["overview", "alarms", "scheduler", "group_chat", "sale_list_build", "sale_list_market", "jump_planner", "route_planner"];

    /// <summary>The view model each tool is expected to show. A tool not listed is still swept and
    /// checked against the view model its tab holds; this says it is the RIGHT one.</summary>
    private static readonly Dictionary<string, string> Expected = new()
    {
        ["overview"] = "OverviewViewModel",          ["characters"] = "CharacterViewerViewModel",
        ["assets"] = "AssetBrowserViewModel",        ["items"] = "ItemBrowserViewModel",
        ["industry"] = "IndustryBrowserViewModel",   ["indy_parks"] = "IndyParksViewModel",
        ["system_index"] = "SystemIndexViewModel",   ["prod_calc"] = "ProductionCalculatorViewModel",
        ["fitting"] = "FittingViewModel",            ["price_overrides"] = "PriceOverrideViewModel",
        ["structure_browser"] = "StructureBrowserViewModel", ["planetary_industry"] = "PlanetaryIndustryViewModel",
        ["universe"] = "MapToolViewModel",           ["jump_planner"] = "MapToolViewModel", ["route_planner"] = "MapToolViewModel",
        ["intel"] = "IntelViewModel",            ["alarms"] = "AlarmsViewModel",
        ["scheduler"] = "SchedulerViewModel",        ["trade"] = "TradeOpportunitiesViewModel",
        ["industry_opps"] = "IndustryOpportunitiesViewModel", ["market_levels"] = "MarketLevelViewModel",
        ["inv_levels"] = "InvLevelViewModel",        ["sale_posting"] = "SalePostingViewModel",
        ["stores"] = "StoresViewModel",              ["net_worth"] = "NetWorthViewModel",
        ["income_expense"] = "IncomeExpenseToolViewModel", ["wallet"] = "WalletViewModel",
        ["contracts"] = "ContractsViewModel",        ["market_viewer"] = "MarketViewerViewModel",
        ["sales_tracker"] = "SalesTrackerViewModel", ["sale_list_build"] = "SaleListingViewModel",
        ["sale_list_market"] = "SaleListingViewModel", ["order_tracker"] = "OrderTrackerViewModel",
        ["market_orders"] = "MarketOrdersViewModel", ["skill_plans"] = "SkillPlansViewModel",
        ["standing_buy_orders"] = "StandingBuyOrdersViewModel", ["worklist"] = "WorklistViewModel",
        ["lp_market_values"] = "LpMarketValuesViewModel", ["item_valuation"] = "ItemValuationViewModel",
        ["player_entities"] = "PlayerEntitiesViewModel", ["npc_entities"] = "NpcEntitiesViewModel",
        ["corp_activity"] = "CorpActivityViewModel", ["corp_structures"] = "CorpStructuresViewModel",
        ["mercenary_dens"] = "MercenaryDensViewModel", ["client_layouts"] = "ClientLayoutsViewModel",
        ["killmails"] = "KillmailBrowserViewModel",  ["battle_report"] = "BattleReportViewModel",
        ["community"] = "CommunityViewModel",        ["articles"] = "ArticlesViewModel",
        ["web_page"] = "WebPageViewModel",
        ["eve_mail"] = "EveMailViewModel",           ["messages"] = "MessagesViewModel",
        ["group_chat"] = "GroupChatViewModel",       ["notifications"] = "NotificationsViewModel",
        ["background"] = "ApiActivityViewModel", ["data"] = "EsiExplorerViewModel",
        ["error_log"] = "ErrorLogViewModel",         ["ai_usage"] = "AgentUsageViewModel",
        ["game_log"] = "GameLogViewerViewModel",     ["chat_log"] = "ChatLogViewerViewModel",
    };

    public static IReadOnlyList<string> ToolIds =>
        [.. Ui.Vm.NavGroups.SelectMany(g => g.Items).Select(i => i.ToolId).Concat(OffNav).Distinct()];

    public static async Task RunAsync()
    {
        var tools = ToolIds;
        Console.WriteLine();
        Console.WriteLine($"sweep        {tools.Count} tools");
        var n = 0;
        foreach (var id in tools)
        {
            n++;
            Check.Where = $"sweep {id}";
            var clock = Stopwatch.StartNew();
            var failuresBefore = Check.Failures.Count;
            try
            {
                await AppLog.MarkAsync();
                var (window, view, vm) = await Ui.OpenTool(id);

                if (vm is not null && Expected.TryGetValue(id, out var expected))
                    Check.Equal(expected, vm.GetType().Name, "view model behind the tab");
                else if (vm is not null)
                    Check.Note($"no expected view model listed for '{id}' ({vm.GetType().Name}); add it to Sweep.Expected");

                if (view is not null)
                {
                    Check.That(view.IsEffectivelyVisible, $"view {view.GetType().Name} is not visible");
                    Check.That(view.Bounds.Width > 100 && view.Bounds.Height > 100,
                               $"view {view.GetType().Name} has no room ({view.Bounds.Width:0}×{view.Bounds.Height:0})");
                    Check.That(ReferenceEquals(Ui.Vm.SelectedTab?.ViewModel, vm) || window != Ui.Main,
                               "the opened tool is not the selected tab");
                }

                if (window is not null) Ui.Shot(window, $"sweep-{n:00}-{id}");
                await AppLog.ExpectNoneAsync($"opening {id}");

                // Closed again, so the tab strip stays short and closing is exercised too.
                Ui.CloseTool(id);
                await Ui.Settle(60);
                await AppLog.ExpectNoneAsync($"closing {id}");
            }
            catch (Exception ex)
            {
                Check.Fail($"threw: {ex.GetType().Name}: {ex.Message}");
            }
            var bad = Check.Failures.Count - failuresBefore;
            Console.WriteLine($"  {id,-22} {(bad == 0 ? "ok" : $"{bad} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s");
        }
    }
}
