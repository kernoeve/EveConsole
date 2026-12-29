using System.Globalization;
using System.Reactive;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The Planetary Industry tool's Planner tab: what to make, how often its colonies are visited, and the
/// colonies that would make it. The planets come from the area on the Find planets tab.
/// </summary>
public sealed class PiPlannerViewModel : ReactiveObject
{
    private readonly PiPlannerService _service;
    private readonly PiService        _pi;
    private readonly AppErrorLogger   _errorLogger;
    private PiPlanBasis?              _basis;
    private Dictionary<int, string>   _names = [];
    private int  _asked;
    private bool _setting, _read;

    /// <summary>Where to look: shared with the Find planets tab.</summary>
    public PiFinderViewModel Finder { get; }

    /// <summary>The plan for what is asked now: for whoever has to wait for it.</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    public PiPlannerViewModel(PiPlannerService service, PiFinderViewModel finder, PiService pi, AppErrorLogger errorLogger)
    {
        (_service, Finder, _pi, _errorLogger) = (service, finder, pi, errorLogger);
        finder.AreaRead += () => { if (_basis is not null) Replan(save: false); };
    }

    // ── What to make ─────────────────────────────────────────────────────────

    public BulkObservableCollection<PiPlannerWantRow> Wanted { get; } = [];

    /// <summary>Everything planets make; nothing raw, which nobody plans for.</summary>
    public IReadOnlyList<Choice<int>> Products { get; private set; } = [];
    private Choice<int>? _product;
    public Choice<int>? Product { get => _product; set => this.RaiseAndSetIfChanged(ref _product, value); }
    private decimal? _amount = 100;
    public decimal? Amount { get => _amount; set => this.RaiseAndSetIfChanged(ref _amount, value); }

    private decimal? _within = 30, _every = 3;
    /// <summary>Over how many days the amounts of the Worklist or of a production plan are spread.</summary>
    public decimal? Within { get => _within; set { if (_within == value) return; this.RaiseAndSetIfChanged(ref _within, value); if (!_setting && value is not null) Save(); } }
    public decimal? Every  { get => _every;  set { if (_every == value) return; this.RaiseAndSetIfChanged(ref _every, value); if (!_setting && value is not null) Replan(); } }
    private bool _makeInputs = true;
    public bool MakeInputs { get => _makeInputs; set { this.RaiseAndSetIfChanged(ref _makeInputs, value); if (!_setting) Replan(); } }

    public IReadOnlyList<Choice<long>> SavedPlans { get; private set; } = [];
    public bool HasSavedPlans => SavedPlans.Count > 0;
    private Choice<long>? _savedPlan;
    public Choice<long>? SavedPlan { get => _savedPlan; set => this.RaiseAndSetIfChanged(ref _savedPlan, value); }

    public ReactiveCommand<Unit, Unit> AddCommand      => field ??= ReactiveCommand.Create(Add);
    public ReactiveCommand<Unit, Unit> ClearCommand    => field ??= ReactiveCommand.Create(() => { Wanted.ResetTo([]); Replan(); });
    public ReactiveCommand<Unit, Unit> WorklistCommand => field ??= ReactiveCommand.CreateFromTask(() => TakeAsync(async () => await _service.WorklistNeedsAsync().ConfigureAwait(false)));
    public ReactiveCommand<Unit, Unit> PlanCommand     => field ??= ReactiveCommand.CreateFromTask(() => _savedPlan is { } plan
        ? TakeAsync(() => _service.PlanNeedsAsync(plan.Value)) : Task.CompletedTask);

    private void Add()
    {
        if (_product is not { } product || _amount is not > 0) return;
        Put(product.Value, _amount.Value);
        Replan();
    }

    public void Remove(PiPlannerWantRow row)
    {
        Wanted.Remove(row);
        Replan();
    }

    // One on the list already is set to the new amount, so that asking twice does not double it.
    private void Put(int typeId, decimal perDay)
    {
        perDay = Math.Clamp(perDay, 1, 10_000_000);
        if (Wanted.FirstOrDefault(w => w.TypeId == typeId) is { } row) row.Set(perDay);
        else Wanted.Add(new PiPlannerWantRow(typeId, NameOf(typeId), perDay, () => Replan()));
    }

    private bool _busy;
    public bool IsBusy { get => _busy; private set => this.RaiseAndSetIfChanged(ref _busy, value); }

    private async Task TakeAsync(Func<Task<IReadOnlyDictionary<int, long>?>> read)
    {
        IsBusy = true;
        Status = PiText.PlannerWorking;
        try
        {
            var needs = await Task.Run(read) ?? new Dictionary<int, long>();
            foreach (var (type, units) in needs.OrderBy(n => NameOf(n.Key), StringComparer.CurrentCultureIgnoreCase)) Put(type, Math.Ceiling(units / Math.Max(1, _within ?? 30)));
            if (needs.Count > 0) Replan(); else Status = PiText.PlannerNoneNeeded;
        }
        catch (Exception ex) { Failed("Needs", ex); }
        finally { IsBusy = false; }
    }

    // ── The plan ─────────────────────────────────────────────────────────────

    public BulkObservableCollection<PiPlannerColonyRow> Colonies { get; } = [];
    public BulkObservableCollection<PiPlannerInputRow>  Inputs   { get; } = [];

    private PiPlannerColonyRow? _colony;
    public PiPlannerColonyRow? Colony { get => _colony; set { this.RaiseAndSetIfChanged(ref _colony, value); this.RaisePropertyChanged(nameof(HasColony)); } }
    public bool HasColony => _colony is not null;

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }
    private string _summary = "";
    public string Summary { get => _summary; private set => this.RaiseAndSetIfChanged(ref _summary, value); }

    /// <summary>The tab is on screen: characters, colonies and templates are read anew, and the plan worked out.</summary>
    public async Task ShownAsync()
    {
        try
        {
            await Finder.ShownAsync();
            var (basis, names, plans) = await Task.Run(async () =>
            {
                var b = await _service.BasisAsync().ConfigureAwait(false);
                return (b, await _pi.TypeNamesAsync([.. b.On.Data.Commodities.Keys, .. b.On.Data.PlanetTypes.Keys]).ConfigureAwait(false), await _service.SavedPlansAsync().ConfigureAwait(false));
            });
            (_basis, _names) = (basis, names);
            _setting = true;
            try
            {
                Products = [.. basis.On.Data.Commodities.Values.Where(c => c.Tier > PiTier.P0)
                    .Select(c => (c.Tier, Choice: new Choice<int>(c.TypeId, string.Format(PiText.FinderProductTier, $"P{(int)c.Tier}", NameOf(c.TypeId)))))
                    .OrderBy(p => p.Tier).ThenBy(p => p.Choice.Label, StringComparer.CurrentCultureIgnoreCase).Select(p => p.Choice)];
                SavedPlans = [.. plans.Select(p => new Choice<long>(p.Id, p.Name))];
                this.RaisePropertyChanged(nameof(Products));
                this.RaisePropertyChanged(nameof(SavedPlans));
                this.RaisePropertyChanged(nameof(HasSavedPlans));
                Product   = Products.FirstOrDefault(p => p.Value == _product?.Value);
                SavedPlan = SavedPlans.FirstOrDefault(p => p.Value == _savedPlan?.Value);
                if (!_read && Products.Count > 0) { _read = true; Load(); }
            }
            finally { _setting = false; }
            Replan(save: false);
            await Settled;
        }
        catch (Exception ex) { Failed("Open", ex); }
    }

    private void Failed(string what, Exception ex)
    {
        _errorLogger.Log(nameof(PiPlannerViewModel), what, ex);
        Status = string.Format(CommonText.ErrorWithMessage, ex.Message);
    }

    private void Replan(bool save = true)
    {
        if (save) Save();
        Settled = WorkOutAsync();
    }

    private async Task WorkOutAsync()
    {
        if (_basis is not { } basis) return;
        var mine = ++_asked;
        try
        {
            var wanted  = Wanted.ToDictionary(w => w.TypeId, w => (double)(w.PerDay ?? 0));
            var area    = Finder.Area;
            var options = new PiPlanOptions((double)Math.Max(1, _every ?? 3), _makeInputs);
            var plan    = await Task.Run(() => basis.Plan(wanted, area, options));
            // Something else was asked for meanwhile; its plan is on its way.
            if (mine != _asked) return;
            foreach (var row in Wanted) row.Show(plan.Wanted.FirstOrDefault(n => n.TypeId == row.TypeId));
            Colonies.ResetTo(plan.Colonies.Select(c => new PiPlannerColonyRow(c, NameOf, PlanetTypeOf(c.Planet))).ToList());
            Inputs.ResetTo(plan.Inputs.OrderByDescending(n => n.Missing).ThenBy(n => NameOf(n.TypeId), StringComparer.CurrentCultureIgnoreCase)
                .Select(n => new PiPlannerInputRow(n, NameOf(n.TypeId), options, basis.On.Prices.GetValueOrDefault(n.TypeId))).ToList());
            Summary = Wanted.Count == 0 ? "" : Plurals.Format(PiText.ResourceManager, nameof(PiText.PlannerSummaryOther), plan.Colonies.Count, plan.SlotsLeft.ToString("N0"), MarketFmt.Isk(plan.ProfitPerDay));
            Status  = basis.Library.Count == 0 ? PiText.PlannerNoTemplates : Wanted.Count == 0 ? PiText.PlannerNothing : area.Count == 0 ? Finder.Status : "";
        }
        catch (Exception ex) { if (mine == _asked) Failed("Plan", ex); }
    }

    private string NameOf(int typeId) => PiNames.Type(typeId, _names.GetValueOrDefault(typeId));
    private string PlanetTypeOf(PiFinderPlanet p) => PiNames.PlanetType(p.PlanetTypeId, _names.GetValueOrDefault(p.PlanetTypeId, ""), p.PlanetType);

    // ── Kept from one time to the next ───────────────────────────────────────

    private void Save() => UiState.Set(UiState.PiPlanner, string.Create(CultureInfo.InvariantCulture, $"{_every ?? 3},{_within ?? 30},{(_makeInputs ? 1 : 0)}")
        + string.Concat(Wanted.Select(w => string.Create(CultureInfo.InvariantCulture, $";{w.TypeId}:{w.PerDay ?? 0}"))));

    private void Load()
    {
        static decimal Number(string s, decimal least, decimal most, decimal otherwise) =>
            decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, least, most) : otherwise;
        var parts = (UiState.Get(UiState.PiPlanner) ?? "").Split(';');
        if (parts[0].Split(',') is [var every, var within, var inputs])
            (Every, Within, MakeInputs) = (Number(every, 1, 30, 3), Number(within, 1, 365, 30), inputs != "0");
        foreach (var part in parts.Skip(1))
            if (part.Split(':') is [var type, var perDay] && int.TryParse(type, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && Products.Any(p => p.Value == id))
                Put(id, Number(perDay, 1, 10_000_000, 1));
    }
}

/// <summary>One product to make: how much is wanted, and what comes of it.</summary>
public sealed class PiPlannerWantRow(int typeId, string name, decimal perDay, Action changed) : ReactiveObject
{
    public int    TypeId => typeId;
    public string Name   => name;

    private decimal? _perDay = perDay;
    /// <summary>Typed over in the list.</summary>
    public decimal? PerDay { get => _perDay; set { if (_perDay == value) return; this.RaiseAndSetIfChanged(ref _perDay, value); if (value is > 0) changed(); } }
    /// <summary>Set by the tab, which works the plan out once for all of them.</summary>
    public void Set(decimal value) => this.RaiseAndSetIfChanged(ref _perDay, value, nameof(PerDay));

    public string ColoniesText { get; private set; } = "";
    public string PlannedText  { get; private set; } = "";
    public string MissingText  { get; private set; } = "";
    public string WhyText      { get; private set; } = "";
    public bool   IsShort      { get; private set; }

    public void Show(PiPlanNeed? need)
    {
        ColoniesText = PiPlannerWording.Units(need?.FromColonies ?? 0);
        PlannedText  = PiPlannerWording.Units(need?.Planned ?? 0);
        WhyText      = PiPlannerWording.Why(need?.Why ?? PiPlanShort.None);
        IsShort      = WhyText.Length > 0;
        MissingText  = IsShort ? PiPlannerWording.Units(need!.Missing) : "";
        this.RaisePropertyChanged(string.Empty);
    }
}

/// <summary>A colony the plan suggests.</summary>
public sealed class PiPlannerColonyRow(PiPlannedColony c, Func<int, string> name, string planetType)
{
    public PiPlannedColony Planned => c;
    public string Character    => c.Pilot.Name;
    public int    PlanetId     => c.Planet.PlanetId;
    public string PlanetName   { get; } = PiNames.Planet(c.Planet.PlanetId, c.Planet.Name, c.System.SolarSystemId, c.System.Name);
    public string PlanetType   => planetType;
    public string TemplateName => c.Template.Template.Name;
    public int    CcLevel      => c.Layout.CommandCenterLevel;
    public string MakesText    { get; } = PiPlannerWording.PerDay(c.Makes, name);
    public string TakesText    { get; } = PiPlannerWording.PerDay(c.Takes, name);
    public double Runs         => c.Use;
    public string RunsText     { get; } = string.Format(PiText.Percent, Math.Round(c.Use * 100).ToString("N0"));
    public double Profit       => c.ProfitPerDay;
    public string ProfitText   { get; } = MarketFmt.Isk(c.ProfitPerDay);
    public double AloneSort    => c.Figures.Alone.TotalHours;
    public string AloneText    { get; } = PiTemplateWording.Alone(c.Figures);
    public string AloneTip     => c.StopsEarly ? PiText.TipPlannerStops : AloneText;
    public IBrush AloneColor   => c.StopsEarly ? Palette.Warn : Palette.TextPrimary;
    public string EstimateTip  => c.Figures.IsEstimate ? PiText.TemplateEstimate : "";
}

/// <summary>Something the planned factories take.</summary>
public sealed class PiPlannerInputRow(PiPlanNeed n, string name, PiPlanOptions options, double price)
{
    public int    TypeId        => n.TypeId;
    public string Name          => name;
    public double PerDay        => n.PerDay;
    public string PerDayText    { get; } = PiPlannerWording.Units(n.PerDay);
    public double FromColonies  => n.FromColonies;
    public string ColoniesText  { get; } = PiPlannerWording.Units(n.FromColonies);
    public double Planned       => n.Planned;
    public string PlannedText   { get; } = PiPlannerWording.Units(n.Planned);
    public double PerVisit      => n.Missing * options.DaysBetweenVisits;
    public string PerVisitText  { get; } = PiPlannerWording.Units(n.Missing * options.DaysBetweenVisits);
    public double Cost          => n.Missing * price;
    public string CostText      { get; } = n.Missing * price >= 1 ? MarketFmt.Isk(n.Missing * price) : "";
    public string WhyText       { get; } = PiPlannerWording.Why(n.Why);
}

internal static class PiPlannerWording
{
    /// <summary>Blank rather than a nought: most cells of the plan would be one.</summary>
    public static string Units(double units) => units < 0.5 ? "" : units.ToString("N0");

    public static string PerDay(IEnumerable<(int TypeId, double PerDay)> flows, Func<int, string> name)
        => string.Join(CommonText.ListSeparator, flows.Where(x => x.PerDay >= 0.05).OrderByDescending(x => x.PerDay)
            .Select(x => string.Format(PiText.QuantityOf, x.PerDay.ToString(x.PerDay >= 100 ? "N0" : "N1"), name(x.TypeId))));

    public static string Why(PiPlanShort why) => why switch
    {
        PiPlanShort.NoTemplate => PiText.PlannerNoTemplate,
        PiPlanShort.NoPlanet   => PiText.PlannerNoPlanet,
        PiPlanShort.Skills     => PiText.PlannerSkills,
        PiPlanShort.NoSlots    => PiText.PlannerNoSlots,
        _                      => "",
    };
}
