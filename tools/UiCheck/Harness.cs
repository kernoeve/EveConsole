using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Logging;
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
//  The harness: the running app, and ways to drive it.
//
//  Everything here runs ON the UI thread, from async code the dispatcher resumes. Waiting is an
//  await, never a blocking sleep, so the app's own work (loads, bindings, layout) carries on
//  while a check waits for it. Layout and drawing on the headless platform move only when its
//  render timer is ticked, which every wait here does.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>What has been checked, and what failed: one line per failure, a summary at the end.</summary>
static class Check
{
    public static int Count;
    public static readonly List<string> Failures = [];

    /// <summary>The scenario or tab a failure line is filed under.</summary>
    public static string Where = "start-up";

    public static bool That(bool condition, string what)
    {
        Count++;
        if (!condition) Fail(what);
        return condition;
    }

    public static bool Equal<T>(T expected, T actual, string what) =>
        That(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected '{expected}', got '{actual}'");

    public static void Fail(string what)
    {
        var line = $"FAIL [{Where}] {what}";
        Failures.Add(line);
        Console.WriteLine(line);
    }

    public static void Note(string what) => Console.WriteLine($"     [{Where}] {what}");
}

static class Ui
{
    public static IClassicDesktopStyleApplicationLifetime Life = null!;
    public static MainWindow Main = null!;
    public static MainWindowViewModel Vm = null!;
    public static string OutDir = "";

    public static IServiceProvider Services => App.Services;
    public static IDbContextFactory<AppDbContext> Db => Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    public static List<Window> Windows => [.. Life.Windows];

    // ── Waiting ──────────────────────────────────────────────────────────────

    /// <summary>One headless frame: layout, then drawing.</summary>
    public static void Tick() => AvaloniaHeadlessPlatform.ForceRenderTimerTick();

    /// <summary>Until everything already queued on the dispatcher has run.</summary>
    public static async Task Idle()
    {
        Tick();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.SystemIdle);
    }

    /// <summary>A few frames with the dispatcher drained between them, and a breath for work off the
    /// UI thread (a database read) to post its result back.</summary>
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

    /// <summary>Pumps until <paramref name="condition"/> holds or the time is up; whether it held.</summary>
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

    /// <summary>As <see cref="Until"/>, failing the check with <paramref name="what"/> if it never holds.</summary>
    public static async Task<bool> Expect(Func<bool> condition, string what, double seconds = 10) =>
        Check.That(await Until(condition, seconds), what);

    /// <summary>Awaits a task the app returned, pumping as it runs; false (and a failure) past the timeout.</summary>
    public static async Task<bool> Wait(Task task, string what, double seconds = 20)
    {
        if (!await Until(() => task.IsCompleted, seconds)) { Check.Fail($"{what}: still running after {seconds:0} s"); return false; }
        if (task.IsFaulted) { Check.Fail($"{what}: threw {task.Exception!.InnerException?.GetType().Name}: {task.Exception.InnerException?.Message}"); return false; }
        return true;
    }

    /// <summary>
    /// A view model's own "busy" flags (IsLoading, IsBusy, ...) all down, read by name so any tool can
    /// be waited on. A tool without them is taken as settled once the dispatcher is.
    /// </summary>
    public static async Task<bool> UntilNotBusy(object vm, double seconds = 15)
    {
        var flags = vm.GetType().GetProperties()
            .Where(p => p.PropertyType == typeof(bool) && p.GetIndexParameters().Length == 0
                     && p.Name is "IsLoading" or "IsBusy" or "Loading" or "IsRefreshing" or "IsSearching")
            .ToList();
        return await Until(() => flags.All(f => f.GetValue(vm) is false), seconds);
    }

    // ── Finding things ───────────────────────────────────────────────────────

    public static IEnumerable<T> All<T>(Visual root) where T : class =>
        root.GetVisualDescendants().OfType<T>();

    public static T? Find<T>(Visual root, Func<T, bool>? where = null) where T : class =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => where is null || where(c));

    /// <summary>Through the logical tree: finds what isn't drawn yet, a tab page not shown, say.</summary>
    public static T? FindLogical<T>(ILogical root, Func<T, bool>? where = null) where T : class =>
        root.GetLogicalDescendants().OfType<T>().FirstOrDefault(c => where is null || where(c));

    public static T? Named<T>(Visual root, string name) where T : Control =>
        Find<T>(root, c => c.Name == name) ?? FindLogical<T>((ILogical)root, c => c.Name == name);

    /// <summary>The text a control shows: its own text, a string content, or its text blocks joined.</summary>
    public static string TextOf(Visual c) => c switch
    {
        TextBlock t                     => t.Text ?? "",
        TextBox t                       => t.Text ?? "",
        ContentControl { Content: string s } => s,
        _ => string.Join(" ", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t))),
    };

    /// <summary>A visible text block whose text contains <paramref name="text"/>.</summary>
    public static TextBlock? TextBlock(Visual root, string text) =>
        Find<TextBlock>(root, t => t.IsEffectivelyVisible && (t.Text?.Contains(text, StringComparison.Ordinal) ?? false));

    /// <summary>A visible button showing <paramref name="text"/> (exactly, or contained when <paramref name="exact"/> is false).</summary>
    public static Button? ButtonWithText(Visual root, string text, bool exact = true) =>
        Find<Button>(root, b => b.IsEffectivelyVisible &&
            (exact ? TextOf(b).Trim() == text : TextOf(b).Contains(text, StringComparison.Ordinal)));

    /// <summary>All the text drawn under <paramref name="root"/>, for "is it on screen" checks.</summary>
    public static string VisibleText(Visual root) =>
        string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text));

    // ── Tools ────────────────────────────────────────────────────────────────

    /// <summary>The window a tool's tab is in, and the view drawn for it: the root of the view its
    /// pane made for the view model, which has that view model as its DataContext.</summary>
    public static (Window? Window, Control? View) ViewOf(object toolVm)
    {
        foreach (var w in Windows)
        {
            var pane = Find<ContentControl>(w, c => c.Name == "PaneContent" && ReferenceEquals(c.Content, toolVm));
            if (pane is null) continue;
            var view = pane.GetVisualDescendants().OfType<UserControl>().FirstOrDefault(v => ReferenceEquals(v.DataContext, toolVm));
            return (w, view);
        }
        return (null, null);
    }

    /// <summary>Opens a tool the way its navigation entry does, and waits for its view to be drawn and
    /// its first load to finish. The view, or null (with a failure) if it never appeared.</summary>
    public static async Task<(Window? Window, Control? View, object? Vm)> OpenTool(string toolId)
    {
        Vm.OpenTool(toolId);
        // The jump and route planners were tools of their own once and are tabs of the map now:
        // asked for by their old names, they open the map's tab.
        var tabId = toolId is "jump_planner" or "route_planner" ? "universe" : toolId;
        var tab = Vm.AllTabs.FirstOrDefault(t => t.Id == tabId);
        if (!Check.That(tab is not null, $"opening '{toolId}' made no tab")) return (null, null, null);
        if (!await Until(() => ViewOf(tab!.ViewModel).View is not null, 15))
        {
            Check.Fail($"'{toolId}': no view for {tab!.ViewModel.GetType().Name} appeared");
            return (null, null, tab.ViewModel);
        }
        await UntilNotBusy(tab!.ViewModel);
        await Settle();
        var (w, v) = ViewOf(tab.ViewModel);
        return (w, v, tab.ViewModel);
    }

    public static void CloseTool(string toolId)
    {
        var tabId = toolId is "jump_planner" or "route_planner" ? "universe" : toolId;
        if (Vm.AllTabs.FirstOrDefault(t => t.Id == tabId) is { CanClose: true } tab)
            Vm.CloseTabCommand.Execute(tab).Subscribe();
    }

    // ── Doing things ─────────────────────────────────────────────────────────

    /// <summary>
    /// Clicks a button the way a person does as far as the button is concerned: through its
    /// automation peer, which refuses a disabled button and otherwise runs the button's own click
    /// (its Click handlers, then its Command). False if it was disabled or hidden.
    /// </summary>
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

    /// <summary>Ticks or unticks a check box or toggle through its automation peer.</summary>
    public static async Task Toggle(ToggleButton box)
    {
        var peer = ControlAutomationPeer.CreatePeerForElement(box);
        if (peer.GetProvider<IToggleProvider>() is { } toggle) toggle.Toggle();
        else box.IsChecked = !(box.IsChecked ?? false);
        await Settle();
    }

    /// <summary>A real left click: pointer down and up at the middle of <paramref name="target"/>,
    /// through the window's input, so hit testing and pointer handlers take part.</summary>
    public static async Task<bool> PointerClick(Control? target, string what, KeyModifiers modifiers = KeyModifiers.None)
    {
        if (target is null) { Check.Fail($"{what}: nothing to click"); return false; }
        target.BringIntoView();
        await Settle(30);
        if (TopLevel.GetTopLevel(target) is not { } top) { Check.Fail($"{what}: not in a window"); return false; }
        var p = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), top);
        if (!Check.That(p is not null, $"{what}: could not place the pointer")) return false;
        var raw = (RawInputModifiers)modifiers;
        top.MouseMove(p!.Value, raw);
        top.MouseDown(p.Value, MouseButton.Left, raw);
        top.MouseUp(p.Value, MouseButton.Left, raw);
        await Settle();
        return true;
    }

    /// <summary>Types into a text box as keystrokes would: focused, emptied, then the text as typed input.
    /// Falls back to setting the text (noted) if the platform would not deliver the keystrokes.</summary>
    public static async Task Type(TextBox box, string text, bool pressEnter = false)
    {
        box.Focus();
        await Settle(30);
        box.SelectAll();
        box.Text = "";
        if (TopLevel.GetTopLevel(box) is { } top && box.IsFocused)
        {
            top.KeyTextInput(text);
            if (pressEnter)
            {
                top.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
                top.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            }
        }
        if (box.Text != text)
        {
            Check.Note($"typing into {box.Name ?? "a text box"} was not delivered as keystrokes; set its text instead");
            box.Text = text;
        }
        await Settle();
    }

    /// <summary>Leaves a field as Tab does, so a binding that saves when the field loses focus
    /// (UpdateSourceTrigger=LostFocus) saves.</summary>
    public static async Task TabAway(Control field)
    {
        if (TopLevel.GetTopLevel(field) is { } top)
        {
            top.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            top.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            await Settle(30);
            if (field.IsKeyboardFocusWithin) top.FocusManager?.Focus(null);
        }
        await Settle();
    }

    /// <summary>Selects an item the way a click on its row would leave it.</summary>
    public static async Task Select(SelectingItemsControl list, object? item)
    {
        list.SelectedItem = item;
        await Settle();
    }

    public static async Task Select(DataGrid grid, object? item)
    {
        grid.SelectedItem = item;
        await Settle();
    }

    /// <summary>Shows a tab page, found by its header text, as a click on its header would.</summary>
    public static async Task<bool> SelectTab(Visual root, string header)
    {
        var tab = Find<TabItem>(root, t => t.Header as string == header) ?? FindLogical<TabItem>((ILogical)root, t => t.Header as string == header);
        if (!Check.That(tab is not null, $"no tab headed '{header}'")) return false;
        tab!.IsSelected = true;
        await Settle();
        return true;
    }

    // ── Popups and menus ─────────────────────────────────────────────────────

    private static readonly List<WeakReference<Popup>> Popups = [];

    /// <summary>Notes every popup as it opens (menus, flyouts, drop-downs): they are top levels of their
    /// own, in no window's tree, so this is how a check finds what a button popped up.</summary>
    public static void WatchPopups() =>
        Popup.IsOpenProperty.Changed.Subscribe(e =>
        {
            if (e.Sender is Popup p && e.NewValue.GetValueOrDefault())
                lock (Popups) Popups.Add(new WeakReference<Popup>(p));
        });

    public static List<Popup> OpenPopups()
    {
        lock (Popups)
        {
            Popups.RemoveAll(w => !w.TryGetTarget(out _));
            return [.. Popups.Select(w => w.TryGetTarget(out var p) ? p : null).OfType<Popup>().Where(p => p.IsOpen)];
        }
    }

    /// <summary>A menu item on an open menu, by its header.</summary>
    public static MenuItem? OpenMenuItem(string header) =>
        OpenPopups().Select(p => p.Child).OfType<Control>()
            .SelectMany(c => c.GetLogicalDescendants().OfType<MenuItem>())
            .FirstOrDefault(m => m.Header as string == header);

    /// <summary>Clicks a menu item: its Click handlers and its Command, and the menu closes.</summary>
    public static async Task<bool> Click(MenuItem? item, string what)
    {
        if (!Check.That(item is not null, $"{what}: menu item not found")) return false;
        if (!Check.That(item!.IsEffectivelyEnabled, $"{what}: menu item is disabled")) return false;
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Settle();
        foreach (var p in OpenPopups()) p.IsOpen = false;
        await Settle();
        return true;
    }

    // ── Grids ────────────────────────────────────────────────────────────────

    /// <summary>The rows a grid draws, top to bottom, as their items.</summary>
    public static List<T> GridRows<T>(DataGrid grid) =>
        [.. grid.GetVisualDescendants().OfType<DataGridRow>()
            .Where(r => r.IsVisible && r.DataContext is T)
            .OrderBy(r => r.Index)
            .Select(r => (T)r.DataContext!)];

    /// <summary>A grid's column header, by its text.</summary>
    public static DataGridColumnHeader? GridHeader(DataGrid grid, string header) =>
        grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .FirstOrDefault(h => h.Content as string == header || TextOf(h).Trim() == header);

    // ── Pictures ─────────────────────────────────────────────────────────────

    /// <summary>How bright a part of a window is as last drawn, 0 (black) to 255 (white).</summary>
    public static double Brightness(TopLevel window, PixelRect area)
    {
        // ⚠️ Not disposed: the headless platform hands back the frame it keeps, and disposing it
        // crashed the next picture taken (an access violation inside Skia).
        var frame = window.CaptureRenderedFrame();
        if (frame is null) return -1;
        using var fb = frame.Lock();
        double sum = 0; var n = 0;
        var right  = Math.Min(area.Right,  fb.Size.Width);
        var bottom = Math.Min(area.Bottom, fb.Size.Height);
        for (var y = Math.Max(0, area.Y); y < bottom; y += 2)
            for (var x = Math.Max(0, area.X); x < right; x += 2)
            {
                var px = System.Runtime.InteropServices.Marshal.ReadInt32(fb.Address, y * fb.RowBytes + x * 4);
                sum += ((px & 0xFF) + ((px >> 8) & 0xFF) + ((px >> 16) & 0xFF)) / 3.0;
                n++;
            }
        return n == 0 ? -1 : sum / n;
    }

    public static string Shot(TopLevel window, string name)
    {
        var safe = Regex.Replace(name, @"[^\w\-.]+", "_");
        var path = Path.Combine(OutDir, safe + ".png");
        try
        {
            // ⚠️ Held in a using, not saved straight off the call: with no reference left the GC may
            // finalize the bitmap while Skia is still encoding its pixels, a native crash (#248).
            using var frame = window.CaptureRenderedFrame();
            frame?.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        catch (Exception ex) { Check.Fail($"picture '{name}' could not be saved: {ex.Message}"); }
        return path;
    }
}

/// <summary>
/// The app's own error log (the AppErrors table AppErrorLogger writes), read as it fills, plus anything
/// the dispatcher or the task scheduler saw go unhandled. A step's new entries are read after it.
/// </summary>
static class AppLog
{
    private static int _seen;
    public static readonly List<string> Unhandled = [];

    /// <summary>Entries reported rather than failed, counted by source for the summary.</summary>
    public static readonly Dictionary<string, int> Tolerated = [];

    /// <summary>Errors the dispatcher marked handled, or tasks nobody observed: the app logs these too,
    /// but the log is a table and a failure to write it would hide them.</summary>
    public static void Watch()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
            Unhandled.Add($"[{Check.Where}] dispatcher: {e.Exception.GetType().Name}: {e.Exception.Message}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Unhandled.Add($"[{Check.Where}] unobserved task: {e.Exception.InnerException?.GetType().Name}: {e.Exception.InnerException?.Message}");
    }

    /// <summary>What was logged since the last read. The logger writes on its own, after the fact, so
    /// this gives it a moment first.</summary>
    public static async Task<List<AppErrorEntry>> NewAsync()
    {
        await Task.Delay(150);
        await using var db = await Ui.Db.CreateDbContextAsync();
        var rows = await db.AppErrors.AsNoTracking().Where(e => e.Id > _seen).OrderBy(e => e.Id).ToListAsync();
        if (rows.Count > 0) _seen = rows.Max(r => r.Id);
        return rows;
    }

    /// <summary>Skips what is already in the log, so the next read starts from here.</summary>
    public static async Task MarkAsync() => await NewAsync();

    public static string Describe(AppErrorEntry e) =>
        $"{(LogSeverity)e.Severity} {e.Source} / {e.Context}: {e.Message}{(e.InnerMessage is { Length: > 0 } i ? " — " + Trim(i) : "")}";

    private static string Trim(string s)
    {
        var first = s.Split('\n', 2)[0].Trim();
        return first.Length > 200 ? first[..200] + "…" : first;
    }

    /// <summary>
    /// Entries that come from the network being out of reach, which this check arranges on purpose
    /// (Program.cs): the app's background start-up asks ESI and others, finds nothing, and says so.
    /// Not a fault of the screen being checked.
    /// </summary>
    public static bool IsNetwork(AppErrorEntry e)
    {
        var text = $"{e.Message} {e.InnerMessage}";
        return text.Contains("127.0.0.1:9", StringComparison.Ordinal)
            || text.Contains("actively refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Connection refused", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The UI-stall monitor's reports, and the timed scheduler's: how long the UI thread was held, which on a cold headless
    /// start (everything compiled on first use) or a busy CI runner says more about the machine
    /// than the app. Counted, not failed; a real hang still fails the wait that it holds up.
    /// </summary>
    public static bool IsTiming(AppErrorEntry e) => e.Source is "UiStallMonitor" or "TimedMainThreadScheduler";

    /// <summary>
    /// Errors the made-up world is built to cause (OnData.cs adds them once it signs in): a pilot
    /// whose sign-in the SSO revoked, an endpoint a sign-in has no scope for. Each with the name
    /// it is counted under; the app saying so is it working.
    /// </summary>
    public static readonly List<(string What, Func<AppErrorEntry, bool> Is)> ByDesign = [];

    /// <summary>Fails the check for each error (not warning or note) logged since the last read, and for
    /// anything that went unhandled; network refusals and stall timings are only counted.</summary>
    public static async Task ExpectNoneAsync(string during)
    {
        foreach (var e in await NewAsync())
        {
            if (e.Severity != (int)LogSeverity.Error) { Check.Note($"logged during {during}: {Describe(e)}"); continue; }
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
        Check.Count++;
        foreach (var u in Unhandled) Check.Fail($"unhandled during {during}: {u}");
        Unhandled.Clear();
    }
}

/// <summary>Avalonia's own log: binding errors and the like, kept for the report, filed under the step.</summary>
sealed class AvaloniaLog : ILogSink
{
    public readonly List<string> Lines = [];
    public readonly Dictionary<string, int> PerStep = [];
    private readonly HashSet<string> WrongRow = [];

    public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate) =>
        Log(level, area, source, messageTemplate, []);

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] values)
    {
        if (level < LogEventLevel.Warning) return;
        var i = 0;
        var text = Regex.Replace(messageTemplate, @"\{[^}]+\}", m => i < values.Length ? Convert.ToString(values[i++]) ?? "null" : m.Value);
        var sb = new StringBuilder(source?.GetType().Name ?? "null");
        if (source is StyledElement { Name: { Length: > 0 } n }) sb.Append('#').Append(n);
        lock (Lines)
        {
            Lines.Add($"[{Check.Where}] [{level} {area}] {sb}: {text}");
            PerStep[Check.Where] = PerStep.GetValueOrDefault(Check.Where) + 1;

            // ⚠️ A binding built for another class than the row it is on: what it shows stays blank, and the build does
            // not say so when the other class happens to have a property of the same name.
            if (text.Contains("Unable to cast object of type") && WrongRow.Add(text)) Check.Fail($"a binding for the wrong class, on {sb}: {text}");
        }
    }
}
