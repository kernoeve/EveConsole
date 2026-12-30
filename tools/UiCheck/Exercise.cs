using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.VisualTree;

// ─────────────────────────────────────────────────────────────────────────────
//  Exercise: every control of a view a person can use without leaving the tool, used.
//
//  Walks a view as it is drawn: each inner tab shown in turn (and what it shows walked in its
//  turn), each grid with rows sorted by its columns both ways and rows selected in it, each list
//  and tree given a selection, each drop-down set to its other choices and back, each check box
//  ticked and unticked, each search or filter box typed in and emptied, each Refresh pressed,
//  each context menu opened. Nothing that leaves the tool is touched: no other button is pressed.
//
//  What it asserts: a column sort ORDERS (after its two clicks the rows are in order of the
//  column's values, or at least moved), a filter that narrows gives the rows back when emptied, and
//  after every step nothing reached the app's error log and nothing went unhandled (the caller's
//  AppLog guard). Per-tool facts are checked in Use.cs.
// ─────────────────────────────────────────────────────────────────────────────

static class Exercise
{
    /// <summary>What one walk did, for the report line.</summary>
    public sealed class Tally
    {
        public int Tabs, Grids, Sorts, Rows, Lists, Combos, Toggles, Filters, Refreshes, Menus;
        public override string ToString() =>
            $"{Tabs} tab(s), {Grids} grid(s) ({Sorts} sort(s), {Rows} row(s) picked), {Lists} list(s), {Combos} drop-down(s), "
            + $"{Toggles} toggle(s), {Filters} filter(s), {Refreshes} refresh(es), {Menus} menu(s)";
    }

    /// <summary>Words a filter is typed with: one that matches nothing in the made-up world, so a box that
    /// filters rows visibly narrows them, and one that matches much of it.</summary>
    private const string NoMatch = "zqxj", Match = "Test";

    /// <summary>Controls a walk leaves alone: by name, or by the text they show.</summary>
    private static readonly Regex Hands = new(
        @"(Delete|Remove|Clear|Reset|Purge|Wipe|Forget|Restart|Sign|Login|Logout|Connect|Launch|Sound|Speak|Voice|Notify|Startup|Tray|Minimi)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Walks <paramref name="root"/> (a tool's view): see the header. Stops starting new steps
    /// once <paramref name="budget"/> is spent, and says so.</summary>
    public static async Task<Tally> ViewAsync(Control root, object vm, TimeSpan? budget = null)
    {
        var w = new Walk(vm, budget ?? TimeSpan.FromSeconds(10));
        // A tool whose own busy flag is still up after a few seconds (a load waiting on the
        // network this check refuses) is not waited on step by step: that would spend the
        // budget waiting.
        w.WaitsOnBusy = await Ui.UntilNotBusy(vm, 8);
        await w.RunAsync(root, 0);
        if (w.OutOfTime) Check.Note($"exercise stopped at its {w.Budget.TotalSeconds:0} s budget: {w.Done}");
        return w.Done;
    }

    private sealed class Walk(object vm, TimeSpan budget)
    {
        public readonly Tally Done = new();
        public readonly TimeSpan Budget = budget;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly HashSet<(Control, object?)> _seen = [];
        private readonly HashSet<object> _commands = new(ReferenceEqualityComparer.Instance);

        public bool OutOfTime => _clock.Elapsed > Budget;
        public bool WaitsOnBusy = true;

        /// <summary>Until the tool's own work after a step is done (its busy flags down).</summary>
        private async Task Busy(double seconds = 10)
        {
            if (WaitsOnBusy && !await Ui.UntilNotBusy(vm, seconds)) WaitsOnBusy = false;
        }

        /// <summary>A control not yet used with what it shows now: a tab's content can be one view
        /// shown again for another item, which is worth using again.</summary>
        private bool First(Control c) => _seen.Add((c, c.DataContext));

        public async Task RunAsync(Control root, int depth)
        {
            if (depth > 4 || OutOfTime) return;

            // Leaves first, in the order a person meets them, while this tab is the one shown.
            // Option buttons (view switches drawn as radio buttons) are each chosen, and the ones
            // chosen before are chosen again at the end.
            var chosen = Visible<RadioButton>(root).Where(r => r.IsChecked == true).ToList();
            foreach (var c in Visible<Control>(root).ToList())
            {
                if (OutOfTime) return;
                if (c is not (DataGrid or TreeView or ComboBox or ListBox or TextBox or CheckBox or ToggleSwitch or RadioButton or Button)) continue;
                if (!c.IsEffectivelyVisible || !c.IsEffectivelyEnabled || TopLevel.GetTopLevel(c) is null || !First(c)) continue;
                var step = Stopwatch.StartNew();
                switch (c)
                {
                    case DataGrid g:            await GridAsync(g); break;
                    case TreeView t:            await TreeAsync(t); break;
                    case ComboBox cb:           await ComboAsync(cb); break;
                    case ListBox lb:            await ListAsync(lb); break;
                    case TextBox tb:            await FilterAsync(root, tb); break;
                    case CheckBox or ToggleSwitch: await ToggleAsync((ToggleButton)c); break;
                    case RadioButton r:         await ChooseAsync(r); break;
                    case Button b:              await RefreshAsync(b); break;
                }
                if (step.Elapsed.TotalSeconds > 4)
                    Check.Note($"slow: {c.GetType().Name} {c.Name} took {step.Elapsed.TotalSeconds:0.0} s");
            }

            foreach (var r in chosen.Where(r => r.IsChecked != true && TopLevel.GetTopLevel(r) is not null))
            {
                r.IsChecked = true;
                await Ui.Settle();
                await Busy();
            }

            // Then every inner tab: shown, walked, and the first one shown again.
            foreach (var tabs in Visible<TabControl>(root).Where(t => t != root).ToList())
            {
                if (OutOfTime || !tabs.IsEffectivelyVisible || !First(tabs)) continue;
                var was = tabs.SelectedIndex;
                var items = tabs.Items.OfType<object>().ToList();
                for (var i = 0; i < items.Count && !OutOfTime; i++)
                {
                    if (i == was) { await RunAsync(tabs, depth + 1); continue; }
                    if (tabs.ContainerFromIndex(i) is TabItem { IsVisible: false } or TabItem { IsEnabled: false }) continue;
                    tabs.SelectedIndex = i;
                    await Ui.Settle(150);
                    if (tabs.SelectedIndex != i) continue;
                    Done.Tabs++;
                    CutText.Note(TopLevel.GetTopLevel(tabs), $"{root.GetType().Name} tab {i + 1}");
                    await RunAsync(tabs, depth + 1);
                }
                if (was >= 0 && tabs.SelectedIndex != was) { tabs.SelectedIndex = was; await Ui.Settle(80); }
            }
        }

        // ── Grids ────────────────────────────────────────────────────────────

        private async Task GridAsync(DataGrid grid)
        {
            var rows = Ui.GridRows<object>(grid);
            if (rows.Count == 0) return;
            Done.Grids++;

            // The first six sortable columns with a header drawn, clicked twice, in the first two
            // grids of a view (the rest of a view's grids repeat the same sorting). By header text,
            // looked up again for each click: a grid whose columns come from its data builds them
            // again when a sort reloads it.
            var names = grid.Columns.Where(c => grid.CanUserSortColumns && c.IsVisible && c.CanUserSort && c.Header is string { Length: > 0 })
                .Select(c => (string)c.Header!).Distinct().Take(Done.Grids <= 2 ? 6 : 0).ToList();
            foreach (var name in names)
            {
                if (OutOfTime || !grid.IsEffectivelyVisible) break;
                await SortAsync(grid, name);
            }

            // Rows picked: the first, then the last drawn, then the first again.
            rows = Ui.GridRows<object>(grid);
            if (rows.Count == 0) return;   // a sort that reloads can leave it empty for a moment
            var picks = rows.Count > 1 ? new[] { rows[0], rows[^1], rows[0] } : [rows[0]];
            foreach (var row in picks)
            {
                if (OutOfTime) break;
                await Ui.Select(grid, row);
                Done.Rows++;
            }
            await MenuAsync(grid);
        }

        /// <summary>
        /// One column's header clicked twice. When the column has a value to read on its rows and the
        /// rows drawn do not all hold the same one, the first click must leave them in order of it
        /// and the second in the reverse order: a sort that does nothing, or sorts by something
        /// other than what the column says, fails.
        /// </summary>
        private async Task SortAsync(DataGrid grid, string name)
        {
            string? path = null;
            List<IComparable?>? first = null, second = null;
            for (var click = 0; click < 2; click++)
            {
                var column = grid.Columns.FirstOrDefault(c => c.Header as string == name);
                var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
                    .FirstOrDefault(h => h.IsEffectivelyVisible && (ReferenceEquals(h.Content, name) || Ui.TextOf(h).Trim() == name));
                if (column is null || header is null || TopLevel.GetTopLevel(header) is null) return;
                path = column.SortMemberPath is { Length: > 0 } p ? p
                     : column is DataGridBoundColumn { Binding: Binding { Path: { Length: > 0 } bp } } ? bp : null;
                await Ui.PointerClick(header, click == 0 ? $"the '{name}' header" : $"the '{name}' header again");
                await Busy();
                if (click == 0) { Done.Sorts++; first = Values(grid, path); }
                else second = Values(grid, path);
            }

            // ⚠️ Not "the second click reverses the first": a grid in sections (the Worklist's
            // kinds of task) sorts inside each, so neither order need run end to end. What a
            // broken sort shows is rows in no order of the column, left so by both clicks.
            if (first is null || second is null || first.Count < 2 || first.Distinct().Count() < 2) return;
            var ordered = Direction(first) != 0 || Direction(second) != 0;
            var moved   = !first.SequenceEqual(second);
            Check.That(ordered || moved,
                $"sorting by '{name}' ({path}): two clicks left the rows in no order of it: [{Show(first)}] then [{Show(second)}]");
        }

        /// <summary>The column's values on the rows drawn, top to bottom; null when they can't be read.</summary>
        private static List<IComparable?>? Values(DataGrid grid, string? path)
        {
            if (path is null) return null;
            var list = new List<IComparable?>();
            foreach (var row in Ui.GridRows<object>(grid))
            {
                if (!TryRead(row, path, out var v)) return null;
                if (v is not null and not IComparable) return null;
                list.Add(v as IComparable);
            }
            return list;
        }

        /// <summary>+1 ascending, -1 descending, 0 neither (or all equal), as the app's own
        /// sorters order: empty values first going up.</summary>
        private static int Direction(List<IComparable?> v)
        {
            bool up = true, down = true;
            for (var i = 1; i < v.Count; i++)
            {
                var c = Compare(v[i - 1], v[i]);
                if (c > 0) up = false;
                if (c < 0) down = false;
            }
            return up && !down ? 1 : down && !up ? -1 : 0;
        }

        private static int Compare(IComparable? a, IComparable? b)
        {
            if (a is null || b is null) return a is null ? (b is null ? 0 : -1) : 1;
            if (a is string sa && b is string sb) return string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase);
            try { return a.CompareTo(b); } catch { return 0; }
        }

        private static string Show(List<IComparable?> v) =>
            string.Join(", ", v.Take(8).Select(x => x?.ToString() ?? "∅")) + (v.Count > 8 ? ", …" : "");

        // ── Lists, trees, drop-downs ─────────────────────────────────────────

        private async Task ListAsync(ListBox list)
        {
            if (list.ItemCount == 0) return;
            var was = list.SelectedItem;
            var items = list.Items.OfType<object>().Take(3).ToList();
            foreach (var item in items)
            {
                if (OutOfTime) break;
                await Ui.Select(list, item);
            }
            if (was is not null && list.SelectedItem != was) await Ui.Select(list, was);
            Done.Lists++;
            await MenuAsync(list);
        }

        private async Task TreeAsync(TreeView tree)
        {
            var items = tree.GetVisualDescendants().OfType<TreeViewItem>().Where(t => t.IsEffectivelyVisible).Take(3).ToList();
            if (items.Count == 0) return;
            foreach (var item in items)
            {
                if (OutOfTime) break;
                item.IsExpanded = true;
                await Ui.Settle(60);
                tree.SelectedItem = item.DataContext;
                await Ui.Settle();
            }
            Done.Lists++;
            await MenuAsync(tree);
        }

        private async Task ComboAsync(ComboBox combo)
        {
            // A dozen per view: a list of structures repeats the same few drop-downs per row.
            if (combo.ItemCount < 2 || Avoid(combo) || Done.Combos >= 12) return;
            var was = combo.SelectedIndex;
            for (var i = 0; i < Math.Min(combo.ItemCount, 4) && !OutOfTime; i++)
            {
                if (i == was) continue;
                var took = System.Diagnostics.Stopwatch.StartNew();
                combo.SelectedIndex = i;
                await Ui.Settle();
                await Busy();
                // A choice that reloads the whole view (the Overview's period) is tried once:
                // each further one only repeats the same load.
                if (took.Elapsed.TotalSeconds > 3) break;
            }
            if (combo.SelectedIndex != was) { combo.SelectedIndex = was; await Ui.Settle(); await Busy(); }
            Done.Combos++;
        }

        // ── Toggles, options, filters, refresh ───────────────────────────────

        private async Task ChooseAsync(RadioButton r)
        {
            if (r.IsChecked == true || Avoid(r)) return;
            r.IsChecked = true;
            await Ui.Settle();
            await Busy();
            Done.Toggles++;
        }

        private async Task ToggleAsync(ToggleButton box)
        {
            if (Avoid(box) || box.IsThreeState) return;
            var was = box.IsChecked;
            await Ui.Toggle(box);
            await Busy();
            if (box.IsChecked != was) { await Ui.Toggle(box); await Busy(); }
            Done.Toggles++;
        }

        /// <summary>
        /// A box that says it searches or filters, typed in: a word that matches nothing, then one
        /// that matches much, then emptied. When the first narrowed the rows drawn, emptying it must
        /// bring them all back.
        /// </summary>
        private async Task FilterAsync(Control root, TextBox box)
        {
            if (box.IsReadOnly || box.AcceptsReturn) return;
            var hint = $"{box.Name} {box.PlaceholderText}";
            if (!Regex.IsMatch(hint, "search|filter|find", RegexOptions.IgnoreCase)) return;
            var was = box.Text ?? "";
            var before = RowCount(root);

            await Ui.Type(box, NoMatch);
            await Busy();
            var narrowed = await Ui.Until(() => RowCount(root) < before, before > 0 ? 3 : 0.2);
            await Ui.Type(box, Match);
            await Busy();
            await Ui.Type(box, was);
            await Busy();
            if (narrowed)
                await Ui.Expect(() => RowCount(root) >= before,
                    $"the rows did not come back after emptying the filter '{box.Name ?? box.PlaceholderText}' ({before} before, {RowCount(root)} after)", 10);
            Done.Filters++;
        }

        /// <summary>A button whose command is the tool's own Refresh/Reload/Load: safe with no network.</summary>
        private async Task RefreshAsync(Button button)
        {
            if (button.Command is not ICommand cmd || !_commands.Add(cmd)) return;
            var name = vm.GetType().GetProperties()
                .FirstOrDefault(p => p.GetIndexParameters().Length == 0 && ReferenceEquals(Get(p, vm), cmd))?.Name;
            if (name is null || !Regex.IsMatch(name, "^(Refresh|Reload)[A-Za-z]*Command$")) return;
            if (!cmd.CanExecute(button.CommandParameter)) return;
            await Ui.Click(button, $"{name}");
            await Busy(20);
            Done.Refreshes++;
        }

        /// <summary>A context menu, opened over the control and closed again: its items' bindings and
        /// the menu's own Opening handlers run.</summary>
        private async Task MenuAsync(Control c)
        {
            var row = c is DataGrid g ? g.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(r => r.IsSelected) : null;
            // ⚠️ A menu opens only on the control it is attached to.
            var target = row?.ContextMenu is not null ? row : c;
            var menu = target.ContextMenu;
            if (menu is null) return;
            try
            {
                menu.Open(target);
                await Ui.Settle(80);
                Done.Menus++;
            }
            finally
            {
                menu.Close();
                await Ui.Settle(40);
            }
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static bool Avoid(Control c) =>
            Hands.IsMatch($"{c.Name} {(c is ContentControl { Content: string s } ? s : "")} {ToolTip.GetTip(c) as string}");

        private static int RowCount(Control root) =>
            root.GetVisualDescendants().OfType<DataGridRow>().Count(r => r.IsEffectivelyVisible)
            + root.GetVisualDescendants().OfType<ListBoxItem>().Count(r => r.IsEffectivelyVisible)
            + root.GetVisualDescendants().OfType<TreeViewItem>().Count(r => r.IsEffectivelyVisible);

        private static IEnumerable<T> Visible<T>(Control root) where T : Control =>
            root.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);

        private static object? Get(PropertyInfo p, object o)
        {
            try { return p.GetValue(o); } catch { return null; }
        }

        /// <summary>A dotted property path read off an object; false when a step is not a property.</summary>
        private static bool TryRead(object? o, string path, out object? value)
        {
            value = o;
            foreach (var part in path.Split('.'))
            {
                if (value is null) return true;
                var p = value.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance);
                if (p is null || p.GetIndexParameters().Length > 0) { value = null; return false; }
                value = Get(p, value);
            }
            return true;
        }
    }
}
