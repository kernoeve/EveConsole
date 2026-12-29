using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>A plan ready to be saved, with what it costs and is worth today.</summary>
public sealed record PlanToSave(PlanContent Content, decimal NetCost, decimal MarketValue);

/// <summary>
/// The calculator's saved plans: the list to pick from, and saving, renaming and deleting them. What is in a plan is the calculator's,
/// which hands over what it shows (<see cref="Current"/>) and shows what is picked (<see cref="Open"/>).
/// </summary>
public sealed class ProductionPlansViewModel : ReactiveObject
{
    private readonly ProductionPlanStore _store;
    private readonly AppErrorLogger?     _errors;

    public ProductionPlansViewModel(ProductionPlanStore store, AppErrorLogger? errors)
    {
        (_store, _errors) = (store, errors);
        SaveNewCommand = ReactiveCommand.CreateFromTask(SaveNewAsync);
        UpdateCommand  = ReactiveCommand.CreateFromTask(UpdateAsync);
        RenameCommand  = ReactiveCommand.CreateFromTask(RenameAsync);
        DeleteCommand  = ReactiveCommand.CreateFromTask(DeleteAsync);
    }

    // ── Handed over by the calculator and its view ────────────────────────────

    /// <summary>What is on screen, calculated first where it is out of date; null with nothing queued.</summary>
    public Func<Task<PlanToSave?>>? Current { get; set; }

    /// <summary>Shows a plan and calculates it.</summary>
    public Func<PlanContent, Task>? Open { get; set; }

    /// <summary>What is on screen would be lost if another plan took its place.</summary>
    public Func<bool>? IsUnsaved { get; set; }

    /// <summary>Asks, with a title and a question.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    // ── The list ──────────────────────────────────────────────────────────────

    public ObservableCollection<PlanListed> Plans { get; } = [];

    private PlanListed? _selected;

    /// <summary>The saved plan in use. Picking one opens it.</summary>
    public PlanListed? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected)) return;
            var before = _selected;
            this.RaiseAndSetIfChanged(ref _selected, value);
            if (value is not null) _ = GuardAsync(() => OpenAsync(value.Id, before));
        }
    }

    private NamedPlan? _inUse;

    /// <summary>The saved plan in use as it was saved, or null when what is on screen has not been.</summary>
    public NamedPlan? InUse
    {
        get => _inUse;
        private set
        {
            _inUse    = value;
            _selected = value is null ? null : Plans.FirstOrDefault(p => p.Id == value.Listed.Id);
            Name      = value?.Listed.Name ?? "";
            Notice    = "";
            IsChanged = false;
            this.RaisePropertyChanged(nameof(InUse));
            this.RaisePropertyChanged(nameof(Selected));
            this.RaisePropertyChanged(nameof(HasSelected));
        }
    }

    public bool HasSelected => _inUse is not null;

    private string _name = "";
    public string Name { get => _name; set => this.RaiseAndSetIfChanged(ref _name, value); }

    private bool _isChanged;
    /// <summary>What is on screen is no longer the saved plan.</summary>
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
        var plans = await _store.ListAsync();
        await OnUi.InvokeAsync(() => Fill(plans));
    });

    /// <summary>⚠️ Only when something differs: the list is open while this runs, and refilling it moves what is under the pointer.</summary>
    private void Fill(List<PlanListed> plans)
    {
        if (!plans.SequenceEqual(Plans))
        {
            // None chosen while it is filled: emptying a list under a chosen entry makes the picker choose none itself.
            _selected = null;
            this.RaisePropertyChanged(nameof(Selected));
            Plans.Clear();
            foreach (var p in plans) Plans.Add(p);
        }
        _selected = _inUse is null ? null : Plans.FirstOrDefault(p => p.Id == _inUse.Listed.Id);
        this.RaisePropertyChanged(nameof(Selected));
    }

    /// <summary>The calculator now shows this.</summary>
    public void Shows(PlanContent content) => IsChanged = _inUse is { } plan && !ProductionPlanStore.IsSame(plan.Content, content);

    /// <summary>The queue was cleared: no plan is in use, and the saved ones stay.</summary>
    public void Cleared() => InUse = null;

    /// <summary>The plan that was in use when the app was last closed. What is on screen may have been changed since it was saved.</summary>
    public Task TakeUpAsync(long id) => GuardAsync(async () =>
    {
        var plan = await _store.OpenAsync(id);
        await OnUi.InvokeAsync(() => InUse = plan);
    });

    /// <summary>Opens a plan by its id, as picking it in the list does.</summary>
    public Task OpenByIdAsync(long id) => GuardAsync(async () =>
    {
        var plans = await _store.ListAsync();
        await OnUi.InvokeAsync(() => Fill(plans));
        await OpenAsync(id, _selected);
    });

    // ── Actions ───────────────────────────────────────────────────────────────

    private async Task OpenAsync(long id, PlanListed? before)
    {
        var plan = await _store.OpenAsync(id);
        if (plan is null)
        {
            var plans = await _store.ListAsync();
            await OnUi.InvokeAsync(() => { Fill(plans); Notice = IndustryText.SavedPlanUnreadable; });
            return;
        }
        if (IsUnsaved?.Invoke() == true
            && (Confirm is null || !await Confirm(IndustryText.TitleOpenSavedPlan, string.Format(IndustryText.ConfirmOpenSavedPlan, plan.Listed.Name))))
        {
            await OnUi.InvokeAsync(() => { _selected = before; this.RaisePropertyChanged(nameof(Selected)); });
            return;
        }
        await OnUi.InvokeAsync(() => InUse = plan);
        if (Open is not null) await Open(plan.Content);
    }

    private Task SaveNewAsync() => GuardAsync(async () =>
    {
        if (!Named(out var name, except: null) || await CurrentAsync() is not { } plan) return;
        if (await _store.SaveAsync(null, null, name, plan.Content, plan.NetCost, plan.MarketValue) is { } saved) await SavedAsync(saved, plan.Content);
    });

    private Task UpdateAsync() => GuardAsync(async () =>
    {
        if (_inUse is not { Listed: var s } || await CurrentAsync() is not { } plan) return;
        var saved = await _store.SaveAsync(s.Id, s.Revision, s.Name, plan.Content, plan.NetCost, plan.MarketValue);
        if (saved is null)
        {
            // Saved by another PC since it was opened here: neither is thrown away without asking.
            if (Confirm is null || !await Confirm(IndustryText.TitleSavedPlanChanged, string.Format(IndustryText.ConfirmSavedPlanChanged, s.Name))) return;
            saved = await _store.SaveAsync(s.Id, null, s.Name, plan.Content, plan.NetCost, plan.MarketValue);
        }
        if (saved is not null) await SavedAsync(saved, plan.Content);
    });

    private Task RenameAsync() => GuardAsync(async () =>
    {
        if (_inUse is not { } plan || !Named(out var name, except: plan.Listed.Id)) return;
        await _store.RenameAsync(plan.Listed.Id, name);
        var plans = await _store.ListAsync();
        await OnUi.InvokeAsync(() =>
        {
            var changed = IsChanged;
            Fill(plans);
            InUse     = plan with { Listed = plan.Listed with { Name = name } };
            IsChanged = changed;
        });
    });

    private Task DeleteAsync() => GuardAsync(async () =>
    {
        if (_inUse is not { Listed: var s }) return;
        if (Confirm is null || !await Confirm(IndustryText.TitleDeleteSavedPlan, string.Format(IndustryText.ConfirmDeleteSavedPlan, s.Name))) return;
        await _store.DeleteAsync(s.Id);
        var plans = await _store.ListAsync();
        await OnUi.InvokeAsync(() => { InUse = null; Fill(plans); });   // what is on screen stays: only the name for it is gone
    });

    private async Task SavedAsync(PlanListed saved, PlanContent content)
    {
        var plans = await _store.ListAsync();
        await OnUi.InvokeAsync(() => { Fill(plans); InUse = new NamedPlan(saved, content); });
    }

    private async Task<PlanToSave?> CurrentAsync()
    {
        var before = _inUse;
        var plan   = Current is null ? null : await Current();
        if (plan is null && ReferenceEquals(before, _inUse)) Notice = IndustryText.SavedPlanNothing;
        return plan;
    }

    private bool Named(out string name, long? except)
    {
        var typed = name = Name.Trim();
        if (typed.Length == 0) { Notice = IndustryText.SavedPlanNoName; return false; }
        if (Plans.Any(p => p.Id != except && string.Equals(p.Name, typed, StringComparison.OrdinalIgnoreCase)))
        {
            Notice = string.Format(IndustryText.SavedPlanNameTaken, typed);
            return false;
        }
        return true;
    }

    private async Task GuardAsync(Func<Task> run)
    {
        try { await run(); }
        catch (Exception ex)
        {
            _errors?.Log(nameof(ProductionPlansViewModel), "saved production plans", ex);
            await OnUi.InvokeAsync(() => Notice = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }
}
