using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The route planner's saved routes: the list to pick from, and saving, updating, renaming and deleting them. The route itself is the
/// planner's, which hands over what it shows (<see cref="Current"/>) and opens what is picked (<see cref="Open"/>).
/// </summary>
public sealed class SavedRoutesViewModel : ReactiveObject
{
    private readonly SavedRouteStore _store;
    private readonly AppErrorLogger? _errors;

    public SavedRoutesViewModel(SavedRouteStore store, AppErrorLogger? errors)
    {
        (_store, _errors) = (store, errors);
        SaveNewCommand = ReactiveCommand.CreateFromTask(SaveNewAsync);
        UpdateCommand  = ReactiveCommand.CreateFromTask(UpdateAsync);
        RenameCommand  = ReactiveCommand.CreateFromTask(RenameAsync);
        DeleteCommand  = ReactiveCommand.CreateFromTask(DeleteAsync);
        _ = GuardAsync(() => ReloadAsync(null));
    }

    // ── Handed over by the planner and its view ───────────────────────────────

    /// <summary>The route as it stands on screen, planned first so its jumps are known; null when there is none to save.</summary>
    public Func<Task<(RouteTrip Trip, int Jumps)?>>? Current { get; set; }

    /// <summary>Shows a saved route and plans it.</summary>
    public Func<NamedRoute, Task>? Open { get; set; }

    public Func<string, Task<bool>>? ConfirmDelete { get; set; }

    // ── The list ──────────────────────────────────────────────────────────────

    public ObservableCollection<NamedRoute> Routes { get; } = [];

    private NamedRoute? _selected;

    /// <summary>The saved route in use. Picking one opens it.</summary>
    public NamedRoute? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected)) return;
            SetSelected(value);
            if (value is not null && Open is not null) _ = GuardAsync(() => Open(value));
        }
    }

    private void SetSelected(NamedRoute? value)
    {
        this.RaiseAndSetIfChanged(ref _selected, value, nameof(Selected));
        this.RaisePropertyChanged(nameof(HasSelected));
        Name      = value?.Name ?? "";
        Notice    = "";
        IsChanged = false;
    }

    public bool HasSelected => _selected is not null;

    private string _name = "";
    public string Name { get => _name; set => this.RaiseAndSetIfChanged(ref _name, value); }

    private bool _isChanged;
    /// <summary>The route on screen is no longer the saved one.</summary>
    public bool IsChanged { get => _isChanged; private set => this.RaiseAndSetIfChanged(ref _isChanged, value); }

    private string _notice = "";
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

    /// <summary>Reads the list again, as another PC on the same database may have added to it.</summary>
    public Task RefreshAsync() => GuardAsync(async () =>
    {
        var routes = await _store.ListAsync();
        // Only when something differs: the list is open while this runs, and refilling it moves what is under the pointer.
        if (!routes.Select(Kept).SequenceEqual(Routes.Select(Kept))) await FillAsync(routes, _selected?.Id);

        static string Kept(NamedRoute r) => $"{r.Id} {r.Name} {string.Join(',', r.Trip.Stops)} {r.Trip with { Stops = [] }}";
    });

    /// <summary>The planner now shows this route.</summary>
    public void Shows(RouteTrip trip) => IsChanged = _selected is { } s && !trip.SameAs(s.Trip);

    /// <summary>The route was cleared: none is in use, and the saved ones stay.</summary>
    public void Cleared() => SetSelected(null);

    // ── Actions ───────────────────────────────────────────────────────────────

    private Task SaveNewAsync() => GuardAsync(async () =>
    {
        if (!Named(out var name, except: null) || await CurrentAsync() is not { } route) return;
        await ReloadAsync(await _store.SaveAsync(null, name, route.Trip, route.Jumps));
    });

    private Task UpdateAsync() => GuardAsync(async () =>
    {
        if (_selected is not { } s || await CurrentAsync() is not { } route) return;
        await ReloadAsync(await _store.SaveAsync(s.Id, s.Name, route.Trip, route.Jumps));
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
        if (ConfirmDelete is null || !await ConfirmDelete(string.Format(MapText.ConfirmDeleteSavedRoute, s.Name))) return;
        await _store.DeleteAsync(s.Id);
        await ReloadAsync(null);   // the route on screen stays: only the name for it is gone
    });

    private async Task<(RouteTrip Trip, int Jumps)?> CurrentAsync()
    {
        var route = Current is null ? null : await Current();
        if (route is null) Notice = MapText.SavedRouteNothing;
        return route;
    }

    private bool Named(out string name, long? except)
    {
        var typed = name = Name.Trim();
        if (typed.Length == 0) { Notice = MapText.SavedRouteNoName; return false; }
        if (Routes.Any(r => r.Id != except && string.Equals(r.Name, typed, StringComparison.OrdinalIgnoreCase)))
        {
            Notice = string.Format(MapText.SavedRouteNameTaken, typed);
            return false;
        }
        return true;
    }

    /// <summary>Reads the list again, and marks one as in use without opening it a second time.</summary>
    private async Task ReloadAsync(long? select) => await FillAsync(await _store.ListAsync(), select);

    private async Task FillAsync(List<NamedRoute> routes, long? select) => await OnUi.InvokeAsync(() =>
    {
        // ⚠️ None chosen while the list is filled: emptying a list under a chosen entry makes the picker set null itself.
        SetSelected(null);
        Routes.Clear();
        foreach (var r in routes) Routes.Add(r);
        SetSelected(routes.FirstOrDefault(r => r.Id == select));
        ListRead?.Invoke();
    });

    /// <summary>The list was filled again: the planner says anew whether its route is the saved one.</summary>
    public Action? ListRead { get; set; }

    private async Task GuardAsync(Func<Task> run)
    {
        try { await run(); }
        catch (Exception ex)
        {
            _errors?.Log(nameof(SavedRoutesViewModel), "saved routes", ex);
            await OnUi.InvokeAsync(() => Notice = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }
}
