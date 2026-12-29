using System.Collections.ObjectModel;
using System.Reactive;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>One figure of two plans, side by side.</summary>
/// <param name="Good">Whether the other plan is better by it, or null when it isn't a question of better or worse.</param>
public sealed record PlanCompareRow(string Label, string This, string Other, string Difference, bool? Good)
{
    public bool IsGood => Good == true;
    public bool IsBad  => Good == false;
}

/// <summary>The Compare tab: the plan on screen beside a saved one, or beside itself built elsewhere or with its components bought.</summary>
public sealed class PlanCompareViewModel : ReactiveObject
{
    private const long ThisPlan = 0, ThisBought = -1;

    private readonly ProductionPlanner             _planner;
    private readonly ProductionPlanStore           _store;
    private readonly ProductionCalculatorViewModel _calc;
    private readonly AppErrorLogger?               _errors;

    public PlanCompareViewModel(ProductionCalculatorViewModel calc, ProductionPlanner planner, ProductionPlanStore store, AppErrorLogger? errors)
    {
        (_calc, _planner, _store, _errors) = (calc, planner, store, errors);
        _with = With[0];
        _at   = At[0];
        CompareCommand = ReactiveCommand.CreateFromTask(CompareAsync, this.WhenAnyValue(x => x.IsBusy, busy => !busy));
    }

    public ObservableCollection<Choice<long>> With { get; } = [new(ThisPlan, IndustryText.CompareThisPlan), new(ThisBought, IndustryText.CompareThisBought)];
    public ObservableCollection<Choice<int>>  At   { get; } = [new(0, IndustryText.CompareOwnPark)];

    private Choice<long>? _with;
    public Choice<long>? SelectedWith { get => _with; set => this.RaiseAndSetIfChanged(ref _with, value); }

    private Choice<int>? _at;
    public Choice<int>? SelectedAt { get => _at; set => this.RaiseAndSetIfChanged(ref _at, value); }

    public ObservableCollection<PlanCompareRow> Rows { get; } = [];
    public bool HasRows => Rows.Count > 0;

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    private string _notice = "";
    public string Notice { get => _notice; private set => this.RaiseAndSetIfChanged(ref _notice, value); }

    public ReactiveCommand<Unit, Unit> CompareCommand { get; }

    /// <summary>The saved plans and the parks as they are now.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            var plans = await _store.ListAsync();
            await OnUi.InvokeAsync(() =>
            {
                var (with, at) = (_with?.Value ?? ThisPlan, _at?.Value ?? 0);
                ListSync.Sync(With, [new(ThisPlan, IndustryText.CompareThisPlan), new(ThisBought, IndustryText.CompareThisBought), .. plans.Select(p => new Choice<long>(p.Id, p.Name))], c => c);
                ListSync.Sync(At, [new(0, IndustryText.CompareOwnPark), .. _calc.Parks.Select(p => new Choice<int>(p.Id, p.Name))], c => c);
                SelectedWith = With.FirstOrDefault(c => c.Value == with) ?? With[0];
                SelectedAt   = At.FirstOrDefault(c => c.Value == at) ?? At[0];
            });
        }
        catch (Exception ex) { Failed(ex); }
    }

    /// <summary>What was compared no longer is what is on screen.</summary>
    public void Clear()
    {
        if (Rows.Count == 0 && Notice.Length == 0) return;
        Rows.Clear();
        Notice = "";
        this.RaisePropertyChanged(nameof(HasRows));
    }

    private async Task CompareAsync()
    {
        if (_calc.Planned is not { } mine || _calc.SelectedPark is not { } park || _with is null || _at is null) return;
        IsBusy = true;
        try
        {
            var content = _with.Value switch
            {
                ThisPlan   => _calc.Content(),
                ThisBought => ProductionPlanner.AllBought(_calc.Content(), mine),
                var id     => (await _store.OpenAsync(id))?.Content,
            };
            if (content is null) { Clear(); Notice = IndustryText.SavedPlanUnreadable; return; }

            // Its own park, unless another was picked or its own is gone.
            var notice = "";
            var at     = _at.Value != 0 ? _at.Value : content.ParkId ?? 0;
            if (_calc.Parks.All(p => p.Id != at))
            {
                if (content.ParkName.Length > 0) notice = string.Format(IndustryText.PlanParkGone, content.ParkName, park.Name);
                at = park.Id;
            }
            var other = await _planner.PlanAsync(content, at, _calc.MissingMode);
            if (other.CantBuild.Count > 0) notice = string.Join(Environment.NewLine, new[] { notice, string.Format(IndustryText.PlanCantBuild, string.Join(", ", other.CantBuild)) }.Where(n => n.Length > 0));
            Rows.Clear();
            foreach (var row in RowsOf(mine.Plan, other.Plan)) Rows.Add(row);
            Notice = notice;
            this.RaisePropertyChanged(nameof(HasRows));
        }
        catch (Exception ex) { Failed(ex); }
        finally { IsBusy = false; }
    }

    private void Failed(Exception ex)
    {
        _errors?.Log(nameof(PlanCompareViewModel), "comparing production plans", ex);
        Notice = string.Format(CommonText.ErrorWithMessage, ex.Message);
    }

    public static IEnumerable<PlanCompareRow> RowsOf(ProductionPlan mine, ProductionPlan other)
    {
        yield return Isk(IndustryText.TabRawMaterials,    mine.TotalRawMaterialCost, other.TotalRawMaterialCost, moreIsGood: false);
        yield return Isk(IndustryText.CompareColJobCost,  mine.TotalJobCost,         other.TotalJobCost,         moreIsGood: false);
        yield return Isk(IndustryText.CompareColLeftovers, mine.TotalLeftoverValue,  other.TotalLeftoverValue,   moreIsGood: null);
        yield return Isk(IndustryText.KpiNetCost,         mine.NetCost,              other.NetCost,              moreIsGood: false);
        yield return Isk(IndustryText.KpiMarketValue,     mine.TotalMarketValue,     other.TotalMarketValue,     moreIsGood: true);
        yield return Isk(IndustryText.KpiProfit,          mine.TotalProfit,          other.TotalProfit,          moreIsGood: true);
        yield return Row(IndustryText.ColMargin, (double)mine.TotalMargin, (double)other.TotalMargin, v => $"{v:F1}%", true);
        yield return Isk(IndustryText.KpiCashNeeded,      mine.CashNeeded,           other.CashNeeded,           moreIsGood: false);
        yield return Row(IndustryText.KpiRawVolume, mine.TotalRawMaterialVolume, other.TotalRawMaterialVolume, v => $"{v:N0} m³", false);
        yield return Row(IndustryText.KpiJobTime, mine.LongestChainSeconds, other.LongestChainSeconds, Time, false);
        yield return Row(IndustryText.CompareAllJobTime, mine.TotalJobSeconds, other.TotalJobSeconds, Time, false);

        static string Time(double seconds) => seconds > 0 ? PlanTime.Format(seconds) : "—";
        static PlanCompareRow Isk(string label, decimal a, decimal b, bool? moreIsGood) => Row(label, (double)a, (double)b, v => $"{v:N0} ISK", moreIsGood);
        static PlanCompareRow Row(string label, double a, double b, Func<double, string> text, bool? moreIsGood)
        {
            var more = b - a;
            var same = text(a) == text(b);
            return new PlanCompareRow(label, text(a), text(b), same ? "—" : (more > 0 ? "+" : "−") + text(Math.Abs(more)), same || moreIsGood is null ? null : more > 0 == moreIsGood);
        }
    }
}
