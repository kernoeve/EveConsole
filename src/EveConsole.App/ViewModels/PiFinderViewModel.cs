using System.Globalization;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Media;
using EveConsole.Localization;
using EveConsole.Services;
using EveConsole.Services.Pi;
using ReactiveUI.Reactive;

namespace EveConsole.ViewModels;

/// <summary>
/// The Planetary Industry tool's Find planets tab: a product and an area, the systems there with
/// what their planets can do towards it, and for the system picked its planets and everything it can
/// make on its own.
/// </summary>
public sealed class PiFinderViewModel : ReactiveObject
{
    public const int MaxJumps = 20;

    private readonly PiPlanetFinderService _finder;
    private readonly GameData              _game;
    private readonly AppErrorLogger        _errorLogger;

    private PiPlanetFinder?            _planets;
    private Dictionary<int, string>    _names = [];
    private IReadOnlyList<PiFinderSystem> _area = [];
    // Whose colonies stand on which planet.
    private ILookup<int, string>       _colonies = Array.Empty<PiColonyStatus>().ToLookup(c => c.PlanetId, c => c.CharacterName);
    private int  _busiest;
    private bool _shown, _setting;
    private int  _asked;

    public PiFinderViewModel(PiPlanetFinderService finder, GameData game, AppErrorLogger errorLogger)
    {
        (_finder, _game, _errorLogger) = (finder, game, errorLogger);
        this.WhenAnyValue(x => x.SearchText)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .ObserveOnUi("PiFinder.Search")
            .SubscribeAsyncSafe(t => SuggestAsync(t ?? ""), errorLogger, "PiFinder.Search");
    }

    // ── What to look for ─────────────────────────────────────────────────────

    /// <summary>Everything planets make; the first is "anything".</summary>
    public IReadOnlyList<Choice<int>> Products { get; private set; } = [new(0, PiText.FinderAnything)];
    private Choice<int>? _product = new(0, PiText.FinderAnything);
    public Choice<int>? Product
    {
        get => _product;
        set { if (Equals(_product, value)) return; this.RaiseAndSetIfChanged(ref _product, value); if (!_setting && value is not null) { Save(); Show(); } }
    }

    /// <summary>The regions; the first is "around a system".</summary>
    public IReadOnlyList<Choice<int>> Regions { get; private set; } = [new(0, PiText.FinderAroundSystem)];
    private Choice<int>? _region = new(0, PiText.FinderAroundSystem);
    public Choice<int>? Region
    {
        get => _region;
        set
        {
            if (Equals(_region, value)) return;
            this.RaiseAndSetIfChanged(ref _region, value);
            this.RaisePropertyChanged(nameof(AroundSystem));
            if (!_setting && value is not null) { Save(); _ = ReadAsync(); }
        }
    }
    public bool AroundSystem => (_region?.Value ?? 0) == 0;

    private int _systemId;
    private string _systemText = "";
    /// <summary>Where the search starts.</summary>
    public string SystemText { get => _systemText; private set => this.RaiseAndSetIfChanged(ref _systemText, value); }

    private decimal? _jumps = 5;
    public decimal? Jumps
    {
        get => _jumps;
        set
        {
            if (_jumps == value) return;
            this.RaiseAndSetIfChanged(ref _jumps, value);
            if (!_setting && value is not null) { Save(); _ = ReadAsync(); }
        }
    }

    private bool _completeOnly;
    /// <summary>Only the systems that make all of the product on their own.</summary>
    public bool CompleteOnly { get => _completeOnly; set { this.RaiseAndSetIfChanged(ref _completeOnly, value); if (!_setting) { Save(); Show(); } } }
    public bool HasProduct => (_product?.Value ?? 0) != 0;

    private string _searchText = "";
    public string SearchText { get => _searchText; set => this.RaiseAndSetIfChanged(ref _searchText, value); }
    public BulkObservableCollection<SystemSearchResult> Suggestions { get; } = [];
    private bool _showSuggestions;
    public bool ShowSuggestions { get => _showSuggestions; private set => this.RaiseAndSetIfChanged(ref _showSuggestions, value); }

    /// <summary>A suggestion clicked: the search starts there, after the click that picked it.</summary>
    public SystemSearchResult? Suggested
    {
        get => null;
        set { if (value is { } pick) OnUi.Post(() => StartFrom(pick)); }
    }

    /// <summary>Enter in the box: the first suggestion, which is the name typed when there is one.</summary>
    public ReactiveCommand<Unit, Unit> TakeFirstCommand => field ??= ReactiveCommand.CreateFromTask(async () =>
    {
        await SuggestAsync(SearchText);
        if (Suggestions.FirstOrDefault() is { } first) StartFrom(first);
    });

    private void StartFrom(SystemSearchResult pick)
    {
        SearchText = "";
        Suggestions.ResetTo([]);
        ShowSuggestions = false;
        (_systemId, SystemText) = (pick.SystemId, pick.Label);
        Save();
        _ = ReadAsync();
    }

    private async Task SuggestAsync(string text)
    {
        text = text.Trim();
        var found = text.Length < 2 ? [] : await Task.Run(() => _game.FindSystemsAsync(text));
        if (SearchText.Trim() != text) return;
        Suggestions.ResetTo(found.Select(Result).OrderByDescending(r => r.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList());
        ShowSuggestions = Suggestions.Count > 0;
    }

    private static SystemSearchResult Result(IndexSystem s) => new() { SystemId = s.SystemId, Name = s.Name, Region = s.Region };

    private void Save() => UiState.Set(UiState.PiFinder, string.Create(CultureInfo.InvariantCulture,
        $"{_product?.Value ?? 0},{_region?.Value ?? 0},{_systemId},{(int)(_jumps ?? 0)},{(_completeOnly ? 1 : 0)}"));

    // ── What was found ───────────────────────────────────────────────────────

    /// <summary>Every system of the area with its planets, whatever is looked for in it.</summary>
    public IReadOnlyList<PiFinderSystem> Area => _area;
    /// <summary>Another area has been read.</summary>
    public event Action? AreaRead;

    public BulkObservableCollection<PiFinderSystemRow>  Systems  { get; } = [];
    public BulkObservableCollection<PiFinderPlanetRow>  Planets  { get; } = [];
    public BulkObservableCollection<PiFinderProductRow> MadeHere { get; } = [];

    private PiFinderSystemRow? _system;
    public PiFinderSystemRow? System { get => _system; set { if (_system == value) return; this.RaiseAndSetIfChanged(ref _system, value); ShowSystem(); } }

    private string _needs = "", _status = "", _planetsHeading = "", _madeHeading = "";
    /// <summary>The raw materials the product takes.</summary>
    public string Needs          { get => _needs;          private set => this.RaiseAndSetIfChanged(ref _needs, value); }
    public string Status         { get => _status;         private set => this.RaiseAndSetIfChanged(ref _status, value); }
    public string PlanetsHeading { get => _planetsHeading; private set => this.RaiseAndSetIfChanged(ref _planetsHeading, value); }
    public string MadeHeading    { get => _madeHeading;    private set => this.RaiseAndSetIfChanged(ref _madeHeading, value); }

    /// <summary>A product of the list below picked as the one to look for.</summary>
    public void LookFor(PiFinderProductRow row)
    {
        if (Products.FirstOrDefault(p => p.Value == row.TypeId) is { } product) Product = product;
    }

    /// <summary>The tool has read the colonies: the planets they stand on are marked.</summary>
    public void Update(IReadOnlyList<PiColonyStatus> colonies)
    {
        _colonies = colonies.ToLookup(c => c.PlanetId, c => c.CharacterName);
        _busiest  = colonies.GroupBy(c => c.SolarSystemId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault()?.Key ?? 0;
        foreach (var row in Planets) row.SetColonies(_colonies[row.PlanetId]);
    }

    /// <summary>The tab is on screen: the first time, its lists are read and the last search is run again.</summary>
    public async Task ShownAsync()
    {
        if (_shown) return;
        _shown = true;
        try
        {
            var saved = (UiState.Get(UiState.PiFinder) ?? "").Split(',').Select(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
            int At(int i, int otherwise = 0) => saved.Length == 5 ? saved[i] : otherwise;
            var start = At(2) is > 0 and var kept ? kept : _busiest;

            var (finder, names, regions, from) = await Task.Run(async () =>
            {
                var f = await _finder.FinderAsync().ConfigureAwait(false);
                return (f, await _finder.NamesAsync(f).ConfigureAwait(false), await _game.RegionNamesAsync().ConfigureAwait(false),
                        start > 0 ? await _game.SystemsInOrderAsync([start]).ConfigureAwait(false) : []);
            });
            (_planets, _names) = (finder, names);
            // Before the SDE is imported there is nothing to choose from: asked again the next time.
            if (finder.Products.Count == 0) { _shown = false; Status = PiText.FinderNoData; return; }

            _setting = true;
            try
            {
                Products = [new(0, PiText.FinderAnything), .. finder.Products
                    .Select(p => (p.Tier, Choice: new Choice<int>(p.TypeId, string.Format(PiText.FinderProductTier, TierText(p.Tier), NameOf(p.TypeId)))))
                    .OrderBy(p => p.Tier).ThenBy(p => p.Choice.Label, StringComparer.CurrentCultureIgnoreCase).Select(p => p.Choice)];
                Regions = [new(0, PiText.FinderAroundSystem), .. regions
                    .Select(r => new Choice<int>(r.Key, SdeNames.Region(r.Key, r.Value)))
                    .OrderBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase)];
                this.RaisePropertyChanged(nameof(Products));
                this.RaisePropertyChanged(nameof(Regions));
                Product      = Products.FirstOrDefault(p => p.Value == At(0)) ?? Products[0];
                Region       = Regions.FirstOrDefault(r => r.Value == At(1)) ?? Regions[0];
                Jumps        = Math.Clamp(At(3, 5), 0, MaxJumps);
                CompleteOnly = At(4) == 1;
                if (from.FirstOrDefault() is { } s) (_systemId, SystemText) = (s.SystemId, Result(s).Label);
            }
            finally { _setting = false; }
            await ReadAsync();
        }
        catch (Exception ex)
        {
            _shown = false;
            Failed("Open", ex);
        }
    }

    private void Failed(string what, Exception ex)
    {
        _errorLogger.Log(nameof(PiFinderViewModel), what, ex);
        Status = string.Format(CommonText.ErrorWithMessage, ex.Message);
    }

    private async Task ReadAsync()
    {
        var mine = ++_asked;
        var (region, system, jumps) = (_region?.Value ?? 0, _systemId, (int)Math.Clamp(_jumps ?? 0, 0, MaxJumps));
        try
        {
            var area = region > 0 ? await Task.Run(() => _finder.RegionAsync(region))
                     : system > 0 ? await Task.Run(() => _finder.NearAsync(system, jumps))
                     :              [];
            // Another area was asked for meanwhile; that one is on its way.
            if (mine != _asked) return;
            _area = area;
            Show();
            AreaRead?.Invoke();
        }
        catch (Exception ex) { if (mine == _asked) Failed("Search", ex); }
    }

    private void Show()
    {
        if (_planets is not { } finder) return;
        this.RaisePropertyChanged(nameof(HasProduct));
        var product = _product?.Value ?? 0;
        Needs = product == 0 ? "" : string.Format(PiText.FinderNeeds, List(finder.RawFor(product)));

        var kept = _system?.System.SolarSystemId;
        var all  = _area.Select(s => new PiFinderSystemRow(s, product == 0 ? null : finder.For(product, s.Planets.Select(p => p.PlanetType)),
                                                           product == 0 ? finder.MadeFrom(s.Planets.Select(p => p.PlanetType)).Count : 0, NameOf, TypeOf)).ToList();
        var complete = all.Count(r => r.Answer is { Complete: true });
        var rows = (product != 0 && _completeOnly ? all.Where(r => r.Answer is { Complete: true }) : all)
            .OrderByDescending(r => r.Rank).ThenBy(r => r.System.Jumps ?? 0).ThenBy(r => r.Fewest).ThenBy(r => r.SystemName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Systems.ResetTo(rows);
        Status = _area.Count == 0 ? (AroundSystem && _systemId == 0 ? PiText.FinderPickSystem : PiText.FinderNoPlanets)
               : product == 0     ? Plurals.Format(PiText.ResourceManager, nameof(PiText.FinderSystemsOther), all.Count)
               :                    Plurals.Format(PiText.ResourceManager, nameof(PiText.FinderCompleteOther), complete, all.Count);
        System = rows.FirstOrDefault(r => r.System.SolarSystemId == kept) ?? rows.FirstOrDefault();
        ShowSystem();
    }

    private void ShowSystem()
    {
        if (_planets is not { } finder || _system is not { } row)
        {
            Planets.ResetTo([]);
            MadeHere.ResetTo([]);
            PlanetsHeading = MadeHeading = "";
            return;
        }
        var product = _product?.Value ?? 0;
        var wanted  = product == 0 ? null : finder.RawFor(product).ToHashSet();
        Planets.ResetTo(row.System.Planets.Select(p =>
        {
            var gives = finder.ResourcesOf(p.PlanetType);
            var made  = new PiFinderPlanetRow(row.System, p, TypeOf(p),
                List(wanted is null ? gives : gives.Where(wanted.Contains)), List(gives), List(finder.FirstStepOf(p.PlanetType)), finder.HoldsHighTech(p.PlanetType));
            made.SetColonies(_colonies[p.PlanetId]);
            return made;
        }).ToList());
        MadeHere.ResetTo(finder.MadeFrom(row.System.Planets.Select(p => p.PlanetType))
            .OrderByDescending(p => p.Tier).ThenBy(p => p.FewestPlanets).ThenBy(p => NameOf(p.TypeId), StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new PiFinderProductRow(p.TypeId, NameOf(p.TypeId), TierText(p.Tier), p.FewestPlanets)).ToList());
        PlanetsHeading = string.Format(PiText.FinderPlanetsIn, row.SystemName);
        MadeHeading    = string.Format(PiText.FinderMadeIn, row.SystemName);
    }

    private string NameOf(int typeId) => PiNames.Type(typeId, _names.GetValueOrDefault(typeId));
    private string TypeOf(PiFinderPlanet p) => PiNames.PlanetType(p.PlanetTypeId, _names.GetValueOrDefault(p.PlanetTypeId, ""), p.PlanetType);
    private string List(IEnumerable<int> typeIds) =>
        string.Join(CommonText.ListSeparator, typeIds.Select(NameOf).Order(StringComparer.CurrentCultureIgnoreCase));
    /// <summary>"P2": how players write a tier in every language.</summary>
    private static string TierText(PiTier tier) => $"P{(int)tier}";
}

/// <summary>One system of the area.</summary>
public sealed class PiFinderSystemRow
{
    public PiFinderSystem  System { get; }
    /// <summary>What it can do towards the product; null when none is picked.</summary>
    public PiFinderAnswer? Answer { get; }

    public string SystemName    { get; }
    public string RegionName    { get; }
    public string SecurityText  => SecurityLevel.Text(System.Security);
    public string SecurityColor => SecurityLevel.Hex(System.Security);
    public string SecurityTip   => SecurityLevel.Tip(System.Security);
    public double Security      => System.Security;
    public string JumpsText     => System.Jumps?.ToString("N0") ?? "";
    public int    JumpsSort     => System.Jumps ?? 0;
    public int    PlanetCount   => System.Planets.Count;
    public string TypesText     { get; }
    public string ResultText    { get; }
    public IBrush ResultColor   { get; }
    /// <summary>The best first: all of the product, then the most of it; or the most products.</summary>
    public int    Rank          { get; }
    public int    Fewest        => Answer?.FewestPlanets ?? 0;

    public PiFinderSystemRow(PiFinderSystem system, PiFinderAnswer? answer, int products, Func<int, string> name, Func<PiFinderPlanet, string> type)
    {
        (System, Answer) = (system, answer);
        SystemName = PiNames.System(system.SolarSystemId, system.Name);
        RegionName = SdeNames.Region(system.RegionId, system.RegionName);
        TypesText  = string.Join(CommonText.ListSeparator, system.Planets
            .GroupBy(type)
            .Select(g => (Count: g.Count(), Type: g.Key))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Type, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.Count == 1 ? g.Type : string.Format(PiText.QuantityOf, g.Count.ToString("N0"), g.Type)));

        if (answer is null)
        {
            (Rank, ResultText, ResultColor) = (products, Plurals.Format(PiText.ResourceManager, nameof(PiText.FinderProductsOther), products), Palette.TextPrimary);
        }
        else if (answer.Complete)
        {
            (Rank, ResultText, ResultColor) = (1000, Plurals.Format(PiText.ResourceManager, nameof(PiText.FinderAllOther), answer.FewestPlanets), Palette.Good);
        }
        else
        {
            var missing = answer.Missing.Select(name).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            if (answer.NoHighTech) missing.Add(PiText.FinderNoHighTech);
            Rank        = -missing.Count;
            ResultText  = string.Format(PiText.FinderMissing, string.Join(CommonText.ListSeparator, missing));
            ResultColor = answer.Has.Count > 0 ? Palette.Warn : Palette.TextFaint;
        }
    }
}

/// <summary>One planet of the system picked.</summary>
public sealed class PiFinderPlanetRow : ReactiveObject
{
    public int    PlanetId     { get; }
    public string PlanetName   { get; }
    public string PlanetType   { get; }
    public string GivesText    { get; }
    public string AllText      { get; }
    public string MakesText    { get; }
    public string HighTechText { get; }
    public double Radius       { get; }
    public string RadiusText   { get; }

    private string _colonies = "";
    /// <summary>Which of the user's characters have a colony there.</summary>
    public string ColoniesText { get => _colonies; private set => this.RaiseAndSetIfChanged(ref _colonies, value); }
    public void SetColonies(IEnumerable<string> characters) =>
        ColoniesText = string.Join(CommonText.ListSeparator, characters.Order(StringComparer.CurrentCultureIgnoreCase));

    public PiFinderPlanetRow(PiFinderSystem system, PiFinderPlanet planet, string type, string gives, string all, string makes, bool highTech)
    {
        PlanetId     = planet.PlanetId;
        PlanetName   = PiNames.Planet(planet.PlanetId, planet.Name, system.SolarSystemId, system.Name);
        PlanetType   = type;
        GivesText    = gives;
        AllText      = all;
        MakesText    = makes;
        HighTechText = highTech ? CommonText.Yes : "";
        Radius       = planet.Radius / 1000;
        RadiusText   = planet.Radius > 0 ? Radius.ToString("N0") : "";
    }
}

/// <summary>Something the system picked makes on its own.</summary>
public sealed record PiFinderProductRow(int TypeId, string Name, string Tier, int FewestPlanets);
