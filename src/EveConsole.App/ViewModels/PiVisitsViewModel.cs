using System.Reactive;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The Planetary Industry tool's Visits tab: when to log in, everything coming up on every colony,
/// and what a login at a chosen time would find and take — by character and system, and in total.
///
/// <para>The Worklist's tasks come from the same sums (<see cref="PiVisitPlanner"/>), asked about
/// now.</para>
/// </summary>
public sealed class PiVisitsViewModel(PiVisitService visits, AppErrorLogger errorLogger) : ReactiveObject
{
    /// <summary>How far ahead the colonies are worked out, and so how far ahead a login can be.</summary>
    private static TimeSpan Ahead => PiEngine.DefaultHorizon;
    public const int MaxDays = 30;

    public BulkObservableCollection<PiComingRow> Coming { get; } = [];
    public BulkObservableCollection<PiVisitRow>  Visits { get; } = [];
    public BulkObservableCollection<PiGoodsRow>  Bring  { get; } = [];
    public BulkObservableCollection<PiGoodsRow>  Fetch  { get; } = [];

    private PiLoginPlan? _plan;
    // The first moment any colony needs somebody; now when one does already.
    private DateTimeOffset? _logInBy;
    // Set once the user has chosen a time: until then the login follows "log in by".
    private bool _chosen;
    private bool _setting;
    private int  _asked;

    private string _logInByText = "";
    public string LogInByText { get => _logInByText; private set => this.RaiseAndSetIfChanged(ref _logInByText, value); }
    private IBrush _logInByColor = Palette.TextPrimary;
    public IBrush LogInByColor { get => _logInByColor; private set => this.RaiseAndSetIfChanged(ref _logInByColor, value); }

    private DateTimeOffset? _date;
    public DateTimeOffset? Date
    {
        get => _date;
        set { if (_date == value) return; this.RaiseAndSetIfChanged(ref _date, value); Chosen(); }
    }

    private TimeSpan? _time;
    public TimeSpan? Time
    {
        get => _time;
        set { if (_time == value) return; this.RaiseAndSetIfChanged(ref _time, value); Chosen(); }
    }

    private decimal? _days = Math.Clamp(UiState.GetLong(UiState.PiVisitDays, visits.Pi.Settings.Thresholds.InputDays), 1, MaxDays);
    /// <summary>How long the colonies are to run after the login. Kept for next time, on this PC.</summary>
    public decimal? Days
    {
        get => _days;
        set
        {
            if (_days == value) return;
            this.RaiseAndSetIfChanged(ref _days, value);
            if (value is null) return;
            UiState.SetLong(UiState.PiVisitDays, DaysToCover);
            _ = PlanAsync();
        }
    }
    private int DaysToCover => (int)Math.Clamp(_days ?? 1, 1, MaxDays);

    public IReadOnlyList<Choice<long>> Characters { get; private set; } = [new(0, PiText.VisitsAllCharacters)];
    private Choice<long>? _character = new(0, PiText.VisitsAllCharacters);
    /// <summary>Whose visits and totals are listed; 0 for everybody's.</summary>
    public Choice<long>? Character
    {
        get => _character;
        set { this.RaiseAndSetIfChanged(ref _character, value); if (!_setting && value is not null) Show(); }
    }

    private string _heading = "";
    public string Heading { get => _heading; private set => this.RaiseAndSetIfChanged(ref _heading, value); }
    private string _bringTotal = "";
    public string BringTotal { get => _bringTotal; private set => this.RaiseAndSetIfChanged(ref _bringTotal, value); }
    private string _fetchTotal = "";
    public string FetchTotal { get => _fetchTotal; private set => this.RaiseAndSetIfChanged(ref _fetchTotal, value); }
    private bool _nothing;
    public bool NothingToDo { get => _nothing; private set => this.RaiseAndSetIfChanged(ref _nothing, value); }

    /// <summary>What to bring, one item and amount a line, as the game's multibuy takes it.</summary>
    public string BringLines => Lines(Bring);
    public string FetchLines => Lines(Fetch);
    private static string Lines(IEnumerable<PiGoodsRow> rows) => string.Join("\n", rows.Select(r => $"{r.EnglishName}\t{r.Units}"));

    public ReactiveCommand<Unit, Unit> NowCommand     => field ??= ReactiveCommand.Create(() => ChooseTime(AppClock.UtcNow));
    public ReactiveCommand<Unit, Unit> LogInByCommand => field ??= ReactiveCommand.Create(() => ChooseTime(_logInBy ?? AppClock.UtcNow));

    /// <summary>The tool has read the colonies: what is coming, and the plan again on what they hold now.</summary>
    public async Task UpdateAsync(IReadOnlyList<PiColonyStatus> colonies, IReadOnlyDictionary<int, string> names, DateTimeOffset now)
    {
        var coming = PiVisitPlanner.Coming(colonies);
        Coming.ResetTo(coming.Select(c => new PiComingRow(c, now, names)).ToList());

        if (Coming.Count == 0)
        {
            (LogInByText, LogInByColor, _logInBy) = (colonies.Count == 0 ? "" : PiText.VisitsNothingComing, Palette.TextPrimary, null);
        }
        else
        {
            var first = Coming[0];
            var what  = string.Format(PiText.VisitsWhatWhere, first.What, first.PlanetName, first.CharacterName);
            var late  = first.At <= now;
            _logInBy     = late ? now : first.At;
            LogInByText  = late ? string.Format(PiText.VisitsNeedNow, what)
                                : string.Format(PiText.VisitsLogInBy, first.WhenText, first.InText, what);
            LogInByColor = late ? Palette.Bad : Palette.TextPrimary;
        }

        if (!_chosen) SetTime(_logInBy ?? now);
        await PlanAsync();
    }

    private void Chosen()
    {
        if (_setting) return;
        _chosen = true;
        _ = PlanAsync();
    }

    private void ChooseTime(DateTimeOffset at)
    {
        _chosen = true;
        SetTime(at);
        _ = PlanAsync();
    }

    private void SetTime(DateTimeOffset at)
    {
        // ⚠️ Up to the next minute: the pickers have no seconds, and a minute early is before the
        // extractor that sets the time has stopped.
        var local = at.ToLocalTime();
        if (local.TimeOfDay.Ticks % TimeSpan.TicksPerMinute != 0) local = local.AddMinutes(1);
        _setting = true;
        try
        {
            Date = new DateTimeOffset(local.Date, local.Offset);
            Time = new TimeSpan(local.Hour, local.Minute, 0);
        }
        finally { _setting = false; }
    }

    /// <summary>The time picked, kept between now and as far ahead as the colonies can be worked out.</summary>
    private DateTimeOffset LoginAt()
    {
        var now = AppClock.UtcNow;
        if (_date is not { } date) return now;
        var local = DateTime.SpecifyKind(date.Date + (_time ?? TimeSpan.Zero), DateTimeKind.Local);
        var at    = new DateTimeOffset(local).ToUniversalTime();
        return at < now ? now : at > now + Ahead ? now + Ahead : at;
    }

    private async Task PlanAsync()
    {
        var mine = ++_asked;
        var (at, days) = (LoginAt(), DaysToCover);
        try
        {
            var plan = await Task.Run(() => visits.AtLoginAsync(at, days));
            // Another time or number of days was asked for meanwhile; that one is on its way.
            if (mine != _asked) return;
            _plan = plan;
            Show();
        }
        catch (Exception ex)
        {
            errorLogger.Log(nameof(PiVisitsViewModel), "Plan", ex);
            if (mine == _asked) Heading = string.Format(CommonText.ErrorWithMessage, ex.Message);
        }
    }

    private void Show()
    {
        if (_plan is not { } plan) return;

        var choices = plan.Visits.GroupBy(v => v.CharacterId).Select(g => new Choice<long>(g.Key, g.First().CharacterName))
            .Prepend(new Choice<long>(0, PiText.VisitsAllCharacters)).ToList();
        if (!choices.SequenceEqual(Characters))
        {
            var kept = _character?.Value ?? 0;
            _setting = true;
            try
            {
                Characters = choices;
                this.RaisePropertyChanged(nameof(Characters));
                Character = choices.FirstOrDefault(c => c.Value == kept) ?? choices[0];
            }
            finally { _setting = false; }
        }

        var who   = _character?.Value ?? 0;
        var shown = plan.Visits.Where(v => who == 0 || v.CharacterId == who).ToList();
        var stops = shown.SelectMany(v => v.Planets).ToList();

        Heading = Plurals.Format(PiText.ResourceManager, nameof(PiText.VisitsPlanForOther), plan.Days,
                                 PiFormat.When(plan.At), PiFormat.Relative(plan.At, AppClock.UtcNow.AddMinutes(-1)));
        Visits.ResetTo(shown.SelectMany(v => v.Planets.Select(p => new PiVisitRow(v, p, plan))).ToList());
        NothingToDo = Visits.Count == 0;

        List<PiGoodsRow> Goods(IEnumerable<(int TypeId, long Units)> goods, bool supply) => goods
            .GroupBy(g => g.TypeId)
            .Select(g => new PiGoodsRow(g.Key, g.Sum(x => x.Units), plan, supply))
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        static string Total(IReadOnlyCollection<PiGoodsRow> rows) => rows.Count == 0 ? ""
            : string.Format(PiText.VisitsTotal, rows.Sum(r => r.Volume).ToString("N0"), IskText.ShortOrDash((decimal)rows.Sum(r => r.Value)));

        Bring.ResetTo(Goods(stops.SelectMany(p => p.Bring.Items).Select(i => (i.TypeId, i.Quantity)), supply: true));
        Fetch.ResetTo(Goods(stops.SelectMany(p => p.TakeOff).Select(i => (i.Key, i.Value)), supply: false));
        BringTotal = Total(Bring);
        FetchTotal = Total(Fetch);
    }
}

/// <summary>One thing coming up on a colony.</summary>
public sealed class PiComingRow
{
    public DateTimeOffset At   { get; }
    public string WhenText      { get; }
    public string InText        { get; }
    public string CharacterName { get; }
    public string PlanetName    { get; }
    public string What          { get; }
    /// <summary>Exact, or an estimate worked out from the colony's last save.</summary>
    public string SureText      { get; }
    public IBrush Color         { get; }

    public PiComingRow(PiComing c, DateTimeOffset now, IReadOnlyDictionary<int, string> names)
    {
        string Name(int typeId) => PiNames.Type(typeId, names.GetValueOrDefault(typeId));
        At            = c.At;
        WhenText      = PiFormat.When(c.At);
        InText        = PiFormat.Relative(c.At, now);
        CharacterName = c.Colony.CharacterName;
        PlanetName    = PiNames.Planet(c.Colony);
        What          = c.Kind switch
        {
            PiComingKind.ExtractorsEnd => string.Format(PiText.ComingExtractor, c.TypeId > 0 ? Name(c.TypeId) : PiText.NoProduct),
            PiComingKind.StorageFills  => string.Format(PiText.ComingStorage, Name(c.PinTypeId)),
            _                          => string.Format(PiText.ComingInput, Name(c.TypeId)),
        };
        SureText = c.IsEstimate ? PiText.TimeEstimate : PiText.TimeExact;
        Color    = c.At <= now ? Palette.Bad : Palette.TextPrimary;
    }
}

/// <summary>What to do on one planet at the login planned for.</summary>
public sealed class PiVisitRow
{
    public string CharacterName { get; }
    public string SystemName    { get; }
    public string PlanetName    { get; }
    public string RestartText   { get; }
    public string TakeOffText   { get; }
    public string BringText     { get; }
    public string LastsText     { get; }
    public double LastsSort     { get; }
    public IBrush LastsColor    { get; }

    public PiVisitRow(PiSystemVisit v, PiColonyVisit p, PiLoginPlan plan)
    {
        string List(IEnumerable<(int TypeId, long Units)> goods) => string.Join(CommonText.ListSeparator, goods
            .OrderByDescending(g => g.Units)
            .Select(g => string.Format(PiText.QuantityOf, g.Units.ToString("N0"), PiNames.Type(g.TypeId, plan.Names.GetValueOrDefault(g.TypeId)))));

        CharacterName = v.CharacterName;
        SystemName    = PiNames.System(v.SolarSystemId, v.SystemName);
        PlanetName    = PiNames.Planet(p.Colony);
        RestartText   = p.Restart ? PiText.VisitsRestart : "";
        TakeOffText   = List(p.TakeOff.Select(kv => (kv.Key, kv.Value)));
        BringText     = List(p.Bring.Items.Select(i => (i.TypeId, i.Quantity)));
        LastsSort     = p.Bring.Items.Count > 0 || p.Bring.NoRoom ? p.Bring.Covers : double.MaxValue;
        LastsText     = p.Bring.NoRoom         ? PiText.VisitsNoRoom
                      : p.Bring.Limited        ? string.Format(PiText.VisitsLastsOnly, p.Bring.Covers.ToString("0.#"), plan.Days)
                      : p.Bring.Items.Count > 0 ? Plurals.Format(PiText.ResourceManager, nameof(PiText.VisitsLastsOther), plan.Days)
                      :                          "";
        LastsColor    = p.Bring.Limited ? Palette.Warn : Palette.TextPrimary;
    }
}

/// <summary>One item over all the visits listed: how much, and for input, how much there is already.</summary>
public sealed class PiGoodsRow
{
    public string Name        { get; }
    public string EnglishName { get; }
    public int    TypeId      { get; }
    public long   Units       { get; }
    public double Volume      { get; }
    public double Value       { get; }
    public string UnitsText   => Units.ToString("N0");
    public string VolumeText  => Volume.ToString("N0");
    public string ValueText   => IskText.ShortOrDash((decimal)Value);

    /// <summary>What there is of it over everybody, against what everybody's visits take: a pile is
    /// not split between characters.</summary>
    public long   InAssets       { get; }
    public string InAssetsText   => InAssets.ToString("N0");
    public string InAssetsTip    { get; } = "";
    public long   OnColonies     { get; }
    public string OnColoniesText => OnColonies.ToString("N0");
    public long   Missing        { get; }
    public string MissingText    => Missing.ToString("N0");
    public IBrush MissingColor   => Missing > 0 ? Palette.Warn : Palette.TextFaint;

    public PiGoodsRow(int typeId, long units, PiLoginPlan plan, bool supply)
    {
        TypeId      = typeId;
        EnglishName = plan.Names.GetValueOrDefault(typeId, "");
        Name        = PiNames.Type(typeId, plan.Names.GetValueOrDefault(typeId));
        Units       = units;
        Volume      = units * plan.Static.VolumeOf(typeId);
        Value       = units * plan.Prices.GetValueOrDefault(typeId);
        if (!supply || plan.Supply.FirstOrDefault(s => s.TypeId == typeId) is not { } have) return;

        InAssets    = have.InAssets;
        OnColonies  = have.OnColonies;
        Missing     = have.Missing;
        InAssetsTip = have.InAssets == 0 ? PiText.VisitsNoneInAssets
            : string.Join("\n", plan.Stock.Where(s => s.TypeId == typeId).Take(12)
                .Select(s => string.Format(PiText.VisitsStockAt, s.Units, s.Place)));
    }
}
