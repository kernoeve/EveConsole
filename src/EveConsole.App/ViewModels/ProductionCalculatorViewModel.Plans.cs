using System.Collections.ObjectModel;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>What the plan on screen decides for itself, item by item, and keeping it: under a name, and across a restart.</summary>
public partial class ProductionCalculatorViewModel
{
    private readonly ProductionPlanner _planner;
    private readonly AppErrorLogger?   _errors;

    public ProductionPlansViewModel Saved   { get; }
    public PlanCompareViewModel     Compare { get; }

    // ── The whole plan ────────────────────────────────────────────────────────

    /// <summary>What the plan decides item by item. Replaced as a whole, never changed in place.</summary>
    public PlanChoices Choices { get; private set; } = new();

    /// <summary>The plan as last worked out, with its components.</summary>
    public PlannedPlan? Planned
    {
        get => _planned;
        private set
        {
            _planned = value;
            Components.Clear();
            foreach (var c in (value?.Components ?? []).OrderByDescending(c => c.IsProduct).ThenByDescending(c => c.IsBuilt)
                         .ThenBy(c => SdeNames.Type(c.TypeId, c.TypeName), StringComparer.CurrentCulture))
                Components.Add(new PlanComponentRow(this, c));
            foreach (var q in Queue) q.CantBuild = value?.CantBuild.Contains(q.TypeName) == true;
            this.RaisePropertyChanged(nameof(CantBuildText));
            this.RaisePropertyChanged(nameof(HasCantBuild));
            this.RaisePropertyChanged(nameof(UnusedText));
            this.RaisePropertyChanged(nameof(HasUnused));
        }
    }
    private PlannedPlan? _planned;

    public ObservableCollection<PlanComponentRow> Components { get; } = [];

    /// <summary>Everything on screen a plan is made of.</summary>
    public PlanContent Content() => new()
    {
        Items         = [.. Queue.Select(q => new PlanItem(q.TypeId, q.TypeName, q.Quantity, q.MeLevel))],
        ParkId        = SelectedPark?.Id,
        ParkName      = SelectedPark?.Name ?? "",
        IncludeCopies = IncludeBpcCost,
        AtOwnCost     = UseAcquisitionCost,
        SalesTaxPct   = _salesTaxPct,
        FeePct        = _feePct,
        Choices       = Choices,
    };

    public bool   HasCantBuild  => _planned?.CantBuild.Count > 0;
    public string CantBuildText => HasCantBuild
        ? string.Format(IndustryText.PlanCantBuild, string.Join(", ", Queue.Where(q => q.CantBuild).Select(q => q.DisplayName))) : "";

    public bool   HasUnused  => _planned?.Unused > 0;
    public string UnusedText => HasUnused ? string.Format(IndustryText.ChoicesUnused, _planned!.Unused) : "";

    private string _parkNotice = "";
    /// <summary>The park the plan was for is gone, and which one it uses instead.</summary>
    public string ParkNotice
    {
        get => _parkNotice;
        private set { this.RaiseAndSetIfChanged(ref _parkNotice, value); this.RaisePropertyChanged(nameof(HasParkNotice)); }
    }
    public bool HasParkNotice => _parkNotice.Length > 0;

    // ── Figures that go with it ───────────────────────────────────────────────

    public string CashNeededText   => _plan is { } p ? string.Format(IndustryText.FmtIskAmount, p.CashNeeded) : "";
    public bool   CashIsUpperBound => _plan?.CashIsUpperBound == true;

    private void RaiseCashNeeded()
    {
        this.RaisePropertyChanged(nameof(CashNeededText));
        this.RaisePropertyChanged(nameof(CashIsUpperBound));
    }

    public bool   HasWhenSaved   => _plan is not null && Saved.InUse is { Listed.NetCost: > 0 };
    public string CostWhenSaved  => WhenSaved(Saved.InUse?.Listed.NetCost);
    public string ValueWhenSaved => WhenSaved(Saved.InUse?.Listed.MarketValue);
    private static string WhenSaved(decimal? then) =>
        then is { } v ? string.Format(IndustryText.FmtWhenSaved, string.Format(IndustryText.FmtIskAmount, v)) : "";

    private void RaiseWhenSaved()
    {
        this.RaisePropertyChanged(nameof(HasWhenSaved));
        this.RaisePropertyChanged(nameof(CostWhenSaved));
        this.RaisePropertyChanged(nameof(ValueWhenSaved));
    }

    // ── Choices ───────────────────────────────────────────────────────────────

    private void SetChoices(PlanChoices choices)
    {
        Choices = choices;
        this.RaisePropertyChanged(nameof(OwnedMe));
        this.RaisePropertyChanged(nameof(TimesFor));
        this.RaisePropertyChanged(nameof(PricesLocked));
        this.RaisePropertyChanged(nameof(LockPricesText));
        this.RaisePropertyChanged(nameof(HasChoices));
        MarkStale();
    }

    private static Dictionary<int, T> With<T>(Dictionary<int, T> choices, int typeId, T? value) where T : struct
    {
        var changed = new Dictionary<int, T>(choices);
        if (value is { } v) changed[typeId] = v; else changed.Remove(typeId);
        return changed;
    }

    public void ChooseBuild(int typeId, bool? build) => SetChoices(Choices with { Build = With(Choices.Build, typeId, build) });
    public void ChooseMe(int typeId, int? me)        => SetChoices(Choices with { Me    = With(Choices.Me, typeId, me) });

    /// <summary>What was paid for a material; null for the plan's usual price.</summary>
    public void ChoosePaid(int typeId, decimal? paid) => SetChoices(Choices with { Paid = With(Choices.Paid, typeId, paid) });

    /// <summary>A decryptor, or null to go back to the settings. A queued item is then built at the ME that one leaves the copy with, and pays for it.</summary>
    public void ChooseDecryptor(PlanComponent item, PlanDecryptor? chosen)
    {
        if (chosen is not null && Queue.FirstOrDefault(q => q.TypeId == item.TypeId) is { } queued)
        {
            queued.MeLevel = chosen.Me;
            IncludeBpcCost = true;
        }
        SetChoices(Choices with { Decryptors = With(Choices.Decryptors, item.TypeId, chosen?.TypeId) });
    }

    /// <summary>What each decryptor would come to, or why that can't be said.</summary>
    public async Task<(List<PlanDecryptor> Found, string Problem)> CompareDecryptorsAsync(PlanComponent item)
    {
        if (SelectedPark is not { } park) return ([], "");
        try { return (await _planner.CompareDecryptorsAsync(Content(), park.Id, item.TypeId, item.Needed), ""); }
        catch (Exception ex)
        {
            _errors?.Log(nameof(ProductionCalculatorViewModel), "comparing decryptors", ex);
            return ([], string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    public string DecryptorName(int typeId) =>
        typeId == 0 ? IndustryText.CompareNoDecryptor : SdeNames.Type(typeId, _planned?.DecryptorNames.GetValueOrDefault(typeId) ?? "");

    public bool HasChoices => Choices.Build.Count + Choices.Me.Count + Choices.Decryptors.Count + Choices.Paid.Count > 0;

    public ReactiveCommand<Unit, Unit> ClearChoicesCommand { get; private set; } = null!;

    private void ClearChoices()
    {
        SetChoices(Choices with { Build = [], Me = [], Decryptors = [], Paid = [] });
        foreach (var row in Components) row.Refresh();
    }

    public bool OwnedMe { get => Choices.OwnedMe; set { if (value != Choices.OwnedMe) SetChoices(Choices with { OwnedMe = value }); } }

    // ── Whose skills the job times are for ────────────────────────────────────

    public ObservableCollection<Choice<long>> TimesForChoices { get; } = [new(0, IndustryText.TimesAllV)];

    public Choice<long>? TimesFor
    {
        get => TimesForChoices.FirstOrDefault(c => c.Value == (Choices.TimesFor ?? 0)) ?? TimesForChoices[0];
        set
        {
            if (value is null || value.Value == (Choices.TimesFor ?? 0)) return;   // null while the list is filled
            SetChoices(Choices with { TimesFor = value.Value == 0 ? null : value.Value });
        }
    }

    private async Task LoadCharactersAsync()
    {
        var all = await _planner.CharactersAsync();
        await OnUi.InvokeAsync(() =>
        {
            ListSync.Sync(TimesForChoices, [new(0, IndustryText.TimesAllV), .. all], c => c);
            this.RaisePropertyChanged(nameof(TimesFor));
        });
    }

    // ── Locked prices ─────────────────────────────────────────────────────────

    public string LockPricesText => Choices.LockedAt is { } at ? string.Format(IndustryText.FmtLockPricesSince, at.LocalDateTime) : IndustryText.LockPrices;

    /// <summary>Keeps the plan at the prices it has now, worked out first where it is out of date.</summary>
    public bool PricesLocked
    {
        get => Choices.Locked is not null;
        set
        {
            if (value == PricesLocked) return;
            if (value) _ = LockPricesAsync();
            else SetChoices(Choices with { Locked = null, LockedAt = null });
        }
    }

    private async Task LockPricesAsync()
    {
        if ((_plan is null || IsStale) && !await CalculateAsync() || _plan is null || IsStale) { this.RaisePropertyChanged(nameof(PricesLocked)); return; }   // nothing queued, it failed or was overtaken: the box goes back
        SetChoices(Choices with { Locked = new(_plan.Prices), LockedAt = AppClock.UtcNow });
        await CalculateAsync();   // the same figures, now marked as locked
    }

    // ── Opening and saving ────────────────────────────────────────────────────

    public Task OpenPlanAsync(long id) => Saved.OpenByIdAsync(id);

    private async Task<PlanToSave?> PlanToSaveAsync()
    {
        if (Queue.Count == 0) return null;
        var inUse = Saved.InUse;
        if (_plan is null || IsStale) await CalculateAsync();
        // ⚠️ Another plan was opened, or the queue cleared, while it was worked out: what is on screen now isn't what was to be saved.
        if (!ReferenceEquals(inUse, Saved.InUse) || Queue.Count == 0) return null;
        return new PlanToSave(Content(), _plan?.NetCost ?? 0, _plan?.TotalMarketValue ?? 0);
    }

    private bool _isOpening;
    private int? _defaultParkId;

    private async Task OpenContentAsync(PlanContent content)
    {
        await OnUi.InvokeAsync(() => Show(content));
        await CalculateAsync();
    }

    private void Show(PlanContent content)
    {
        DropCalculation();
        _isOpening = true;
        try
        {
            Planned = null;
            Plan    = null;
            IsStale = false;
            Status  = "";
            Queue.Clear();
            foreach (var i in content.Items) Queue.Add(NewEntry(i.TypeId, i.Name, i.Quantity, i.Me));
            IncludeBpcCost     = content.IncludeCopies;
            UseAcquisitionCost = content.AtOwnCost;
            SalesTaxPct        = content.SalesTaxPct;
            FeePct             = content.FeePct;
            SetChoices(content.Choices);
            if (Parks.FirstOrDefault(p => p.Id == content.ParkId) is { } park) { SelectedPark = park; ParkNotice = ""; }
            else if (content.ParkId is not null && _defaultParkId is { } fallback && Parks.FirstOrDefault(p => p.Id == fallback) is { } usual)
            {
                SelectedPark = usual;
                ParkNotice   = string.Format(IndustryText.PlanParkGone, content.ParkName, usual.Name);
            }
        }
        finally { _isOpening = false; }
        ContentChanged();
    }

    // ── Kept across a restart ─────────────────────────────────────────────────

    /// <summary>⚠️ One calculator of this app keeps its queue: a second one, opened beside it, starts empty and leaves the kept one alone.</summary>
    private static ProductionCalculatorViewModel? s_keeper;
    private bool _isStarted;
    private readonly Subject<Unit> _contentChanged = new();

    private void StartPlans()
    {
        ClearChoicesCommand = ReactiveCommand.Create(ClearChoices);
        Saved.WhenAnyValue(s => s.InUse).Subscribe(_ => RaiseWhenSaved());
        var keeps = Interlocked.CompareExchange(ref s_keeper, this, null) is null;
        if (keeps)
            _life.Keep(_contentChanged.Merge(Saved.WhenAnyValue(s => s.InUse).Select(_ => Unit.Default)).Throttle(TimeSpan.FromSeconds(1))
                .ObserveOn(RxSchedulers.MainThreadScheduler).Subscribe(_ => KeepQueue()));
        _life.OnChanged(DataArea.Owners, () => _ = GuardAsync(LoadCharactersAsync));
        _ = GuardAsync(() => StartAsync(keeps));
    }

    private void StopPlans()
    {
        if (!ReferenceEquals(s_keeper, this)) return;
        KeepQueue();
        s_keeper = null;
    }

    private async Task StartAsync(bool keeps)
    {
        await Task.WhenAll(LoadParksAsync(), LoadCharactersAsync(), Saved.RefreshAsync());
        if (keeps && ProductionPlanStore.Decode(UiState.Get(UiState.ProdCalcQueue)) is { Items.Count: > 0 } kept)
        {
            var taken = false;
            // Not over what another tool queued here meanwhile.
            await OnUi.InvokeAsync(() => { if (Queue.Count > 0) return; Show(kept); taken = true; });
            if (taken && UiState.GetLong(UiState.ProdCalcPlan, 0) is > 0 and var id)
            {
                await Saved.TakeUpAsync(id);
                await OnUi.InvokeAsync(ContentChanged);
            }
        }
        _isStarted = true;
    }

    private void KeepQueue()
    {
        if (!_isStarted) return;
        UiState.Set(UiState.ProdCalcQueue, Queue.Count > 0 ? ProductionPlanStore.Encode(Content()) : null);
        UiState.SetLong(UiState.ProdCalcPlan, Saved.InUse?.Listed.Id);
    }

    private void ContentChanged()
    {
        Saved.Shows(Content());
        _contentChanged.OnNext(Unit.Default);
    }

    private async Task GuardAsync(Func<Task> run)
    {
        try { await run(); }
        catch (Exception ex)
        {
            _errors?.Log(nameof(ProductionCalculatorViewModel), "production plans", ex);
            await OnUi.InvokeAsync(() => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }
}
