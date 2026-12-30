using EveConsole.Themes;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
using SkiaSharp;
using Avalonia.Media;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>One industry job that produced, or will produce, something the operation sells.</summary>
public sealed class FinalProductJobVm
{
    public int    JobId  { get; init; }
    public int    TypeId { get; init; }
    public string Item   { get; init; } = "";
    public string Source { get; init; } = "";   // why it is on this list
    public string Status { get; init; } = "";

    public int    Runs      { get; init; }
    public long   Units     { get; init; }
    public string UnitsText => Units.ToString("N0");

    public DateTime Started   { get; init; }
    public DateTime Completed { get; init; }
    public string StartedText   => Started.ToString("yyyy-MM-dd");
    public string CompletedText => Completed.ToString("yyyy-MM-dd");

    /// <summary>Sorted on the tick count: the column shows a date, and two jobs finishing on one
    /// day are not interchangeable.</summary>
    public long CompletedSort => Completed.Ticks;

    public double BuildCost   { get; init; }
    public double MarketValue { get; init; }

    /// <summary>⚠️ POTENTIAL. Nothing here has been sold — these are jobs, and the market value
    /// is what the output would fetch, not what anybody paid.</summary>
    public double PotentialProfit => MarketValue - BuildCost;

    public string BuildText  => BuildCost   > 0 ? MarketFmt.Isk(BuildCost)   : "—";
    public string MarketText => MarketValue > 0 ? MarketFmt.Isk(MarketValue) : "—";
    public string ProfitText => BuildCost > 0 || MarketValue > 0
                              ? MarketFmt.Isk(PotentialProfit) : "—";

    public IBrush ProfitColor => PotentialProfit >= 0 ? Palette.Good : Palette.Bad;

    public double ProfitPctRaw => BuildCost > 0 ? PotentialProfit / BuildCost * 100 : double.MinValue;
    public string ProfitPct    => BuildCost > 0 ? $"{PotentialProfit / BuildCost * 100:N1}%" : "—";
}

public sealed record ChartGrain(string Label, string Key)
{
    public override string ToString() => Label;
}

public sealed record ValuationMode(string Label, string Key)
{
    public override string ToString() => Label;
}

/// <summary>
/// What the worklist is ultimately for: the things the operation sells.
///
/// <para>The rest of the tool is about the work in front of you. This is the record of what that
/// work produced — every job, past and running, whose output is a final product or something a
/// buyer has ordered, with what it cost and what it would be worth.</para>
///
/// <para>⚠️ Two sources of "final", because neither is complete on its own. The inventory rules
/// carry a hand-set final-product flag, which is the operation's own statement of what it sells;
/// but an order can name anything, and a T2 rig or a batch of battleships sold to one buyer never
/// appears in those rules. Taking the union means the list matches what was actually made rather
/// than what was configured.</para>
/// </summary>
public class WorklistFinalProductsViewModel : ReactiveObject
{
    public const string ValuationKey = "worklist.final_products.valuation";
    public const string OverBuildKey = "worklist.final_products.over_build_pct";

    private readonly FinalProductsService  _finalProducts;
    private readonly AppPreferencesService _prefs;
    private readonly AppErrorLogger _errorLogger;

    /// <summary>Everything the database said, before a valuation or a date range is applied. Held
    /// so changing either does not go back for figures that have not moved.</summary>
    private List<FinalProductJob> _all = [];

    public ObservableCollection<FinalProductJobVm> Jobs { get; } = [];

    public IReadOnlyList<ChartGrain> Grains { get; } =
    [
        new(WorklistText.GrainDaily,   "d"),
        new(WorklistText.GrainWeekly,  "w"),
        new(WorklistText.GrainMonthly, "m"),
    ];

    public IReadOnlyList<ValuationMode> Valuations { get; } =
    [
        new(WorklistText.ValuationMarket,    "market"),
        new(WorklistText.ValuationOverBuild, "pct"),
    ];

    private ChartGrain _grain;
    public ChartGrain Grain
    {
        get => _grain;
        set { this.RaiseAndSetIfChanged(ref _grain, value ?? Grains[0]); BuildCharts(); }
    }

    private ValuationMode _valuation;
    public ValuationMode Valuation
    {
        get => _valuation;
        set
        {
            this.RaiseAndSetIfChanged(ref _valuation, value ?? Valuations[0]);
            this.RaisePropertyChanged(nameof(IsOverBuild));
            _ = _prefs.SetAsync(ValuationKey, _valuation.Key);
            Apply();
        }
    }

    /// <summary>Whether the percentage box applies. Bound to its visibility, so the box is absent
    /// rather than disabled when the market is what is being quoted.</summary>
    public bool IsOverBuild => Valuation.Key == "pct";

    private int _overBuildPercent;
    public int OverBuildPercent
    {
        get => _overBuildPercent;
        set
        {
            this.RaiseAndSetIfChanged(ref _overBuildPercent, value);
            _ = _prefs.SetAsync(OverBuildKey, value.ToString(CultureInfo.InvariantCulture));
            if (IsOverBuild) Apply();
        }
    }

    private string _from;
    public string From
    {
        get => _from;
        set { this.RaiseAndSetIfChanged(ref _from, value ?? ""); Apply(); }
    }

    private string _thru = "";
    public string Thru
    {
        get => _thru;
        set { this.RaiseAndSetIfChanged(ref _thru, value ?? ""); Apply(); }
    }

    private string _status = "";
    public string StatusText { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private bool _loading;
    public bool IsLoading { get => _loading; private set => this.RaiseAndSetIfChanged(ref _loading, value); }

    private ISeries[] _marketSeries = [];
    public ISeries[] MarketSeries { get => _marketSeries; private set => this.RaiseAndSetIfChanged(ref _marketSeries, value); }

    private ISeries[] _profitSeries = [];
    public ISeries[] ProfitSeries { get => _profitSeries; private set => this.RaiseAndSetIfChanged(ref _profitSeries, value); }

    public Axis[] XAxes { get; } =
    [
        new Axis
        {
            Labeler = v =>
            {
                var t = (long)v;
                return t < DateTime.MinValue.Ticks || t > DateTime.MaxValue.Ticks
                    ? "" : new DateTime(t).ToString(CommonText.DateMonthDay);
            },
            UnitWidth       = TimeSpan.FromDays(1).Ticks,
            MinStep         = TimeSpan.FromDays(1).Ticks,
            TextSize        = FontSizes.Small,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    public Axis[] YAxes { get; } =
    [
        new Axis
        {
            Labeler         = IskText.Axis,
            TextSize        = FontSizes.Small,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    public WorklistFinalProductsViewModel(FinalProductsService finalProducts,
                                          AppPreferencesService prefs,
                                          AppErrorLogger errorLogger)
    {
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _finalProducts = finalProducts;
        _prefs         = prefs;
        _errorLogger   = errorLogger;

        // ⚠️ Weekly, not Daily. Jobs land in ones and twos, so a daily chart is mostly gaps with
        // the occasional spike — true, and unreadable as a trend. A week is the smallest bucket
        // that usually has something in it.
        _grain = Grains[1];

        // Restored rather than defaulted: which valuation someone works in is a standing
        // preference, not a per-visit choice, and re-picking it every session is friction.
        var savedMode = prefs.Get(ValuationKey);
        _valuation = Valuations.FirstOrDefault(v => v.Key == savedMode) ?? Valuations[0];

        _overBuildPercent =
            int.TryParse(prefs.Get(OverBuildKey), NumberStyles.Integer,
                         CultureInfo.InvariantCulture, out var pct) && pct > 0
                ? pct
                : 15;

        // A year back, so the charts open on something worth looking at. Blank "thru" because the
        // interesting end of this list is the jobs that have not finished yet.
        _from = AppClock.UtcDateTime.Date.AddYears(-1).ToString("yyyy-MM-dd");

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (IsLoading) return;
        IsLoading = true;

        try
        {
            _all = await Task.Run(() => _finalProducts.JobsAsync(ct), ct);

            // Apply names each row's item in the interface language; wait for the names once, so
            // a tab opened right after start does not show them in English.
            await SdeNames.EnsureLoadedAsync(ct);
            Apply();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(WorklistFinalProductsViewModel), nameof(LoadAsync), ex);
            StatusText = string.Format(WorklistText.FinalLoadFailed, ex.Message);
        }
        finally { IsLoading = false; }
    }

    /// <summary>Applies the valuation and date range, re-sorts, and rebuilds both charts.</summary>
    private void Apply()
    {
        IEnumerable<FinalProductJob> q = _all;

        if (TryDate(From, out var from)) q = q.Where(r => r.Completed >= from);
        if (TryDate(Thru, out var thru)) q = q.Where(r => r.Completed <= thru);

        // Newest first: the question this list answers is usually "what have we just made".
        var rows = q
            .OrderByDescending(r => r.Completed)
            .Select(r => new FinalProductJobVm
            {
                JobId     = r.JobId,
                TypeId    = r.TypeId,
                // Only ever shown; the raw row keeps the English.
                Item      = PrintLabel.Name(r.TypeId, r.Item ?? string.Format(WorklistText.TypeWithId, r.TypeId), r.Print),
                // Which list put it here. An item on both is a final product that also happens to
                // have been ordered, and saying so is more use than picking one.
                Source    = r is { IsFinalProduct: true, IsOrdered: true } ? WorklistText.SourceFinalAndOrdered
                          : r.IsFinalProduct                               ? WorklistText.SourceFinalProduct
                          :                                                  WorklistText.SourceOrdered,
                Status    = IndustryJobWords.Status(r.Status),
                Runs      = r.Runs,
                Units     = r.Units,
                Started   = r.Started,
                Completed = r.Completed,
                BuildCost = r.BuildCost,

                // ⚠️ The market is one answer, not the only one. A shop selling at a fixed margin
                // over cost never sees the market price, and valuing its work by one describes
                // somebody else's business. Over-build prices the same job the way it is sold.
                MarketValue = IsOverBuild
                    ? r.BuildCost * (1 + OverBuildPercent / 100.0)
                    : r.MarketValue,
            })
            .ToList();

        Jobs.Clear();
        foreach (var r in rows) Jobs.Add(r);

        StatusText = rows.Count == 0
            ? WorklistText.FinalNoJobs
            : string.Format(WorklistText.FinalSummary, rows.Count,
                            MarketFmt.Isk(rows.Sum(r => r.MarketValue)),
                            MarketFmt.Isk(rows.Sum(r => r.PotentialProfit)));

        BuildCharts();
    }

    private void BuildCharts()
    {
        var rows = Jobs.ToList();
        if (rows.Count == 0)
        {
            MarketSeries = [];
            ProfitSeries = [];
            return;
        }

        var byBucket = rows
            .GroupBy(r => Bucket(r.Completed))
            .ToDictionary(
                g => g.Key,
                g => (Market: g.Sum(r => r.MarketValue), Profit: g.Sum(r => r.PotentialProfit)));

        var market = new List<DateTimePoint>();
        var profit = new List<DateTimePoint>();

        // ⚠️ Every bucket between the first and the last, whether anything landed in it or not.
        // Plotting only the days that carry a job draws a line straight from one to the next, so
        // a month with two jobs in it looks like a month of steady production. A zero says what
        // actually happened.
        foreach (var day in Buckets(byBucket.Keys.Min(), byBucket.Keys.Max()))
        {
            var hit = byBucket.GetValueOrDefault(day);
            market.Add(new DateTimePoint(day, hit.Market));
            profit.Add(new DateTimePoint(day, hit.Profit));
        }

        MarketSeries = [Line(WorklistText.MarketValue,     market, new SKColor(0x55, 0x99, 0xaa))];
        ProfitSeries = [Line(WorklistText.PotentialProfit, profit, new SKColor(0x4a, 0x8a, 0x5a))];
    }

    /// <summary>Every bucket start from <paramref name="first"/> to <paramref name="last"/>.</summary>
    private IEnumerable<DateTime> Buckets(DateTime first, DateTime last)
    {
        for (var d = first; d <= last; d = Step(d)) yield return d;
    }

    private DateTime Step(DateTime d) => Grain.Key switch
    {
        "m" => d.AddMonths(1),
        "w" => d.AddDays(7),
        _   => d.AddDays(1),
    };

    /// <summary>
    /// The day a job's figures are counted against, at the chosen granularity.
    ///
    /// <para>⚠️ Weeks start on Monday rather than on the first row's day. A bucket that floats
    /// with the data cannot be compared between two loads of the same chart.</para>
    /// </summary>
    private DateTime Bucket(DateTime day) => Grain.Key switch
    {
        "m" => new DateTime(day.Year, day.Month, 1),
        "w" => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)),
        _   => day,
    };
    /// <summary>
    /// One series of the value landing per bucket.
    ///
    /// <para>⚠️ A line, and the bucket is what makes that honest. Daily, this was bars on purpose:
    /// jobs land on the day they land, nothing happens in between, and a line through that invites
    /// the eye to read the slope as a rate it is not. Weekly — the default now — a bucket is a
    /// period total rather than an event, consecutive buckets ARE comparable, and the slope
    /// between them is the trend somebody opens this chart to see.</para>
    ///
    /// <para>Points are kept visible so a single week still reads as a value rather than as a
    /// line going nowhere, and the fill is dropped: two overlapping filled areas hide each
    /// other.</para>
    /// </summary>
    private static LineSeries<DateTimePoint> Line(string name, List<DateTimePoint> pts, SKColor color) =>
        new()
        {
            Name           = name,
            Values         = pts,
            Stroke         = new SolidColorPaint(color, 2),
            Fill           = null,
            GeometrySize   = 6,
            GeometryStroke = new SolidColorPaint(color, 2),
            GeometryFill   = new SolidColorPaint(color),
            EasingFunction = null,
            YToolTipLabelFormatter = p => $"{name}: {p.Coordinate.PrimaryValue:N0} ISK",
        };

    private static bool TryDate(string s, out DateTime date)
    {
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            date = d.Date;
            return true;
        }
        date = default;
        return false;
    }
}
