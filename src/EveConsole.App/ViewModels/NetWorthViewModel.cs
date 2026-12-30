using EveConsole.Themes;
using System.Collections.ObjectModel;
using EveConsole.Data;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView.Drawing.Geometries;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;
using SkiaSharp;
using EveConsole.Services;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public record NetWorthOwnerOption(string DisplayName, bool IsPersonal, long? CorpId);

public enum NetWorthTimeframe { Days90, Days365, YearToDate, PriorYear, Custom }
public record TimeframeOption(string Label, NetWorthTimeframe Kind);

public class NetWorthViewModel : ReactiveObject, IDisposable
{
    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    private readonly NetWorthService _netWorth;
    private readonly OwnerDirectory  _owners;

    // ── Owner dropdown ────────────────────────────────────────────────────────

    public ObservableCollection<NetWorthOwnerOption> OwnerOptions { get; } = [];

    private NetWorthOwnerOption? _selectedOwner;
    public NetWorthOwnerOption? SelectedOwner
    {
        get => _selectedOwner;
        set { this.RaiseAndSetIfChanged(ref _selectedOwner, value); _ = LoadDataAsync(); }
    }

    // ── Timeframe ─────────────────────────────────────────────────────────────

    public ObservableCollection<TimeframeOption> TimeframeOptions { get; } =
    [
        new(FinanceText.Last90Days,   NetWorthTimeframe.Days90),
        new(FinanceText.Last365Days,  NetWorthTimeframe.Days365),
        new(FinanceText.YearToDate,   NetWorthTimeframe.YearToDate),
        new(FinanceText.PriorYear,     NetWorthTimeframe.PriorYear),
        new(FinanceText.CustomRange,   NetWorthTimeframe.Custom),
    ];

    private TimeframeOption _selectedTimeframe;
    public TimeframeOption SelectedTimeframe
    {
        get => _selectedTimeframe;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedTimeframe, value);
            this.RaisePropertyChanged(nameof(IsCustomRange));
            _ = LoadDataAsync();
        }
    }

    private string _customFromText = AppClock.UtcDateTime.AddDays(-30).ToString("yyyy-MM-dd");
    public string CustomFromText
    {
        get => _customFromText;
        set
        {
            this.RaiseAndSetIfChanged(ref _customFromText, value);
            if (_selectedTimeframe.Kind == NetWorthTimeframe.Custom
                && DateTime.TryParseExact(value, "yyyy-MM-dd", null,
                       System.Globalization.DateTimeStyles.None, out _))
                _ = LoadDataAsync();
        }
    }

    private string _customToText = AppClock.UtcDateTime.ToString("yyyy-MM-dd");
    public string CustomToText
    {
        get => _customToText;
        set
        {
            this.RaiseAndSetIfChanged(ref _customToText, value);
            if (_selectedTimeframe.Kind == NetWorthTimeframe.Custom
                && DateTime.TryParseExact(value, "yyyy-MM-dd", null,
                       System.Globalization.DateTimeStyles.None, out _))
                _ = LoadDataAsync();
        }
    }

    public bool IsCustomRange => _selectedTimeframe.Kind == NetWorthTimeframe.Custom;

    // ── Chart options ─────────────────────────────────────────────────────────

    private bool _autoRange;
    public bool AutoRange
    {
        get => _autoRange;
        set { this.RaiseAndSetIfChanged(ref _autoRange, value); ApplyAxisOptions(); }
    }

    private bool _isLogScale;
    public bool IsLogScale
    {
        get => _isLogScale;
        set { this.RaiseAndSetIfChanged(ref _isLogScale, value); BuildSeries(_cachedRows); }
    }

    // ── Chart ─────────────────────────────────────────────────────────────────

    private ISeries[] _series = [];
    public ISeries[] Series
    {
        get => _series;
        private set => this.RaiseAndSetIfChanged(ref _series, value);
    }

    public Axis[] XAxes { get; } =
    [
        new Axis
        {
            Labeler    = value =>
            {
                var ticks = (long)value;
                return ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks
                    ? ""
                    : new DateTime(ticks).ToString(CommonText.DateMonthDay);
            },
            UnitWidth  = TimeSpan.FromDays(1).Ticks,
            MinStep    = TimeSpan.FromDays(1).Ticks,
            TextSize   = FontSizes.Small,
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
            MinLimit        = 0,
            LabelsPaint     = ChartPaint.Labels,
            SeparatorsPaint = ChartPaint.Separators,
        }
    ];

    // ── KPI strip ─────────────────────────────────────────────────────────────

    private string _currentDate       = "—";
    private string _currentTotal      = "—";
    private string _currentAssets     = "—";
    private string _currentIndustry   = "—";
    private string _currentWallet     = "—";
    private string _currentSellOrders = "—";
    private string _currentBuyEscrow  = "—";
    private string _currentCollateral = "—";
    private string _currentContracts  = "—";

    public string CurrentDate       { get => _currentDate;       private set => this.RaiseAndSetIfChanged(ref _currentDate,       value); }
    public string CurrentTotal      { get => _currentTotal;      private set => this.RaiseAndSetIfChanged(ref _currentTotal,      value); }
    public string CurrentAssets     { get => _currentAssets;     private set => this.RaiseAndSetIfChanged(ref _currentAssets,     value); }
    public string CurrentIndustry   { get => _currentIndustry;   private set => this.RaiseAndSetIfChanged(ref _currentIndustry,   value); }
    public string CurrentWallet     { get => _currentWallet;     private set => this.RaiseAndSetIfChanged(ref _currentWallet,     value); }
    public string CurrentSellOrders { get => _currentSellOrders; private set => this.RaiseAndSetIfChanged(ref _currentSellOrders, value); }
    public string CurrentBuyEscrow  { get => _currentBuyEscrow;  private set => this.RaiseAndSetIfChanged(ref _currentBuyEscrow,  value); }
    public string CurrentCollateral { get => _currentCollateral; private set => this.RaiseAndSetIfChanged(ref _currentCollateral, value); }
    public string CurrentContracts  { get => _currentContracts;  private set => this.RaiseAndSetIfChanged(ref _currentContracts,  value); }

    // ── State ─────────────────────────────────────────────────────────────────

    private bool _isEmpty = true;
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => this.RaiseAndSetIfChanged(ref _isEmpty, value);
    }

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    private List<NetWorthDay> _cachedRows = [];

    // ── Construction ─────────────────────────────────────────────────────────

    public NetWorthViewModel(NetWorthService netWorth, OwnerDirectory owners)
    {
        // ⚠️ Registered here rather than where the axes are built: several of these replace their
        // axis arrays wholesale on every reload, so anything holding the arrays would restyle the
        // set that was on screen two loads ago. Only a weak reference is kept.
        ChartPaint.TrackAxesOf(this);

        _netWorth = netWorth;
        _owners   = owners;
        _selectedTimeframe = TimeframeOptions[0];
    }

    public async Task InitializeAsync()
    {
        _life.OnChanged(DataArea.Owners, () => _ = LoadOwnerOptionsAsync());
        await LoadOwnerOptionsAsync();
        await LoadDataAsync();
    }

    /// <summary>Personal, then each non-personal corporation. Read again, in place, when
    /// corporations are added or removed (<see cref="OwnerList"/>), so the owner picked stays picked.</summary>
    private async Task LoadOwnerOptionsAsync()
    {
        var corps = (await _owners.CorporationsAsync()).Where(c => !c.IsPersonal);

        var options = new List<NetWorthOwnerOption> { new(FinanceText.OwnerPersonal, IsPersonal: true, CorpId: null) };
        options.AddRange(corps.Select(c => new NetWorthOwnerOption(c.Name, IsPersonal: false, CorpId: c.Id)));
        ListSync.Sync(OwnerOptions, options, o => o.CorpId ?? 0);

        if (_selectedOwner is null || !OwnerOptions.Contains(_selectedOwner))
        {
            var first = _selectedOwner is null;
            _selectedOwner = OwnerOptions[0];
            this.RaisePropertyChanged(nameof(SelectedOwner));
            // The corporation on screen was removed: show what is left rather than its last figures.
            if (!first) await LoadDataAsync();
        }
    }

    // ── Data loading ──────────────────────────────────────────────────────────

    public Task ReloadAsync() => LoadDataAsync();

    private async Task LoadDataAsync()
    {
        if (_selectedOwner is null) return;
        IsLoading = true;

        try
        {
            var (from, to) = GetDateRange();
            var rows = await _netWorth.HistoryAsync(_selectedOwner.IsPersonal ? null : (int?)_selectedOwner.CorpId, from, to);
            _cachedRows = rows;
            IsEmpty = rows.Count == 0;
            BuildSeries(rows);
            UpdateKpi(rows.Count > 0 ? rows[^1] : null);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private (string From, string To) GetDateRange()
    {
        var today = AppClock.UtcDateTime.Date;
        return _selectedTimeframe.Kind switch
        {
            NetWorthTimeframe.Days90     => (today.AddDays(-90).ToString("yyyy-MM-dd"),                today.ToString("yyyy-MM-dd")),
            NetWorthTimeframe.Days365    => (today.AddDays(-365).ToString("yyyy-MM-dd"),               today.ToString("yyyy-MM-dd")),
            NetWorthTimeframe.YearToDate => (new DateTime(today.Year, 1, 1).ToString("yyyy-MM-dd"),    today.ToString("yyyy-MM-dd")),
            NetWorthTimeframe.PriorYear  => (new DateTime(today.Year - 1, 1, 1).ToString("yyyy-MM-dd"), new DateTime(today.Year - 1, 12, 31).ToString("yyyy-MM-dd")),
            NetWorthTimeframe.Custom     => (
                DateTime.TryParseExact(_customFromText, "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var cf)
                    ? cf.ToString("yyyy-MM-dd") : today.AddDays(-30).ToString("yyyy-MM-dd"),
                DateTime.TryParseExact(_customToText, "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var ct)
                    ? ct.ToString("yyyy-MM-dd") : today.ToString("yyyy-MM-dd")),
            _ => (today.AddDays(-90).ToString("yyyy-MM-dd"), today.ToString("yyyy-MM-dd")),
        };
    }

    // ── Chart building ────────────────────────────────────────────────────

    private void ApplyAxisOptions()
    {
        YAxes[0].MinLimit = _autoRange && !_isLogScale ? null : (double?)0;
    }

    private void BuildSeries(List<NetWorthDay> rows)
    {
        if (rows.Count == 0) { Series = []; return; }

        Func<double, double> scale = _isLogScale
            ? v => Math.Log10(Math.Max(v, 1.0))
            : v => v;

        YAxes[0].MinLimit = _autoRange && !_isLogScale ? null : (double?)0;
        YAxes[0].Labeler  = _isLogScale
            ? v => IskText.Axis(Math.Pow(10, v))
            : IskText.Axis;

        bool log = _isLogScale;
        Series =
        [
            MakeLine(FinanceText.LineNetWorthTotal, rows, r => scale(r.Total),      0xc8, 0xa8, 0x4b, thickness: 3, logScale: log),
            MakeLine(FinanceText.LineAssets,            rows, r => scale(r.Assets),     0x5b, 0x9b, 0xd5, logScale: log),
            MakeLine(FinanceText.LineWallet,            rows, r => scale(r.Wallet),     0x70, 0xad, 0x47, logScale: log),
            MakeLine(FinanceText.LineIndustryJobs,     rows, r => scale(r.Industry),   0xed, 0x7d, 0x31, logScale: log),
            MakeLine(FinanceText.LineSellOrders,       rows, r => scale(r.SellOrders), 0xa8, 0x79, 0xd8, logScale: log),
            MakeLine(FinanceText.LineBuyEscrow,        rows, r => scale(r.BuyEscrow),  0x17, 0xbe, 0xcf, logScale: log),
            MakeLine(FinanceText.LineContractCollateral,   rows, r => scale(r.Collateral), 0xe7, 0x4c, 0x3c, logScale: log),
            MakeLine(FinanceText.LineContractValue,    rows, r => scale(r.Contracts),  0xf1, 0xc4, 0x0f, logScale: log),
        ];
    }

    private static LineSeries<DateTimePoint> MakeLine(
        string name, List<NetWorthDay> rows, Func<NetWorthDay, double> selector,
        byte r, byte g, byte b, float thickness = 1.5f, bool logScale = false)
    {
        var color  = new SKColor(r, g, b);
        var points = rows.Select(row => new DateTimePoint(
            DateTime.ParseExact(row.Date, "yyyy-MM-dd", null), selector(row))).ToArray();

        Func<ChartPoint<DateTimePoint, CircleGeometry, LabelGeometry>, string> formatter = logScale
            ? p => $"{FormatIskFull(Math.Pow(10, p.Coordinate.PrimaryValue))} ISK"
            : p => $"{FormatIskFull(p.Coordinate.PrimaryValue)} ISK";

        return new LineSeries<DateTimePoint>
        {
            Name                   = name,
            Values                 = points,
            Stroke                 = new SolidColorPaint(color) { StrokeThickness = thickness },
            Fill                   = null,
            GeometryFill           = new SolidColorPaint(color),
            GeometryStroke         = null,
            GeometrySize           = thickness > 2 ? 7 : 4,
            LineSmoothness         = 0.3,
            YToolTipLabelFormatter = formatter,
        };
    }

    // ── KPI strip ─────────────────────────────────────────────────────────────

    private void UpdateKpi(NetWorthDay? row)
    {
        if (row is null)
        {
            CurrentDate = "—"; CurrentTotal = "—"; CurrentAssets = "—";
            CurrentIndustry = "—"; CurrentWallet = "—"; CurrentSellOrders = "—";
            CurrentBuyEscrow = "—"; CurrentCollateral = "—"; CurrentContracts = "—";
            return;
        }
        CurrentDate       = string.Format(FinanceText.AsOfDate, row.Date);
        CurrentTotal      = IskText.Exact(row.Total);
        CurrentAssets     = IskText.Exact(row.Assets);
        CurrentIndustry   = IskText.Exact(row.Industry);
        CurrentWallet     = IskText.Exact(row.Wallet);
        CurrentSellOrders = IskText.Exact(row.SellOrders);
        CurrentBuyEscrow  = IskText.Exact(row.BuyEscrow);
        CurrentCollateral = IskText.Exact(row.Collateral);
        CurrentContracts  = IskText.Exact(row.Contracts);
    }

    // ── Formatting ────────────────────────────────────────────────────────────

    private static string FormatIskFull(double v) => $"{v:N2}";
}
