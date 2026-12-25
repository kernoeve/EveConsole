using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EveConsole;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.ViewModels;
using EveConsole.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

// ─────────────────────────────────────────────────────────────────────────────
//  The harness: the running app, and ways to drive it — the UI check's, cut down to what the store
//  and mail screens need. Everything here runs ON the UI thread, from async code the dispatcher resumes;
//  waiting is an await, never a blocking sleep, so the app's own work carries on meanwhile.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>What has been checked, and what failed: one line per failure, a summary at the end.</summary>
static class Check
{
    private static int _count;
    public static int Count => Volatile.Read(ref _count);
    public static readonly List<string> Failures = [];

    /// <summary>The part of the run a failure line is filed under.</summary>
    public static string Where { get; set; } = "start-up";

    public static bool That(bool condition, string what)
    {
        Interlocked.Increment(ref _count);
        if (!condition) Fail(what);
        return condition;
    }

    public static bool Equal<T>(T expected, T actual, string what) =>
        That(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected '{expected}', got '{actual}'");

    /// <summary><paramref name="text"/> holds <paramref name="part"/>; the text is quoted when it does not.</summary>
    public static bool Has(string? text, string part, string what) =>
        That(text?.Contains(part, StringComparison.Ordinal) == true, $"{what}: expected it to contain '{part}', got '{Cut(text)}'");

    public static bool Lacks(string? text, string part, string what) =>
        That(text?.Contains(part, StringComparison.Ordinal) != true, $"{what}: expected it NOT to contain '{part}', got '{Cut(text)}'");

    public static string Cut(string? text) => text is null ? "(null)" : text.Length > 300 ? text[..300] + "…" : text;

    public static void Fail(string what)
    {
        var line = $"FAIL [{Where}] {what}";
        lock (Failures) Failures.Add(line);
        Console.WriteLine(line);
    }

    public static void Note(string what) => Console.WriteLine($"     [{Where}] {what}");
}

static class Ui
{
    public static IClassicDesktopStyleApplicationLifetime? Life;
    public static MainWindow Main = null!;
    public static MainWindowViewModel Vm = null!;
    public static string OutDir = "";

    public static IServiceProvider Services => App.Services;
    public static IDbContextFactory<AppDbContext> Db => Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    public static List<Window> Windows => Life is null ? [] : [.. Life.Windows];

    // ── Waiting ──────────────────────────────────────────────────────────────

    public static void Tick() => AvaloniaHeadlessPlatform.ForceRenderTimerTick();

    public static async Task Idle()
    {
        Tick();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.SystemIdle);
    }

    public static async Task Settle(int ms = 120)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            await Idle();
            await Task.Delay(15);
        }
        while (DateTime.UtcNow < until);
        await Idle();
    }

    public static async Task<bool> Until(Func<bool> condition, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            bool ok;
            try { ok = condition(); } catch { ok = false; }
            if (ok) { await Idle(); return true; }
            if (DateTime.UtcNow > until) return false;
            await Idle();
            await Task.Delay(20);
        }
    }

    /// <summary>As <see cref="Until"/>, for a condition that has to read the database.</summary>
    public static async Task<bool> UntilAsync(Func<Task<bool>> condition, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            bool ok;
            try { ok = await condition(); } catch { ok = false; }
            if (ok) return true;
            if (DateTime.UtcNow > until) return false;
            await Settle(250);
        }
    }

    public static async Task<bool> Expect(Func<bool> condition, string what, double seconds = 10) =>
        Check.That(await Until(condition, seconds), what);

    /// <summary>Awaits a task the app returned, pumping as it runs; false (and a failure) past the timeout.</summary>
    public static async Task<bool> Wait(Task task, string what, double seconds = 30)
    {
        if (!await Until(() => task.IsCompleted, seconds)) { Check.Fail($"{what}: still running after {seconds:0} s"); return false; }
        if (task.IsFaulted) { Check.Fail($"{what}: threw {task.Exception!.InnerException?.GetType().Name}: {task.Exception.InnerException?.Message}"); return false; }
        return true;
    }

    /// <summary>As <see cref="Wait"/>, with the task's result (default on a failure).</summary>
    public static async Task<T?> Wait<T>(Task<T> task, string what, double seconds = 30) =>
        await Wait((Task)task, what, seconds) ? task.Result : default;

    // ── Finding things ───────────────────────────────────────────────────────

    public static T? Find<T>(Visual root, Func<T, bool>? where = null) where T : class =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => where is null || where(c));

    public static T? FindLogical<T>(ILogical root, Func<T, bool>? where = null) where T : class =>
        root.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => where is null || where(c));

    public static T? Named<T>(Visual root, string name) where T : Control =>
        Find<T>(root, c => c.Name == name) ?? FindLogical<T>((ILogical)root, c => c.Name == name);

    /// <summary>All the text drawn under <paramref name="root"/>, for "is it on screen" checks.</summary>
    public static string VisibleText(Visual root) =>
        string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible)
            .Select(t => !string.IsNullOrEmpty(t.Text) ? t.Text
                       : t.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text))
                       : "")
            .Where(t => t!.Length > 0));

    // ── Tools ────────────────────────────────────────────────────────────────

    public static ToolTab? Tab(string id) => Vm.AllTabs.FirstOrDefault(t => t.Id == id);

    /// <summary>The window a tool's tab is in, and the view drawn for it.</summary>
    public static Control? ViewOf(object toolVm)
    {
        foreach (var w in Windows)
        {
            var pane = Find<ContentControl>(w, c => c.Name == "PaneContent" && ReferenceEquals(c.Content, toolVm));
            if (pane is null) continue;
            return pane.GetVisualDescendants().OfType<UserControl>().FirstOrDefault(v => ReferenceEquals(v.DataContext, toolVm));
        }
        return null;
    }

    /// <summary>Opens a tool the way its navigation entry does and waits for its view; its view model, or null.</summary>
    public static async Task<T?> OpenTool<T>(string toolId) where T : class
    {
        Vm.OpenTool(toolId);
        var tab = Tab(toolId);
        if (!Check.That(tab is not null, $"opening '{toolId}' made no tab")) return null;
        if (!await Expect(() => ViewOf(tab!.ViewModel) is not null, $"'{toolId}': no view appeared", 15)) return null;
        await Settle(300);
        return Check.That(tab!.ViewModel is T, $"'{toolId}' opened a {tab.ViewModel.GetType().Name}") ? (T)tab.ViewModel : null;
    }

    // ── Doing things ─────────────────────────────────────────────────────────

    /// <summary>Clicks a button through its automation peer, as a person's click reaches it.</summary>
    public static async Task<bool> Click(Button? button, string what)
    {
        if (!Check.That(button is not null, $"{what}: button not found")) return false;
        if (!Check.That(button!.IsEffectivelyVisible && button.IsEffectivelyEnabled, $"{what}: button is hidden or disabled")) return false;
        var peer = ControlAutomationPeer.CreatePeerForElement(button);
        if (peer.GetProvider<IInvokeProvider>() is { } invoke) invoke.Invoke();
        else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        return true;
    }

    /// <summary>Types into a text box as keystrokes would, Enter after it when asked. False when the
    /// platform would not deliver the keystrokes (the text is then set, and the caller decides).</summary>
    public static async Task<bool> Type(TextBox box, string text, bool pressEnter = false)
    {
        box.Focus();
        await Settle(30);
        box.SelectAll();
        box.Text = "";
        var typed = false;
        if (TopLevel.GetTopLevel(box) is { } top && box.IsFocused)
        {
            top.KeyTextInput(text);
            typed = box.Text == text;
            if (typed && pressEnter)
            {
                top.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                top.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            }
        }
        if (!typed) box.Text = text;
        await Settle();
        return typed;
    }
}

/// <summary>
/// The app's own error log (the AppErrors table), read as it fills, and anything the dispatcher or
/// the task scheduler saw go unhandled.
/// </summary>
static class AppLog
{
    private static int _seen;
    public static readonly List<string> Unhandled = [];
    public static readonly Dictionary<string, int> Tolerated = [];

    /// <summary>Errors the made-up world causes on purpose, and the app rightly logs.</summary>
    public static readonly List<(string What, Func<AppErrorEntry, bool> Is)> ByDesign = [];

    public static void Watch()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
            Unhandled.Add($"[{Check.Where}] dispatcher: {e.Exception.GetType().Name}: {e.Exception.Message}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Unhandled.Add($"[{Check.Where}] unobserved task: {e.Exception.InnerException?.GetType().Name}: {e.Exception.InnerException?.Message}");
    }

    public static async Task<List<AppErrorEntry>> NewAsync()
    {
        await Task.Delay(150);
        await using var db = await Ui.Db.CreateDbContextAsync();
        var rows = await db.AppErrors.AsNoTracking().Where(e => e.Id > _seen).OrderBy(e => e.Id).ToListAsync();
        if (rows.Count > 0) _seen = rows.Max(r => r.Id);
        return rows;
    }

    public static async Task MarkAsync() => await NewAsync();

    public static string Describe(AppErrorEntry e) =>
        $"{(LogSeverity)e.Severity} {e.Source} / {e.Context}: {e.Message}{(e.InnerMessage is { Length: > 0 } i ? " — " + i.Split('\n', 2)[0].Trim() : "")}";

    /// <summary>The network being out of reach, which this check arranges on purpose.</summary>
    private static bool IsNetwork(AppErrorEntry e)
    {
        var text = $"{e.Message} {e.InnerMessage}";
        return text.Contains("127.0.0.1:9", StringComparison.Ordinal)
            || text.Contains("actively refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("made-up web has none", StringComparison.Ordinal);
    }

    private static bool IsTiming(AppErrorEntry e) => e.Source is "UiStallMonitor" or "TimedMainThreadScheduler";

    /// <summary>Fails the check for each error logged since the last read, and anything unhandled;
    /// network refusals, stall timings and the made-up world's own faults are only counted.</summary>
    public static async Task ExpectNoneAsync(string during)
    {
        foreach (var e in await NewAsync())
        {
            if (e.Severity != (int)LogSeverity.Error) continue;
            if (IsNetwork(e) || IsTiming(e))
            {
                var key = IsTiming(e) ? "UI stall reports (timing)" : $"network refused: {e.Source}";
                Tolerated[key] = Tolerated.GetValueOrDefault(key) + 1;
                continue;
            }
            if (ByDesign.FirstOrDefault(d => d.Is(e)) is { What: { } what })
            {
                Tolerated[$"made-up world: {what}"] = Tolerated.GetValueOrDefault($"made-up world: {what}") + 1;
                continue;
            }
            Check.Fail($"error logged during {during}: {Describe(e)}");
        }
        Check.That(true, "");
        foreach (var u in Unhandled) Check.Fail($"unhandled during {during}: {u}");
        Unhandled.Clear();
    }
}
