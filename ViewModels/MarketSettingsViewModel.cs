using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive;
using System.Reactive.Linq;
using EveConsole.Api;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

public class CharacterAuthOption
{
    public long   CharId { get; init; }
    public string Name   { get; init; } = "";
    public override string ToString() => Name;
}

/// <summary>A search hit. <see cref="Name"/> is English: picking one makes it the source's name.</summary>
public record LocationResult(long Id, string Name, string Category)
{
    /// <summary>What the results list shows: an NPC station in the interface language, a structure as named.</summary>
    public string DisplayName => SdeNames.Location(Id, Name);
}

public class StationFilterOption
{
    public long?  LocationId { get; init; }
    public string Name       { get; init; } = "";

    /// <summary>An NPC station in the interface language; the filter is kept by its id.</summary>
    public string DisplayName => LocationId is { } id ? SdeNames.Location(id, Name) : Name;

    public override string ToString() => DisplayName;
}

/// <summary>
/// A market source's name as the screens show it. The name is the user's to edit and is shown as
/// stored — except while it is still exactly the English name of the NPC station or region the
/// source reads, as picking one leaves it: that is shown in the interface language.
///
/// <para>⚠️ Display only. A source is saved, remembered and matched by its stored name.</para>
/// </summary>
internal static class MarketSourceNames
{
    /// <summary>The English names of the NPC stations and regions among these location ids, by id:
    /// what a stored name is held against.</summary>
    public static async Task<Dictionary<long, string>> PlacesAsync(
        AppDbContext db, IEnumerable<long> locationIds, CancellationToken ct = default)
    {
        var ids        = locationIds.Distinct().ToList();
        var stationIds = ids.Where(id => id is >= 60_000_000 and <= 63_999_999).Select(id => (int)id).ToList();
        var regionIds  = ids.Where(id => id is >= 10_000_000 and <= 10_999_999).Select(id => (int)id).ToList();

        var places = new Dictionary<long, string>();
        if (stationIds.Count > 0)
            foreach (var s in await db.SdeStations.AsNoTracking().Where(s => stationIds.Contains(s.StationId))
                         .Select(s => new { s.StationId, s.Name }).ToListAsync(ct))
                places[s.StationId] = s.Name;
        if (regionIds.Count > 0)
            foreach (var r in await db.SdeRegions.AsNoTracking().Where(r => regionIds.Contains(r.RegionId))
                         .Select(r => new { r.RegionId, r.Name }).ToListAsync(ct))
                places[r.RegionId] = r.Name;
        return places;
    }

    /// <summary>The name shown for a source reading <paramref name="locationId"/>, stored as
    /// <paramref name="stored"/>; <paramref name="placeEnglish"/> is that place's English name, when
    /// it is a station or region.</summary>
    public static string Shown(long locationId, string stored, string? placeEnglish) =>
        placeEnglish is not null && stored == placeEnglish ? SdeNames.Location(locationId, stored) : stored;
}

public class SdeRegionOption
{
    public SdeRegionOption() { }
    public SdeRegionOption(int regionId, string name) { RegionId = regionId; Name = name; }
    public int    RegionId { get; init; }

    /// <summary>English: saved as the source's or the price-history region's name.</summary>
    public string Name     { get; init; } = "";

    /// <summary>The region in the interface language, which the pickers show and sort on.</summary>
    public string DisplayName => SdeNames.Region(RegionId, Name);

    public override string ToString() => DisplayName;
}

/// <summary>
/// One price source as the Market tab edits it. The tab saves a source as it is changed; see
/// <see cref="MarketSettingsViewModel"/>.
///
/// <para>The location id is checked as it is typed (<see cref="INotifyDataErrorInfo"/>, which the
/// box shows): one that does not read as an id is never saved, where it used to be saved as 0.</para>
/// </summary>
public class MarketPricingConfigVm : ReactiveObject, INotifyDataErrorInfo
{
    public int Id { get; init; }

    /// <summary>
    /// The price-source methods: the key the database keeps (MarketMethod), and the name shown.
    /// ⚠️ Chosen and compared by key — the shown name is translated, the stored one is not.
    /// </summary>
    public static IReadOnlyList<Choice<string>> MethodChoices { get; } =
    [
        new(MarketMethod.EsiRegion,       SettingsText.MethodRegion),
        new(MarketMethod.PlayerStructure, SettingsText.MethodPlayerStructure),
        new(MarketMethod.Fuzzwork,        MarketMethod.Fuzzwork),
    ];

    private string _method = MarketMethod.EsiRegion;

    /// <summary>The method's key, as the database keeps it.</summary>
    public string MethodKey
    {
        get => _method;
        set
        {
            this.RaiseAndSetIfChanged(ref _method, value);
            this.RaisePropertyChanged(nameof(Method));
            this.RaisePropertyChanged(nameof(IsFuzzwork));
            this.RaisePropertyChanged(nameof(IsEsiRegion));
            this.RaisePropertyChanged(nameof(IsPlayerStructure));
            this.RaisePropertyChanged(nameof(MethodBadge));
        }
    }

    /// <summary>The method as the lists show it; a key none of them knows shows as itself.</summary>
    public Choice<string> Method
    {
        get => MethodChoices.FirstOrDefault(o => o.Value == _method) ?? new(_method, _method);
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            MethodKey = value.Value;
        }
    }

    private string _locationName = "";
    /// <summary>The name as stored, which the user edits: what the source is saved, remembered and
    /// matched by. The lists show <see cref="DisplayName"/>.</summary>
    public string LocationName
    {
        get => _locationName;
        set
        {
            this.RaiseAndSetIfChanged(ref _locationName, value);
            this.RaisePropertyChanged(nameof(DisplayName));
        }
    }

    private string? _placeName;
    /// <summary>The English name of the NPC station or region the source reads, when it reads one:
    /// what tells a name left as the place's own from one typed in.</summary>
    public string? PlaceName
    {
        get => _placeName;
        set
        {
            _placeName = value;
            this.RaisePropertyChanged(nameof(DisplayName));
        }
    }

    /// <summary>The name as the lists show it — see <see cref="MarketSourceNames"/>.</summary>
    public string DisplayName =>
        long.TryParse(LocationIdText, out var id) ? MarketSourceNames.Shown(id, LocationName, PlaceName) : LocationName;

    private string _locationIdText = "";
    public string LocationIdText
    {
        get => _locationIdText;
        set
        {
            var another = _locationIdText != value;
            this.RaiseAndSetIfChanged(ref _locationIdText, value);
            ResolvedLocationName = "";
            if (another)
            {
                PlaceName = null;   // named again once the lookup has found it
                ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(nameof(LocationIdText)));
            }
        }
    }

    /// <summary>The location id as typed, when it reads as one: a whole number above zero.</summary>
    public long? LocationId => long.TryParse(_locationIdText, out var id) && id > 0 ? id : null;

    // ── Validation: the location id only ─────────────────────────────────────

    public bool HasErrors => LocationId is null;

    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public IEnumerable GetErrors(string? propertyName) =>
        propertyName == nameof(LocationIdText) && LocationId is null
            ? new[] { SettingsText.MarketInvalidId }
            : Array.Empty<string>();

    private string _priceType = MarketPriceType.Midpoint;
    public string PriceType
    {
        get => _priceType;
        set => this.RaiseAndSetIfChanged(ref _priceType, value);
    }

    private CharacterAuthOption? _selectedAuthChar;
    public CharacterAuthOption? SelectedAuthChar
    {
        get => _selectedAuthChar;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedAuthChar, value);
            if (value is not null) AuthCharId = value.CharId;
        }
    }

    private long? _authCharId;
    /// <summary>Raised only when it changes: picking the character it already is saves nothing.</summary>
    public long? AuthCharId
    {
        get => _authCharId;
        set => this.RaiseAndSetIfChanged(ref _authCharId, value);
    }

    private SdeRegionOption? _selectedRegion;
    public SdeRegionOption? SelectedRegion
    {
        get => _selectedRegion;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedRegion, value);
            if (value is null) return;
            _locationIdText = value.RegionId.ToString();
            this.RaisePropertyChanged(nameof(LocationIdText));
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(nameof(LocationIdText)));
            PlaceName    = value.Name;
            LocationName = value.Name;
        }
    }

    private bool _isEnabled = true;
    public bool IsEnabled
    {
        get => _isEnabled;
        set => this.RaiseAndSetIfChanged(ref _isEnabled, value);
    }

    private string _lastRefreshedText = SettingsText.Never;
    public string LastRefreshedText
    {
        get => _lastRefreshedText;
        set => this.RaiseAndSetIfChanged(ref _lastRefreshedText, value);
    }

    private string _lastStatus = "";
    public string LastStatus
    {
        get => _lastStatus;
        set => this.RaiseAndSetIfChanged(ref _lastStatus, value);
    }

    private string _resolvedLocationName = "";
    public string ResolvedLocationName
    {
        get => _resolvedLocationName;
        set => this.RaiseAndSetIfChanged(ref _resolvedLocationName, value);
    }

    private bool _isResolvingLocation;
    public bool IsResolvingLocation
    {
        get => _isResolvingLocation;
        set => this.RaiseAndSetIfChanged(ref _isResolvingLocation, value);
    }

    private bool _usePercentileFilter = true;
    public bool UsePercentileFilter
    {
        get => _usePercentileFilter;
        set => this.RaiseAndSetIfChanged(ref _usePercentileFilter, value);
    }

    private double _percentilePercent = 5.0;
    public double PercentilePercent
    {
        get => _percentilePercent;
        set => this.RaiseAndSetIfChanged(ref _percentilePercent, value);
    }

    private long? _stationFilter;
    public long? StationFilter
    {
        get => _stationFilter;
        set => this.RaiseAndSetIfChanged(ref _stationFilter, value);
    }

    public bool IsFuzzwork       => _method == MarketMethod.Fuzzwork;
    public bool IsEsiRegion      => _method == MarketMethod.EsiRegion;
    public bool IsPlayerStructure => _method == MarketMethod.PlayerStructure;
    public bool HasRawOrders     => !IsFuzzwork;
    public string MethodBadge    => _method == MarketMethod.Fuzzwork ? "FW" : "ESI";
}

/// <summary>
/// The Market tab — the price sources, and the default pricing it shares with the Industry tab.
///
/// <para>Saved as they are changed: a source by itself (<see cref="_sourceSave"/>), the defaults
/// as a whole (<see cref="_defaultsSave"/>). Names and ids are typed, so they are saved once typing
/// pauses; everything else at once.</para>
/// </summary>
public class MarketSettingsViewModel : ReactiveObject
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly MarketPricingService            _svc;
    private readonly EsiClient                       _esiClient;
    private readonly BuildCostService?               _buildCostSvc;

    /// <summary>
    /// The sources changed since the last save. ⚠️ Kept by source, not read from
    /// <see cref="Selected"/> when the save runs: picking another source while a name is still
    /// waiting to be saved must save the one that was typed into.
    /// </summary>
    private readonly HashSet<MarketPricingConfigVm> _changedSources = [];
    private readonly AutoSave                       _sourceSave;
    private readonly AutoSave                       _defaultsSave;
    private readonly AutoSave                       _haulSave;

    /// <summary>What a source saves.</summary>
    private static readonly HashSet<string> SourceFields =
    [
        nameof(MarketPricingConfigVm.MethodKey),      nameof(MarketPricingConfigVm.LocationName),
        nameof(MarketPricingConfigVm.LocationIdText), nameof(MarketPricingConfigVm.PriceType),
        nameof(MarketPricingConfigVm.AuthCharId),     nameof(MarketPricingConfigVm.IsEnabled),
        nameof(MarketPricingConfigVm.StationFilter),  nameof(MarketPricingConfigVm.UsePercentileFilter),
        nameof(MarketPricingConfigVm.PercentilePercent),
    ];

    // Fuzzwork is intentionally omitted — too much of the app (per-order views, station filters,
    // structure markets) needs raw orders, which the Fuzzwork method does not provide.
    public IReadOnlyList<Choice<string>>      Methods    { get; }
        = [.. MarketPricingConfigVm.MethodChoices.Where(c => c.Value != MarketMethod.Fuzzwork)];
    public IReadOnlyList<string>              PriceTypes { get; }
        = [MarketPriceType.Midpoint, MarketPriceType.Buy, MarketPriceType.Sell];

    private IReadOnlyList<CharacterAuthOption> _characterOptions = [];
    public IReadOnlyList<CharacterAuthOption> CharacterOptions
    {
        get => _characterOptions;
        private set => this.RaiseAndSetIfChanged(ref _characterOptions, value);
    }

    private IReadOnlyList<SdeRegionOption> _regionOptions = [];
    public IReadOnlyList<SdeRegionOption> RegionOptions
    {
        get => _regionOptions;
        private set => this.RaiseAndSetIfChanged(ref _regionOptions, value);
    }

    public ObservableCollection<MarketPricingConfigVm>  Configs              { get; } = [];
    public ObservableCollection<LocationResult>         LocationResults       { get; } = [];
    public ObservableCollection<StationFilterOption>    StationFilterOptions  { get; } = [];

    private bool _loadingStationOptions;
    private StationFilterOption? _selectedStationFilter;
    public StationFilterOption? SelectedStationFilter
    {
        get => _selectedStationFilter;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedStationFilter, value);
            // ⚠️ Null is the box letting go — the list refilled, or the window closing — never a
            // choice: "all stations" is an entry of its own. Taken as one, it would save the
            // filter away.
            if (!_loadingStationOptions && Selected is not null && value is not null)
                Selected.StationFilter = value.LocationId;
        }
    }

    private MarketPricingConfigVm? _selected;
    public MarketPricingConfigVm? Selected
    {
        get => _selected;
        set
        {
            this.RaiseAndSetIfChanged(ref _selected, value);
            this.RaisePropertyChanged(nameof(HasSelected));
            LocationResults.Clear();
            LocationSearch = "";
            SearchStatus   = "";
            _ = LoadStationFilterOptionsAsync(value);
        }
    }
    public bool HasSelected => _selected != null;

    private string _status = "";
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    private string _locationSearch = "";
    public string LocationSearch
    {
        get => _locationSearch;
        set => this.RaiseAndSetIfChanged(ref _locationSearch, value);
    }

    private string _searchStatus = "";
    public string SearchStatus
    {
        get => _searchStatus;
        set => this.RaiseAndSetIfChanged(ref _searchStatus, value);
    }

    private LocationResult? _selectedLocationResult;
    public LocationResult? SelectedLocationResult
    {
        get => _selectedLocationResult;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedLocationResult, value);
            this.RaisePropertyChanged(nameof(HasLocationResult));
        }
    }
    public bool HasLocationResult => _selectedLocationResult != null;

    // ── Default pricing ──────────────────────────────────────────────────────
    private MarketPricingConfigVm? _selectedAssetConfig;
    public MarketPricingConfigVm? SelectedAssetConfig
    {
        get => _selectedAssetConfig;
        set { if (value is not null) SetDefault(ref _selectedAssetConfig, value); else this.RaisePropertyChanged(); }
    }

    private string _assetValuePriceType = MarketPriceType.Midpoint;
    public string AssetValuePriceType
    {
        get => _assetValuePriceType;
        set { if (value is not null) SetDefault(ref _assetValuePriceType, value); else this.RaisePropertyChanged(); }
    }

    private MarketPricingConfigVm? _selectedManufacturingConfig;
    public MarketPricingConfigVm? SelectedManufacturingConfig
    {
        get => _selectedManufacturingConfig;
        set { if (value is not null) SetDefault(ref _selectedManufacturingConfig, value); else this.RaisePropertyChanged(); }
    }

    private string _manufacturingPriceType = MarketPriceType.Sell;
    public string ManufacturingPriceType
    {
        get => _manufacturingPriceType;
        set { if (value is not null) SetDefault(ref _manufacturingPriceType, value); else this.RaisePropertyChanged(); }
    }

    private decimal _missingPriceMarkupPct = 15m;
    public decimal MissingPriceMarkupPct
    {
        get => _missingPriceMarkupPct;
        set => SetDefault(ref _missingPriceMarkupPct, value);
    }

    private bool _filterLowballBuyOrders = true;
    public bool FilterLowballBuyOrders
    {
        get => _filterLowballBuyOrders;
        set => SetDefault(ref _filterLowballBuyOrders, value);
    }

    private decimal _lowballBuyOrderThresholdPct = 25m;
    public decimal LowballBuyOrderThresholdPct
    {
        get => _lowballBuyOrderThresholdPct;
        set => SetDefault(ref _lowballBuyOrderThresholdPct, value);
    }

    private bool _purchaseWhenCheaper;
    public bool PurchaseWhenCheaper
    {
        get => _purchaseWhenCheaper;
        set => SetDefault(ref _purchaseWhenCheaper, value);
    }

    private decimal _purchaseThresholdPct = 100m;
    public decimal PurchaseThresholdPct
    {
        get => _purchaseThresholdPct;
        set => SetDefault(ref _purchaseThresholdPct, value);
    }

    // Contract prices (ContractPricing.Rule): the averaging period; the average replaces a lowest
    // contract more than this far above it; an item needs this many contracts in the period.
    // decimal for the number boxes; whole numbers are stored.
    private decimal _contractAverageDays = 30m;
    public decimal ContractAverageDays
    {
        get => _contractAverageDays;
        set => SetDefault(ref _contractAverageDays, value);
    }

    private bool _contractMinCountEnabled = true;
    public bool ContractMinCountEnabled
    {
        get => _contractMinCountEnabled;
        set => SetDefault(ref _contractMinCountEnabled, value);
    }

    private bool _contractCheckEnabled = true;
    public bool ContractCheckEnabled
    {
        get => _contractCheckEnabled;
        set => SetDefault(ref _contractCheckEnabled, value);
    }

    private decimal _contractCheckPct = 50m;
    public decimal ContractCheckPct
    {
        get => _contractCheckPct;
        set => SetDefault(ref _contractCheckPct, value);
    }

    private decimal _contractMinCount = 3m;
    public decimal ContractMinCount
    {
        get => _contractMinCount;
        set => SetDefault(ref _contractMinCount, value);
    }

    // Contract prices no longer stand in for missing market prices (still worked out and kept).
    private bool _ignoreContractPrices;
    public bool IgnoreContractPrices
    {
        get => _ignoreContractPrices;
        set => SetDefault(ref _ignoreContractPrices, value);
    }

    // Acquisition cost: our own purchases over this many days (decimal for the number box).
    private decimal _acquisitionDays = 30m;
    public decimal AcquisitionDays
    {
        get => _acquisitionDays;
        set => SetDefault(ref _acquisitionDays, value);
    }

    // Net Worth only: value held to build cost plus this much.
    private bool _netWorthBuildCapEnabled = true;
    public bool NetWorthBuildCapEnabled
    {
        get => _netWorthBuildCapEnabled;
        set => SetDefault(ref _netWorthBuildCapEnabled, value);
    }

    private decimal _netWorthBuildCapPct = 50m;
    public decimal NetWorthBuildCapPct
    {
        get => _netWorthBuildCapPct;
        set => SetDefault(ref _netWorthBuildCapPct, value);
    }

    /// <summary>
    /// A default changed: saved at once — they are all picks, ticks and number boxes.
    ///
    /// <para>⚠️ Null is refused by the four pickers' setters before it gets here. It is what a box
    /// sends when its list is refilled or the window closes, and there is no "none" entry for a
    /// person to pick.</para>
    /// </summary>
    private void SetDefault<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        this.RaisePropertyChanged(name);
        _defaultsSave.Changed();
    }

    private string _defaultsStatus = "";
    public string DefaultsStatus
    {
        get => _defaultsStatus;
        private set => this.RaiseAndSetIfChanged(ref _defaultsStatus, value);
    }

    private string _buildCostStatus = "";
    public string BuildCostStatus
    {
        get => _buildCostStatus;
        private set => this.RaiseAndSetIfChanged(ref _buildCostStatus, value);
    }

    public ReactiveCommand<Unit, Unit> AddCommand                       { get; }
    public ReactiveCommand<Unit, Unit> RemoveCommand                    { get; }
    public ReactiveCommand<Unit, Unit> RefreshAllCommand                { get; }
    public ReactiveCommand<Unit, Unit> RefreshSelectedCommand           { get; }
    public ReactiveCommand<Unit, Unit> SearchLocationsCommand           { get; }
    public ReactiveCommand<Unit, Unit> UseSelectedLocationCommand       { get; }
    public ReactiveCommand<Unit, Unit> RecalculateBuildCostsCommand     { get; }

    // ⚠️ A context of its own for each read and write, never one kept for the screen: picking a
    // source reads its stations while the place typed is looked up, and a source removed straight
    // after picking it threw "a second operation was started on this context" — on a command with
    // nothing to catch it, which took the app down.
    public MarketSettingsViewModel(
        IDbContextFactory<AppDbContext> dbFactory,
        MarketPricingService            svc,
        EsiClient                       esiClient,
        ObservableCollection<Character> characters,
        BuildCostService?               buildCostSvc = null,
        AppPreferencesService?          prefs = null)
    {
        _prefs         = prefs;
        _dbFactory     = dbFactory;
        _svc           = svc;
        _esiClient     = esiClient;
        _buildCostSvc  = buildCostSvc;
        _sourceSave    = new AutoSave(SaveSourcesAsync,
            ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        _defaultsSave  = new AutoSave(SaveDefaultsAsync,
            ex => DefaultsStatus = string.Format(CommonText.ErrorWithMessage, ex.Message));
        _haulSave      = new AutoSave(SaveBuildCostHaulAsync,
            ex => BuildCostStatus = string.Format(CommonText.ErrorWithMessage, ex.Message));

        RebuildCharacterOptions(characters);
        characters.CollectionChanged += (_, _) => RebuildCharacterOptions(characters);

        AddCommand                    = ReactiveCommand.CreateFromTask(AddAsync);
        RemoveCommand                 = ReactiveCommand.CreateFromTask(RemoveAsync);
        RefreshAllCommand             = ReactiveCommand.CreateFromTask(RefreshAllAsync);
        RefreshSelectedCommand        = ReactiveCommand.CreateFromTask(RefreshSelectedAsync);
        SearchLocationsCommand        = ReactiveCommand.CreateFromTask(SearchLocationsAsync);
        UseSelectedLocationCommand    = ReactiveCommand.Create(UseSelectedLocation);
        RecalculateBuildCostsCommand  = ReactiveCommand.CreateFromTask(RecalculateBuildCostsAsync);

        // A command that throws with nothing subscribed here goes to RxApp's handler, which
        // rethrows on the UI thread and closes the app; the error belongs in the status line.
        foreach (var command in new[] { AddCommand, RemoveCommand, RefreshAllCommand, RefreshSelectedCommand, SearchLocationsCommand, RecalculateBuildCostsCommand })
            command.ThrownExceptions.Subscribe(ex => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));

        // Auto-resolve location name 600 ms after the user stops typing an ID.
        this.WhenAnyValue(x => x.Selected)
            .Select(s => s is null
                ? Observable.Return("")
                : s.WhenAnyValue(x => x.LocationIdText))
            .Switch()
            .Throttle(TimeSpan.FromMilliseconds(600))
            .ObserveOn(RxApp.MainThreadScheduler)
            .Subscribe(id => { _ = LookupLocationAsync(); });

        _ = LoadAsync();
    }

    // Re-runs the initial load. Used to recover from the first-run case where this VM
    // loaded before the SDE finished importing, leaving region dropdowns unresolved.
    public Task ReloadAsync() => LoadAsync();

    /// <summary>Saves a change still waiting — a box losing focus, or the Settings window closing.</summary>
    public Task FlushAsync() => Task.WhenAll(_sourceSave.FlushAsync(), _defaultsSave.FlushAsync(), _haulSave.FlushAsync());

    /// <summary>
    /// A source, watched for changes from here on — after it holds its stored values, so building
    /// it saves nothing.
    /// </summary>
    private MarketPricingConfigVm Watched(MarketPricingConfigVm vm)
    {
        vm.Changed.Subscribe(e =>
        {
            if (e.PropertyName is not { } name || !SourceFields.Contains(name) || _sourceSave.IsSuspended) return;
            _changedSources.Add(vm);

            // The id is typed, except under the region method, where picking a region sets it.
            var typed = name == nameof(MarketPricingConfigVm.LocationName)
                     || (name == nameof(MarketPricingConfigVm.LocationIdText) && !vm.IsEsiRegion);
            if (typed) _sourceSave.Typed(); else _sourceSave.Changed();
        });
        return vm;
    }

    private async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        // Whatever is waiting is saved before the sources are read back over it.
        await FlushAsync();

        // By the name shown, so the picker waits for the interface language's names first.
        await SdeNames.EnsureLoadedAsync();
        RegionOptions = (await db.SdeRegions.AsNoTracking()
                .Where(r => !r.IsWormhole)
                .Select(r => new SdeRegionOption { RegionId = r.RegionId, Name = r.Name })
                .ToListAsync())
            .OrderBy(r => r.DisplayName, StringComparer.CurrentCulture)
            .ToList();

        var rows = await db.MarketPricingConfigs.AsNoTracking()
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .ToListAsync();
        var places = await MarketSourceNames.PlacesAsync(db, rows.Select(r => r.LocationId));

        Configs.Clear();
        foreach (var row in rows)
            Configs.Add(Watched(ToVm(row, places)));

        Selected = Configs.FirstOrDefault();

        await using (var fdb = _dbFactory.CreateDbContext())
        {
            var defaults = await fdb.MarketDefaultSettings.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == 1);
            if (defaults is not null)
            {
                using var loading = _defaultsSave.Suspend();
                // The two sources by their fields: "none" is a stored value, and the setters
                // refuse null (see SetDefault).
                SetDefault(ref _selectedAssetConfig, defaults.AssetValueConfigId.HasValue
                    ? Configs.FirstOrDefault(c => c.Id == defaults.AssetValueConfigId.Value) : null,
                    nameof(SelectedAssetConfig));
                AssetValuePriceType         = defaults.AssetValuePriceType;
                SetDefault(ref _selectedManufacturingConfig, defaults.ManufacturingConfigId.HasValue
                    ? Configs.FirstOrDefault(c => c.Id == defaults.ManufacturingConfigId.Value) : null,
                    nameof(SelectedManufacturingConfig));
                ManufacturingPriceType      = defaults.ManufacturingPriceType;
                MissingPriceMarkupPct          = defaults.MissingPriceMarkupPct;
                FilterLowballBuyOrders         = defaults.FilterLowballBuyOrders;
                LowballBuyOrderThresholdPct    = defaults.LowballBuyOrderThresholdPct;
                PurchaseWhenCheaper            = defaults.PurchaseWhenCheaper;
                PurchaseThresholdPct           = defaults.PurchaseThresholdPct;
                ContractAverageDays            = ContractPricing.AverageDaysOf(defaults);
                ContractCheckEnabled           = defaults.ContractCheckEnabled;
                ContractCheckPct               = defaults.ContractCheckPct;
                ContractMinCountEnabled        = defaults.ContractMinCountEnabled;
                ContractMinCount               = defaults.ContractMinCount;
                NetWorthBuildCapEnabled        = defaults.NetWorthBuildCapEnabled;
                NetWorthBuildCapPct            = defaults.NetWorthBuildCapPct;
                AcquisitionDays                = AcquisitionCosts.DaysOf(defaults);
                IgnoreContractPrices           = defaults.IgnoreContractPrices;
            }
        }
    }

    /// <summary>
    /// Writes the default pricing. Nothing is re-priced now: the screens and services that use a
    /// default read it when they next price something, and stored build costs follow at the next
    /// recalculation (the Industry tab's button, or the next market refresh).
    /// </summary>
    private async Task SaveDefaultsAsync()
    {
        int?    assetConfigId = SelectedAssetConfig?.Id;
        string  assetType     = AssetValuePriceType;
        int?    mfgConfigId   = SelectedManufacturingConfig?.Id;
        string  mfgType       = ManufacturingPriceType;
        decimal markup        = MissingPriceMarkupPct;
        // ⚠️ bool, never 1/0: BOOLEAN on PostgreSQL, which refuses an integer and so failed the
        // whole save there. SQLite stores a bool as 1/0 anyway.
        bool    filterLowball = FilterLowballBuyOrders;
        decimal lowballPct    = LowballBuyOrderThresholdPct;
        bool    buyCheaper    = PurchaseWhenCheaper;
        decimal buyThreshold  = PurchaseThresholdPct;
        int     avgDays       = (int)Math.Clamp(Math.Round(ContractAverageDays),
                                    ContractPricing.MinAverageDays, ContractPricing.MaxAverageDays);
        bool    contractCheck = ContractCheckEnabled;
        decimal contractPct   = ContractCheckPct;
        bool    minEnabled    = ContractMinCountEnabled;
        int     contractMin   = (int)Math.Max(1m, Math.Round(ContractMinCount));
        bool    buildCap      = NetWorthBuildCapEnabled;
        decimal buildCapPct   = NetWorthBuildCapPct;
        int     acqDays       = (int)Math.Clamp(Math.Round(AcquisitionDays),
                                    AcquisitionCosts.MinDays, AcquisitionCosts.MaxDays);
        bool    ignoreContr   = IgnoreContractPrices;

        // Read above, on the UI thread; written off it.
        await Task.Run(async () =>
        {
            await using var fdb = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
            await fdb.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "MarketDefaultSettings"
                    ("Id", "AssetValueConfigId", "AssetValuePriceType",
                     "ManufacturingConfigId", "ManufacturingPriceType", "MissingPriceMarkupPct",
                     "FilterLowballBuyOrders", "LowballBuyOrderThresholdPct",
                     "PurchaseWhenCheaper", "PurchaseThresholdPct",
                     "ContractAverageDays", "ContractCheckEnabled", "ContractCheckPct",
                     "ContractMinCountEnabled", "ContractMinCount",
                     "NetWorthBuildCapEnabled", "NetWorthBuildCapPct", "AcquisitionDays",
                     "IgnoreContractPrices")
                VALUES
                    (1, {assetConfigId}, {assetType},
                     {mfgConfigId}, {mfgType}, {markup},
                     {filterLowball}, {lowballPct},
                     {buyCheaper}, {buyThreshold},
                     {avgDays}, {contractCheck}, {contractPct},
                     {minEnabled}, {contractMin},
                     {buildCap}, {buildCapPct}, {acqDays},
                     {ignoreContr})
                ON CONFLICT("Id") DO UPDATE SET
                    "IgnoreContractPrices"         = excluded."IgnoreContractPrices",
                    "AcquisitionDays"              = excluded."AcquisitionDays",
                    "ContractAverageDays"          = excluded."ContractAverageDays",
                    "ContractCheckEnabled"         = excluded."ContractCheckEnabled",
                    "ContractCheckPct"             = excluded."ContractCheckPct",
                    "ContractMinCountEnabled"      = excluded."ContractMinCountEnabled",
                    "ContractMinCount"             = excluded."ContractMinCount",
                    "NetWorthBuildCapEnabled"      = excluded."NetWorthBuildCapEnabled",
                    "NetWorthBuildCapPct"          = excluded."NetWorthBuildCapPct",
                    "AssetValueConfigId"          = excluded."AssetValueConfigId",
                    "AssetValuePriceType"         = excluded."AssetValuePriceType",
                    "ManufacturingConfigId"        = excluded."ManufacturingConfigId",
                    "ManufacturingPriceType"       = excluded."ManufacturingPriceType",
                    "MissingPriceMarkupPct"        = excluded."MissingPriceMarkupPct",
                    "FilterLowballBuyOrders"       = excluded."FilterLowballBuyOrders",
                    "LowballBuyOrderThresholdPct"  = excluded."LowballBuyOrderThresholdPct",
                    "PurchaseWhenCheaper"          = excluded."PurchaseWhenCheaper",
                    "PurchaseThresholdPct"         = excluded."PurchaseThresholdPct"
                """).ConfigureAwait(false);
        });

        _ = _defaultsSave.FlashAsync(s => DefaultsStatus = s, SettingsText.Saved);
    }

    // ── Which park build costs are worked out at ────────────────────────────

    private readonly AppPreferencesService? _prefs;

    /// <summary>"Default" (0: whichever park is marked default), then every park by name.</summary>
    public ObservableCollection<Choice<int>> BuildCostParks { get; } = [];

    private Choice<int>? _buildCostPark;
    public Choice<int>? BuildCostPark
    {
        get => _buildCostPark;
        set
        {
            // ⚠️ A refilled ComboBox sets null; that is not a choice and is not saved.
            if (value is null || value == _buildCostPark) return;
            var changed = _buildCostPark is not null && _buildCostPark.Value != value.Value;
            this.RaiseAndSetIfChanged(ref _buildCostPark, value);
            if (changed && _prefs is not null)
                _ = _prefs.SetLongAsync(BuildCostService.ParkKey, value.Value == 0 ? null : value.Value);
        }
    }

    /// <summary>The parks, and the one build costs use, read again: a park added or renamed since shows here.</summary>
    public async Task LoadBuildCostParksAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var parks = await db.IndyParks.AsNoTracking()
            .OrderBy(p => p.Name).Select(p => new { p.Id, p.Name, p.IsDefault }).ToListAsync();
        var chosen = (int)(_prefs?.GetLong(BuildCostService.ParkKey, 0) ?? 0);
        if (chosen != 0 && parks.All(p => p.Id != chosen)) chosen = 0;   // a deleted park: back to the default

        var defaultName = parks.FirstOrDefault(p => p.IsDefault)?.Name;
        BuildCostParks.Clear();
        BuildCostParks.Add(new Choice<int>(0, defaultName is null
            ? SettingsText.BuildCostParkDefault
            : string.Format(SettingsText.BuildCostParkDefaultNamed, defaultName)));
        foreach (var p in parks) BuildCostParks.Add(new Choice<int>(p.Id, p.Name));
        _buildCostPark = BuildCostParks.First(c => c.Value == chosen);
        this.RaisePropertyChanged(nameof(BuildCostPark));

        using (_haulSave.Suspend())
            BuildCostHaulIskPerM3 = BuildCostService.HaulRateOf(_prefs?.Get(BuildCostService.HaulKey));
    }

    // ── Hauling on bought materials ─────────────────────────────────────────

    private decimal? _buildCostHaulIskPerM3 = 0m;

    /// <summary>ISK per m³ added to every bought material (<see cref="BuildCostService.HaulKey"/>).
    /// Nullable because an emptied number box sends null, which is saved as 0.</summary>
    public decimal? BuildCostHaulIskPerM3
    {
        get => _buildCostHaulIskPerM3;
        set
        {
            if (value == _buildCostHaulIskPerM3) return;
            this.RaiseAndSetIfChanged(ref _buildCostHaulIskPerM3, value);
            _haulSave.Typed();
        }
    }

    /// <summary>
    /// Saves the rate and starts a recalculation: the calculator uses a new rate on its next plan,
    /// so stored costs left at the old one would disagree with it until the next market refresh.
    /// </summary>
    private async Task SaveBuildCostHaulAsync()
    {
        if (_prefs is null) return;
        var rate = Math.Max(0m, BuildCostHaulIskPerM3 ?? 0m);
        if (rate == BuildCostService.HaulRateOf(_prefs.Get(BuildCostService.HaulKey))) return;

        await _prefs.SetAsync(BuildCostService.HaulKey,
            rate == 0m ? null : rate.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _ = RecalculateForHaulAsync();   // not awaited: closing Settings waits for the save, not for this
    }

    private async Task RecalculateForHaulAsync()
    {
        if (_buildCostSvc is not { } costs) return;
        BuildCostStatus = SettingsText.MarketRecalculating;
        try
        {
            // Off the UI thread: every recipe is costed, and none of it touches the screen.
            await Task.Run(() => costs.RecalculateAllAsync());
            BuildCostStatus = costs.StatusText;
        }
        catch (Exception ex) { BuildCostStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    private async Task RecalculateBuildCostsAsync()
    {
        if (_buildCostSvc == null) return;
        BuildCostStatus = SettingsText.MarketRecalculating;
        try
        {
            await _buildCostSvc.RunAfterMarketRefreshAsync();
            BuildCostStatus = _buildCostSvc.StatusText;
        }
        catch (Exception ex) { BuildCostStatus = string.Format(CommonText.ErrorWithMessage, ex.Message[..Math.Min(60, ex.Message.Length)]); }
    }

    private void RebuildCharacterOptions(IEnumerable<Character> characters)
    {
        CharacterOptions = characters
            .Select(c => new CharacterAuthOption { CharId = c.Id, Name = c.Name })
            .ToList();

        foreach (var vm in Configs)
        {
            if (vm.AuthCharId.HasValue && vm.SelectedAuthChar is null)
                vm.SelectedAuthChar = CharacterOptions.FirstOrDefault(o => o.CharId == vm.AuthCharId.Value);
        }
    }

    /// <param name="places">The English names of the stations and regions the sources read
    /// (<see cref="MarketSourceNames.PlacesAsync"/>), for the names the lists show.</param>
    private MarketPricingConfigVm ToVm(MarketPricingConfig c, IReadOnlyDictionary<long, string>? places = null)
    {
        var authChar  = c.AuthCharId.HasValue
            ? CharacterOptions.FirstOrDefault(o => o.CharId == c.AuthCharId.Value)
            : null;
        var regionOpt = c.Method == MarketMethod.EsiRegion
            ? RegionOptions.FirstOrDefault(r => r.RegionId == (int)c.LocationId)
            : null;

        var vm = new MarketPricingConfigVm
        {
            Id                   = c.Id,
            MethodKey            = c.Method,
            LocationIdText       = c.LocationId.ToString(),
            PriceType            = c.PriceType,
            AuthCharId           = c.AuthCharId,
            IsEnabled            = c.IsEnabled,
            LastRefreshedText    = c.LastRefreshed.HasValue
                ? c.LastRefreshed.Value.UtcDateTime.ToString("g") : SettingsText.Never,
            LastStatus           = c.LastStatus,
            StationFilter        = c.StationFilter,
            UsePercentileFilter  = c.UsePercentileFilter,
            PercentilePercent    = c.PercentilePercent,
        };
        // Set SelectedRegion after construction so its setter can fire, then restore the
        // saved LocationName (the setter overwrites it with the region name).
        vm.SelectedRegion    = regionOpt;
        vm.LocationName      = c.LocationName;
        vm.PlaceName         = places?.GetValueOrDefault(c.LocationId) ?? vm.PlaceName;
        vm.SelectedAuthChar  = authChar; // may be null if characters not loaded yet — AuthCharId preserved above
        return vm;
    }

    private async Task LoadStationFilterOptionsAsync(MarketPricingConfigVm? config)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        _loadingStationOptions = true;
        StationFilterOptions.Clear();
        SelectedStationFilter = null;
        if (config is null || config.IsFuzzwork) { _loadingStationOptions = false; return; }

        var locationIds = await db.MarketRawOrders.AsNoTracking()
            .Where(o => o.ConfigId == config.Id && !o.IsBuyOrder)
            .Select(o => o.LocationId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync();

        StationFilterOptions.Add(new StationFilterOption { LocationId = null, Name = SettingsText.MarketAllStations });

        var namedOptions = new List<StationFilterOption>();
        foreach (var locId in locationIds)
        {
            var station = await db.SdeStations.AsNoTracking()
                .FirstOrDefaultAsync(s => s.StationId == (int)locId);
            namedOptions.Add(new StationFilterOption { LocationId = locId, Name = station?.Name ?? string.Format(SettingsText.MarketLocationFallback, locId) });
        }
        foreach (var opt in namedOptions.OrderBy(o => o.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            StationFilterOptions.Add(opt);

        SelectedStationFilter = StationFilterOptions.FirstOrDefault(o => o.LocationId == config.StationFilter)
                             ?? StationFilterOptions.FirstOrDefault();
        _loadingStationOptions = false;
    }

    private async Task AddAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var config = new MarketPricingConfig
        {
            Method       = MarketMethod.EsiRegion,
            LocationName = SettingsText.MarketNewSourceName,
            LocationId   = 60003760,
            PriceType    = MarketPriceType.Midpoint,
            IsEnabled    = true,
            SortOrder    = Configs.Count,
            LastStatus   = "",
        };
        db.MarketPricingConfigs.Add(config);
        await db.SaveChangesAsync();

        var vm = Watched(ToVm(config));
        Configs.Add(vm);
        Selected = vm;
        Status = SettingsText.MarketSourceAdded;
    }

    /// <summary>
    /// Writes the sources changed since the last save. A location id that does not read as one is
    /// left as stored (the box says why); the rest of that source is saved.
    ///
    /// <para>Nothing refreshes: a source's prices are fetched at its next refresh — Refresh this,
    /// Refresh all, or the market timer — and read with its new settings then.</para>
    ///
    /// <para>⚠️ Through a context of its own, off the UI thread, not the tab's long-lived one: that
    /// one also serves the station list and the id lookup, which can be running when a save lands,
    /// and a context runs one thing at a time.</para>
    /// </summary>
    private async Task SaveSourcesAsync()
    {
        var changed = _changedSources.ToList();
        _changedSources.Clear();
        if (changed.Count == 0) return;

        // Read here, on the UI thread; a change made while these are written is the next save's.
        var rows = changed.Select(s => new
        {
            s.Id, s.MethodKey, s.LocationName, s.LocationId, s.PriceType, s.AuthCharId,
            s.IsEnabled, s.StationFilter, s.UsePercentileFilter, s.PercentilePercent,
        }).ToList();

        try
        {
            await Task.Run(async () =>
            {
                await using var db = await _dbFactory.CreateDbContextAsync().ConfigureAwait(false);
                foreach (var r in rows)
                {
                    // Removed since it was changed: nothing to save.
                    if (await db.MarketPricingConfigs.FindAsync(r.Id).ConfigureAwait(false) is not { } config) continue;

                    config.Method               = r.MethodKey;
                    config.LocationName         = r.LocationName;
                    if (r.LocationId is { } id) config.LocationId = id;
                    config.PriceType            = r.PriceType;
                    config.AuthCharId           = r.AuthCharId;
                    config.IsEnabled            = r.IsEnabled;
                    config.StationFilter        = r.StationFilter;
                    config.UsePercentileFilter  = r.UsePercentileFilter;
                    config.PercentilePercent    = r.PercentilePercent;
                }
                await db.SaveChangesAsync().ConfigureAwait(false);
            });
        }
        catch
        {
            _changedSources.UnionWith(changed);   // tried again with the next change
            throw;
        }

        Status = string.Format(SettingsText.MarketSourceSaved, changed[^1].DisplayName);
    }

    private async Task RemoveAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        if (Selected is null) return;

        var config = await db.MarketPricingConfigs.FindAsync(Selected.Id);
        if (config is not null)
        {
            await db.MarketItemPrices
                .Where(p => p.ConfigId == config.Id)
                .ExecuteDeleteAsync();
            // Its orders too: left behind, they went on being read by what lists every source's orders.
            await MarketPricingService.DeleteRawOrdersAsync(config.Id, db);
            db.MarketPricingConfigs.Remove(config);
            await db.SaveChangesAsync();
        }

        var removed = Selected;
        _changedSources.Remove(removed);
        Configs.Remove(removed);
        Selected = Configs.FirstOrDefault();
        Status = SettingsText.MarketSourceRemoved;

        // A default that priced from it prices from nothing now, and is saved so — the setters
        // refuse null, which is what a box sends when it lets go.
        if (ReferenceEquals(_selectedAssetConfig, removed))
            SetDefault(ref _selectedAssetConfig, null, nameof(SelectedAssetConfig));
        if (ReferenceEquals(_selectedManufacturingConfig, removed))
            SetDefault(ref _selectedManufacturingConfig, null, nameof(SelectedManufacturingConfig));
    }

    private async Task RefreshAllAsync()
    {
        // Whatever is waiting is saved first, and refreshed with it — before the status says
        // what is happening, which the save's own message would otherwise replace.
        await _sourceSave.FlushAsync();
        IsBusy = true;
        Status = SettingsText.MarketRefreshingAll;
        try
        {
            await Task.Run(async () => await _svc.RefreshAllAsync());
            await LoadAsync();
            Status = SettingsText.MarketRefreshedAll;
        }
        catch (Exception ex) { Status = string.Format(CommonText.ErrorWithMessage, ex.Message); }
        finally { IsBusy = false; }
    }

    private async Task RefreshSelectedAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        if (Selected is null) return;
        await _sourceSave.FlushAsync();   // as Refresh all
        IsBusy = true;
        Status = string.Format(SettingsText.MarketRefreshing, Selected.DisplayName);
        try
        {
            var refreshed = await Task.Run(async () => await _svc.RefreshConfigAsync(Selected.Id));

            var updated = await db.MarketPricingConfigs.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == Selected.Id);
            if (updated is not null)
            {
                // As the refresh left them, not a change to save back.
                using var loading = _sourceSave.Suspend();
                Selected.LastRefreshedText      = updated.LastRefreshed?.UtcDateTime.ToString("g") ?? SettingsText.Never;
                Selected.LastStatus             = updated.LastStatus;
                Selected.UsePercentileFilter    = updated.UsePercentileFilter;
                Selected.PercentilePercent      = updated.PercentilePercent;
            }
            await LoadStationFilterOptionsAsync(Selected);

            // ⚠️ By the outcome the service returns, not by the status starting with "OK": that
            // word is translated now, and stored in whichever language the refresh ran under.
            Status = refreshed
                ? string.Format(SettingsText.MarketRefreshComplete, Selected.LastRefreshedText, Selected.LastStatus)
                : string.Format(SettingsText.MarketRefreshFailed, Selected.LastStatus);
        }
        catch (Exception ex) { Status = string.Format(CommonText.ErrorWithMessage, ex.Message); }
        finally { IsBusy = false; }
    }

    // ── Location lookup ───────────────────────────────────────────────────────

    private async Task LookupLocationAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        if (Selected is null) return;
        if (Selected.IsEsiRegion) return;
        if (!long.TryParse(Selected.LocationIdText, out var id) || id <= 0)
        {
            Selected.ResolvedLocationName = SettingsText.MarketInvalidId;
            return;
        }

        Selected.IsResolvingLocation  = true;
        Selected.ResolvedLocationName = SettingsText.MarketResolving;
        try
        {
            if (id >= 1_000_000_000_000L)
            {
                // Player-owned structure — GET /universe/structures/{id}/ (auth required)
                if (!Selected.AuthCharId.HasValue)
                {
                    Selected.ResolvedLocationName = SettingsText.MarketSelectAuthChar;
                    return;
                }
                var detailResult = await _esiClient.GetStructureAsync(Selected.AuthCharId.Value, id);
                var resolvedName = detailResult.Data?.Name ?? SettingsText.MarketStructureNotFound;
                Selected.ResolvedLocationName = resolvedName;
            }
            else
            {
                // NPC station — query local SDE first (faster, no network). Shown in the interface
                // language; its English is what tells a name left as the station's own.
                var station = await db.SdeStations.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.StationId == (int)id);
                if (station is not null)
                {
                    Selected.ResolvedLocationName = SdeNames.Station(id, station.Name);
                    Selected.PlaceName            = station.Name;
                }
                else
                {
                    // Fall back to ESI /universe/stations/{id}/ for stations not in SDE
                    var detail = await _esiClient.GetStationAsync(id);
                    Selected.ResolvedLocationName = detail?.Name ?? SettingsText.MarketStationNotFound;
                }
            }
        }
        catch (Exception ex) { Selected.ResolvedLocationName = string.Format(CommonText.ErrorWithMessage, ex.Message); }
        finally { Selected.IsResolvingLocation = false; }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1309",
        Justification = "The results are sorted for the user by the name shown, in the user's language.")]
    private async Task SearchLocationsAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        if (string.IsNullOrWhiteSpace(LocationSearch)) return;

        long? charId = Selected?.AuthCharId ?? (CharacterOptions is [var first, ..] ? first.CharId : null);
        if (!charId.HasValue)
        {
            SearchStatus = SettingsText.MarketSearchNeedsChar;
            return;
        }

        SearchStatus = SettingsText.MarketSearching;
        LocationResults.Clear();
        try
        {
            var result = await _esiClient.SearchLocationsAsync(charId.Value, LocationSearch);
            var found  = new List<LocationResult>();

            // Resolve station IDs from local SDE — with the stations whose name in the interface
            // language holds the text, since ESI searches the English names only.
            var ids = (result?.Station ?? []).Concat(SdeNames.Find(SdeNameKind.Station, LocationSearch.Trim()))
                .Select(i => (int)i).Distinct().ToList();
            if (ids.Count > 0)
            {
                var stations = await db.SdeStations.AsNoTracking()
                    .Where(s => ids.Contains(s.StationId))
                    .ToListAsync();
                found.AddRange(stations.Select(s => new LocationResult(s.StationId, s.Name, SettingsText.MarketResultStation)));
            }

            // Resolve structure IDs via ESI — fetch up to 100, parallelized with a cap of 10 concurrent.
            if (result?.Structure?.Count > 0)
            {
                var structIds = result.Structure.Take(100).ToList();
                var sem       = new SemaphoreSlim(10, 10);
                var tasks     = structIds.Select(async sid =>
                {
                    await sem.WaitAsync();
                    try
                    {
                        var detailResult = await _esiClient.GetStructureAsync(charId.Value, sid);
                        return detailResult.Data is not null
                            ? new LocationResult(sid, detailResult.Data.Name, SettingsText.MarketResultStructure)
                            : new LocationResult(sid, string.Format(SettingsText.MarketStructureFallback, sid), SettingsText.MarketResultStructure);
                    }
                    finally { sem.Release(); }
                });
                found.AddRange(await Task.WhenAll(tasks));
            }

            // By the name shown.
            found.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));

            foreach (var r in found)
                LocationResults.Add(r);

            SearchStatus = found.Count == 0 ? SettingsText.MarketNoResults : string.Format(SettingsText.MarketResultCount, found.Count);
        }
        catch (Exception ex) { SearchStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    private void UseSelectedLocation()
    {
        if (Selected is null || SelectedLocationResult is null) return;
        Selected.LocationIdText       = SelectedLocationResult.Id.ToString();
        Selected.LocationName         = SelectedLocationResult.Name;          // English: stored
        Selected.ResolvedLocationName = SelectedLocationResult.DisplayName;
        SelectedLocationResult        = null;
        LocationResults.Clear();
        LocationSearch = "";
        SearchStatus   = SettingsText.MarketLocationApplied;

        // Picked, not typed: saved now rather than after the typing pause.
        _sourceSave.Changed();
    }
}
