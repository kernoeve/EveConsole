using System.Collections.ObjectModel;
using System.Globalization;
using System.Reactive;
using Avalonia.Media.Imaging;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>One den in the list.</summary>
public sealed class MercenaryDenRowVm : ReactiveObject
{
    public MercenaryDenInfo Info { get; }

    public MercenaryDenRowVm(MercenaryDenInfo info, int anarchyAlertLevel, DateTimeOffset now)
    {
        Info = info;
        if (info.TypeId > 0) _ = ItemIcons.LoadAsync(info.TypeId, b => Icon = b);
        Location      = info.Security is { } sec ? $"{info.SystemName} {SecurityLevel.Text(sec)}" : info.SystemName;
        StateText     = CorpStructureWords.DenStateLabel(info.State);
        Infomorphs    = info.ReadAt is null ? "" : info.Infomorphs.ToString("N0", CultureInfo.CurrentCulture);
        PerHour       = info.InfomorphsPerHour is { } h ? h.ToString(h < 10 ? "N1" : "N0", CultureInfo.CurrentCulture) : "";
        Development   = info.ReadAt is null ? "" : CorpStructureWords.DenLevel(info.DevelopmentLevel, info.DevelopmentAmount);
        Anarchy       = info.ReadAt is null ? "" : CorpStructureWords.DenLevel(info.AnarchyLevel, info.AnarchyAmount);
        AnarchyHigh   = info.AnarchyLevel >= anarchyAlertLevel;
        Reinforced    = info.ReinforcedUntil is { } r && r > now ? $"{PiFormat.When(r)} ({PiFormat.Relative(r, now)})" : "";
        OperationsOpen = info.Operations.Count(o => o.State is "Available" or "Started");
        Operations    = OperationsOpen > 0 ? OperationsOpen.ToString(CultureInfo.CurrentCulture) : "";
    }

    public string Owner        => Info.Owner;
    public string Planet       => Info.Planet;
    public string Location     { get; }
    public string Region       => Info.RegionName;
    public string SkyhookCorp  => Info.SkyhookCorporation;
    public string StateText    { get; }
    public string Infomorphs   { get; }
    public double InfomorphsSort => Info.Infomorphs;
    public string PerHour      { get; }
    public double PerHourSort  => Info.InfomorphsPerHour ?? -1;
    public string Development  { get; }
    public long   DevelopmentSort => Info.DevelopmentLevel * 1000L + Info.DevelopmentAmount;
    public string Anarchy      { get; }
    public long   AnarchySort  => Info.AnarchyLevel * 1000L + Info.AnarchyAmount;
    /// <summary>At or above the anarchy level the alert is raised at (Settings → Alerts).</summary>
    public bool   AnarchyHigh  { get; }
    public string Reinforced   { get; }
    public string Operations   { get; }
    public int    OperationsOpen { get; }

    private Bitmap? _icon;
    public Bitmap? Icon { get => _icon; private set => this.RaiseAndSetIfChanged(ref _icon, value); }
}

/// <summary>An operation at the chosen den: its state and when it expires.</summary>
public sealed record MercenaryOperationRowVm(string State, string Expires, string Seen, bool IsOpen)
{
    /// <summary>What is left of the time since it was first seen, 0 to 100; null once it is over.</summary>
    public double? Left    { get; init; }
    public bool    IsShort { get; init; }
}

/// <summary>
/// Mercenary Dens: every den the user's characters own, with where it is, its state, infomorphs
/// and how fast they build, development, anarchy, and the tactical operations it offers.
/// </summary>
public class MercenaryDensViewModel : ReactiveObject, IPeriodicRefresh
{
    /// <summary>Set the first time this tool is opened; until then nothing is read.</summary>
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

    private readonly MercenaryDenStore _store;
    private readonly AppErrorLogger? _errorLogger;
    private int _loadSeq;
    private long? _showDen;

    public ObservableCollection<MercenaryDenRowVm> Rows { get; } = [];
    public ObservableCollection<CorpStructureField> DetailFields { get; } = [];
    public ObservableCollection<MercenaryOperationRowVm> OperationRows { get; } = [];

    private MercenaryDenRowVm? _selected;
    public MercenaryDenRowVm? Selected
    {
        get => _selected;
        set { this.RaiseAndSetIfChanged(ref _selected, value); if (value is not null) _closed = false; BuildDetail(); }
    }

    private bool _closed;
    /// <summary>Closes the panel, which then stays closed until a den is picked.</summary>
    public void CloseDetail()
    {
        _closed  = true;
        Selected = null;
    }

    private IReadOnlyList<HeadlineFigure> _headline = [];
    /// <summary>What needs looking at over every den, and what they have made.</summary>
    public IReadOnlyList<HeadlineFigure> Headline
    {
        get => _headline;
        private set { this.RaiseAndSetIfChanged(ref _headline, value); this.RaisePropertyChanged(nameof(HasHeadline)); }
    }
    public bool HasHeadline => _headline.Count > 0;

    private static List<HeadlineFigure> HeadlineOf(IReadOnlyList<MercenaryDenRowVm> rows, int anarchyAlertLevel)
    {
        if (rows.Count == 0) return [];
        static string Count(double n) => n.ToString("N0", CultureInfo.CurrentCulture);
        var high       = rows.Count(r => r.AnarchyHigh);
        var reinforced = rows.Count(r => r.Reinforced.Length > 0);
        var perHour    = rows.Sum(r => r.Info.InfomorphsPerHour ?? 0);
        List<HeadlineFigure> figures =
        [
            new(CorpText.DenHeadDens, Count(rows.Count)),
            new(string.Format(CorpText.DenHeadHigh, anarchyAlertLevel), Count(high), high > 0 ? FigureTone.Bad : FigureTone.Good),
            new(CorpText.DenHeadOperations, Count(rows.Sum(r => r.OperationsOpen))),
            new(CorpText.DenInfomorphs, Count(rows.Sum(r => r.Info.Infomorphs)))
                { Detail = perHour > 0 ? string.Format(CorpText.DenHeadPerHour, perHour.ToString(perHour < 10 ? "N1" : "N0", CultureInfo.CurrentCulture)) : "" },
        ];
        if (reinforced > 0) figures.Insert(1, new(CorpText.CsStateReinforced, Count(reinforced), FigureTone.Bad));
        return figures;
    }

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private bool _hasRows;
    public bool HasRows { get => _hasRows; private set => this.RaiseAndSetIfChanged(ref _hasRows, value); }

    private bool _hasDetail;
    public bool HasDetail { get => _hasDetail; private set => this.RaiseAndSetIfChanged(ref _hasDetail, value); }

    private bool _hasOperations;
    public bool HasOperations { get => _hasOperations; private set => this.RaiseAndSetIfChanged(ref _hasOperations, value); }

    private int _detailTypeId;
    public int DetailTypeId { get => _detailTypeId; private set => this.RaiseAndSetIfChanged(ref _detailTypeId, value); }

    private string _detailTitle = "", _detailSubtitle = "";
    public string DetailTitle    { get => _detailTitle;    private set => this.RaiseAndSetIfChanged(ref _detailTitle, value); }
    public string DetailSubtitle { get => _detailSubtitle; private set => this.RaiseAndSetIfChanged(ref _detailSubtitle, value); }

    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    public MercenaryDensViewModel(MercenaryDenStore store, AppErrorLogger? errorLogger = null)
    {
        _store       = store;
        _errorLogger = errorLogger;
        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        RefreshCommand.ThrownExceptions.Subscribe(_ => { });
    }

    /// <summary>Opens on <paramref name="denId"/>, for an Overview alert.</summary>
    public void Show(long? denId)
    {
        _showDen = denId;
        if (_opened) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var seq = ++_loadSeq;
        Status = CorpText.CsLoading;
        try
        {
            var (dens, level) = await Task.Run(() => _store.LoadAsync());
            if (seq != _loadSeq) return;

            var now  = AppClock.UtcNow;
            var keep = _showDen ?? Selected?.Info.DenId;
            _showDen = null;
            Rows.Clear();
            foreach (var d in dens.OrderByDescending(d => d.AnarchyLevel).ThenByDescending(d => d.AnarchyAmount)
                                  .ThenBy(d => d.Owner, StringComparer.CurrentCultureIgnoreCase))
                Rows.Add(new MercenaryDenRowVm(d, level, now));
            HasRows = Rows.Count > 0;

            Headline = HeadlineOf(Rows, level);
            Status   = string.Format(CorpText.CsLoadedAt, AppClock.LocalDateTime.ToString("t", CultureInfo.CurrentCulture));
            Selected = Rows.FirstOrDefault(r => r.Info.DenId == keep) ?? (_closed ? null : Rows.FirstOrDefault());
        }
        catch (Exception ex)
        {
            Status = string.Format(CorpText.CsLoadFailed, ex.Message);
            _errorLogger?.Log("MercenaryDensViewModel", "LoadAsync", ex);
        }
    }

    private void BuildDetail()
    {
        DetailFields.Clear(); OperationRows.Clear();
        if (Selected is not { Info: var d })
        {
            HasDetail = false; HasOperations = false;
            return;
        }

        var now = AppClock.UtcNow;
        DetailTypeId   = d.TypeId;
        DetailTitle    = d.Planet;
        DetailSubtitle = d.TypeName.Length > 0 ? $"{d.TypeName} · {d.Owner}" : d.Owner;

        DetailFields.Add(new(CorpText.CsState, Selected.StateText,
            d.State is "Paused" or "Disabled" ? FuelUrgency.Soon : FuelUrgency.None));
        if (d.ReadAt is not null)
        {
            DetailFields.Add(new(CorpText.DenInfomorphs, d.InfomorphsPerHour is { } h
                ? string.Format(CorpText.DenInfomorphsRate, d.Infomorphs.ToString("N0", CultureInfo.CurrentCulture),
                    h.ToString(h < 10 ? "N1" : "N0", CultureInfo.CurrentCulture))
                : d.Infomorphs.ToString("N0", CultureInfo.CurrentCulture)));
            DetailFields.Add(new(CorpText.DenDevelopment, Selected.Development));
            DetailFields.Add(new(CorpText.DenAnarchy, Selected.Anarchy, Selected.AnarchyHigh ? FuelUrgency.Critical : FuelUrgency.None));
        }
        if (d.ReinforcedUntil is { } r && r > now)
            DetailFields.Add(new(CorpText.CsReinforcedUntil, Selected.Reinforced, FuelUrgency.Critical));
        DetailFields.Add(new(CorpText.CsSystem, Selected.Location));
        if (d.RegionName.Length > 0) DetailFields.Add(new(CorpText.CsRegion, d.RegionName));
        if (d.SkyhookCorporation.Length > 0) DetailFields.Add(new(CorpText.DenSkyhookOwner, d.SkyhookCorporation));
        DetailFields.Add(new(CorpText.CsSkyRead, d.ReadAt is { } at ? PiFormat.When(at) : CorpText.CsSkyNotRead));

        foreach (var o in d.Operations)
            OperationRows.Add(new MercenaryOperationRowVm(CorpStructureWords.OperationState(o.State),
                o.Expires > now ? $"{PiFormat.When(o.Expires)} ({PiFormat.Relative(o.Expires, now)})" : PiFormat.When(o.Expires),
                PiFormat.When(o.SeenAt), o.State is "Available" or "Started")
            {
                Left    = o.Expires > now && o.Expires > o.SeenAt ? (o.Expires - now) / (o.Expires - o.SeenAt) * 100 : null,
                IsShort = o.Expires > now && o.Expires - now < TimeSpan.FromHours(6),
            });
        HasOperations = OperationRows.Count > 0;
        HasDetail     = true;
    }
}
