using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// A tool's saved filters: the list to pick from, and saving, updating, renaming and deleting them. The filter rows
/// themselves belong to the tool's view, which hands over what they hold (<see cref="OnScreen"/>) and shows what is
/// picked (<see cref="Show"/>).
/// </summary>
public sealed class SavedFiltersViewModel : ReactiveObject
{
    private readonly SavedFilterStore _store;
    private readonly AppErrorLogger _errors;
    private readonly string _tool;
    private readonly IReadOnlyList<string> _columns;
    private readonly IReadOnlyList<FilterOp> _operators;
    private IReadOnlyList<ColumnFilter> _applied = [];

    public SavedFiltersViewModel(SavedFilterStore store, AppErrorLogger errors, string tool,
                                 IReadOnlyList<string> columns, IReadOnlyList<FilterOp> operators)
    {
        (_store, _errors, _tool, _columns, _operators) = (store, errors, tool, columns, operators);
        SaveNewCommand = ReactiveCommand.CreateFromTask(SaveNewAsync);
        UpdateCommand  = ReactiveCommand.CreateFromTask(UpdateAsync);
        RenameCommand  = ReactiveCommand.CreateFromTask(RenameAsync);
        DeleteCommand  = ReactiveCommand.CreateFromTask(DeleteAsync);
        _ = GuardAsync(() => ReloadAsync(null));
    }

    // ── Handed over by the view ───────────────────────────────────────────────

    /// <summary>The rows as they stand on screen, applied or not; those without a value are left out.</summary>
    public Func<IReadOnlyList<ColumnFilter>>? OnScreen { get; set; }

    /// <summary>Puts rows on screen in place of what is there, and applies them.</summary>
    public Func<IReadOnlyList<ColumnFilter>, Task>? Show { get; set; }

    public Func<string, Task<bool>>? ConfirmDelete { get; set; }

    // ── The list ──────────────────────────────────────────────────────────────

    public ObservableCollection<NamedFilter> Filters { get; } = [];

    private NamedFilter? _selected;

    /// <summary>The saved filter in use. Picking one shows and applies its rows in place of what was there.</summary>
    public NamedFilter? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected)) return;
            SetSelected(value);
            if (value is not null) _ = GuardAsync(() => ShowAsync(value));
        }
    }

    private void SetSelected(NamedFilter? value)
    {
        this.RaiseAndSetIfChanged(ref _selected, value, nameof(Selected));
        this.RaisePropertyChanged(nameof(HasSelected));
        Name   = value?.Name ?? "";
        Notice = "";
        RefreshChanged();
    }

    public bool HasSelected => _selected is not null;

    private string _name = "";
    /// <summary>The name box: what Save as new and Rename use.</summary>
    public string Name { get => _name; set => this.RaiseAndSetIfChanged(ref _name, value); }

    private bool _isChanged;
    /// <summary>The filters applied are no longer the saved ones.</summary>
    public bool IsChanged { get => _isChanged; private set => this.RaiseAndSetIfChanged(ref _isChanged, value); }

    private string _notice = "";
    /// <summary>What was left out of a filter, or why a save was refused; "" for nothing to say.</summary>
    public string Notice
    {
        get => _notice;
        private set { this.RaiseAndSetIfChanged(ref _notice, value); this.RaisePropertyChanged(nameof(HasNotice)); }
    }
    public bool HasNotice => _notice.Length > 0;

    public ReactiveCommand<Unit, Unit> SaveNewCommand { get; }
    public ReactiveCommand<Unit, Unit> UpdateCommand  { get; }
    public ReactiveCommand<Unit, Unit> RenameCommand  { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand  { get; }

    /// <summary>Reads the list again, as another PC on the same database may have added to it. The one in use stays in use.</summary>
    public Task RefreshAsync() => GuardAsync(async () =>
    {
        var filters = await _store.ListAsync(_tool);
        // Only when something differs: the list is open while this runs, and refilling it moves what is under the pointer.
        if (!filters.Select(Kept).SequenceEqual(Filters.Select(Kept))) await FillAsync(filters, _selected?.Id);

        static string Kept(NamedFilter f) => $"{f.Id} {f.Name} {string.Join('\n', f.Rows)}";
    });

    // ── What the tool tells it ────────────────────────────────────────────────

    /// <summary>The tool now shows what these filters find.</summary>
    public void Applied(IReadOnlyList<ColumnFilter> filters)
    {
        _applied = [.. filters];
        RefreshChanged();
    }

    /// <summary>The filters were cleared: none is in use, and the saved ones stay.</summary>
    public void Cleared()
    {
        _applied = [];
        SetSelected(null);
    }

    private void RefreshChanged() =>
        IsChanged = _selected is { } s && !Rows(_applied).SequenceEqual(s.Rows);

    // ── Actions ───────────────────────────────────────────────────────────────

    private async Task ShowAsync(NamedFilter filter)
    {
        var known   = new List<ColumnFilter>();
        var unknown = new List<string>();
        foreach (var row in filter.Rows)
        {
            var op = _operators.FirstOrDefault(o => o.Sql == row.Op);
            if (op is not null && _columns.Contains(row.Column)) known.Add(new ColumnFilter(row.Column, op, row.Value));
            else unknown.Add($"{row.Column} {row.Op} {row.Value}");
        }
        if (Show is not null) await Show(known);

        // Said, not passed over: without that row the list shows more than the filter was saved to show.
        if (unknown.Count > 0)
            Notice = string.Format(AssetsText.SavedFilterLeftOut, string.Join(CommonText.ListSeparator, unknown));
    }

    private Task SaveNewAsync() => GuardAsync(async () =>
    {
        if (!Named(out var name, except: null) || await RowsOnScreenAsync() is not { } rows) return;
        await ReloadAsync(await _store.SaveAsync(null, _tool, name, rows));
    });

    private Task UpdateAsync() => GuardAsync(async () =>
    {
        if (_selected is not { } s || await RowsOnScreenAsync() is not { } rows) return;
        await ReloadAsync(await _store.SaveAsync(s.Id, _tool, s.Name, rows));
    });

    private Task RenameAsync() => GuardAsync(async () =>
    {
        if (_selected is not { } s || !Named(out var name, except: s.Id)) return;
        await _store.RenameAsync(s.Id, name);
        await ReloadAsync(s.Id);
    });

    private Task DeleteAsync() => GuardAsync(async () =>
    {
        if (_selected is not { } s) return;
        if (ConfirmDelete is null || !await ConfirmDelete(string.Format(AssetsText.ConfirmDeleteSavedFilter, s.Name))) return;
        await _store.DeleteAsync(s.Id);
        await ReloadAsync(null);   // the rows on screen stay: only the name for them is gone
    });

    /// <summary>What to save: the rows on screen, applied first so the list below is what was saved.</summary>
    private async Task<List<SavedFilterRow>?> RowsOnScreenAsync()
    {
        var filters = OnScreen?.Invoke() ?? _applied;
        if (filters.Count == 0) { Notice = AssetsText.SavedFilterNothing; return null; }
        if (Show is not null) await Show(filters);
        return Rows(filters);
    }

    private bool Named(out string name, long? except)
    {
        var typed = name = Name.Trim();
        if (typed.Length == 0) { Notice = AssetsText.SavedFilterNoName; return false; }
        if (Filters.Any(f => f.Id != except && string.Equals(f.Name, typed, StringComparison.OrdinalIgnoreCase)))
        {
            Notice = string.Format(AssetsText.SavedFilterNameTaken, typed);
            return false;
        }
        return true;
    }

    /// <summary>Reads the list again, and marks one as in use without applying it a second time.</summary>
    private async Task ReloadAsync(long? select) => await FillAsync(await _store.ListAsync(_tool), select);

    private static async Task OnUiAsync(Action work) => await OnUi.InvokeAsync(work);

    private Task FillAsync(List<NamedFilter> filters, long? select) =>
        OnUiAsync(() =>
        {
            // ⚠️ None chosen while the list is filled: emptying a list under a chosen entry makes the picker set null itself.
            SetSelected(null);
            Filters.Clear();
            foreach (var f in filters) Filters.Add(f);
            SetSelected(filters.FirstOrDefault(f => f.Id == select));
        });

    private static List<SavedFilterRow> Rows(IEnumerable<ColumnFilter> filters) =>
        [.. filters.Select(f => new SavedFilterRow(f.Column, f.Op.Sql, f.Value))];

    private async Task GuardAsync(Func<Task> run)
    {
        try { await run(); }
        catch (Exception ex)
        {
            _errors.Log(nameof(SavedFiltersViewModel), _tool, ex);
            await OnUi.InvokeAsync(() => Notice = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }
}
