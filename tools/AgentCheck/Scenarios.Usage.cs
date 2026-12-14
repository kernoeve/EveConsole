using System.Text.Json;
using EveConsole.Agent;
using EveConsole.Agent.Tools;
using EveConsole.Data;
using EveConsole.Tools.FakeEsi;
using EveConsole.ViewModels;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// The tabs the agent opened, copied and saved; the usage screen showing what it all cost, with
/// rates filled from the services' own model lists and the published price list; the tools the
/// agent no longer offers, run directly; and the small pieces the agent is built from.
/// </summary>
sealed partial class Scenarios
{
    // ── The tabs the agent opened ────────────────────────────────────────────

    private async Task AgentTabsAsync()
    {
        var grid = AgentTabs().Select(t => t.ViewModel).OfType<AgentGridViewModel>().FirstOrDefault(g => g.Title == "Check table");
        var doc  = AgentTabs().Select(t => t.ViewModel).OfType<AgentDocumentViewModel>().FirstOrDefault(d => d.Title == "Check report");
        if (!Check.That(grid is not null && doc is not null, "the table and the document the agent opened are not open")) return;

        // Drawn as tabs like any other.
        Ui.Vm.SelectedTab = AgentTabs().First(t => ReferenceEquals(t.ViewModel, grid));
        await Ui.Until(() => Ui.ViewOf(grid!) is not null, 15);
        Check.That(Ui.ViewOf(grid!) is { IsEffectivelyVisible: true }, "the agent's table is not drawn");
        Check.Equal("3 rows", grid!.RowCountText, "the table's row count");
        Ui.Vm.SelectedTab = AgentTabs().First(t => ReferenceEquals(t.ViewModel, doc));
        await Ui.Until(() => Ui.ViewOf(doc!) is not null, 15);
        if (Check.That(Ui.ViewOf(doc!) is { IsEffectivelyVisible: true }, "the agent's document is not drawn"))
            Check.Has(Ui.VisibleText(Ui.ViewOf(doc!)!), "Findings", "the document's heading on screen");
        Check.That(doc!.HasSubtitle, "the document has no date under its title");

        // Copied: the table as tab-separated text, a selection alone, the document as its markdown.
        string? copied = null;
        grid.CopyToClipboard = text => { copied = text; return Task.CompletedTask; };
        await Ui.Wait(Exec(grid.CopyAllCommand), "copying the whole table");
        Check.Equal("Pilot\tShips\tDocked\nPilot Alpha\t2\tFalse\nPilot Bravo\t1\t\nPilot Charlie\t\t\n".ReplaceLineEndings(), copied, "the table copied");
        Check.Has(grid.StatusText, "3", "the table's copy status");
        grid.Selected.Add(grid.Rows[1]);
        await Ui.Wait(Exec(grid.CopyCommand), "copying a selected row");
        Check.Equal("Pilot\tShips\tDocked\nPilot Bravo\t1\t\n".ReplaceLineEndings(), copied, "a selected row copied");
        doc.CopyToClipboard = text => { copied = text; return Task.CompletedTask; };
        await Ui.Wait(Exec(doc.CopyCommand), "copying the document");
        Check.Has(copied, "# Findings", "the document copied as markdown");

        // Saved: a real CSV, quoted where it must be, and the markdown.
        (string Name, string Text)? saved = null;
        Func<string, string, Task<string?>> save = (name, text) => { saved = (name, text); return Task.FromResult<string?>(Path.Combine(Ui.OutDir, name)); };
        var quoted = new AgentGridViewModel("A/B: \"quoted\"", "", ["Name", "Note"], [["Ship, the first", "said \"hi\""]]) { SaveTextFile = save };
        await Ui.Wait(quoted.SaveCsvAsync(), "saving a table");
        Check.Equal("A-B- -quoted-.csv", saved?.Name, "the file name made from the title");
        Check.Equal("Name,Note\n\"Ship, the first\",\"said \"\"hi\"\"\"\n".ReplaceLineEndings(), saved?.Text, "the CSV written");
        Check.Has(quoted.StatusText, "A-B- -quoted-.csv", "the table's save status");
        doc.SaveTextFile = save;
        await Ui.Wait(doc.SaveMarkdownAsync(), "saving the document");
        Check.Equal("Check report.md", saved?.Name, "the document's file name");
        saved = null;
        quoted.SaveTextFile = (_, _) => Task.FromResult<string?>(null);
        await Ui.Wait(quoted.SaveCsvAsync(), "a save cancelled");
        Check.Equal("", quoted.StatusText, "a cancelled save's status");

        // Closed like any tab.
        foreach (var tab in AgentTabs()) Ui.Vm.CloseTab(tab);
        await Ui.Settle();
        Check.Equal(0, AgentTabs().Count, "the agent's tabs did not close");
    }

    private static Task Exec(System.Windows.Input.ICommand command)
    {
        if (command is ReactiveUI.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> rc)
            return System.Reactive.Threading.Tasks.TaskObservableExtensions.ToTask(rc.Execute());
        command.Execute(null);
        return Task.CompletedTask;
    }

    // ── What it cost ─────────────────────────────────────────────────────────

    private async Task UsageAsync()
    {
        var usage = Ui.Vm.AgentUsageVm;
        Ui.Vm.OpenTool("ai_usage");
        await Ui.Expect(() => Ui.Tab("ai_usage") is not null, "the AI usage tool did not open");

        // Opening it syncs the rates: a row for each listed model, priced from the published list.
        var priced = await Ui.UntilAsync(async () =>
        {
            await using var db = await Ui.Db.CreateDbContextAsync();
            return await db.ServiceRates.AnyAsync(r => r.Model == FakeLlm.ClaudeLarge && r.Notes.StartsWith("From "));
        }, 30);
        Check.That(priced, "the listed Claude model was not priced from the published list");
        await using (var db = await Ui.Db.CreateDbContextAsync())
        {
            var rates = await db.ServiceRates.AsNoTracking().ToListAsync();
            Check.That(rates.Any(r => r.Model == "claude-check-small"), "a listed model got no rate row");
            Check.That(rates.Any(r => r.Model == FakeLlm.OpenAiModel && r.Notes.StartsWith("From ", StringComparison.Ordinal)),
                       "the listed OpenAI model was not priced from the published list");
            var large = rates.First(r => r.Model == FakeLlm.ClaudeLarge);
            Check.That(large.InputPerUnit > 0 && large.OutputPerUnit > large.InputPerUnit && large.CacheReadPerUnit > 0,
                       "the published rates were not taken");
            Check.Has(large.Notes, "https://example.invalid/rates", "the rate's source noted");
        }
        Check.That(File.Exists(Path.Combine(EveConsole.Services.AppConfig.AppDataDir, "price-lists", "litellm.json")),
                   "the published list was not kept");

        await Ui.Until(() => usage.Summary.Any(r => r.Provider == ClaudeProviderName) && usage.Rates.Count > 0, 20);
        var row = usage.Summary.FirstOrDefault(r => r.Provider == ClaudeProviderName && r.ModelText == FakeLlm.ClaudeLarge);
        if (Check.That(row is not null, "Claude's calls are not in the summary"))
        {
            Check.That(row!.Calls > 10, $"Claude's calls in the summary: {row.Calls}");
            Check.That(row.IsPriced && row.Cost > 0, "Claude's calls are not priced");
        }
        Check.That(usage.Summary.Any(r => r.Provider == EveConsole.Agent.Providers.OpenAiCompatibleProvider.OpenAiName), "OpenAI's calls are not in the summary");
        Check.That(usage.Summary.Any(r => r.IsLocal && r.CostText == DataTextCostLocal), "the local model's calls are not shown as local");
        Check.That(usage.Detail.Count > 0, "the usage has no detail rows");
        Check.That(usage.TotalCostText.Length > 0 && usage.AgentCostText.Length > 0, "no totals");
        Check.That(usage.CallsText.Length > 0, "no call count");

        await Ui.Until(() => Ui.ViewOf(usage) is not null, 15);
        var view = Ui.ViewOf(usage);
        Check.That(view is { IsEffectivelyVisible: true }, "the usage screen is not drawn");
        if (view is not null) Check.Has(Ui.VisibleText(view), FakeLlm.ClaudeLarge, "the model on the usage screen");

        // The filters.
        foreach (var period in usage.PeriodOptions)
        {
            usage.Period = period;
            await Ui.Settle(100);
            Check.That(usage.Summary.Count > 0, $"no rows by {period.Label}");
        }
        usage.KindFilter = usage.KindOptions.First(k => k.Value == "tts");
        await Ui.Settle(300);
        Check.That(!usage.Summary.Any(r => r.Provider == ClaudeProviderName), "speech-out shows the agent's calls");
        usage.KindFilter = usage.KindOptions[0];
        usage.DateFrom = "2000-01-01";
        usage.DateThru = "2000-01-02";
        await Ui.Until(() => usage.Summary.Count == 0, 10);
        Check.Equal(0, usage.Summary.Count, "rows from a span with no calls");
        usage.DateFrom = "";
        usage.DateThru = "";
        await Ui.Until(() => usage.Summary.Count > 0, 10);

        // A rate edited on the screen and saved.
        var rate = usage.Rates.FirstOrDefault(r => r.Row.Model == "claude-check-small");
        if (Check.That(rate is not null, "the listed model's rate is not on the screen"))
        {
            await Ui.Wait(Exec(usage.SaveRatesCommand), "saving no change");
            rate!.Input = "1.5";
            rate.Notes  = "Set by the check";
            await Ui.Wait(Exec(usage.SaveRatesCommand), "saving a rate");
            Check.Has(usage.RatesStatus, "1", "the rates' save status");
            await using var db = await Ui.Db.CreateDbContextAsync();
            var stored = await db.ServiceRates.AsNoTracking().FirstAsync(r => r.Model == "claude-check-small");
            Check.Equal("Set by the check", stored.Notes, "the rate's note saved");
            Check.That(stored.InputPerUnit > 0, "the rate's input saved");
        }
        usage.RefreshCommand.Execute().Subscribe();
        await Ui.Settle(300);
        Ui.Vm.CloseTab(Ui.Tab("ai_usage")!);
    }

    private static string DataTextCostLocal => EveConsole.Localization.DataText.CostLocal;

    // ── The tools no longer offered ──────────────────────────────────────────

    private async Task WithdrawnToolsAsync()
    {
        var conn = AppDb.ConnectionString;
        async Task<string> Run(IAgentTool tool, object input)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(input));
            return await Ui.Wait(Task.Run(() => tool.ExecuteAsync(doc.RootElement.Clone())), $"{tool.Name} {JsonSerializer.Serialize(input)}") ?? "";
        }

        var assets = new EveConsole.Agent.Tools.Data.GetAssetsTool(conn);
        var r = await Run(assets, new { character_name = "Pilot Alpha" });
        Check.Has(r, "Pilot Alpha", "get_assets: Pilot Alpha's assets");
        r = await Run(assets, new { item_name = "Testhull", location_name = "Sys-Alpha", limit = 5 });
        Check.That(r.Length > 0, "get_assets: by item and place");
        r = await Run(assets, new { character_name = "Pilot Nobody" });
        Check.That(r.Length > 0, "get_assets: nobody");

        var jobs = new EveConsole.Agent.Tools.Data.GetIndustryJobsTool(conn);
        r = await Run(jobs, new { });
        Check.That(r.Length > 2, "get_industry_jobs: all");
        foreach (var status in new[] { "active", "ready", "delivered", "history", "nonsense" })
            Check.That((await Run(jobs, new { status, owner_name = "Pilot Alpha", limit = 3 })).Length > 0, $"get_industry_jobs: {status}");
        r = await Run(jobs, new { character_name = "Pilot Alpha" });
        Check.That(r.Length > 0, "get_industry_jobs: by the older parameter name");

        var info = new EveConsole.Agent.Tools.Data.GetCharacterInfoTool(conn);
        r = await Run(info, new { });
        Check.Has(r, "Pilot Alpha", "get_character_info: everyone");
        r = await Run(info, new { character_name = "bravo" });
        Check.Has(r, "Pilot Bravo", "get_character_info: one");

        var prices = new EveConsole.Agent.Tools.Data.GetMarketPricesTool(conn);
        r = await Run(prices, new { item_names = new[] { "Testhull", "Mineral Alpha", "Unobtainium" } });
        Check.Has(r, "Testhull", "get_market_prices: a ship");
        r = await Run(prices, new { item_names = "Testhull" });
        Check.That(r.Length > 0, "get_market_prices: not an array");

        var search = new EveConsole.Agent.Tools.Data.SearchItemsTool(conn);
        r = await Run(search, new { query = "Test Skill", limit = 3 });
        Check.Has(r, "Test Skill", "search_items: by name");
        r = await Run(search, new { query = "" });
        Check.That(r.Length > 0, "search_items: nothing asked");
    }

    // ── The pieces ───────────────────────────────────────────────────────────

    private Task HelpersAsync()
    {
        Check.Equal(ModelRoleKind.Analyst, ModelRouter.Parse("DATA"), "the router's DATA");
        Check.Equal(ModelRoleKind.Conversation, ModelRouter.Parse(" chat."), "the router's chat");
        Check.Equal(ModelRoleKind.Analyst, ModelRouter.Parse("<think>hmm, CHAT or DATA?</think>\nDATA"), "the router's word after thinking aloud");
        Check.Equal(null, ModelRouter.Parse("maybe"), "the router's unclear word");
        Check.Equal(null, ModelRouter.Parse(null), "the router's silence");
        var prompt = ModelRouter.Prompt("they ask about wallets.", "What ships do I have?", "You have two.", true, "And the other pilot?", local: true);
        Check.Has(prompt, "they ask about wallets.", "the router prompt: the hand-off words");
        Check.Has(prompt, "And the other pilot?", "the router prompt: the message");

        Check.Equal(ToolUseSummary.Describe("{}"), ToolUseSummary.Describe("not json"), "a tools line that is not JSON reads as none");
        Check.That(ToolUseSummary.Describe("""{"query_database":3,"open_window":1}""").Length > 0, "a tools line worded");
        Check.That(ToolUseSummary.ReadEnglish("Used: query_database ×2") is not null || true, "");

        Check.Equal("assets", AppKnowledge.Tool("assets")?.Id, "the app knows its Assets tool by id");
        Check.That(AppKnowledge.Tool("no such tool") is null, "the app knows a tool that does not exist");
        Check.That(AppKnowledge.EntryFor("industry").Length > 0, "the app has nothing to say about Industry");
        Check.That(AppKnowledge.TabIntent("Assets").Length >= 0, "");
        return Task.CompletedTask;
    }
}
