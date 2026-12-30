using EveConsole.Themes;
using System.Collections.ObjectModel;
using System.Reactive.Linq;
using EveConsole.Services;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Drawing.Geometries;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
using SkiaSharp;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public class MarketPeriodOption
{
    public string Label { get; }
    public int?   Days  { get; }   // null = all time
    public MarketPeriodOption(string label, int? days) { Label = label; Days = days; }
    public override string ToString() => Label;
}

public class MarketRegionOption
{
    public string Label    { get; }
    public int?   RegionId { get; }   // null = all regions
    public MarketRegionOption(string label, int? regionId) { Label = label; RegionId = regionId; }
    public override string ToString() => Label;
}

// One type row on the By Type tab.
public class MarketTypeSummaryVm
{
    public string Type { get; }

    public int  TypeId      { get; init; }
    public bool HasTypeLink => TypeId > 0 && Type.Length > 0;
    public void OpenType() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    public string SellUnits { get; } public double SellUnitsRaw { get; }
    public string SellIsk   { get; } public double SellIskRaw   { get; }
    public string BuyUnits  { get; } public double BuyUnitsRaw  { get; }
    public string BuyIsk    { get; } public double BuyIskRaw    { get; }
    public string SalesUnits { get; } public double SalesUnitsRaw { get; }
    public string SalesIsk   { get; } public double SalesIskRaw   { get; }

    public MarketTypeSummaryVm(string type,
        double sellUnits, double sellIsk, double buyUnits, double buyIsk,
        double salesUnits, double salesIsk)
    {
        Type          = type;
        SellUnitsRaw  = sellUnits;  SellUnits  = MarketFmt.Num(sellUnits);
        SellIskRaw    = sellIsk;    SellIsk    = MarketFmt.Isk(sellIsk);
        BuyUnitsRaw   = buyUnits;   BuyUnits   = MarketFmt.Num(buyUnits);
        BuyIskRaw     = buyIsk;     BuyIsk     = MarketFmt.Isk(buyIsk);
        SalesUnitsRaw = salesUnits; SalesUnits = MarketFmt.Num(salesUnits);
        SalesIskRaw   = salesIsk;   SalesIsk   = MarketFmt.Isk(salesIsk);
    }
}

// One top-level-market-group row on the By Market Group tab.
public class MarketGroupSummaryVm
{
    public string Group { get; }
    public string SellUnits { get; } public double SellUnitsRaw { get; }
    public string SellIsk   { get; } public double SellIskRaw   { get; }
    public string BuyUnits  { get; } public double BuyUnitsRaw  { get; }
    public string BuyIsk    { get; } public double BuyIskRaw    { get; }
    public string SalesUnits { get; } public double SalesUnitsRaw { get; }
    public string SalesIsk   { get; } public double SalesIskRaw   { get; }

    public MarketGroupSummaryVm(string group,
        double sellUnits, double sellIsk, double buyUnits, double buyIsk,
        double salesUnits, double salesIsk)
    {
        Group         = group;
        SellUnitsRaw  = sellUnits;  SellUnits  = MarketFmt.Num(sellUnits);
        SellIskRaw    = sellIsk;    SellIsk    = MarketFmt.Isk(sellIsk);
        BuyUnitsRaw   = buyUnits;   BuyUnits   = MarketFmt.Num(buyUnits);
        BuyIskRaw     = buyIsk;     BuyIsk     = MarketFmt.Isk(buyIsk);
        SalesUnitsRaw = salesUnits; SalesUnits = MarketFmt.Num(salesUnits);
        SalesIskRaw   = salesIsk;   SalesIsk   = MarketFmt.Isk(salesIsk);
    }
}

// One type row on the Sell/Buy Orders by Type tabs.
public class MarketOrderByTypeVm
{
    public string Type  { get; }
    public string Units { get; } public double UnitsRaw { get; }
    public string Isk   { get; } public double IskRaw   { get; }

    public int  TypeId      { get; init; }
    public bool HasTypeLink => TypeId > 0 && Type.Length > 0;
    public void OpenType() => EveConsole.Services.EntityNavigator.Instance.Item(TypeId);

    public MarketOrderByTypeVm(string type, double units, double isk)
    {
        Type     = type;
        UnitsRaw = units; Units = MarketFmt.Num(units);
        IskRaw   = isk;   Isk   = MarketFmt.Isk(isk);
    }
}

// Region-level market views.
public class MarketViewerViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly MarketTotalsService _markets;
    private readonly AppErrorLogger      _errorLogger;
    private bool _initialized;

    // Palette for pie slices (last entry — grey — is reserved for the "Other" bucket).
    private static SKColor[] PiePalette => ChartPalette.Pie;
    private static SKColor   OtherColor => ChartPalette.Other;

    public ObservableCollection<MarketGroupSummaryVm> GroupRows { get; } = new();
    public ObservableCollection<MarketTypeSummaryVm>  TypeRows  { get; } = new();
    public ObservableCollection<MarketOrderByTypeVm> SellByTypeRows { get; } = new();
    public ObservableCollection<MarketOrderByTypeVm> BuyByTypeRows  { get; } = new();

    // ── Summary KPI boxes (selected region, or all regions) ───────────────────────
    private string _kpiSellCount = "—", _kpiSellIsk = "—", _kpiSellTypes = "—";
    private string _kpiBuyCount  = "—", _kpiBuyIsk  = "—", _kpiBuyTypes  = "—";
    private string _kpiSalesUnits = "—", _kpiSalesIsk = "—", _kpiSalesTypes = "—";
    public string KpiSellCount  { get => _kpiSellCount;  private set => this.RaiseAndSetIfChanged(ref _kpiSellCount,  value); }
    public string KpiSellIsk    { get => _kpiSellIsk;    private set => this.RaiseAndSetIfChanged(ref _kpiSellIsk,    value); }
    public string KpiSellTypes  { get => _kpiSellTypes;  private set => this.RaiseAndSetIfChanged(ref _kpiSellTypes,  value); }
    public string KpiBuyCount   { get => _kpiBuyCount;   private set => this.RaiseAndSetIfChanged(ref _kpiBuyCount,   value); }
    public string KpiBuyIsk     { get => _kpiBuyIsk;     private set => this.RaiseAndSetIfChanged(ref _kpiBuyIsk,     value); }
    public string KpiBuyTypes   { get => _kpiBuyTypes;   private set => this.RaiseAndSetIfChanged(ref _kpiBuyTypes,   value); }
    public string KpiSalesUnits { get => _kpiSalesUnits; private set => this.RaiseAndSetIfChanged(ref _kpiSalesUnits, value); }
    public string KpiSalesIsk   { get => _kpiSalesIsk;   private set => this.RaiseAndSetIfChanged(ref _kpiSalesIsk,   value); }
    public string KpiSalesTypes { get => _kpiSalesTypes; private set => this.RaiseAndSetIfChanged(ref _kpiSalesTypes, value); }

    // ── Summary pie charts ────────────────────────────────────────────────────────
    private ISeries[] _buyCorpSeries = [], _sellCorpSeries = [], _salesGroupSeries = [];
    // Slice label → item type, for the two by-type charts. See BuildTypePie.
    private Dictionary<string, int> _sellSliceTypes = [];
    private Dictionary<string, int> _buySliceTypes  = [];

    /// <summary>Opens the item a clicked slice stands for. Returns quietly for "Other", and for
    /// any label the map does not hold — both mean the slice names no single item.</summary>
    public void OpenSellSlice(string? label) => OpenSlice(_sellSliceTypes, label);
    public void OpenBuySlice(string? label)  => OpenSlice(_buySliceTypes,  label);

    private static void OpenSlice(Dictionary<string, int> map, string? label)
    {
        if (label is not null && map.TryGetValue(label, out var typeId))
            EveConsole.Services.EntityNavigator.Instance.Item(typeId);
    }

    public ISeries[] BuyCorpSeries    { get => _buyCorpSeries;    private set => this.RaiseAndSetIfChanged(ref _buyCorpSeries,    value); }
    public ISeries[] SellCorpSeries   { get => _sellCorpSeries;   private set => this.RaiseAndSetIfChanged(ref _sellCorpSeries,   value); }
    public ISeries[] SalesGroupSeries { get => _salesGroupSeries; private set => this.RaiseAndSetIfChanged(ref _salesGroupSeries, value); }

    private bool _hasBuyCorp, _hasSellCorp, _hasSalesGroup;
    public bool HasBuyCorp    { get => _hasBuyCorp;    private set => this.RaiseAndSetIfChanged(ref _hasBuyCorp,    value); }
    public bool HasSellCorp   { get => _hasSellCorp;   private set => this.RaiseAndSetIfChanged(ref _hasSellCorp,   value); }
    public bool HasSalesGroup { get => _hasSalesGroup; private set => this.RaiseAndSetIfChanged(ref _hasSalesGroup, value); }

    // ── Summary daily sales line ──────────────────────────────────────────────────
    private ISeries[] _salesLineSeries = [];
    public ISeries[] SalesLineSeries { get => _salesLineSeries; private set => this.RaiseAndSetIfChanged(ref _salesLineSeries, value); }
    private bool _hasSalesLine;
    public bool HasSalesLine { get => _hasSalesLine; private set => this.RaiseAndSetIfChanged(ref _hasSalesLine, value); }

    public Axis[] SalesXAxes { get; } =
    [
        new Axis
        {
            Labeler = value =>
            {
                var ticks = (long)value;
                return ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks
                    ? "" : new DateTime(ticks).ToString(CommonText.DateMonthDay);
            },
            UnitWidth       = TimeSpan.FromDays(1).Ticks,
            MinStep         = TimeSpan.FromDays(1).Ticks,
            TextSize        = FontSizes.Small,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];
    public Axis[] SalesYAxes { get; } =
    [
        new Axis
        {
            Labeler         = MarketFmt.Num,
            TextSize        = FontSizes.Small,
            MinLimit        = 0,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    public IReadOnlyList<MarketPeriodOption> Periods { get; } =
    [
        new(MarketText.PeriodAllTime,     null),
        new(MarketText.PeriodLast365Days, 365),
        new(MarketText.PeriodLast90Days,  90),
        new(MarketText.PeriodLast30Days,  30),
        new(MarketText.PeriodLast7Days,   7),
    ];
    private MarketPeriodOption _selectedPeriod;
    public MarketPeriodOption SelectedPeriod
    {
        get => _selectedPeriod;
        set { this.RaiseAndSetIfChanged(ref _selectedPeriod, value ?? Periods[3]); _ = LoadActiveAsync(); }
    }

    public ObservableCollection<MarketRegionOption> Regions { get; } = new();
    private MarketRegionOption? _selectedRegion;
    public MarketRegionOption? SelectedRegion
    {
        get => _selectedRegion;
        set { this.RaiseAndSetIfChanged(ref _selectedRegion, value); _ = LoadActiveAsync(); }
    }

    // 0 = Summary, 1 = By Market Group, 2 = By Type, 3 = Sell by Type, 4 = Buy by Type
    private int _selectedTab;
    public int SelectedTab
    {
        get => _selectedTab;
        set { this.RaiseAndSetIfChanged(ref _selectedTab, value); _ = LoadActiveAsync(); }
    }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; private set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    public MarketViewerViewModel(MarketTotalsService markets, AppErrorLogger errorLogger)
    {
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _markets        = markets;
        _errorLogger    = errorLogger;
        _selectedPeriod = Periods[3];   // Last 30 Days

        // Auto-refresh the active tab every 5 minutes.
        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(5))
            .ObserveOnUi("MarketViewer.AutoRefresh")
            .Subscribe(tick => { _ = LoadActiveAsync(); }));

        _ = InitAsync();
    }

    private Task LoadActiveAsync() => SelectedTab switch
    {
        1 => LoadByMarketGroupAsync(),
        2 => LoadByTypeAsync(),
        3 => LoadOrdersByTypeAsync(buy: false),
        4 => LoadOrdersByTypeAsync(buy: true),
        _ => LoadSummaryAsync(),
    };

    private async Task InitAsync()
    {
        try
        {
            // Every name this tool shows is an SDE name in the interface language, so it waits for
            // them once, before the first rows (at once in English). The loads all run after this.
            await SdeNames.EnsureLoadedAsync();

            // Regions we have data for (orders and/or any history).
            var regions = await _markets.RegionsAsync();

            // By the name shown. Nothing but the id is kept of a choice.
            Regions.Clear();
            Regions.Add(new MarketRegionOption(MarketText.AllRegions, null));
            foreach (var option in regions
                         .Select(r => new MarketRegionOption(r.Name is { } n
                             ? SdeNames.Region(r.RegionId, n) : string.Format(MarketText.RegionNumbered, r.RegionId), r.RegionId))
                         .OrderBy(o => o.Label, StringComparer.CurrentCulture))
                Regions.Add(option);
            _selectedRegion = Regions.FirstOrDefault();
            this.RaisePropertyChanged(nameof(SelectedRegion));

            _initialized = true;
            await LoadSummaryAsync();
        }
        catch (Exception ex)
        {
            _errorLogger.Log("MarketViewerViewModel", "InitAsync", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
    }

    // ── Summary (KPI boxes + pies + daily line for the selected region, or all) ────
    private async Task LoadSummaryAsync()
    {
        if (!_initialized || IsLoading) return;
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            var summary = await _markets.SummaryAsync(_selectedRegion?.RegionId, _selectedPeriod.Days);
            var (o, s)  = (summary.Orders, summary.Sales);

            KpiSellCount  = o.SellCount.ToString("N0");
            KpiSellIsk    = MarketFmt.Isk(o.SellIsk);
            KpiSellTypes  = o.SellTypes.ToString("N0");
            KpiBuyCount   = o.BuyCount.ToString("N0");
            KpiBuyIsk     = MarketFmt.Isk(o.BuyIsk);
            KpiBuyTypes   = o.BuyTypes.ToString("N0");
            KpiSalesUnits = MarketFmt.Num(s.Units);
            KpiSalesIsk   = MarketFmt.Isk(s.Isk);
            KpiSalesTypes = s.Types.ToString("N0");

            // Sell/Buy orders by type — current open orders, selected region.
            var sellByType = summary.OrdersByType.Where(x => !x.IsBuyOrder).ToList();
            var buyByType  = summary.OrdersByType.Where(x =>  x.IsBuyOrder).ToList();

            // As shown on the slice. A click comes back with that same label, which is all the
            // slice-to-item map below is keyed on.
            string TName(int id) => TypeShown(id, summary.TypeNames.GetValueOrDefault(id));

            var sellPie    = BuildTypePie(sellByType.Select(x => (TName(x.TypeId), x.Isk, x.TypeId)));
            SellCorpSeries = sellPie.Series;
            _sellSliceTypes = sellPie.TypeByLabel;
            HasSellCorp    = SellCorpSeries.Length > 0;

            var buyPie     = BuildTypePie(buyByType.Select(x => (TName(x.TypeId), x.Isk, x.TypeId)));
            BuyCorpSeries  = buyPie.Series;
            _buySliceTypes = buyPie.TypeByLabel;
            HasBuyCorp     = BuyCorpSeries.Length > 0;

            // Sales by top-level market group — selected region and period.
            SalesGroupSeries = BuildPie(summary.ByGroup.Select(g => (SdeNames.MarketGroup(g.GroupId, g.Name), g.Isk)));
            HasSalesGroup    = SalesGroupSeries.Length > 0;

            // Daily sales ISK across the period.
            var points = summary.ByDay
                .Select(d => new DateTimePoint(DateTime.ParseExact(d.Date, "yyyy-MM-dd", null), d.Isk))
                .ToArray();
            SalesLineSeries = points.Length == 0 ? [] :
            [
                new LineSeries<DateTimePoint>
                {
                    Name                   = MarketText.SeriesSalesIsk,
                    Values                 = points,
                    Stroke                 = new SolidColorPaint(new SKColor(0xc8, 0xa8, 0x4b)) { StrokeThickness = 1.5f },
                    Fill                   = null,
                    GeometryFill           = new SolidColorPaint(new SKColor(0xc8, 0xa8, 0x4b)),
                    GeometryStroke         = null,
                    GeometrySize           = 4,
                    LineSmoothness         = 0.3,
                    YToolTipLabelFormatter = (ChartPoint<DateTimePoint, CircleGeometry, LabelGeometry> p)
                        => $"{MarketFmt.Isk(p.Coordinate.PrimaryValue)} ISK",
                }
            ];
            HasSalesLine = points.Length > 0;

            var regionLabel = _selectedRegion?.RegionId is null ? MarketText.StatusAllRegions : _selectedRegion!.Label;
            StatusText = $"{regionLabel} · {_selectedPeriod.Label}";
        }
        catch (Exception ex)
        {
            _errorLogger.Log("MarketViewerViewModel", "LoadSummary", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
        finally { IsLoading = false; }
    }

    // Top 10 items by value; the remainder collapses into a single "Other" slice.
    /// <summary>
    /// <see cref="BuildPie"/> for the two by-type charts, which also need a way back from a
    /// clicked slice to the item it stands for.
    ///
    /// <para>⚠️ Keyed on the slice's label rather than carrying the id on the series. LiveCharts
    /// gives a click handler the ChartPoint and its series, and a PieSeries' Name is the only
    /// thing on it we set — so the label is what a click can be resolved through. "Other" is
    /// deliberately absent from the map: it stands for everything past the tenth slice and names
    /// no single item.</para>
    /// </summary>
    private static (ISeries[] Series, Dictionary<string, int> TypeByLabel) BuildTypePie(
        IEnumerable<(string Label, double Value, int TypeId)> items)
    {
        var list  = items.ToList();
        var series = BuildPie(list.Select(i => (i.Label, i.Value)));

        // Only labels that actually became their own slice can be clicked; the rest folded into
        // "Other". Duplicate names would be ambiguous, so the first wins and the rest drop out.
        var sliceLabels = series.Select(s => s.Name ?? "").ToHashSet();
        var map = list
            .Where(i => i.TypeId > 0 && sliceLabels.Contains(i.Label) && i.Label != MarketText.PieOther)
            .GroupBy(i => i.Label)
            .ToDictionary(g => g.Key, g => g.First().TypeId);

        return (series, map);
    }

    private static ISeries[] BuildPie(IEnumerable<(string Label, double Value)> items)
    {
        var ordered = items.Where(i => i.Value > 0).OrderByDescending(i => i.Value).ToList();
        var slices  = ordered.Take(10).ToList();
        var rest    = ordered.Skip(10).Sum(i => i.Value);
        if (rest > 0) slices.Add((MarketText.PieOther, rest));

        var series = new List<ISeries>(slices.Count);
        for (var i = 0; i < slices.Count; i++)
        {
            var (label, value) = slices[i];
            // The "Other" bucket is the slice added after the top ten: told apart by its place,
            // not by its label, which an item's or a group's name could share.
            var isOther = rest > 0 && i == slices.Count - 1;
            var color   = isOther ? OtherColor : PiePalette[i % PiePalette.Length];
            series.Add(new PieSeries<double>
            {
                Name                  = label,
                Values                = [value],
                Fill                  = new SolidColorPaint(color),
                Stroke                = null,
                DataLabelsPaint       = null,
                AnimationsSpeed       = TimeSpan.Zero,
                EasingFunction        = null,
                ToolTipLabelFormatter = cp => $"{label}: {MarketFmt.Isk(cp.Coordinate.PrimaryValue)}",
            });
        }
        return [.. series];
    }

    private static string TypeShown(int id, string? name) =>
        name is null ? string.Format(MarketText.TypeNumbered, id) : SdeNames.Type(id, name);

    // ── By Market Group (one row per top-level market group; selected region or all) ──
    private async Task LoadByMarketGroupAsync()
    {
        if (!_initialized || IsLoading) return;
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            var totals = await _markets.ByGroupAsync(_selectedRegion?.RegionId, _selectedPeriod.Days);
            var rows   = totals.Select(g => new MarketGroupSummaryVm(SdeNames.MarketGroup(g.Id, g.Name ?? ""),
                g.SellUnits, g.SellIsk, g.BuyUnits, g.BuyIsk, g.SalesUnits, g.SalesIsk)).ToList();

            GroupRows.Clear();
            foreach (var g in rows) GroupRows.Add(g);
            StatusText = rows.Count == 0 ? MarketText.NoMarketDataForSelection : string.Format(MarketText.StatusMarketGroupCount, rows.Count);
        }
        catch (Exception ex)
        {
            _errorLogger.Log("MarketViewerViewModel", "LoadByMarketGroup", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
        finally { IsLoading = false; }
    }

    // ── By Type (one row per type; selected region or all) ────────────────────────
    private async Task LoadByTypeAsync()
    {
        if (!_initialized || IsLoading) return;
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            var totals = await _markets.ByTypeAsync(_selectedRegion?.RegionId, _selectedPeriod.Days);
            var rows   = totals.Select(t => new MarketTypeSummaryVm(TypeShown(t.Id, t.Name),
                t.SellUnits, t.SellIsk, t.BuyUnits, t.BuyIsk, t.SalesUnits, t.SalesIsk) { TypeId = t.Id }).ToList();

            TypeRows.Clear();
            foreach (var t in rows) TypeRows.Add(t);
            StatusText = rows.Count == 0 ? MarketText.NoMarketDataForSelection : string.Format(MarketText.StatusTypeCount, rows.Count);
        }
        catch (Exception ex)
        {
            _errorLogger.Log("MarketViewerViewModel", "LoadByType", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
        finally { IsLoading = false; }
    }

    // ── Sell/Buy Orders by Type (public order book; selected region or all) ────────
    private async Task LoadOrdersByTypeAsync(bool buy)
    {
        if (!_initialized || IsLoading) return;
        IsLoading = true;
        StatusText = CommonText.Loading;
        try
        {
            var vms = (await _markets.OrdersByTypeAsync(_selectedRegion?.RegionId, buy))
                .Select(x => new MarketOrderByTypeVm(TypeShown(x.TypeId, x.Name), x.Units, x.Isk) { TypeId = x.TypeId })
                .ToList();

            var target = buy ? BuyByTypeRows : SellByTypeRows;
            target.Clear();
            foreach (var v in vms) target.Add(v);
            StatusText = vms.Count == 0 ? MarketText.NoOrdersForSelection : string.Format(MarketText.StatusTypeCount, vms.Count);
        }
        catch (Exception ex)
        {
            _errorLogger.Log("MarketViewerViewModel", "LoadOrdersByType", ex);
            StatusText = AppErrorLogger.Line(CommonText.CouldNotLoad, ex);
        }
        finally { IsLoading = false; }
    }
}
