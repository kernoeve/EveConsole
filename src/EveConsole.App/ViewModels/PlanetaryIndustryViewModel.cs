using EveConsole.Themes;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The Planetary Industry tool: every colony of every character that does PI, one colony in
/// detail, and the characters' colony slots and command-center headroom.
///
/// <para>Everything comes from <see cref="PiService"/>, which works on stored layouts: the poll
/// brings new ones every ten minutes, and this re-reads every minute while the tool is open so the
/// countdowns move. ⚠️ Extractor times are exact; storage and input times are replayed from the
/// last time each colony was opened in game, so every one of them is labelled an estimate and the
/// data's age is always on screen.</para>
/// </summary>
public sealed class PlanetaryIndustryViewModel : ReactiveObject, IPeriodicRefresh, IDisposable
{
    /// <summary>Set the first time this tool is opened; until then its refresh timer is a no-op.
    /// See IPeriodicRefresh.</summary>
    public bool AutoRefreshEnabled { get; set; }

    public const int TabColonies   = 0;
    public const int TabVisits     = 1;
    public const int TabColony     = 2;
    public const int TabFinder     = 3;
    public const int TabTemplates  = 4;
    public const int TabPlanner    = 5;
    public const int TabCharacters = 6;

    private readonly PiService      _pi;
    private readonly AppErrorLogger _errorLogger;
    private bool _loading;
    // A refresh asked for while one was running: run once more when it ends, rather than drop it.
    private bool _again;
    // When Refresh last asked ESI for the colonies; null once the poll has answered.
    private DateTimeOffset? _askedEsiAt;

    // What the last load read, kept for building a colony's detail without another read.
    private Dictionary<int, string> _typeNames = [];
    private PiStaticData            _static    = new();

    // A colony asked for before the list had it (an Overview alert, opened as the tool opens).
    private (long CharacterId, int PlanetId)? _pending;

    public BulkObservableCollection<PiColonyRowVm>    Colonies   { get; } = [];
    public BulkObservableCollection<PiCharacterRowVm> Characters { get; } = [];

    /// <summary>The Visits tab.</summary>
    public PiVisitsViewModel Visits { get; }

    /// <summary>The Find planets tab.</summary>
    public PiFinderViewModel Finder { get; }

    /// <summary>The Templates tab.</summary>
    public PiTemplatesViewModel Templates { get; }

    /// <summary>The Planner tab.</summary>
    public PiPlannerViewModel Planner { get; }

    private PiColonyRowVm? _selected;
    public PiColonyRowVm? Selected
    {
        get => _selected;
        set
        {
            if (_filling) return;   // the list being filled again lets go of the colony picked
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(HasSelection));
            Details = value is null ? null : DetailsOf(value);
        }
    }
    public bool HasSelection => _selected is not null;
    private bool _filling;

    private RowDetailsViewModel? _details;
    /// <summary>What the colony picked needs, moves and earns, beside the list; null with none picked.</summary>
    public RowDetailsViewModel? Details { get => _details; private set => this.RaiseAndSetIfChanged(ref _details, value); }

    private RowDetailsViewModel DetailsOf(PiColonyRowVm row)
    {
        var a = row.Attention;
        static FigureTone Tone(bool now, bool soon) => now ? FigureTone.Bad : soon ? FigureTone.Warn : FigureTone.Plain;
        static string Said(string left, string when) => when.Length == 0 ? left : left + PiText.SummarySeparator + when;
        List<RowDetailLine> due = [];
        if (row.ExtractorsText.Length > 0) due.Add(new(PiText.ColExtractorsEnd, Said(row.ExtractorsText, row.ExtractorsWhen), Tone(a.ExtractorsStopped, a.ExtractorsStopping)));
        due.Add(new(PiText.ColStorageFull, Said(row.StorageText, row.StorageWhen), Tone(a.StorageFull, a.StorageFilling)));
        if (row.InputsText.Length > 0) due.Add(new(PiText.ColInputsRunOut, Said(row.InputsText, row.InputsWhen), Tone(a.InputsOut, a.InputsLow)));
        due.Add(new(PiText.ColDataAge, row.AgeText));
        List<RowDetailGroup> groups = [new(PiText.DetailDue, due)];

        if (row.Colony.Waiting.Count > 0)
            groups.Add(new(PiText.HeadWaiting,
            [
                .. row.Colony.Waiting.Select(w => new RowDetailLine(PiNames.Type(w.TypeId, _typeNames.GetValueOrDefault(w.TypeId)), $"{w.Units:N0}") { Open = () => EntityNavigator.Instance.Item(w.TypeId) }),
                new(PiText.ColVolume, $"{row.WaitingVolume:N0} m³"),
                new(AssetsText.ColValue, $"{MarketFmt.Isk(row.WaitingValue)} ISK"),
            ]));

        void Flows(string title, IReadOnlyList<(int TypeId, string Name, double PerDay)> flows)
        {
            if (flows.Count > 0)
                groups.Add(new(title, [.. flows.Select(f => new RowDetailLine(f.Name, string.Format(PiText.PerDay, f.PerDay.ToString(f.PerDay >= 100 ? "N0" : "N1"))) { Open = () => EntityNavigator.Instance.Item(f.TypeId) })]));
        }
        Flows(PiText.ColImports, row.Imports);
        Flows(PiText.ColExports, row.Exports);

        var e = row.Colony.Economics;
        List<RowDetailLine> money =
        [
            new(PiText.DetailOutput,  string.Format(PiText.PerDay, MarketFmt.Isk(e.OutputValuePerDay))),
            new(PiText.DetailInput,   string.Format(PiText.PerDay, MarketFmt.Isk(e.InputCostPerDay))),
            new(PiText.DetailCustoms, string.Format(PiText.PerDay, MarketFmt.Isk(e.ExportChargesPerDay + e.ImportChargesPerDay))),
            new(PiText.ColProfit,     row.ProfitText, e.ProfitPerDay < 0 ? FigureTone.Bad : FigureTone.Good),
        ];
        if (row.EfficiencyText.Length > 0) money.Add(new(PiText.ColEfficiency, row.EfficiencyText));
        groups.Add(new(PiText.DetailMoney, money));

        return new(row.Colony.PlanetTypeId, row.PlanetName, () => Selected = null)
        {
            Under    = string.Join(PiText.SummarySeparator, row.PlanetType, row.KindText, row.CharacterName),
            Notes    = a.State == PiColonyState.Ok ? "" : PiWords.Reasons(a),
            Groups   = groups,
            OpenText = PiText.OpenColony,
            OpenOwn  = () => Open(row),
        };
    }

    private PiColonyDetailVm? _detail;
    public PiColonyDetailVm? Detail
    {
        get => _detail;
        private set { this.RaiseAndSetIfChanged(ref _detail, value); this.RaisePropertyChanged(nameof(HasDetail)); this.RaisePropertyChanged(nameof(NoDetail)); }
    }
    public bool HasDetail => _detail is not null;
    public bool NoDetail  => _detail is null;

    private int _selectedTabIndex;
    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedTabIndex, value);
            if (value == TabFinder) _ = Finder.ShownAsync();
            if (value == TabTemplates) _ = Templates.ShownAsync();
            if (value == TabPlanner) _ = Planner.ShownAsync();
        }
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What the colonies need between them, what is waiting on them and what they earn.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(List<PiColonyRowVm> rows)
    {
        if (rows.Count == 0) return [];
        var all = PiWords.Total([.. rows.Select(r => (r.Colony, r.Attention))]);
        // Bad when it has happened to one of them, a warning while it is only close.
        static FigureTone Tone(int n, bool now) => n == 0 ? FigureTone.Good : now ? FigureTone.Bad : FigureTone.Warn;
        List<HeadlineFigure> figures = [new(PiText.ColColonies, $"{all.Colonies:N0}")];
        if (rows.Any(r => r.Attention.ExtractorsStopAt is not null)) figures.Add(new(PiText.HeadStopped, $"{all.Stopped:N0}", Tone(all.Stopped, true)));
        figures.Add(new(PiText.HeadHauling, $"{all.Hauling:N0}", Tone(all.Hauling, rows.Any(r => r.Attention.StorageFull))));
        if (rows.Any(r => r.Colony.Forecast.Kind == PiColonyKind.Factory)) figures.Add(new(PiText.HeadInputs, $"{all.Inputs:N0}", Tone(all.Inputs, rows.Any(r => r.Attention.InputsOut))));
        figures.Add(new(PiText.HeadWaiting, MarketFmt.Isk(all.WaitingValue)) { Detail = $"{all.WaitingVolume:N0} m³" });
        var profit = rows.Sum(r => r.ProfitPerDay);
        figures.Add(new(PiText.ColProfit, string.Format(PiText.PerDay, MarketFmt.Isk(profit)), profit < 0 ? FigureTone.Bad : profit > 0 ? FigureTone.Good : FigureTone.Plain));
        return figures;
    }

    private string _status = CommonText.Loading;
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private bool _isEmpty;
    /// <summary>No colony with a layout read: the list says why rather than sitting blank.</summary>
    public bool IsEmpty { get => _isEmpty; private set => this.RaiseAndSetIfChanged(ref _isEmpty, value); }

    public ReactiveCommand<Unit, Unit> RefreshCommand    { get; }
    public ReactiveCommand<Unit, Unit> OpenColonyCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenSettingsCommand { get; }

    /// <summary>Settings → Characters, where the PI switch is. Wired by the main window.</summary>
    public Action? OpenPiSettingsRequested { get; set; }

    /// <summary>Has the poll read the colonies from ESI on its next pass rather than at their own
    /// interval. Wired by the main window; <see cref="EsiPolled"/> is called when it has.</summary>
    public Action? AskEsi { get; set; }

    public PlanetaryIndustryViewModel(PiService pi, PiVisitService visits, PiPlanetFinderService finder, PiTemplateLibrary templates, PiPlannerService planner, GameData game, AppErrorLogger errorLogger)
    {
        _pi          = pi;
        Visits       = new PiVisitsViewModel(visits, errorLogger);
        Finder       = new PiFinderViewModel(finder, game, errorLogger);
        Templates    = new PiTemplatesViewModel(templates, pi, errorLogger);
        Planner      = new PiPlannerViewModel(planner, Finder, pi, errorLogger);
        _errorLogger = errorLogger;

        RefreshCommand      = ReactiveCommand.CreateFromTask(RefreshNowAsync);
        OpenColonyCommand   = ReactiveCommand.Create(OpenSelected, this.WhenAnyValue(x => x.HasSelection));
        OpenSettingsCommand = ReactiveCommand.Create(() => OpenPiSettingsRequested?.Invoke());

        // The countdowns move by the minute, and the poll can bring a new layout any ten minutes.
        _timer = Observable.Interval(TimeSpan.FromMinutes(1))
            .Where(_ => AutoRefreshEnabled)
            .ObserveOnUi("PlanetaryIndustry.AutoRefresh")
            .SubscribeAsyncSafe(_ => RefreshAsync(), errorLogger, "PlanetaryIndustry.AutoRefresh");

        // Names arrive in the interface language once they are loaded; until then a list built at
        // start reads English.
        _onNames = () => OnUi.Post(() => { if (AutoRefreshEnabled) _ = RefreshAsync(); });
        SdeNames.Changed += _onNames;
    }

    private readonly IDisposable _timer;
    private readonly Action _onNames;

    /// <summary>A copy of the tool closed: its clock stops, and it stops following the names.</summary>
    public void Dispose()
    {
        _timer.Dispose();
        SdeNames.Changed -= _onNames;
    }

    /// <summary>Opens the selected colony's detail — a double-click on its row, or the button.</summary>
    public void OpenSelected()
    {
        if (_selected is { } row) Open(row);
    }

    // ⚠️ The row asked for, not whatever is selected once it has been: the list, not on screen, can
    // put its own last selection back, and the colony opened was then the one before.
    private void Open(PiColonyRowVm row)
    {
        Detail = BuildDetail(row);
        SelectedTabIndex = TabColony;
    }

    /// <summary>
    /// The tool on one colony, or on its list when <paramref name="characterId"/> is null — what an
    /// Overview alert does. Applied now if the list has it, otherwise when the next load does.
    /// </summary>
    public void ShowColony(long? characterId, int? planetId)
    {
        if (characterId is not { } ch || planetId is not { } planet)
        {
            SelectedTabIndex = TabColonies;
            _ = RefreshAsync();
            return;
        }
        var row = Colonies.FirstOrDefault(r => r.CharacterId == ch && r.PlanetId == planet);
        if (row is not null) { Selected = row; Open(row); }
        else _pending = (ch, planet);
        _ = RefreshAsync();
    }

    /// <summary>The colony on the Colony tab, kept as a template and shown on that tab.</summary>
    public async Task KeepAsTemplateAsync()
    {
        if (_detail is not { } d) return;
        await Templates.AddColonyAsync(d.CharacterId, d.PlanetId, d.TemplateName);
        SelectedTabIndex = TabTemplates;
    }

    /// <summary>The same colony as the text the game takes; null when there is none.</summary>
    public async Task<string?> TemplateTextAsync()
        => _detail is { } d ? await Templates.ColonyTextAsync(d.CharacterId, d.PlanetId, d.TemplateName) : null;

    public void ShowCharacters()
    {
        SelectedTabIndex = TabCharacters;
        _ = RefreshAsync();
    }

    /// <summary>
    /// The Refresh button: asks ESI for the colonies as well as reading again what is stored.
    ///
    /// <para>⚠️ It only read the database again. What it shows comes from the poll, so between polls
    /// nothing changed, and the status line moves by the minute — the button looked dead.</para>
    /// </summary>
    private async Task RefreshNowAsync()
    {
        if (AskEsi is { } ask)
        {
            ask();
            _askedEsiAt = AppClock.UtcNow;
        }
        await RefreshAsync();
    }

    /// <summary>The poll has just read the colony layouts: what it brought is shown at once.</summary>
    public void EsiPolled()
    {
        _askedEsiAt = null;
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_loading) { _again = true; return; }
        _loading = true;
        try
        {
            var now = AppClock.UtcNow;
            // ⚠️ All of it off the UI thread: layouts, a simulation per colony, prices and names.
            var (colonies, characters, sd, names) = await Task.Run(async () =>
            {
                var c  = await _pi.ColoniesAsync(now).ConfigureAwait(false);
                var ch = await _pi.CharactersAsync().ConfigureAwait(false);
                var s  = await _pi.StaticDataAsync().ConfigureAwait(false);
                var typeIds = c.SelectMany(x => TypesOf(x.Forecast)).ToHashSet();
                var n  = await _pi.TypeNamesAsync(typeIds).ConfigureAwait(false);
                return (c, ch, s, n);
            });

            _typeNames = names;
            _static    = sd;
            var t = _pi.Settings.Thresholds;

            var rows = colonies
                .Select(c => new PiColonyRowVm(c, PiColonyAttention.For(c.Forecast, t), names))
                // Soonest action first: what has already happened, then what happens next; a colony
                // with nothing coming due within the horizon last.
                .OrderBy(r => r.NextActionSort)
                .ThenBy(r => r.CharacterName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.PlanetName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            // Asked for once: a colony this reading does not have is not chased on every refresh.
            var pending = _pending;
            _pending = null;
            var keep = pending ?? (_selected is { } sel ? (sel.CharacterId, sel.PlanetId) : null);
            _filling = true;
            try { Colonies.ResetTo(rows); }
            finally { _filling = false; }
            Characters.ResetTo(characters.Select(c => new PiCharacterRowVm(c)).ToList());

            PiColonyRowVm? Find(long ch, int planet) => rows.FirstOrDefault(r => r.CharacterId == ch && r.PlanetId == planet);

            var kept = keep is { } k ? Find(k.CharacterId, k.PlanetId) : null;
            Selected = kept;
            if (pending is not null && kept is not null) Open(kept);
            // The colony on the Colony tab, rebuilt from this reading so its figures move too —
            // or gone, when the colony has gone (given up, or its character's PI box cleared).
            else if (_detail is { } shown)
                Detail = Find(shown.CharacterId, shown.PlanetId) is { } same ? BuildDetail(same) : null;

            Headline = HeadlineOf(rows);
            IsEmpty = rows.Count == 0;
            // When the poll last brought a layout in, beside when this screen read it: a colony
            // is only as current as its owner's last look at it in the game, and that is what
            // the poll can bring.
            var read = colonies.Select(c => c.Forecast.Layout.FetchedAt).Max();
            if (_askedEsiAt is { } asked && AppClock.UtcNow - asked > AskEsiPatience) _askedEsiAt = null;
            var updated = AppClock.Now.ToString(CommonText.DateMonthDayTime);
            Status = _askedEsiAt is not null ? string.Format(PiText.UpdatedAskingEsi, updated)
                   : read is { } lastRead    ? string.Format(PiText.UpdatedReadFromEsi, updated,
                                                             lastRead.ToLocalTime().ToString(CommonText.DateMonthDayTime))
                   :                           string.Format(PiText.Updated, updated);

            Finder.Update(colonies);
            await Visits.UpdateAsync(colonies, names, now);

            foreach (var r in rows) _ = r.LoadPortraitAsync();
            foreach (var c in Characters) _ = c.LoadPortraitAsync();
        }
        catch (Exception ex)
        {
            _errorLogger.Log("PlanetaryIndustryViewModel", "Refresh", ex);
            Status = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
        finally
        {
            _loading = false;
            if (_again) { _again = false; _ = RefreshAsync(); }
        }
    }

    /// <summary>How long "asking ESI" stays on the status line when no poll answers — ESI paused,
    /// or polling stopped.</summary>
    private static readonly TimeSpan AskEsiPatience = TimeSpan.FromMinutes(3);

    /// <summary>Every type a colony's screens name: products, contents, flows, pins.</summary>
    private static IEnumerable<int> TypesOf(PiColonyForecast f)
        => f.Layout.Pins.Select(p => p.TypeId)
            .Concat(f.Flows.Select(x => x.TypeId))
            .Concat(f.Extractors.Where(x => x.ProductTypeId is not null).Select(x => x.ProductTypeId!.Value))
            .Concat(f.Storage.SelectMany(s => s.ContentsAt.Keys.Append(s.TypeId)))
            .Concat(f.Factories.Select(p => p.TypeId))
            .Concat(f.Factories.Where(p => p.OutputTypeId is not null).Select(p => p.OutputTypeId!.Value))
            .Concat(f.Period.Losses.SelectMany(l => new[] { l.TypeId, l.PinTypeId }))
            .Concat(f.Period.Idle.Select(i => i.OutputTypeId));

    private PiColonyDetailVm BuildDetail(PiColonyRowVm row) => new(row, _static, _typeNames);
}

// ── Colonies tab ────────────────────────────────────────────────────────────────────────────

/// <summary>One colony on the Colonies tab.</summary>
public sealed class PiColonyRowVm : ReactiveObject
{
    public PiColonyStatus    Colony    { get; }
    public PiColonyAttention Attention { get; }

    public long   CharacterId   => Colony.CharacterId;
    public int    PlanetId      => Colony.PlanetId;
    public string CharacterName => Colony.CharacterName;
    public string PlanetName    { get; }
    public string SystemName    { get; }
    public string RegionName    { get; }
    public string SecurityText  { get; }
    public string SecurityColor { get; }
    public string SecurityTip   { get; }
    public string PlanetType    { get; }
    public string KindText      { get; }

    /// <summary>What comes from off the planet and what goes off it: the end products only, not
    /// what one factory makes for the next. Names in the cell, a day's units in the tooltip.</summary>
    public string ImportsText { get; }
    public string ImportsTip  { get; }
    public string ExportsText { get; }
    public string ExportsTip  { get; }
    /// <summary>The same, one by one, most first.</summary>
    public IReadOnlyList<(int TypeId, string Name, double PerDay)> Imports { get; }
    public IReadOnlyList<(int TypeId, string Name, double PerDay)> Exports { get; }

    /// <summary>Exports in storage now, waiting to be picked up — estimated, like every storage
    /// figure.</summary>
    public string WaitingVolumeText { get; }
    public string WaitingValueText  { get; }
    public string WaitingTip        { get; }
    public double WaitingVolume => Colony.WaitingVolume;
    public double WaitingValue  => Colony.WaitingValue;

    private Bitmap? _planetIcon;
    /// <summary>The planet type's icon from EVE's image server, beside the planet's name.</summary>
    public Bitmap? PlanetIcon { get => _planetIcon; private set => this.RaiseAndSetIfChanged(ref _planetIcon, value); }
    public string CcLevelText   { get; }
    public string CcLevelTip    { get; }
    public IBrush CcLevelColor  { get; }
    public int    CcLevel       => Colony.Forecast.Layout.UpgradeLevel;

    public string ExtractorsText { get; }
    public string ExtractorsWhen { get; }
    public string ExtractorsTip  { get; }
    public IBrush ExtractorsColor { get; }
    public DateTimeOffset ExtractorsSort { get; }
    /// <summary>How much of the wait is left, 0 to 100, for the bar; null with nothing to wait for.</summary>
    public double? ExtractorsLeft { get; }
    public bool ExtractorsSoon => Attention.ExtractorsStopping;

    public string StorageText  { get; }
    public string StorageWhen  { get; }
    public string StorageTip   { get; }
    public IBrush StorageColor { get; }
    public DateTimeOffset StorageSort { get; }
    /// <summary>How much of the wait is left, 0 to 100, for the bar; null with nothing to wait for.</summary>
    public double? StorageLeft { get; }
    public bool StorageSoon => Attention.StorageFilling;

    public string InputsText  { get; }
    public string InputsWhen  { get; }
    public string InputsTip   { get; }
    public IBrush InputsColor { get; }
    public DateTimeOffset InputsSort { get; }
    /// <summary>How much of the wait is left, 0 to 100, for the bar; null with nothing to wait for.</summary>
    public double? InputsLeft { get; }
    public bool InputsSoon => Attention.InputsLow;

    public string StateText    { get; }
    public string StateGlyph   { get; }
    public string StateTip     { get; }
    public IBrush StateColor   { get; }
    public IBrush StateSurface { get; }
    public int    StateSort    => Attention.State switch { PiColonyState.Action => 0, PiColonyState.Attention => 1, _ => 2 };

    public string AgeText  { get; }
    public string AgeTip   { get; }
    public IBrush AgeColor { get; }
    public double AgeHours => Attention.DataAge.TotalHours;

    public string ProfitText   { get; }
    public string ProfitTip    { get; }
    public double ProfitPerDay => Colony.Economics.ProfitPerDay;

    /// <summary>Forecast profit over the colony's period as a share of its potential.</summary>
    public string EfficiencyText  { get; }
    public string EfficiencyTip   { get; }
    public IBrush EfficiencyColor { get; }
    public double EfficiencySort  { get; }

    public DateTimeOffset NextActionSort => Attention.NextActionAt ?? DateTimeOffset.MaxValue;

    private Bitmap? _portrait;
    public Bitmap? Portrait { get => _portrait; private set => this.RaiseAndSetIfChanged(ref _portrait, value); }

    public PiColonyRowVm(PiColonyStatus c, PiColonyAttention a, IReadOnlyDictionary<int, string> typeNames)
    {
        Colony    = c;
        Attention = a;
        var f   = c.Forecast;
        var now = a.Now;
        string Name(int typeId) => PiNames.Type(typeId, typeNames.GetValueOrDefault(typeId));

        Imports = [.. f.Imports.OrderByDescending(x => x.ImportedPerDay).Select(x => (x.TypeId, Name(x.TypeId), x.ImportedPerDay))];
        Exports = [.. f.Exports.OrderByDescending(x => x.ExportedPerDay).Select(x => (x.TypeId, Name(x.TypeId), x.ExportedPerDay))];
        (ImportsText, ImportsTip) = Listed(Imports, PiText.TipImports, PiText.TipNoImports);
        (ExportsText, ExportsTip) = Listed(Exports, PiText.TipExports, PiText.TipNoExports);

        static (string, string) Listed(IReadOnlyList<(int TypeId, string Name, double PerDay)> flows, string heading, string none)
        {
            if (flows.Count == 0) return ("", none);
            return (string.Join(CommonText.ListSeparator, flows.Select(x => x.Name)),
                    heading + "\n" + string.Join("\n", flows.Select(x =>
                        string.Format(PiText.TypePerDay, x.Name, x.PerDay >= 100 ? x.PerDay.ToString("N0") : x.PerDay.ToString("N1")))));
        }

        var visited = PiFormat.When(f.SnapshotAt);
        if (c.Waiting.Count > 0)
        {
            WaitingVolumeText = c.WaitingVolume.ToString("N0");
            WaitingValueText  = MarketFmt.Isk(c.WaitingValue);
            WaitingTip = string.Format(PiText.TipWaiting, visited) + "\n" + string.Join("\n", c.Waiting.Select(w =>
                string.Format(PiText.WaitingLine, w.Units.ToString("N0"), Name(w.TypeId), w.Volume.ToString("N0"), MarketFmt.Isk(w.Value))));
        }
        else
        {
            WaitingVolumeText = "";
            WaitingValueText  = "";
            WaitingTip        = string.Format(PiText.TipNoWaiting, visited);
        }

        PlanetName    = PiNames.Planet(c);
        SystemName    = PiNames.System(c.SolarSystemId, c.SystemName);
        RegionName    = c.RegionId > 0 ? SdeNames.Region(c.RegionId, c.RegionName) : c.RegionName;
        SecurityText  = SecurityLevel.Text(c.Security);
        SecurityColor = SecurityLevel.Hex(c.Security);
        SecurityTip   = SecurityLevel.Tip(c.Security);
        PlanetType    = PiNames.PlanetType(c.PlanetTypeId, c.PlanetTypeName, f.Layout.PlanetType);
        KindText      = PiWords.Kind(f.Kind);

        var level = f.Layout.UpgradeLevel;
        CcLevelText  = string.Format(PiText.LevelOfMax, level, c.MaxUpgradeLevel);
        CcLevelTip   = level < c.MaxUpgradeLevel
            ? string.Format(PiText.TipCcHeadroom, level, c.MaxUpgradeLevel)
            : string.Format(PiText.TipCcAtMax, level);
        CcLevelColor = level < c.MaxUpgradeLevel ? Palette.Info : Palette.TextSecondary;

        // An extractor's wait begins when its program was set, the others' when the colony was last opened: what they are worked out from.
        double? LeftOf(DateTimeOffset? from, DateTimeOffset end)
            => end <= now || from is not { } start || end <= start ? null : Math.Clamp((end - now) / (end - start) * 100, 0, 100);

        // Extractors: exact.
        if (a.ExtractorsStopAt is { } stop)
        {
            ExtractorsText  = a.ExtractorsStopped ? PiText.Stopped : PiFormat.Relative(stop, now);
            ExtractorsWhen  = PiFormat.When(stop);
            ExtractorsTip   = a.ExtractorsStopped
                ? string.Format(PiText.TipExtractorsStopped, PiFormat.Duration(now - stop), PiFormat.When(stop))
                : string.Format(PiText.TipExtractorsStop, PiFormat.When(stop));
            ExtractorsColor = a.ExtractorsStopped ? Palette.Bad : a.ExtractorsStopping ? Palette.Warn : Palette.TextPrimary;
            ExtractorsSort  = stop;
            ExtractorsLeft  = LeftOf(f.Extractors.Where(x => x.ExpiryTime == stop).Min(x => x.InstallTime), stop);
        }
        else
        {
            ExtractorsText = ""; ExtractorsWhen = ""; ExtractorsTip = PiText.TipNoExtractors;
            ExtractorsColor = Palette.TextFaint; ExtractorsSort = DateTimeOffset.MaxValue;
        }

        // Storage: estimated.
        if (a.StorageFullAt is { } full)
        {
            StorageText  = a.StorageFull ? PiText.Full : PiFormat.Relative(full, now);
            StorageWhen  = PiFormat.When(full);
            StorageTip   = a.StorageFull
                ? string.Format(PiText.TipStorageFull, PiFormat.When(full))
                : string.Format(PiText.TipStorageFills, PiFormat.When(full));
            StorageColor = a.StorageFull ? Palette.Bad : a.StorageFilling ? Palette.Warn : Palette.TextPrimary;
            StorageSort  = full;
            StorageLeft  = LeftOf(f.SnapshotAt, full);
        }
        else
        {
            StorageText = PiText.NotWithinHorizon; StorageWhen = ""; StorageTip = PiText.TipStorageNotFull;
            StorageColor = Palette.TextFaint; StorageSort = DateTimeOffset.MaxValue;
        }

        // Inputs: factory planets, estimated.
        if (f.Kind == PiColonyKind.Factory && a.InputsRunOutAt is { } empty)
        {
            InputsText  = a.InputsOut ? PiText.RanOut : PiFormat.Relative(empty, now);
            InputsWhen  = PiFormat.When(empty);
            InputsTip   = a.InputsOut
                ? string.Format(PiText.TipInputsOut, PiFormat.When(empty))
                : string.Format(PiText.TipInputsRunOut, PiFormat.When(empty));
            InputsColor = a.InputsOut ? Palette.Bad : a.InputsLow ? Palette.Warn : Palette.TextPrimary;
            InputsSort  = empty;
            InputsLeft  = LeftOf(f.SnapshotAt, empty);
        }
        else
        {
            InputsText  = f.Kind == PiColonyKind.Factory ? PiText.NotWithinHorizon : "";
            InputsWhen  = "";
            InputsTip   = f.Kind == PiColonyKind.Factory ? PiText.TipInputsNotOut : PiText.TipNoInputs;
            InputsColor = Palette.TextFaint;
            InputsSort  = DateTimeOffset.MaxValue;
        }

        // The chip: a word and a mark, so the state reads without the colour.
        (StateText, StateGlyph, StateColor, StateSurface) = a.State switch
        {
            PiColonyState.Action    => (PiText.StateAction,    "■", Palette.Bad,  Palette.BadSurface),
            PiColonyState.Attention => (PiText.StateAttention, "▲", Palette.Warn, Palette.WarnSurface),
            _                       => (PiText.StateOk,        "●", Palette.Good, Palette.GoodSurface),
        };
        StateTip = PiWords.Reasons(a);

        AgeText  = PiFormat.Duration(a.DataAge);
        AgeTip   = string.Format(PiText.TipAge, PiFormat.When(f.SnapshotAt));
        AgeColor = Palette.TextSecondary;

        ProfitText = string.Format(PiText.PerDay, MarketFmt.Isk(c.Economics.ProfitPerDay));
        ProfitTip  = string.Format(PiText.TipProfit, MarketFmt.Isk(c.Economics.OutputValuePerDay),
                                   MarketFmt.Isk(c.Economics.InputCostPerDay),
                                   MarketFmt.Isk(c.Economics.ExportChargesPerDay + c.Economics.ImportChargesPerDay));

        // Efficiency: a narrow column of its own rather than more in the profit tooltip — it is
        // the number to sort by when asking which colony is wasting the most.
        if (c.Period is { } p)
        {
            var window = PiPeriodText.Window(p.Period);
            if (p.Efficiency is { } share)
            {
                EfficiencyText = string.Format(PiText.Percent, (share * 100).ToString("0"));
                EfficiencyTip  = string.Format(PiText.TipEfficiency, window, MarketFmt.Isk(p.ForecastProfit), MarketFmt.Isk(p.PotentialProfit));
                if (p.DestroyedValue > 0 || p.IdleValue > 0)
                    EfficiencyTip += "\n" + string.Format(PiText.TipEfficiencyShort, MarketFmt.Isk(p.Shortfall),
                                                          MarketFmt.Isk(p.DestroyedValue), MarketFmt.Isk(p.IdleValue));
                // Product destroyed is waste the owner can stop; anything else under potential is
                // worth a look.
                EfficiencyColor = p.Destroyed.Count > 0 ? Palette.Bad : share < 0.95 ? Palette.Warn : Palette.TextPrimary;
                EfficiencySort  = share;
            }
            else
            {
                EfficiencyText  = "";
                EfficiencyTip   = string.Format(PiText.TipEfficiencyNone, window);
                EfficiencyColor = Palette.TextFaint;
                EfficiencySort  = -1;
            }
        }
        else
        {
            EfficiencyText = ""; EfficiencyTip = ""; EfficiencyColor = Palette.TextFaint; EfficiencySort = -1;
        }
    }

    public async Task LoadPortraitAsync()
    {
        var bmp = await EveImageCache.GetAsync($"https://images.evetech.net/characters/{CharacterId}/portrait?size=32");
        if (bmp is not null) OnUi.Post(() => Portrait = bmp);

        // The planet's own type (wormhole and "scorched" variants included), so the icon is the
        // one the game shows for this planet.
        if (Colony.PlanetTypeId > 0
            && await EveImageCache.GetAsync($"https://images.evetech.net/types/{Colony.PlanetTypeId}/icon?size=32") is { } icon)
            OnUi.Post(() => PlanetIcon = icon);
    }
}

// ── Characters tab ──────────────────────────────────────────────────────────────────────────

/// <summary>One PI character: colony slots used against allowed, and each colony's command center
/// against what Command Center Upgrades allows.</summary>
public sealed class PiCharacterRowVm : ReactiveObject
{
    public long   CharacterId { get; }
    public string Name        { get; }
    public string ColoniesText { get; }
    public int    ColoniesUsed { get; }
    public int    FreeSlots   { get; }
    public string FreeText    { get; }
    public IBrush FreeColor   { get; }
    public string SkillsText  { get; }
    public string SkillsTip   { get; }
    public int    Headroom    { get; }
    public IReadOnlyList<PiSlotVm> Slots { get; }

    /// <summary>For copying a row: the colonies written out.</summary>
    public string SlotsText => string.Join(CommonText.ListSeparator, Slots.Select(s => s.Text));

    private Bitmap? _portrait;
    public Bitmap? Portrait { get => _portrait; private set => this.RaiseAndSetIfChanged(ref _portrait, value); }

    public PiCharacterRowVm(PiCharacterStatus c)
    {
        CharacterId  = c.CharacterId;
        Name         = c.Name;
        ColoniesUsed = c.ColoniesUsed;
        FreeSlots    = c.ColoniesFree;
        ColoniesText = string.Format(PiText.ColoniesOfAllowed, c.ColoniesUsed, c.ColoniesAllowed);
        FreeText     = c.ColoniesFree > 0
            ? Plurals.Format(PiText.ResourceManager, nameof(PiText.FreeSlotsOther), c.ColoniesFree)
            : PiText.NoFreeSlots;
        FreeColor    = c.ColoniesFree > 0 ? Palette.Warn : Palette.TextFaint;
        SkillsText   = string.Format(PiText.SkillsShort, c.Skills.InterplanetaryConsolidation, c.Skills.CommandCenterUpgrades);
        SkillsTip    = PiText.TipSkills;
        Slots        = c.Colonies.Select(s => new PiSlotVm(s)).ToList();
        Headroom     = c.Colonies.Sum(s => s.UpgradeHeadroom);
    }

    public async Task LoadPortraitAsync()
    {
        var bmp = await EveImageCache.GetAsync($"https://images.evetech.net/characters/{CharacterId}/portrait?size=32");
        if (bmp is not null) OnUi.Post(() => Portrait = bmp);
    }
}

/// <summary>One colony slot in use: its planet and command center level against the most the
/// skill allows.</summary>
public sealed class PiSlotVm
{
    public string Text  { get; }
    public string Tip   { get; }
    public IBrush Color { get; }

    public PiSlotVm(PiColonySlot s)
    {
        var planet = PiNames.Planet(s.PlanetId, s.PlanetName, s.SolarSystemId, s.SystemName);
        Text  = s.UpgradeHeadroom > 0
            ? string.Format(PiText.SlotWithHeadroom, planet, s.UpgradeLevel, s.MaxUpgradeLevel)
            : string.Format(PiText.SlotAtMax, planet, s.UpgradeLevel, s.MaxUpgradeLevel);
        Tip   = s.UpgradeHeadroom > 0
            ? string.Format(PiText.TipCcHeadroom, s.UpgradeLevel, s.MaxUpgradeLevel)
            : string.Format(PiText.TipCcAtMax, s.UpgradeLevel);
        Color = s.UpgradeHeadroom > 0 ? Palette.Info : Palette.TextSecondary;
    }
}

// ── Colony tab ──────────────────────────────────────────────────────────────────────────────

/// <summary>One colony in full: its pins, flows and money.</summary>
public sealed class PiColonyDetailVm
{
    public long   CharacterId { get; }
    public int    PlanetId    { get; }
    public string Title       { get; }
    public string Subtitle    { get; }
    public string AgeText     { get; }
    public IBrush AgeColor    { get; }
    public string CommandCenterText { get; }
    /// <summary>What it is called as a template: what it makes, and the planet's type.</summary>
    public string TemplateName { get; }

    /// <summary>CPU and powergrid used and spare, and which runs out first; empty before the SDE
    /// has the figures.</summary>
    public string CpuText   { get; } = "";
    public string PowerText { get; } = "";
    public string FirstText { get; } = "";
    public bool   HasCapacity => CpuText.Length > 0;

    /// <summary>How full storage gets from now on.</summary>
    public PiStorageAheadVm StorageAhead { get; }

    /// <summary>The planet's own type, for its picture beside the name.</summary>
    public int    PlanetTypeId { get; }

    /// <summary>The colony as laid out on the surface.</summary>
    public PiColonyMapVm Map { get; }

    public IReadOnlyList<PiExtractorVm>      Extractors { get; }
    public IReadOnlyList<PiProcessorRowVm>   Processors { get; }
    public IReadOnlyList<PiStorageRowVm>     Storage    { get; }
    public IReadOnlyList<PiFlowRowVm>        Flows      { get; }
    public bool HasExtractors => Extractors.Count > 0;
    public bool HasProcessors => Processors.Count > 0;

    /// <summary>Potential against forecast over the period ahead; null on an empty colony.</summary>
    public PiPeriodVm? Period { get; }
    public bool HasPeriod => Period is not null;

    public string OutputValueText   { get; }
    public string InputCostText     { get; }
    public string ExportChargesText { get; }
    public string ImportChargesText { get; }
    public string ProfitText        { get; }
    public IBrush ProfitColor       { get; }
    public string RateText          { get; }

    public PiColonyDetailVm(PiColonyRowVm row, PiStaticData sd, IReadOnlyDictionary<int, string> names)
    {
        var c = row.Colony;
        var f = c.Forecast;
        var now = row.Attention.Now;
        TemplateName = row.ExportsText.Length > 0 ? string.Format(PiText.TemplateColonyName, row.ExportsText, row.PlanetType) : row.PlanetType;
        string Name(int typeId) => PiNames.Type(typeId, names.GetValueOrDefault(typeId));

        CharacterId = c.CharacterId;
        PlanetId    = c.PlanetId;
        Title       = row.PlanetName;
        Subtitle    = string.Format(PiText.DetailSubtitle, c.CharacterName, row.SystemName, row.SecurityText,
                                    row.PlanetType, row.KindText);
        AgeText     = string.Format(PiText.DetailAge,
                                    PiFormat.Duration(row.Attention.DataAge), PiFormat.When(f.SnapshotAt));
        AgeColor    = row.AgeColor;

        PlanetTypeId = c.PlanetTypeId;
        Map          = new PiColonyMapVm(f, sd, Name, now);

        var (cpu, power) = PiCommandCenter.At(f.Layout.UpgradeLevel);
        CommandCenterText = string.Format(PiText.DetailCommandCenter, f.Layout.UpgradeLevel, c.MaxUpgradeLevel, cpu, power);
        if (c.Capacity is { } cap)
        {
            CpuText   = string.Format(PiText.CapacityCpu,   cap.CpuUsed,   cap.Cpu,   cap.CpuSpare,   (cap.CpuShare * 100).ToString("0"));
            PowerText = string.Format(PiText.CapacityPower, cap.PowerUsed, cap.Power, cap.PowerSpare, (cap.PowerShare * 100).ToString("0"));
            FirstText = (cap.CpuFirst ? PiText.CapacityCpuFirst : PiText.CapacityPowerFirst)
                      + (cap.IsEstimate ? " " + PiText.CapacityEstimate : "");
        }
        StorageAhead = new PiStorageAheadVm(c, now, Name);

        Period = c.Period is { } period && f.Kind != PiColonyKind.Empty ? new PiPeriodVm(period, sd, Name) : null;

        Extractors = f.Extractors.Select(x => new PiExtractorVm(x, now, Name)).ToList();

        Processors = f.Factories
            .Select(p => new PiProcessorRowVm(p, sd, Name))
            .OrderBy(p => p.Tier).ThenBy(p => p.SchematicName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        Storage = f.Storage.Select(s => new PiStorageRowVm(s, now, Name)).ToList();

        Flows = f.Flows
            .Select(x => new PiFlowRowVm(x, Name(x.TypeId)))
            .OrderBy(x => x.TierSort).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var e = c.Economics;
        OutputValueText   = string.Format(PiText.PerDay, MarketFmt.Isk(e.OutputValuePerDay));
        InputCostText     = string.Format(PiText.PerDay, MarketFmt.Isk(e.InputCostPerDay));
        ExportChargesText = string.Format(PiText.PerDay, MarketFmt.Isk(e.ExportChargesPerDay));
        ImportChargesText = string.Format(PiText.PerDay, MarketFmt.Isk(e.ImportChargesPerDay));
        ProfitText        = string.Format(PiText.PerDay, MarketFmt.Isk(e.ProfitPerDay));
        ProfitColor       = e.ProfitPerDay >= 0 ? Palette.Good : Palette.Bad;

        RateText = f.Rate is not { } r ? PiText.RateUnknown
            : r.Learned
                ? string.Format(PiText.RateLearned, (r.Rate * 100).ToString("0.##"), CollectorName(r.Kind),
                                r.LearnedAt is { } at ? PiFormat.When(at) : "")
                : string.Format(PiText.RateDefault, (r.Rate * 100).ToString("0.##"), CollectorName(r.Kind));
    }

    private static string CollectorName(PiChargeKind kind)
        => kind == PiChargeKind.Skyhook ? PiText.Skyhook : PiText.CustomsOffice;
}

/// <summary>One structure on the colony map: where its disc goes, and how it reads.</summary>
public sealed record PiMapPinVm(double X, double Y, double Size, IBrush Ring, Avalonia.Thickness RingThickness,
                                int IconTypeId, string Tip)
{
    public Avalonia.CornerRadius Corner => new(Size / 2);
}

/// <summary>A link between two structures, centre to centre.</summary>
/// <param name="Far">One end is a structure drawn at the frame's edge rather than where it stands:
/// the link is dashed, so it does not read as to scale.</param>
public sealed record PiMapLinkVm(Avalonia.Point From, Avalonia.Point To, double Thickness, bool Far)
{
    public Avalonia.Collections.AvaloniaList<double>? Dashes => Far ? [4, 3] : null;
}

/// <summary>
/// The colony drawn as the game lays it out: each structure where it stands, the links between
/// them, and the state that needs a look — an idle factory, a stopped extractor, full storage —
/// as the colour of its ring.
///
/// <para>Seen from straight above the colony's middle: the pins are turned into points on the
/// sphere, and projected onto the plane that touches it there. A colony covers a small patch of
/// its planet, so this keeps its shape where drawing latitude and longitude flat would stretch
/// it towards the poles. Scaled to fill the frame, the same in both directions.</para>
///
/// <para>⚠️ Scaled to the colony's main group, not to every structure. A command center is often
/// set down well away from the rest; fitted to that, eleven structures shared a strip twenty
/// pixels wide, one on top of another. A structure more than <see cref="FarFactor"/> times the
/// usual distance from the middle is drawn at the frame's edge in its true direction instead, its
/// links dashed.</para>
/// </summary>
public sealed class PiColonyMapVm
{
    public const double Width   = 440;
    public const double Height  = 220;
    private const double Padding = 24;

    /// <summary>How many times the median distance from the middle a structure may stand before it
    /// is drawn at the edge rather than to scale.</summary>
    public const double FarFactor = 3;

    public IReadOnlyList<PiMapPinVm>  Pins  { get; }
    public IReadOnlyList<PiMapLinkVm> Links { get; }
    public bool HasMap => Pins.Count > 0;

    public double FrameWidth  => Width;
    public double FrameHeight => Height;

    public PiColonyMapVm(PiColonyForecast f, PiStaticData sd, Func<int, string> name, DateTimeOffset now)
    {
        var pins = f.Layout.Pins;
        if (pins.Count == 0) { Pins = []; Links = []; return; }

        static (double X, double Y, double Z) OnSphere(PiLayoutPin p) =>
            (Math.Sin(p.Latitude) * Math.Cos(p.Longitude), Math.Sin(p.Latitude) * Math.Sin(p.Longitude), Math.Cos(p.Latitude));
        static (double X, double Y, double Z) Unit((double X, double Y, double Z) v)
        {
            var n = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return n < 1e-12 ? (0, 0, 1) : (v.X / n, v.Y / n, v.Z / n);
        }
        static (double X, double Y, double Z) Cross((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
            (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        var points = pins.ToDictionary(p => p.PinId, OnSphere);
        var centre = Unit((points.Values.Sum(v => v.X), points.Values.Sum(v => v.Y), points.Values.Sum(v => v.Z)));

        // East and north at the centre. A colony sitting on a pole has no east; any direction will do.
        var east  = Math.Abs(centre.Z) > 0.999 ? (1.0, 0.0, 0.0) : Unit(Cross((0, 0, 1), centre));
        var north = Cross(centre, east);
        var flat  = points.ToDictionary(kv => kv.Key, kv => (U: Dot(kv.Value, east), V: Dot(kv.Value, north)));

        // The middle by median, so a far structure does not drag it; then which stand far from it.
        static double Median(IEnumerable<double> xs)
        {
            var s = xs.OrderBy(x => x).ToList();
            return s.Count == 0 ? 0 : s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
        }
        var cu = Median(flat.Values.Select(p => p.U));
        var cv = Median(flat.Values.Select(p => p.V));
        double Dist((double U, double V) p) => Math.Sqrt((p.U - cu) * (p.U - cu) + (p.V - cv) * (p.V - cv));
        var usual = Median(flat.Values.Select(Dist));
        var far   = flat.Where(kv => usual > 1e-12 && Dist(kv.Value) > FarFactor * usual).Select(kv => kv.Key).ToHashSet();
        var main  = flat.Where(kv => !far.Contains(kv.Key)).Select(kv => kv.Value).ToList();

        var minU = main.Min(p => p.U); var maxU = main.Max(p => p.U);
        var minV = main.Min(p => p.V); var maxV = main.Max(p => p.V);
        var spanU = maxU - minU; var spanV = maxV - minV;
        var scale = Math.Min(spanU > 1e-9 ? (Width - 2 * Padding) / spanU : double.MaxValue,
                             spanV > 1e-9 ? (Height - 2 * Padding) / spanV : double.MaxValue);
        if (scale == double.MaxValue) scale = 1;   // a single structure: it goes in the middle. NOSONAR - MaxValue is the exact "no extent" mark assigned above, never computed.
        var midU = (minU + maxU) / 2; var midV = (minV + maxV) / 2;
        Avalonia.Point At(long pinId)
        {
            var p = flat[pinId];
            // North up: screen y runs down.
            var x = (p.U - midU) * scale;
            var y = -(p.V - midV) * scale;
            if (far.Contains(pinId))
            {
                // Along its true direction from the middle, out to the frame's edge.
                var reach = Math.Min(Math.Abs(x) > 1e-9 ? (Width / 2 - Padding) / Math.Abs(x) : double.MaxValue,
                                     Math.Abs(y) > 1e-9 ? (Height / 2 - Padding) / Math.Abs(y) : double.MaxValue);
                if (reach < 1) { x *= reach; y *= reach; }
            }
            return new(Width / 2 + x, Height / 2 + y);
        }

        var factories  = f.Factories.ToDictionary(x => x.PinId);
        var storage    = f.Storage.ToDictionary(x => x.PinId);
        var extractors = f.Extractors.ToDictionary(x => x.PinId);

        Links = f.Layout.Links
            .Where(l => points.ContainsKey(l.SourcePinId) && points.ContainsKey(l.DestinationPinId))
            .Select(l => new PiMapLinkVm(At(l.SourcePinId), At(l.DestinationPinId), 1.5 + 0.4 * l.LinkLevel,
                                         far.Contains(l.SourcePinId) || far.Contains(l.DestinationPinId)))
            .ToList();

        var list = new List<PiMapPinVm>();
        foreach (var pin in pins)
        {
            var kind  = PiEngine.KindOf(pin, sd);
            var lines = new List<string> { name(pin.TypeId) };
            var ring  = Palette.BorderStrong;
            var thick = 1.5;
            var icon  = pin.TypeId;
            double size;

            switch (kind)
            {
                case PiPinKind.CommandCenter:
                    size = 32; ring = Palette.Accent;
                    break;

                case PiPinKind.ExtractorControlUnit:
                    size = 28; ring = Palette.Info;
                    if (extractors.TryGetValue(pin.PinId, out var x))
                    {
                        if (x.ProductTypeId is { } product) { icon = product; lines.Add(name(product)); }
                        lines.Add(Plurals.Format(PiText.ResourceManager, nameof(PiText.HeadsOther), x.HeadCount));
                        if (x.IsExpired)
                        {
                            ring = Palette.Bad; thick = 2.5;
                            lines.Add(x.ExpiryTime is { } stopped ? string.Format(PiText.ExtractorStopped, PiFormat.Relative(stopped, now)) : PiText.Stopped);
                        }
                        else if (x.ExpiryTime is { } stops)
                            lines.Add(string.Format(PiText.ExtractorStops, PiFormat.Relative(stops, now)));
                    }
                    break;

                case PiPinKind.Processor:
                    size = 22;
                    if (factories.TryGetValue(pin.PinId, out var p))
                    {
                        size = p.Tier switch { PiProcessorTier.HighTech => 30, PiProcessorTier.Advanced => 25, _ => 22 };
                        if (p.OutputTypeId is { } output) { icon = output; lines.Add(name(output)); }
                        switch (p.StateAt)
                        {
                            case PiFactoryState.Running:
                                ring = Palette.Good; lines.Add(PiText.ProcessorRunning); break;
                            case PiFactoryState.Idle:
                                ring = Palette.Warn; thick = 2.5;
                                lines.Add(p.IdleSince is { } since ? string.Format(PiText.ProcessorIdleSince, PiFormat.When(since)) : PiText.ProcessorIdle);
                                break;
                            default:
                                lines.Add(PiText.NoSchematic); break;
                        }
                    }
                    break;

                case PiPinKind.Storage or PiPinKind.Launchpad:
                    size = 28;
                    if (storage.TryGetValue(pin.PinId, out var s))
                    {
                        lines.Add(string.Format(PiText.VolumeOfCapacity, s.UsedAt.ToString("N0"), s.Capacity.ToString("N0")));
                        if (s.FullAt is { } full && full <= now) { ring = Palette.Bad; thick = 2.5; lines.Add(PiText.Full); }
                    }
                    break;

                default:
                    size = 22;
                    break;
            }

            var c = At(pin.PinId);
            list.Add(new PiMapPinVm(c.X - size / 2, c.Y - size / 2, size, ring, new Avalonia.Thickness(thick), icon,
                                    string.Join("\n", lines)));
        }

        // The command center last, so it is drawn on top of anything placed against it.
        Pins = [.. list.OrderBy(p => p.Size)];
    }
}

/// <summary>The period a colony's potential and forecast cover, in words.</summary>
public static class PiPeriodText
{
    /// <summary>"Until the extractors stop, Oct 8, 13:23", "Next 30 days, to Oct 31, 12:00", or
    /// "The extractors have stopped".</summary>
    public static string Window(PiPeriodForecast p)
        => p.UntilExtractorsStop
            ? p.IsEmpty ? PiText.WindowStopped : string.Format(PiText.WindowUntilStop, PiFormat.When(p.To))
            : Plurals.Format(PiText.ResourceManager, nameof(PiText.WindowNextDaysOther), (long)Math.Round(p.Days), PiFormat.When(p.To));
}

/// <summary>One line under destroyed, raw overflow or idle.</summary>
public sealed record PiPeriodLineVm(string Text, IBrush Color);

/// <summary>
/// The Colony tab's "what it could make against what it will" section: potential, forecast, the
/// shortfall, and the lines that explain it — products destroyed, raw material overflowing,
/// factories waiting.
/// </summary>
public sealed class PiPeriodVm
{
    public string Heading { get; }
    /// <summary>The extractors have stopped: no numbers, only that.</summary>
    public bool   IsStopped  { get; }
    public bool   HasNumbers => !IsStopped;

    public string PotentialText { get; }
    public string ForecastText  { get; }
    public string UnitsTip      { get; }
    public string ShortText     { get; }
    public IBrush ShortColor    { get; }

    public string DestroyedText   { get; }
    public string RawOverflowText { get; }
    public string IdleText        { get; }
    public IReadOnlyList<PiPeriodLineVm> Destroyed   { get; }
    public IReadOnlyList<PiPeriodLineVm> RawOverflow { get; }
    public IReadOnlyList<PiPeriodLineVm> Idle        { get; }
    public bool HasDestroyed   => Destroyed.Count > 0;
    public bool HasRawOverflow => RawOverflow.Count > 0;
    public bool HasIdle        => Idle.Count > 0;
    public bool NothingLost    => HasNumbers && !HasDestroyed && !HasRawOverflow && !HasIdle;

    public PiPeriodVm(PiPeriodEconomics e, PiStaticData sd, Func<int, string> name)
    {
        var p = e.Period;
        Heading   = PiPeriodText.Window(p);
        IsStopped = p.IsEmpty;

        string Units(long n) => Plurals.Format(PiText.ResourceManager, nameof(PiText.OutputUnitsOther), n);
        string Quantity(long n, int type) => string.Format(PiText.QuantityOf, n.ToString("N0"), name(type));

        PotentialText = string.Format(PiText.IskAndUnits, MarketFmt.Isk(e.PotentialProfit), Units(e.PotentialUnits));
        ForecastText  = e.Efficiency is { } share
            ? string.Format(PiText.IskUnitsAndShare, MarketFmt.Isk(e.ForecastProfit), Units(e.ForecastUnits),
                            string.Format(PiText.Percent, (share * 100).ToString("0")))
            : string.Format(PiText.IskAndUnits, MarketFmt.Isk(e.ForecastProfit), Units(e.ForecastUnits));
        UnitsTip = string.Join("\n", e.ByType.Select(kv => string.Format(PiText.TipUnitsByType,
            Math.Round(kv.Value.Potential).ToString("N0"), kv.Value.Forecast.ToString("N0"), name(kv.Key))));
        ShortText  = string.Format(PiText.IskAmount, MarketFmt.Isk(Math.Max(0, e.Shortfall)));
        ShortColor = e.Shortfall > 0 && e.Efficiency is < 0.95 ? Palette.Warn : Palette.TextPrimary;

        // Final products thrown away: the bad colour — that is ISK lost for want of a haul.
        DestroyedText = string.Format(PiText.IskAndUnits, MarketFmt.Isk(e.DestroyedValue), Units(e.Destroyed.Sum(d => d.Loss.Units)));
        Destroyed = e.Destroyed
            .Select(d => new PiPeriodLineVm(string.Format(d.Loss.NoRoute ? PiText.DestroyedNoRoute : PiText.DestroyedFull,
                    Quantity(d.Loss.Units, d.Loss.TypeId), MarketFmt.Isk(d.Value), name(d.Loss.PinTypeId), PiFormat.When(d.Loss.Since)),
                Palette.Bad))
            .ToList();

        // Raw overflow is quieter: no product was lost, the program is larger than the colony uses.
        RawOverflowText = string.Format(PiText.IskAndUnits, MarketFmt.Isk(e.RawOverflowValue), Units(e.RawOverflow.Sum(d => d.Loss.Units)));
        RawOverflow = e.RawOverflow
            .Select(d => new PiPeriodLineVm(string.Format(PiText.RawOverflowLine,
                    Quantity(d.Loss.Units, d.Loss.TypeId), MarketFmt.Isk(d.Value), name(d.Loss.PinTypeId), PiFormat.When(d.Loss.Since)),
                Palette.TextSecondary))
            .ToList();

        IdleText = string.Format(PiText.IskAndUnits, MarketFmt.Isk(e.IdleValue),
                                 Units(e.Idle.Where(i => i.Idle.IsFinal).Sum(i => i.Idle.MissedUnits)));
        Idle = e.Idle
            .Select(i =>
            {
                var x = i.Idle;
                var schematic = sd.Schematics.TryGetValue(x.SchematicId, out var s) ? PiNames.Schematic(x.SchematicId, s.Name) : name(x.OutputTypeId);
                var factories = Plurals.Format(PiText.ResourceManager, nameof(PiText.FactoriesOther), x.Factories);
                var waited    = PiFormat.Duration(TimeSpan.FromSeconds(x.IdleSeconds));
                var text = x.ExpectedIdleSeconds >= 60
                    ? string.Format(PiText.IdleLineExpected, schematic, factories, waited,
                                    PiFormat.Duration(TimeSpan.FromSeconds(x.ExpectedIdleSeconds)),
                                    Quantity(x.MissedUnits, x.OutputTypeId), MarketFmt.Isk(i.Value))
                    : string.Format(PiText.IdleLine, schematic, factories, waited,
                                    Quantity(x.MissedUnits, x.OutputTypeId), MarketFmt.Isk(i.Value));
                return new PiPeriodLineVm(text, Palette.Warn);
            })
            .ToList();
    }
}

/// <summary>One extractor: its program, and a bar per cycle with the current one marked.</summary>
public sealed class PiExtractorVm
{
    public string ProductName { get; }
    public string HeadsText   { get; }
    public string ProgramText { get; }
    public string CyclesText  { get; }
    public string OutputText  { get; }
    public string StateText   { get; }
    public IBrush StateColor  { get; }
    public bool   HasChart    { get; }

    public ISeries[] Series { get; }
    public Axis[]    XAxes  { get; }
    public Axis[]    YAxes  { get; }

    public PiExtractorVm(PiExtractorProgram x, DateTimeOffset now, Func<int, string> name)
    {
        ProductName = x.ProductTypeId is { } p ? name(p) : PiText.NoProduct;
        HeadsText   = Plurals.Format(PiText.ResourceManager, nameof(PiText.HeadsOther), x.HeadCount);
        ProgramText = x.InstallTime is { } start && x.ExpiryTime is { } end
            ? string.Format(PiText.ProgramFromTo, PiFormat.When(start), PiFormat.When(end))
            : PiText.NoProgram;
        CyclesText  = string.Format(PiText.CyclesDoneOfTotal, x.CyclesDone, x.TotalCycles,
                                    PiFormat.Duration(TimeSpan.FromSeconds(x.CycleSeconds)));
        OutputText  = x.YieldKnown
            ? string.Format(PiText.OutputTotalRemaining, x.TotalOutput.ToString("N0"), x.RemainingOutput.ToString("N0"))
            : PiText.YieldUnknown;
        (StateText, StateColor) = x.IsExpired
            ? (x.ExpiryTime is { } stopped ? string.Format(PiText.ExtractorStopped, PiFormat.Relative(stopped, now)) : PiText.Stopped, Palette.Bad)
            : (x.ExpiryTime is { } stops ? string.Format(PiText.ExtractorStops, PiFormat.Relative(stops, now)) : "", Palette.TextSecondary);

        HasChart = x.YieldKnown && x.CycleOutputs.Count > 0 && x.InstallTime is not null && x.CycleSeconds > 0;
        if (!HasChart) { Series = []; XAxes = []; YAxes = []; Sections = []; return; }

        // ⚠️ A timeline, not a row of cycle numbers: "cycle 37" says nothing about when to log in,
        // a date does. Each bar sits across its own cycle's window in local time — the program
        // starts at install and every cycle is the same length — so the axis reads in days (or
        // hours, for a short program), the bar under the "now" line is the one running, and the
        // hover gives the window the bar covers.
        var begin = x.InstallTime!.Value.ToLocalTime().DateTime;
        var cycle = TimeSpan.FromSeconds(x.CycleSeconds);
        DateTime CycleStart(int i) => begin + cycle * i;

        var done    = new List<DateTimePoint>();
        var current = new List<DateTimePoint>();
        var ahead   = new List<DateTimePoint>();
        for (var i = 0; i < x.CycleOutputs.Count; i++)
        {
            var point = new DateTimePoint(CycleStart(i) + cycle / 2, x.CycleOutputs[i]);
            if (i < x.CyclesDone)                       done.Add(point);
            else if (i == x.CyclesDone && !x.IsExpired) current.Add(point);
            else                                        ahead.Add(point);
        }

        // The window a bar covers, for its hover: from the start of its cycle to the end.
        string Window(DateTimePoint p)
        {
            var from = p.DateTime - cycle / 2;
            return string.Format(PiText.ChartCycleWindow, from.ToString(CommonText.DateMonthDayTime),
                                 (from + cycle).ToString("t", System.Globalization.CultureInfo.CurrentCulture));
        }

        ColumnSeries<DateTimePoint> Bars(string title, List<DateTimePoint> values, string token) => new()
        {
            Name               = title,
            Values             = values,
            Fill               = new SolidColorPaint(Palette.Sk(token)),
            Stroke             = null,
            IgnoresBarPosition = true,
            Padding            = 1,
            MaxBarWidth        = 14,
            XToolTipLabelFormatter = pt => pt.Model is { } m ? Window(m) : "",
            YToolTipLabelFormatter = pt => pt.Coordinate.PrimaryValue.ToString("N0"),
        };

        Series =
        [
            Bars(PiText.ChartDone,    done,    "Accent"),
            Bars(PiText.ChartCurrent, current, "Warn"),
            Bars(PiText.ChartAhead,   ahead,   "TextFaint"),
        ];

        // Days along the bottom for a program of two days or more — every second day past ten —
        // and hours for a shorter one. The column width is one cycle.
        var span = cycle * x.CycleOutputs.Count;
        var (step, format) = span >= TimeSpan.FromDays(10) ? (TimeSpan.FromDays(2), CommonText.DateMonthDay)
                           : span >= TimeSpan.FromDays(2)  ? (TimeSpan.FromDays(1), CommonText.DateMonthDay)
                           : span >= TimeSpan.FromHours(12) ? (TimeSpan.FromHours(6), "t")
                           :                                  (TimeSpan.FromHours(1), "t");
        XAxes =
        [
            new DateTimeAxis(cycle, d => d.ToString(format, System.Globalization.CultureInfo.CurrentCulture))
            {
                LabelsPaint     = ChartPaint.Labels,
                SeparatorsPaint = ChartPaint.Separators,
                TextSize        = FontSizes.Small,
                MinStep         = step.Ticks,
                MinLimit        = begin.Ticks,
                MaxLimit        = (begin + span).Ticks,
            },
        ];

        // A few round steps up the side, so the labels never crowd a short chart.
        var top = x.CycleOutputs.Max();
        YAxes =
        [
            new Axis
            {
                Name            = PiText.ChartUnits,
                NamePaint       = ChartPaint.Labels,
                LabelsPaint     = ChartPaint.Labels,
                SeparatorsPaint = ChartPaint.Separators,
                TextSize        = FontSizes.Small,
                Labeler         = v => v.ToString("N0"),
                MinLimit        = 0,
                MinStep         = NiceStep(top / 3.0),
            },
        ];

        // Now, as a line across the timeline, while the program runs.
        var nowLocal = now.ToLocalTime().DateTime;
        Sections = !x.IsExpired && nowLocal >= begin && nowLocal <= begin + span
            ? [new RectangularSection
              {
                  Xi     = nowLocal.Ticks,
                  Xj     = nowLocal.Ticks,
                  Stroke = new SolidColorPaint(Palette.Sk("Warn")) { StrokeThickness = 1.5f },
              }]
            : [];
        ChartPaint.TrackAxesOf(this);
    }

    /// <summary>The marker for "now" on the timeline, or none.</summary>
    public RectangularSection[] Sections { get; }

    /// <summary>1, 2 or 5 times a power of ten, at least <paramref name="rough"/>.</summary>
    private static double NiceStep(double rough)
    {
        if (rough <= 1) return 1;
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        foreach (var m in new[] { 1.0, 2.0, 5.0, 10.0 })
            if (m * power >= rough) return m * power;
        return 10 * power;
    }
}

public sealed class PiProcessorRowVm
{
    public string PinName       { get; }
    public string SchematicName { get; }
    public string OutputName    { get; }
    public int    Tier          { get; }
    public string StateText     { get; }
    public IBrush StateColor    { get; }

    public PiProcessorRowVm(PiFactoryForecast p, PiStaticData sd, Func<int, string> name)
    {
        PinName       = name(p.TypeId);
        Tier          = (int)p.Tier;
        SchematicName = p.SchematicId is { } id && sd.Schematics.TryGetValue(id, out var s)
            ? PiNames.Schematic(id, s.Name) : PiText.NoSchematic;
        OutputName    = p.OutputTypeId is { } o ? name(o) : "";
        (StateText, StateColor) = p.StateAt switch
        {
            PiFactoryState.Running => (PiText.ProcessorRunning, Palette.Good),
            PiFactoryState.Idle    => (p.IdleSince is { } since
                                          ? string.Format(PiText.ProcessorIdleSince, PiFormat.When(since))
                                          : PiText.ProcessorIdle, Palette.Warn),
            _                      => (PiText.NoSchematic, Palette.TextFaint),
        };
    }
}

public sealed class PiStorageRowVm
{
    public string Name         { get; }
    public string KindText     { get; }
    public string FillText     { get; }
    public double Fill         { get; }
    public string VolumeText   { get; }
    public string ContentsText { get; }
    public string FullText     { get; }
    public IBrush FullColor    { get; }

    public PiStorageRowVm(PiStorageForecast s, DateTimeOffset now, Func<int, string> name)
    {
        Name     = name(s.TypeId);
        KindText = s.Kind switch
        {
            PiPinKind.Launchpad     => PiText.PinLaunchpad,
            PiPinKind.CommandCenter => PiText.PinCommandCenter,
            _                       => PiText.PinStorage,
        };
        Fill       = s.FillAt;
        FillText   = string.Format(PiText.Percent, (s.FillAt * 100).ToString("0"));
        VolumeText = string.Format(PiText.VolumeOfCapacity, s.UsedAt.ToString("N0"), s.Capacity.ToString("N0"));
        ContentsText = s.ContentsAt.Count == 0 ? PiText.Empty
            : string.Join(CommonText.ListSeparator, s.ContentsAt
                .OrderByDescending(kv => kv.Value)
                .Select(kv => string.Format(PiText.QuantityOf, kv.Value.ToString("N0"), name(kv.Key))));
        (FullText, FullColor) = s.FullAt is { } full
            ? (full <= now ? PiText.Full : PiFormat.Relative(full, now), full <= now ? Palette.Bad : Palette.TextPrimary)
            : (PiText.NotWithinHorizon, Palette.TextFaint);
    }
}

public sealed class PiFlowRowVm(PiFlow x, string name)
{
    public string Name     { get; } = name;
    public string TierText { get; } = x.Tier is { } t ? $"P{(int)t}" : "";
    public int    TierSort { get; } = x.Tier is { } t ? (int)t : 9;
    public string Produced { get; } = Amount(x.ProducedPerDay);
    public string Consumed { get; } = Amount(x.ConsumedPerDay);
    public string Imported { get; } = Amount(x.ImportedPerDay);
    public string Exported { get; } = Amount(x.ExportedPerDay);

    private static string Amount(double v) => v <= 0 ? "" : v >= 100 ? v.ToString("N0") : v.ToString("N1");
}
