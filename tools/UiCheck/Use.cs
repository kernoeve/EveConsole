using System.Diagnostics;
using Avalonia.Controls;
using EveConsole.Views;

// ─────────────────────────────────────────────────────────────────────────────
//  The use pass: every tool again, now on the data the app polled from the fake ESI (OnData.cs),
//  and USED rather than opened.
//
//  For each tool, first what it must show for the made-up world (its facts, below: the rows, sums
//  and names the fake served, and what its own controls do with them), then the whole view walked
//  by Exercise.cs: inner tabs, grids sorted and picked from, drop-downs, toggles, filters, Refresh.
//  After each tool: nothing in the app's error log, nothing unhandled, a picture saved, any window
//  it opened closed.
// ─────────────────────────────────────────────────────────────────────────────

static partial class Use
{
    public static async Task RunAsync()
    {
        // UICHECK_TOOLS=a,b uses only those, for working on them; CI never sets it.
        var only = Environment.GetEnvironmentVariable("UICHECK_TOOLS")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // The tools that set things up first (stock levels, parks, a sale posting and the store
        // that lists it, the corporation's standing projects), so the Worklist, the Overview and
        // the rest have them to show.
        string[] setUp = ["inv_levels", "market_levels", "indy_parks", "sale_posting", "stores", "corp_activity"];
        // Every part sets things up, and shares only the tools after that.
        var all   = setUp.Where(Sweep.ToolIds.Contains).Concat(Sweep.ToolIds.Except(setUp).Where((_, n) => Part.Has(n))).ToList();
        var tools = only is { Length: > 0 } ? [.. all.Where(only.Contains)] : all;
        Console.WriteLine();
        Console.WriteLine($"use          {tools.Count} tools on data");
        var n = 0;
        foreach (var id in tools)
        {
            n++;
            Check.Where = $"use {id}";
            var clock = Stopwatch.StartNew();
            var checksBefore = Check.Count;
            var failuresBefore = Check.Failures.Count;
            var tally = "";
            try
            {
                await AppLog.MarkAsync();
                var (window, view, vm) = await Ui.OpenTool(id);
                if (view is not null && vm is not null && window is not null)
                {
                    if (Facts.TryGetValue(id, out var facts))
                    {
                        await facts(new Tool(id, window, view, vm));
                        await AppLog.ExpectNoneAsync($"using {id}");
                    }
                    if (Ui.ViewOf(vm).View is { } still)
                        tally = (await Exercise.ViewAsync(still, vm,
                            Budgets.TryGetValue(id, out var seconds) ? TimeSpan.FromSeconds(seconds) : null)).ToString();
                    Ui.Shot(window, $"use-{n:00}-{id}");
                }
                await AppLog.ExpectNoneAsync($"exercising {id}");
            }
            catch (Exception ex)
            {
                Check.Fail($"threw: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            }
            await CloseExtraWindowsAsync();
            Ui.CloseTool(id);
            await Ui.Settle(60);
            await AppLog.ExpectNoneAsync($"closing {id}");
            var bad = Check.Failures.Count - failuresBefore;
            Console.WriteLine($"  {id,-22} {Check.Count - checksBefore,3} checks  {(bad == 0 ? "ok" : $"{bad} failure(s)"),-14} {clock.Elapsed.TotalSeconds,5:0.0} s  {tally}");
        }

        if (only is { Length: > 0 } ? only.Contains("pages") : Part.IsLast) await PagesAsync();
        if (only is { Length: > 0 } ? only.Contains("search") : Part.IsLast) await SearchAsync();
    }

    /// <summary>A tool as opened: its id, the window its tab is in, its view and view model.</summary>
    public sealed record Tool(string Id, Window Window, Control View, object Vm);

    /// <summary>Per-tool facts, by tool id: what it must show on the made-up world, and what its own
    /// controls must do. Listed in Use.Facts.cs.</summary>
    private static readonly Dictionary<string, Func<Tool, Task>> Facts = BuildFacts();

    /// <summary>Seconds of walking for the tools with the most in them (inner tabs of their own
    /// grids and options); the rest get Exercise's default.</summary>
    private static readonly Dictionary<string, int> Budgets = new()
    {
        ["worklist"] = 25, ["corp_activity"] = 25, ["items"] = 20,
    };

    /// <summary>Dialogs and pages a step opened, closed so the next tool starts clean.</summary>
    private static async Task CloseExtraWindowsAsync()
    {
        foreach (var p in Ui.OpenPopups()) p.IsOpen = false;
        foreach (var w in Ui.Windows.Where(w => w is not MainWindow)) w.Close();
        await Ui.Settle();
    }
}
