using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Media.Imaging;
using EveConsole.Localization;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>One fuel in the detail panel's fuel table.</summary>
public sealed class CorpFuelRowVm : ReactiveObject
{
    public CorpFuelRowVm(string name, string onHand, string perDay, string lasts, string runsOut,
                         string source, FuelUrgency urgency, int typeId)
    {
        Name = name; OnHand = onHand; PerDay = perDay; Lasts = lasts; RunsOut = runsOut;
        Source = source; Urgency = urgency;
        _ = ItemIcons.LoadAsync(typeId, b => Icon = b);
    }

    public string Name    { get; }
    public string OnHand  { get; }
    public string PerDay  { get; }
    public string Lasts   { get; }
    public string RunsOut { get; }
    public string Source  { get; }
    public FuelUrgency Urgency { get; }
    public bool IsCritical => Urgency is FuelUrgency.Critical or FuelUrgency.Out;
    public bool IsSoon     => Urgency == FuelUrgency.Soon;

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
}

/// <summary>A band of the fit ("High slots") and what is in it.</summary>
public sealed record CorpFitGroupVm(string Title, IReadOnlyList<CorpFitItemVm> Items);

public sealed class CorpFitItemVm : ReactiveObject
{
    public CorpFitItemVm(string name, string quantity, bool byHand, int typeId)
    {
        Name = name; Quantity = quantity; ByHand = byHand;
        _ = ItemIcons.LoadAsync(typeId, b => Icon = b);
    }

    public string Name        { get; }
    public string Quantity    { get; }
    /// <summary>Entered by hand in the Structure Browser, where the assets did not reach.</summary>
    public bool   ByHand      { get; }
    public bool   HasQuantity => Quantity.Length > 0;

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
}

/// <summary>One type in a Metenox's moon material bay, or the bay's total (no icon, bold).</summary>
public sealed class CorpBayRowVm : ReactiveObject
{
    public CorpBayRowVm(string name, string units, string volume, string value, int typeId, bool isTotal = false)
    {
        Name = name; Units = units; Volume = volume; Value = value; IsTotal = isTotal;
        if (typeId > 0) _ = ItemIcons.LoadAsync(typeId, b => Icon = b);
    }

    public string Name    { get; }
    public string Units   { get; }
    public string Volume  { get; }
    public string Value   { get; }
    public bool   IsTotal { get; }

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
}

public sealed record CorpServiceVm(string Name, string StateText, bool IsOnline);

/// <summary>
/// One structure type on the Config tab: how many the corporation has anchored, and the fit they
/// should carry. Choosing a fit saves it at once.
/// </summary>
public sealed class CorpFitConfigRowVm : ReactiveObject
{
    private readonly Func<CorpFitConfigRowVm, CorpFitChoice, Task> _save;

    public CorpFitConfigRowVm(int typeId, string typeName, string status, IReadOnlyList<CorpFitChoice> choices,
                              CorpFitChoice selected, Func<CorpFitConfigRowVm, CorpFitChoice, Task> save)
    {
        TypeId = typeId; TypeName = typeName; Status = status; Choices = choices;
        _selected = selected; _save = save;
        _ = ItemIcons.LoadAsync(typeId, b => Icon = b);
    }

    public int    TypeId   { get; }
    public string TypeName { get; }
    public string Status   { get; }
    public IReadOnlyList<CorpFitChoice> Choices { get; }

    private CorpFitChoice _selected;
    /// <summary>⚠️ A null from the list is ignored: a ComboBox passes through null while its items
    /// are replaced, and taking that as a choice would clear the fit.</summary>
    public CorpFitChoice? Selected
    {
        get => _selected;
        set
        {
            if (value is null || value == _selected) return;
            var was = _selected;
            this.RaiseAndSetIfChanged(ref _selected, value);
            if (!value.IsCopy) _ = _save(this, value);
            else { _selected = was; this.RaisePropertyChanged(); }
        }
    }

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
}

/// <summary>One structure or tower in the list.</summary>
public sealed class CorpStructureRowVm : ReactiveObject
{
    public CorpStructureInfo Info { get; }
    /// <summary>What there is to say of it.</summary>
    public CorpStructureSheet Sheet { get; }

    /// <param name="read">How current the list this row came from is: see <see cref="CorpListRead"/>.</param>
    public CorpStructureRowVm(CorpStructureInfo info, DateTimeOffset now, CorpListRead? read = null)
    {
        Info = info;
        _ = ItemIcons.LoadAsync(info.TypeId, b => Icon = b);
        Sheet = new(info, now, read);
        PerDay       = info.BlocksPerHour is { } h ? (h * 24).ToString("N0", CultureInfo.CurrentCulture) : "";
        PerDaySort   = info.BlocksPerHour ?? -1;
        IskPerDay    = info.FuelIskPerDay is { } isk ? IskText.Short(isk) : "";
        IskPerDaySort = info.FuelIskPerDay ?? -1;
        if (info.MoonBay.Count > 0)
        {
            PickupValueSort  = info.MoonBay.Sum(m => m.Value ?? 0);
            PickupVolumeSort = info.MoonBay.Sum(m => m.Volume);
            PickupValue      = IskText.Short(PickupValueSort);
            PickupVolume     = PickupVolumeSort.ToString("N0", CultureInfo.CurrentCulture);
        }
        if (!Sheet.FuelUnknown && info.RunsOut is { } dry && dry > now) FuelLeftPct = Math.Min(100, (dry - now).TotalDays / FullBarDays * 100);
        FitTip       = Sheet.FitTip;
        (FitText, FitUrgency) = CorpStructureWords.FitSummary(info.FitCheck);
        Location     = info.Security is { } sec
            ? $"{info.SystemName} {SecurityLevel.Text(sec)}"
            : info.SystemName;
        SecuritySort = info.Security ?? 0;
    }

    public string Name         => Info.Name;
    public string TypeName     => Info.TypeName;
    public string Region       => Info.RegionName;
    public string Location     { get; }
    public double SecuritySort { get; }
    public string StateText    => Sheet.StateText;
    public string ServicesText => Sheet.ServicesText;
    public string FuelLeft     => Sheet.FuelLeft;
    public string RunsOutText  => Sheet.RunsOutText;
    public DateTimeOffset RunsOutSort => Info.RunsOut ?? DateTimeOffset.MaxValue;
    /// <summary>What the fuel columns sort on: out of fuel first, then what cannot be told, then
    /// hours left; nothing to burn last.</summary>
    public double FuelSort     => Sheet.FuelSort;
    /// <summary>The list was not read lately and the expiry it held has passed: see the constructor.</summary>
    public bool   FuelUnknown  => Sheet.FuelUnknown;
    public string? FuelTip     => Sheet.FuelTip ?? (FuelLeftPct is null ? null : string.Format(CorpText.CsFuelBarTip, FullBarDays));
    /// <summary>The fuel left against <see cref="FullBarDays"/>, 0 to 100; null for no fuel, or none that can be told.</summary>
    public double? FuelLeftPct { get; }
    /// <summary>How long the fuel has to last for a full bar: a structure is commonly filled for a month.</summary>
    private const int FullBarDays = 30;
    /// <summary>The list's last read, when it is no longer being read; null while it is current.</summary>
    public CorpListRead? StaleRead => Sheet.StaleRead;
    /// <summary>When the state the structure is in ends — "Jan 3, 2027 01:08 (in 2d 4h)" — or empty.</summary>
    public string StateEnds    => Sheet.StateEnds;
    public DateTimeOffset StateEndsSort => Sheet.Ends ?? DateTimeOffset.MaxValue;

    // The cells that open something: the structure (a tower or skyhook opens its system), its
    // type, system and region.
    public void OpenName()
    {
        if (Info.Kind == CorpStructureKind.Upwell) EntityNavigator.Instance.Structure(Info.Id);
        else EntityNavigator.Instance.System(Info.SystemId);
    }
    public void OpenType()   => EntityNavigator.Instance.Item(Info.TypeId);
    public void OpenSystem() => EntityNavigator.Instance.System(Info.SystemId);
    public void OpenRegion() => EntityNavigator.Instance.Region(Info.RegionId);
    public string PerDay       { get; }
    public double PerDaySort   { get; }
    /// <summary>The fuel it burns a day, in ISK at the asset valuation's prices.</summary>
    public string IskPerDay    { get; }
    public double IskPerDaySort { get; }
    /// <summary>What a Metenox holds to be picked up: its moon bay's worth and m³. Empty otherwise.</summary>
    public string PickupValue  { get; } = "";
    public double PickupValueSort { get; } = -1;
    public string PickupVolume { get; } = "";
    public double PickupVolumeSort { get; } = -1;
    /// <summary>The info icon's tooltip: what is wrong against the fit, line by line. Empty, and
    /// no icon, when nothing is.</summary>
    public string FitTip       { get; } = "";
    public bool   HasFitIssue  => FitTip.Length > 0;
    public FuelUrgency Urgency => Sheet.Urgency;
    public bool IsCritical     => Urgency is FuelUrgency.Critical or FuelUrgency.Out;
    public bool IsSoon         => Urgency == FuelUrgency.Soon;
    public bool IsTower        => Info.Kind == CorpStructureKind.Tower;
    public bool IsSkyhook      => Info.Kind == CorpStructureKind.Skyhook;

    /// <summary>What is wrong against the structure type's fit, in a few words: "2 missing · ammo
    /// low"; "Matches" when nothing is; empty with no fit set for the type.</summary>
    public string FitText      { get; }
    public FuelUrgency FitUrgency { get; }
    public bool FitIsBad       => FitUrgency is FuelUrgency.Critical or FuelUrgency.Out;
    public bool FitIsLow       => FitUrgency == FuelUrgency.Soon;
    public bool FitIsGood      => FitUrgency == FuelUrgency.Fine;
    /// <summary>Problems first when the column is sorted.</summary>
    public int  FitSort        => FitUrgency switch { FuelUrgency.Critical => 0, FuelUrgency.Soon => 1, FuelUrgency.Fine => 3, _ => 2 };

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
}

/// <summary>
/// Corp Structures: every Upwell structure and starbase the chosen corporation has anchored in
/// space, with its state, services, fit, fuel, burn and when it runs dry.
/// </summary>
public class CorpStructuresViewModel : ReactiveObject, IPeriodicRefresh, IDisposable
{
    /// <summary>Set the first time this tool is opened; until then its refresh timer is a
    /// no-op. See IPeriodicRefresh.</summary>
    public bool AutoRefreshEnabled
    {
        get => _opened;
        set
        {
            var first = value && !_opened;
            _opened = value;
            if (first) _ = LoadAsync();
        }
    }
    private bool _opened;


    private readonly CorpStructureStore _store;
    private readonly GameData _gameData;
    private readonly AppErrorLogger? _errorLogger;
    private List<CorpStructureRowVm> _all = [];
    private int _loadSeq;

    public ObservableCollection<Corporation> Corps { get; }

    private Corporation? _selectedCorp;
    public Corporation? SelectedCorp
    {
        get => _selectedCorp;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedCorp, value);
            // Remembered on this machine — a choice, not a pick made for the user while the list
            // fills, nor the null a refilled list passes through.
            _autoPicked = _picking;
            if (value is not null && !_picking) UiState.SetLong(UiState.CorpStructuresCorp, value.Id);
        }
    }

    private bool _picking, _autoPicked;

    public ObservableCollection<CorpStructureRowVm> Rows { get; } = [];

    private CorpStructureRowVm? _selected;
    public CorpStructureRowVm? Selected
    {
        get => _selected;
        set { this.RaiseAndSetIfChanged(ref _selected, value); if (value is not null) _closed = false; BuildDetail(); }
    }

    private bool _closed;
    /// <summary>Closes the panel, which then stays closed until a structure is picked.</summary>
    public void CloseDetail()
    {
        _closed  = true;
        Selected = null;
    }

    private string _search = "";
    public string Search
    {
        get => _search;
        set { this.RaiseAndSetIfChanged(ref _search, value); ApplyFilter(); }
    }

    private bool _showUpwell = true;
    public bool ShowUpwell
    {
        get => _showUpwell;
        set { this.RaiseAndSetIfChanged(ref _showUpwell, value); ApplyFilter(); }
    }

    private bool _showTowers = true;
    public bool ShowTowers
    {
        get => _showTowers;
        set { this.RaiseAndSetIfChanged(ref _showTowers, value); ApplyFilter(); }
    }

    private bool _showSkyhooks = true;
    public bool ShowSkyhooks
    {
        get => _showSkyhooks;
        set { this.RaiseAndSetIfChanged(ref _showSkyhooks, value); ApplyFilter(); }
    }

    private string _status = CorpText.StatusSelectCorp;
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>How many there are, what they need and what they burn, whatever the list is narrowed to.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<CorpStructureRowVm> all)
    {
        if (all.Count == 0) return [];
        List<HeadlineFigure> figures = [];
        void Count(string caption, int n) { if (n > 0) figures.Add(new(caption, $"{n:N0}")); }
        Count(CorpText.CsShowUpwell,   all.Count(r => r.Info.Kind == CorpStructureKind.Upwell));
        Count(CorpText.CsShowTowers,   all.Count(r => r.IsTower));
        Count(CorpText.CsShowSkyhooks, all.Count(r => r.IsSkyhook));

        if (all.Any(r => !r.IsSkyhook))
        {
            var low = all.Where(r => r.Urgency is FuelUrgency.Soon or FuelUrgency.Critical).ToList();
            figures.Add(new(CorpText.CsHeadLow, $"{low.Count:N0}", low.Count == 0 ? FigureTone.Good : low.Any(r => r.IsCritical) ? FigureTone.Bad : FigureTone.Warn));
        }
        if (all.Count(r => r.Urgency == FuelUrgency.Out) is > 0 and var dry) figures.Add(new(CorpText.CsOutOfFuel, $"{dry:N0}", FigureTone.Bad));
        if (all.Count(r => r.Info.FitCheck is { Known: true }) is > 0 and var known)
        {
            var off = all.Count(r => r.Info.FitCheck is { Known: true, HasProblems: true });
            figures.Add(new(CorpText.CsHeadOffFit, $"{off:N0}", off == 0 ? FigureTone.Good : FigureTone.Warn) { Detail = string.Format(MarketText.HeadOfLimit, $"{known:N0}") });
        }
        if (all.Sum(r => r.Info.FuelIskPerDay ?? 0) is > 0 and var burn) figures.Add(new(CorpText.CsFuelIskPerDay, string.Format(CorpText.CsFuelIskValue, IskText.Short(burn))));
        if (all.Sum(r => Math.Max(0, r.PickupValueSort)) is > 0 and var worth)
            figures.Add(new(CorpText.CsColPickupValue, IskText.Short(worth)) { Detail = $"{all.Sum(r => Math.Max(0, r.PickupVolumeSort)):N0} m³" });
        return figures;
    }

    private bool _hasRows;
    public bool HasRows
    {
        get => _hasRows;
        private set => this.RaiseAndSetIfChanged(ref _hasRows, value);
    }

    private string _emptyText = "";
    public string EmptyText
    {
        get => _emptyText;
        private set => this.RaiseAndSetIfChanged(ref _emptyText, value);
    }

    // ── Detail ───────────────────────────────────────────────────────────────

    private bool _hasDetail;
    public bool HasDetail
    {
        get => _hasDetail;
        private set => this.RaiseAndSetIfChanged(ref _hasDetail, value);
    }

    private string _detailTitle = "";
    public string DetailTitle { get => _detailTitle; private set => this.RaiseAndSetIfChanged(ref _detailTitle, value); }

    private string _detailSubtitle = "";
    public string DetailSubtitle { get => _detailSubtitle; private set => this.RaiseAndSetIfChanged(ref _detailSubtitle, value); }

    private Bitmap? _detailRender;
    /// <summary>The structure's picture, from the image server.</summary>
    public Bitmap? DetailRender { get => _detailRender; private set => this.RaiseAndSetIfChanged(ref _detailRender, value); }

    public ObservableCollection<CorpStructureField> StatusFields   { get; } = [];
    public ObservableCollection<CorpStructureField> LocationFields { get; } = [];
    public ObservableCollection<CorpFuelRowVm>      FuelRows       { get; } = [];
    public ObservableCollection<CorpServiceVm>      Services       { get; } = [];
    public ObservableCollection<CorpFitGroupVm>     FitGroups      { get; } = [];
    public ObservableCollection<CorpStructureField> MoonFields     { get; } = [];
    public ObservableCollection<CorpBayRowVm>       MoonBay        { get; } = [];
    public ObservableCollection<CorpStructureField> TowerFields    { get; } = [];

    private bool _hasMoonBay;   public bool HasMoonBay   { get => _hasMoonBay;   private set => this.RaiseAndSetIfChanged(ref _hasMoonBay, value); }

    public ObservableCollection<CorpStructureField> SkyhookFields { get; } = [];
    /// <summary>A skyhook's reagents: name, secured, unsecured, last cycle (in the bay row's columns).</summary>
    public ObservableCollection<CorpBayRowVm>       Reagents      { get; } = [];
    /// <summary>The user's characters' dens on the skyhook: owner, then the den in a line.</summary>
    public ObservableCollection<CorpStructureField> SkyhookDens   { get; } = [];
    private bool _isSkyhookDetail; public bool IsSkyhookDetail { get => _isSkyhookDetail; private set => this.RaiseAndSetIfChanged(ref _isSkyhookDetail, value); }
    private bool _hasReagents;     public bool HasReagents     { get => _hasReagents;     private set => this.RaiseAndSetIfChanged(ref _hasReagents, value); }
    private string _moonBayFill = "";
    /// <summary>"23,828 of 500,000 m³ (4.8% full)"; empty where the bay's size is not known.</summary>
    public string MoonBayFill { get => _moonBayFill; private set => this.RaiseAndSetIfChanged(ref _moonBayFill, value); }
    private double _moonBayPct;
    public double MoonBayPct { get => _moonBayPct; private set => this.RaiseAndSetIfChanged(ref _moonBayPct, value); }
    public bool HasMoonBayFill => MoonBayFill.Length > 0;

    private bool _hasFuel;      public bool HasFuel      { get => _hasFuel;      private set => this.RaiseAndSetIfChanged(ref _hasFuel, value); }
    private bool _hasServices;  public bool HasServices  { get => _hasServices;  private set => this.RaiseAndSetIfChanged(ref _hasServices, value); }
    private bool _hasFit;       public bool HasFit       { get => _hasFit;       private set => this.RaiseAndSetIfChanged(ref _hasFit, value); }
    private bool _hasMoon;      public bool HasMoon      { get => _hasMoon;      private set => this.RaiseAndSetIfChanged(ref _hasMoon, value); }
    private bool _hasTower;     public bool HasTower     { get => _hasTower;     private set => this.RaiseAndSetIfChanged(ref _hasTower, value); }
    private bool _hasTowerSettings; public bool HasTowerSettings { get => _hasTowerSettings; private set => this.RaiseAndSetIfChanged(ref _hasTowerSettings, value); }

    private string _fuelNote = "";
    /// <summary>How the burn figures were arrived at — shown under the fuel table.</summary>
    public string FuelNote { get => _fuelNote; private set => this.RaiseAndSetIfChanged(ref _fuelNote, value); }

    private string _fitNote = "";
    public string FitNote { get => _fitNote; private set => this.RaiseAndSetIfChanged(ref _fitNote, value); }
    public bool HasFitNote => FitNote.Length > 0;

    /// <summary>The structure against its type's fit: what is missing, wrong or low, line by line.</summary>
    public ObservableCollection<CorpStructureField> FitCheckLines { get; } = [];
    private bool _hasFitCheck; public bool HasFitCheck { get => _hasFitCheck; private set => this.RaiseAndSetIfChanged(ref _hasFitCheck, value); }
    private string _fitCheckNote = "";
    /// <summary>Which fit it was checked against, and where that fit is kept.</summary>
    public string FitCheckNote { get => _fitCheckNote; private set => this.RaiseAndSetIfChanged(ref _fitCheckNote, value); }

    // ── Config tab ───────────────────────────────────────────────────────────

    private int _selectedTabIndex;
    /// <summary>0 the structures, 1 the Config tab.</summary>
    public int SelectedTabIndex { get => _selectedTabIndex; set => this.RaiseAndSetIfChanged(ref _selectedTabIndex, value); }

    /// <summary>Each Upwell structure type the corporation has anchored, or has a fit set for.</summary>
    public ObservableCollection<CorpFitConfigRowVm> ConfigRows { get; } = [];
    private bool _hasConfigRows; public bool HasConfigRows { get => _hasConfigRows; private set => this.RaiseAndSetIfChanged(ref _hasConfigRows, value); }

    /// <summary>A structure to choose once the next load is in — set by <see cref="Show"/>.</summary>
    private long? _showStructure;

    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    public CorpStructuresViewModel(
        CorpStructureStore store,
        GameData gameData,
        ObservableCollection<Corporation> corps,
        AppErrorLogger? errorLogger = null)
    {
        _store       = store;
        _gameData    = gameData;
        _errorLogger = errorLogger;
        Corps        = corps;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        RefreshCommand.ThrownExceptions.Subscribe(_ => { });

        PickRemembered();
        System.Collections.Specialized.NotifyCollectionChangedEventHandler onCorps = (_, _) => PickRemembered();
        _life.Follow(() => Corps.CollectionChanged += onCorps, () => Corps.CollectionChanged -= onCorps);

        // Read once the tool has been opened, not at startup for a screen nobody has looked at.
        this.WhenAnyValue(x => x.SelectedCorp)
            .Where(c => c is not null && _opened)
            .Subscribe(t => { _ = LoadAsync(); });

        // The fuel left counts down between polls; a reload every five minutes keeps it honest
        // and picks up whatever the pollers have brought in.
        _life.Keep(Observable.Interval(TimeSpan.FromMinutes(5))
            .Where(_ => AutoRefreshEnabled)
            .ObserveOnUi("CorpStructures.AutoRefresh")
            .Where(_ => SelectedCorp is not null && !IsLoading)
            .Subscribe(t => { _ = LoadAsync(); }));
    }

    private readonly ToolLife _life = new();
    public void Dispose()
    {
        _life.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Selects the corporation chosen last time on this machine, else the first — when nothing is
    /// selected, or when the selection was this method's own and the remembered one has since
    /// been added. The corporations arrive one at a time at startup, and the first in is rarely
    /// the one that was chosen.
    /// </summary>
    private void PickRemembered()
    {
        if (Corps.Count == 0) return;
        var id   = UiState.GetLong(UiState.CorpStructuresCorp, 0);
        var want = Corps.FirstOrDefault(c => c.Id == id);
        if (SelectedCorp is not null && Corps.Contains(SelectedCorp) && !(_autoPicked && want is not null)) return;

        _picking = true;
        try { SelectedCorp = want ?? Corps[0]; }
        finally { _picking = false; }
    }

    /// <summary>
    /// Opens on <paramref name="corpId"/> with <paramref name="structureId"/> chosen, for an
    /// Overview alert. Not remembered as the user's choice of corporation: the alert chose it.
    /// </summary>
    public void Show(long corpId, long? structureId)
    {
        SelectedTabIndex = 0;
        if (structureId is not null) { Search = ""; ShowUpwell = true; ShowTowers = true; ShowSkyhooks = true; }
        _showStructure = structureId;
        if (Corps.FirstOrDefault(c => c.Id == corpId) is { } corp && corp != SelectedCorp)
        {
            _picking = true;
            try { SelectedCorp = corp; }   // loads, once opened
            finally { _picking = false; }
        }
        else if (_opened) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (SelectedCorp is not { } corp) return;
        var seq = ++_loadSeq;
        IsLoading = true;
        Status    = CorpText.CsLoading;
        try
        {
            var (infos, structuresRead, towersRead) = await Task.Run(() => _store.LoadAsync(corp.Id));
            if (seq != _loadSeq) return;

            var now = AppClock.UtcNow;
            _all = [.. infos
                .Select(i => new CorpStructureRowVm(i, now, i.Kind switch
                {
                    CorpStructureKind.Upwell => structuresRead,
                    CorpStructureKind.Tower  => towersRead,
                    _                        => null,
                }))
                .OrderBy(r => r.FuelSort)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];

            StaleNote = string.Join(" ", new[]
                {
                    CorpStructureWords.StaleText(structuresRead, infos.Any(i => i.Kind == CorpStructureKind.Upwell), CorpText.CsStaleStructures),
                    CorpStructureWords.StaleText(towersRead,     infos.Any(i => i.Kind == CorpStructureKind.Tower),  CorpText.CsStaleTowers),
                }.Where(s => s.Length > 0));

            Headline = HeadlineOf(_all);
            Status = string.Format(CorpText.CsLoadedAt, AppClock.LocalDateTime.ToString("t", CultureInfo.CurrentCulture));

            var keep = _showStructure ?? Selected?.Info.Id;
            _showStructure = null;
            ApplyFilter();
            Selected = Rows.FirstOrDefault(r => r.Info.Id == keep) ?? (_closed ? null : Rows.FirstOrDefault());

            await LoadConfigAsync(corp.Id, infos, seq);
        }
        catch (Exception ex)
        {
            Status = string.Format(CorpText.CsLoadFailed, ex.Message);
            _errorLogger?.Log("CorpStructuresViewModel", "LoadAsync", ex);
        }
        finally
        {
            if (seq == _loadSeq) IsLoading = false;
        }
    }

    private string _staleNote = "";
    /// <summary>Shown over the list while it is a snapshot: see <see cref="CorpStructureWords.StaleText"/>.</summary>
    public string StaleNote
    {
        get => _staleNote;
        private set { this.RaiseAndSetIfChanged(ref _staleNote, value); this.RaisePropertyChanged(nameof(HasStaleNote)); }
    }
    public bool HasStaleNote => _staleNote.Length > 0;

    /// <summary>The Config tab: each Upwell structure type anchored, or with a fit set, and the
    /// saved fits for it to choose from.</summary>
    private async Task LoadConfigAsync(long corpId, List<CorpStructureInfo> infos, int seq)
    {
        var upwell   = infos.Where(i => i.Kind == CorpStructureKind.Upwell).ToList();
        var required = await Task.Run(() => _store.RequiredFitsAsync(corpId));
        var typeIds  = upwell.Select(i => i.TypeId).Concat(required.Keys).Distinct().ToList();
        var choices  = await Task.Run(() => _store.FitChoicesAsync(typeIds));
        var unnamed  = typeIds.Where(id => upwell.All(i => i.TypeId != id)).ToList();
        var names    = await Task.Run(() => _gameData.TypeNamesAsync(unnamed));
        if (seq != _loadSeq) return;

        var rows = new List<CorpFitConfigRowVm>();
        foreach (var typeId in typeIds)
        {
            var mine = upwell.Where(i => i.TypeId == typeId).ToList();
            var list = new List<CorpFitChoice> { CorpFitChoice.None };
            list.AddRange(choices.Where(c => c.ShipTypeId == typeId));
            var selected = CorpFitChoice.None;
            if (required.TryGetValue(typeId, out var req))
            {
                selected = list.FirstOrDefault(c => c.Source == req.Source && c.FitId == req.FitId)
                        ?? new CorpFitChoice(req.Source, req.FitId, req.OwnerId, req.OwnerName, req.Name, typeId) { IsCopy = true };
                if (!list.Contains(selected)) list.Add(selected);
            }

            var known = mine.Count(i => i.FitCheck is { Known: true });
            var bad   = mine.Count(i => i.FitCheck is { Known: true, HasProblems: true });
            var status = req is null              ? string.Format(CorpText.CsConfigStatusNoFit, mine.Count)
                       : mine.Count > 0 && known == 0 ? string.Format(CorpText.CsConfigStatusUnknown, mine.Count)
                       : bad > 0                  ? string.Format(CorpText.CsConfigStatus, mine.Count, bad)
                       :                            string.Format(CorpText.CsConfigStatusAllMatch, mine.Count);
            var name = mine.FirstOrDefault()?.TypeName ?? (names.TryGetValue(typeId, out var english) ? SdeNames.Type(typeId, english) : $"#{typeId}");
            rows.Add(new CorpFitConfigRowVm(typeId, name, status, list, selected, SaveFitAsync));
        }

        ConfigRows.Clear();
        foreach (var r in rows.OrderBy(r => r.TypeName, StringComparer.CurrentCultureIgnoreCase)) ConfigRows.Add(r);
        HasConfigRows = ConfigRows.Count > 0;
    }

    /// <summary>Sets a structure type's fit, then reads everything again so the checks follow.</summary>
    private async Task SaveFitAsync(CorpFitConfigRowVm row, CorpFitChoice choice)
    {
        if (SelectedCorp is not { } corp) return;
        try
        {
            await Task.Run(() => _store.SetFitAsync(corp.Id, row.TypeId,
                choice == CorpFitChoice.None ? null : choice));
            await LoadAsync();
            Status = string.Format(CorpText.CsFitSaved, row.TypeName);
        }
        catch (Exception ex)
        {
            Status = string.Format(CorpText.CsFitSaveFailed, ex.Message);
            _errorLogger?.Log("CorpStructuresViewModel", "SaveFitAsync", ex);
        }
    }

    private void ApplyFilter()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _all.Where(r =>
                (r.IsTower ? ShowTowers : r.IsSkyhook ? ShowSkyhooks : ShowUpwell)
                && words.All(w =>
                       r.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                    || r.TypeName.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                    || r.Location.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                    || r.Region.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();

        var keep = Selected;
        Rows.Clear();
        foreach (var r in shown) Rows.Add(r);
        HasRows   = Rows.Count > 0;
        EmptyText = _all.Count == 0 ? CorpText.CsNoneAnchored : CorpText.CsNoneMatch;
        if (keep is not null && Rows.Contains(keep)) Selected = keep;
    }

    // ── Detail panel ─────────────────────────────────────────────────────────

    private void BuildDetail()
    {
        StatusFields.Clear(); LocationFields.Clear(); FuelRows.Clear(); Services.Clear();
        FitGroups.Clear(); MoonFields.Clear(); MoonBay.Clear(); TowerFields.Clear(); FitCheckLines.Clear();

        if (Selected is not { Info: var i } row)
        {
            HasDetail = false;
            return;
        }

        var sheet = row.Sheet;
        FitCheckNote = i.FitCheck is { } fc ? CorpStructureWords.FitCheckAgainst(fc) : FitCheckNote;
        foreach (var line in sheet.FitCheck) FitCheckLines.Add(line);
        HasFitCheck = i.FitCheck is not null;

        DetailTitle    = i.Name;
        DetailSubtitle = i.GroupName.Length > 0 ? $"{i.TypeName} · {i.GroupName}" : i.TypeName;
        DetailRender   = null;
        _ = LoadRenderAsync(i.TypeId);

        foreach (var f in sheet.Location) LocationFields.Add(f);
        foreach (var f in sheet.Status)   StatusFields.Add(f);

        foreach (var f in sheet.Fuel) FuelRows.Add(new CorpFuelRowVm(f.Name, f.OnHand, f.PerDay, f.Lasts, f.RunsOut, f.Source, f.Urgency, f.TypeId));
        HasFuel  = FuelRows.Count > 0;
        FuelNote = sheet.FuelNote;

        foreach (var s in sheet.Services) Services.Add(new CorpServiceVm(s.Name, s.StateText, s.IsOnline));
        HasServices = Services.Count > 0;

        foreach (var g in sheet.Fit)
            FitGroups.Add(new CorpFitGroupVm(g.Title, [.. g.Items.Select(f => new CorpFitItemVm(f.Name, f.Quantity, f.ByHand, f.TypeId))]));
        HasFit  = FitGroups.Count > 0;
        FitNote = sheet.FitNote;
        this.RaisePropertyChanged(nameof(HasFitNote));

        foreach (var f in sheet.Moon)    MoonFields.Add(f);
        foreach (var m in sheet.MoonBay) MoonBay.Add(new CorpBayRowVm(m.Name, m.Units, m.Volume, m.Value, m.TypeId, m.IsTotal));
        HasMoonBay  = MoonBay.Count > 0;
        MoonBayPct  = sheet.MoonBayPct;
        MoonBayFill = sheet.MoonBayFill;
        this.RaisePropertyChanged(nameof(HasMoonBayFill));
        HasMoon = MoonFields.Count > 0 || MoonBay.Count > 0 || HasMoonBayFill;

        SkyhookFields.Clear(); Reagents.Clear(); SkyhookDens.Clear();
        foreach (var f in sheet.Skyhook)  SkyhookFields.Add(f);
        foreach (var r in sheet.Reagents) Reagents.Add(new CorpBayRowVm(r.Name, r.Units, r.Volume, r.Value, r.TypeId));
        foreach (var d in sheet.Dens)     SkyhookDens.Add(d);
        IsSkyhookDetail = i.Kind == CorpStructureKind.Skyhook;
        HasReagents     = Reagents.Count > 0;

        foreach (var f in sheet.Tower) TowerFields.Add(f);
        HasTower  = i.Kind == CorpStructureKind.Tower;
        HasTowerSettings = TowerFields.Count > 0;
        HasDetail = true;
    }

    private async Task LoadRenderAsync(int typeId)
    {
        var bmp = await EveImageCache.GetAsync($"https://images.evetech.net/types/{typeId}/render?size=128");
        OnUi.Post(() => { if (Selected?.Info.TypeId == typeId) DetailRender = bmp; });
    }
}
