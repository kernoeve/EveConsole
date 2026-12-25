using System.Collections.ObjectModel;
using System.Reactive;
using Avalonia.Threading;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Services;
using EveConsole.Services.Worklist;
using Microsoft.EntityFrameworkCore;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>A station added to the asset scope on top of its region or system. LocationName is
/// the chip's text, as the screen names the station; it is removed by Id.</summary>
public sealed record ScopeStationRow(int Id, string LocationName);

/// <summary>
/// A region or system in the scope picker: the id and the English name that are saved, and the
/// name the list shows. â ï¸ The box writes ToString back into its text when one is picked, which
/// is why that is the shown name â nothing reads the text back as a choice.
/// </summary>
/// <param name="Region">A system's region, shown to its right in the list; empty for a region.</param>
public sealed record ScopePlaceOption(long Id, string Name, string Shown, string Region = "")
{
    public override string ToString() => Shown;
}

/// <summary>One enabled character, with their slot picture alongside the switches.</summary>
/// <summary>
/// One industry character in the grid, with the three activity switches editable in place and
/// saved on change. Which slots may be used is the only thing this list decides, so it is the
/// only thing there is to edit.
/// </summary>
public sealed class IndyCharRow : ReactiveObject
{
    private readonly Func<IndyCharRow, Task> _save;
    private readonly bool _loaded;

    public WorklistIndyChar Config { get; }
    public int    Id            => Config.Id;
    public string CharacterName => Config.CharacterName;
    public string Slots         { get; }

    public IndyCharRow(WorklistIndyChar config, string slots, Func<IndyCharRow, Task> save)
    {
        Config = config;
        Slots  = slots;
        _save  = save;

        _manufacturing = config.Manufacturing;
        _reactions     = config.Reactions;
        _science       = config.Science;
        _skillQueue    = config.SkillQueue;
        _pi            = config.PlanetaryIndustry;

        _loaded = true;
    }

    private bool _manufacturing;
    public bool Manufacturing
    {
        get => _manufacturing;
        set { this.RaiseAndSetIfChanged(ref _manufacturing, value); Persist(); }
    }

    private bool _reactions;
    public bool Reactions
    {
        get => _reactions;
        set { this.RaiseAndSetIfChanged(ref _reactions, value); Persist(); }
    }

    private bool _science;
    public bool Science
    {
        get => _science;
        set { this.RaiseAndSetIfChanged(ref _science, value); Persist(); }
    }

    private bool _skillQueue;
    public bool SkillQueue
    {
        get => _skillQueue;
        set { this.RaiseAndSetIfChanged(ref _skillQueue, value); Persist(); }
    }

    private bool _pi;
    /// <summary>Whether the character does Planetary Industry. Clear, it is not in the PI tool at
    /// all and gets no PI alerts or tasks â see PiCharacters.</summary>
    public bool PlanetaryIndustry
    {
        get => _pi;
        set { this.RaiseAndSetIfChanged(ref _pi, value); Persist(); }
    }

    /// <summary>Sorted on, and it still reads as a sentence when every box is clear.</summary>
    public string Activities
    {
        get
        {
            var parts = new List<string>(3);
            if (_manufacturing) parts.Add(WorklistText.ActivityManufacturing);
            if (_reactions)     parts.Add(WorklistText.ActivityReactions);
            if (_science)       parts.Add(WorklistText.ActivityScience);
            return parts.Count == 0 ? WorklistText.ActivitiesNone : string.Join(CommonText.ListSeparator, parts);
        }
    }

    private void Persist()
    {
        if (!_loaded) return;

        Config.Manufacturing = _manufacturing;
        Config.Reactions     = _reactions;
        Config.Science       = _science;
        Config.SkillQueue    = _skillQueue;
        Config.PlanetaryIndustry = _pi;

        this.RaisePropertyChanged(nameof(Activities));
        _ = _save(this);
    }
}

/// <summary>
/// Which characters run industry, on what, and where their materials come from.
///
/// Opt-in rather than "all my alts": slots belonging to characters in corps that never run
/// industry are not available for work, and counting them would turn the free-slot number into
/// fiction.
/// </summary>
public class WorklistIndustryViewModel : ReactiveObject
{
    /// <summary>Ended with the Worklist it belongs to (<see cref="WorklistViewModel.Dispose"/>).</summary>
    internal ToolLife Life { get; } = new();

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IndustryAssignmentService       _assignment;
    private readonly WorklistSettings                _settings;
    private readonly AppErrorLogger                  _errorLogger;
    private readonly CorpActivityService             _corpActivity;
    private readonly WorklistMarketAltService        _marketAlts;

    public ObservableCollection<IndyCharRow>     Chars      { get; } = [];
    public ObservableCollection<ParkOption>      Parks      { get; } = [];

    public ReactiveCommand<Unit, Unit>            AddScopeStationCommand    { get; }
    public ReactiveCommand<ScopeStationRow, Unit> DeleteScopeStationCommand { get; }

    public WorklistIndustryViewModel(IDbContextFactory<AppDbContext> dbFactory,
                                     IndustryAssignmentService assignment,
                                     WorklistSettings settings,
                                     AppErrorLogger errorLogger,
                                     CorpActivityService corpActivity,
                                     WorklistMarketAltService marketAlts)
    {
        _dbFactory    = dbFactory;
        _assignment   = assignment;
        _settings     = settings;
        _errorLogger  = errorLogger;
        _corpActivity = corpActivity;
        _marketAlts   = marketAlts;

        // Neither add nor delete: every authorised character is enrolled automatically, so an
        // added row would be a duplicate and a removed one would return on the next pass. Clearing
        // all three activity boxes is how a character is taken out of consideration, and that
        // survives, because enrolment never touches a row that already exists.
        AddScopeStationCommand    = ReactiveCommand.CreateFromTask(AddScopeStationAsync);
        DeleteScopeStationCommand = ReactiveCommand.CreateFromTask<ScopeStationRow>(async r =>
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            await db.WorklistIndyScopeStations.Where(x => x.Id == r.Id).ExecuteDeleteAsync();
            await LoadAsync();
            if (IndustryChanged is not null) await IndustryChanged();
        });

        // A character added or removed: enrolled or dropped here, in Settings → Characters,
        // without a restart.
        Life.OnChanged(DataArea.Owners, () => _ = LoadAsync());

        _ = LoadAsync();
    }

    public Func<Task>? IndustryChanged { get; set; }

    // ââ Park ââââââââââââââââââââââââââââââââââââââââââââââââââââââââââââââââââ

    /// <summary>
    /// The "follow the starred park" choice, stored as park id 0.
    ///
    /// <para>Resolved when work is planned rather than when it is picked, so moving the star in
    /// Indy Parks moves the planning with it. Pinning the id at the moment of choosing would make
    /// the two silently disagree the first time the default changed.</para>
    /// </summary>
    public static readonly string DefaultParkLabel = WorklistText.ParkDefault;

    private ParkOption? _selectedPark;
    public ParkOption? SelectedPark
    {
        get => _selectedPark;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedPark, value);
            if (value is not null && !_loading) _ = ApplyParkAsync(value.Id);
        }
    }

    private async Task ApplyParkAsync(int parkId)
    {
        await _settings.SetIndustryParkAsync(parkId);
        await LoadAsync();
        if (IndustryChanged is not null) await IndustryChanged();
    }

    /// <summary>
    /// Rebuilds the park dropdown alone, for when Indy Parks adds, deletes, renames or stars a
    /// park, and re-plans only if the park the worklist plans against has moved.
    ///
    /// <para>â ï¸ A chosen park that was deleted goes back to &lt;Default&gt; in the setting, not
    /// only on screen. <see cref="WorklistSettings.ResolveParkIdAsync"/> returns any positive id
    /// as given, so the worklist would otherwise go on planning against a park that no longer
    /// exists while the dropdown read &lt;Default&gt;.</para>
    /// </summary>
    public async Task ReloadParksAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var parks = await db.IndyParks.AsNoTracking().OrderBy(p => p.Name).ToListAsync();

            var chosen = _settings.IndustryParkId;
            if (chosen > 0 && parks.All(p => p.Id != chosen))
            {
                await _settings.SetIndustryParkAsync(0);
                chosen = 0;
            }

            // What the worklist actually plans against: the chosen park, or the starred one for
            // <Default>. It moves when the chosen park is deleted, and when the star is passed on.
            var planned = chosen > 0 ? chosen : parks.FirstOrDefault(p => p.IsDefault)?.Id ?? 0;
            var moved   = planned != _plannedParkId;
            _plannedParkId = planned;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Held for the rebuild, as LoadAsync does: the dropdown settling on its new items
                // must not read as the user picking a park, which would re-plan the worklist.
                _loading = true;
                try
                {
                    Parks.Clear();
                    Parks.Add(new ParkOption { Id = 0, Name = DefaultParkLabel });
                    foreach (var p in parks) Parks.Add(new ParkOption { Id = p.Id, Name = p.Name });
                    _selectedPark = Parks.FirstOrDefault(p => p.Id == _settings.IndustryParkId) ?? Parks[0];
                    this.RaisePropertyChanged(nameof(SelectedPark));
                }
                finally { _loading = false; }
            });

            if (moved && IndustryChanged is not null) await IndustryChanged();
        }
        catch (Exception ex)
        {
            _errorLogger.Log(nameof(WorklistIndustryViewModel), nameof(ReloadParksAsync), ex);
        }
    }

    /// <summary>
    /// Structures in the chosen park with no real location behind them.
    ///
    /// Worth its own warning rather than a silent gap: an unlinked structure models rigs but
    /// points nowhere, so materials sitting in the real facility cannot be counted. Jobs there
    /// would read as blocked for want of materials that are actually present.
    /// </summary>
    private string _parkWarning = "";
    public string ParkWarning { get => _parkWarning; private set => this.RaiseAndSetIfChanged(ref _parkWarning, value); }
    public bool HasParkWarning => ParkWarning.Length > 0;

    /// <summary>Which park <see cref="DefaultParkLabel"/> resolves to, blank when a park is named
    /// outright. The dropdown reads "&lt;Default&gt;" and nothing else would say what that is.</summary>
    private string _parkResolvedText = "";
    public string ParkResolvedText { get => _parkResolvedText; private set => this.RaiseAndSetIfChanged(ref _parkResolvedText, value); }

    // ââ Where industry buys âââââââââââââââââââââââââââââââââââââââââââââââââââ

    /// <summary>Stations for the buy-location and extra-station boxes, listed in the order of the
    /// names shown, which the boxes show; each result keeps the English that is saved.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> LocationPopulator =>
        async (text, ct) =>
            (await _corpActivity.SearchSdeStationsAsync(text ?? "", ct))
                .OrderBy(h => h.DisplayName, StringComparer.CurrentCulture).Cast<object>().ToList();

    private object? _selectedBuyLocation;
    public object? SelectedBuyLocation
    {
        get => _selectedBuyLocation;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedBuyLocation, value);
            if (_loading || value is not SdeStationResult s) return;
            _ = Fire(async () =>
            {
                await _settings.SetIndustryBuyLocationAsync(s.StationId, s.Name);
                await LoadAsync();
                if (IndustryChanged is not null) await IndustryChanged();
            }, "SetBuyLocation");
        }
    }

    private string _buyLocationText = "";
    public string BuyLocationText { get => _buyLocationText; set => this.RaiseAndSetIfChanged(ref _buyLocationText, value); }

    /// <summary>
    /// Says when buying cannot be routed. Shortfalls are still found and still reported on the
    /// jobs they block; what is missing is somewhere to send the purchase, so the buy tasks
    /// would have no station and no character.
    /// </summary>
    private string _buyWarning = "";
    public string BuyWarning { get => _buyWarning; private set => this.RaiseAndSetIfChanged(ref _buyWarning, value); }
    public bool HasBuyWarning => BuyWarning.Length > 0;

    // ââ How far to look for materials âââââââââââââââââââââââââââââââââââââââââ

    /// <summary>Buy minerals, ice products and gas as ore, ice or compressed gas when cheaper.</summary>
    private bool _buyRefined = true;
    public bool BuyRefined
    {
        get => _buyRefined;
        set
        {
            this.RaiseAndSetIfChanged(ref _buyRefined, value);
            if (_loading) return;
            _ = Fire(async () =>
            {
                await _settings.SetBuyRefinedAsync(value);
                if (IndustryChanged is not null) await IndustryChanged();
            }, "SetBuyRefined");
        }
    }

    /// <summary>ISK per m³ hauled from the buy location. Text, so a half-typed value is not
    /// saved. ⚠️ Blank is not 0: blank always buys compressed, a number compares routes.</summary>
    private string _buyHaulIskPerM3 = "";
    public string BuyHaulIskPerM3
    {
        get => _buyHaulIskPerM3;
        set
        {
            this.RaiseAndSetIfChanged(ref _buyHaulIskPerM3, value);
            if (_loading) return;
            double? isk = null;
            if (value.Trim().Length > 0)
            {
                if (NonNegative(value, 0) is not { } typed) return;   // mid-edit garbage
                isk = typed;
            }
            _ = Fire(async () =>
            {
                await _settings.SetBuyHaulIskPerM3Async(isk);
                if (IndustryChanged is not null) await IndustryChanged();
            }, "SetBuyHaulIskPerM3");
        }
    }

    /// <summary>Share of their market value leftover refine outputs count for, 0–100; blank
    /// means the default.</summary>
    private string _leftoverValuePercent = "50";
    public string LeftoverValuePercent
    {
        get => _leftoverValuePercent;
        set
        {
            this.RaiseAndSetIfChanged(ref _leftoverValuePercent, value);
            if (_loading || NonNegative(value, WorklistSettings.DefaultLeftoverValuePct) is not { } pct || pct > 100) return;
            _ = Fire(async () =>
            {
                await _settings.SetLeftoverValuePercentAsync(pct);
                if (IndustryChanged is not null) await IndustryChanged();
            }, "SetLeftoverValuePercent");
        }
    }

    /// <summary>A typed number, or the fallback when blank; null while it is mid-edit garbage.</summary>
    private static double? NonNegative(string text, double blank)
    {
        text = text.Trim();
        if (text.Length == 0) return blank;
        return double.TryParse(text, System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;
    }

    private bool _includeNonPersonalCorps;
    public bool IncludeNonPersonalCorps
    {
        get => _includeNonPersonalCorps;
        set
        {
            this.RaiseAndSetIfChanged(ref _includeNonPersonalCorps, value);
            if (_loading) return;
            _ = Fire(async () =>
            {
                await _settings.SetIncludeNonPersonalCorpsAsync(value);
                if (IndustryChanged is not null) await IndustryChanged();
            }, "SetIncludeNonPersonalCorps");
        }
    }

    /// <summary>How far to look for materials. The value is what the setting saves and the
    /// planner reads; the label is what the combo shows.</summary>
    public IReadOnlyList<Choice<string>> Scopes { get; } =
    [
        new("Everywhere", WorklistText.ScopeEverywhere),
        new("Region",     WorklistText.ScopeRegion),
        new("System",     WorklistText.ScopeSystem),
    ];

    private string _selectedScope = "Everywhere";
    public Choice<string> SelectedScope
    {
        get => Scopes.FirstOrDefault(s => s.Value == _selectedScope) ?? Scopes[0];
        set
        {
            // A detaching ComboBox sets null; that is not a choice.
            if (value is null) { this.RaisePropertyChanged(); return; }
            _selectedScope = value.Value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(NeedsScopePlace));
            if (_loading) return;

            // Everywhere needs no place, so it can save immediately. The other two are only
            // half-specified until one is picked, and saving a region scope with no region would
            // silently mean "nowhere" â every material would read as unowned and every job would
            // raise a purchase.
            if (value.Value == "Everywhere")
                _ = Fire(async () =>
                {
                    await _settings.SetIndustryScopeAsync("Everywhere", null, "");
                    await LoadAsync();
                    if (IndustryChanged is not null) await IndustryChanged();
                }, "SetScope");
        }
    }

    public bool NeedsScopePlace => _selectedScope != "Everywhere";

    /// <summary>Regions or systems for the scope box, named in the interface language and listed in
    /// that name's order. The English travels with each, since that is what is saved.</summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> ScopePlacePopulator =>
        async (text, ct) => (_selectedScope == "System"
                ? (await _corpActivity.SearchSdeSystemsAsync(text ?? "", ct))
                    .Select(s => new ScopePlaceOption(s.SystemId, s.Name, SdeNames.SolarSystem(s.SystemId, s.Name), s.RegionLabel))
                : (await _corpActivity.SearchSdeRegionsAsync(text ?? "", ct))
                    .Select(r => new ScopePlaceOption(r.RegionId, r.Name, SdeNames.Region(r.RegionId, r.Name))))
            .OrderBy(o => o.Shown, StringComparer.CurrentCulture)
            .Cast<object>().ToList();

    private object? _selectedScopePlace;
    public object? SelectedScopePlace
    {
        get => _selectedScopePlace;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedScopePlace, value);
            if (_loading) return;

            // â ï¸ The English name is saved, never the shown one: the worklist reads it back.
            (long Id, string Name)? place = value is ScopePlaceOption o ? (o.Id, o.Name) : null;
            if (place is not { } p) return;

            _ = Fire(async () =>
            {
                await _settings.SetIndustryScopeAsync(_selectedScope, p.Id, p.Name);
                await LoadAsync();
                if (IndustryChanged is not null) await IndustryChanged();
            }, "SetScope");
        }
    }

    private string _scopePlaceText = "";
    public string ScopePlaceText { get => _scopePlaceText; set => this.RaiseAndSetIfChanged(ref _scopePlaceText, value); }

    // ââ Extra stations in scope âââââââââââââââââââââââââââââââââââââââââââââââ

    public ObservableCollection<ScopeStationRow> ScopeStations { get; } = [];

    private object? _selectedExtraStation;
    public object? SelectedExtraStation { get => _selectedExtraStation; set => this.RaiseAndSetIfChanged(ref _selectedExtraStation, value); }

    private string _extraStationText = "";
    public string ExtraStationText { get => _extraStationText; set => this.RaiseAndSetIfChanged(ref _extraStationText, value); }

    private async Task AddScopeStationAsync()
    {
        if (SelectedExtraStation is not SdeStationResult s)
        {
            Status = WorklistText.PickScopeStation;
            return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        if (!await db.WorklistIndyScopeStations.AnyAsync(x => x.LocationId == s.StationId))
        {
            db.WorklistIndyScopeStations.Add(new WorklistIndyScopeStation
            {
                LocationId = s.StationId, LocationName = s.Name,
            });
            await db.SaveChangesAsync();
        }

        SelectedExtraStation = null;
        ExtraStationText     = "";
        await LoadAsync();
        if (IndustryChanged is not null) await IndustryChanged();
    }

    // ââ Job length ââââââââââââââââââââââââââââââââââââââââââââââââââââââââââââ
    //
    // Held as text rather than a number so a half-typed value does not momentarily read as zero
    // and turn the cap off. Nothing is saved until the field loses focus or the value parses,
    // and blank means "no limit" as plainly as it looks.

    private string _maxJobDaysMfg = "";
    public string MaxJobDaysMfg
    {
        get => _maxJobDaysMfg;
        set { this.RaiseAndSetIfChanged(ref _maxJobDaysMfg, value); Save(WorklistSettings.MaxJobDaysMfgKey, value); }
    }

    private string _maxJobDaysRxn = "";
    public string MaxJobDaysRxn
    {
        get => _maxJobDaysRxn;
        set { this.RaiseAndSetIfChanged(ref _maxJobDaysRxn, value); Save(WorklistSettings.MaxJobDaysRxnKey, value); }
    }

    /// <summary>
    /// Copying and invention.
    ///
    /// <para>Apart from the other two because an invention batch behaves differently from a build:
    /// a long build still delivers its first fifth on day two if it is split, while an invention
    /// job yields nothing at all until it ends. A single attempt on a capital blueprint runs about
    /// eight days before rig bonuses, so a limit inherited from manufacturing would force one
    /// attempt per job and spend a science slot on each.</para>
    /// </summary>
    private string _maxJobDaysSci = "";
    public string MaxJobDaysSci
    {
        get => _maxJobDaysSci;
        set { this.RaiseAndSetIfChanged(ref _maxJobDaysSci, value); Save(WorklistSettings.MaxJobDaysSciKey, value); }
    }

    /// <summary>
    /// Hours a busy blueprint may take to free and still have its job's materials held. Text, like
    /// the job lengths, so a half-typed value is not saved; "0" turns it off, blank means the
    /// default.
    /// </summary>
    private string _holdForBusyPrintHours = "";
    public string HoldForBusyPrintHours
    {
        get => _holdForBusyPrintHours;
        set
        {
            this.RaiseAndSetIfChanged(ref _holdForBusyPrintHours, value);
            if (_loading) return;
            var text = value.Trim();
            double hours;
            if (text.Length == 0) hours = 24;
            else if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                                      System.Globalization.CultureInfo.InvariantCulture, out hours) || hours < 0)
                return;   // mid-edit garbage: leave the stored value alone
            _ = Fire(async () =>
            {
                await _settings.SetHoldForBusyPrintHoursAsync(hours);
                if (IndustryChanged is not null) await IndustryChanged();
            }, "SetHoldForBusyPrintHours");
        }
    }

    private void Save(string key, string raw)
    {
        if (_loading) return;
        var text = raw.Trim();
        var days = text.Length == 0 ? 0.0
                 : double.TryParse(text, System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0
                     ? d : -1.0;
        if (days < 0) return;   // mid-edit garbage: leave the stored value alone

        _ = Fire(async () =>
        {
            await _settings.SetMaxJobDaysAsync(key, days);
            if (IndustryChanged is not null) await IndustryChanged();
        }, "SetMaxJobDays");
    }

    /// <summary>
    /// Runs work started from a property setter. Nothing awaits these, so an escaping exception
    /// would land unhandled on the thread pool and take the client down â a poor trade for a
    /// save that lost a race with another writer.
    /// </summary>
    private Task Fire(Func<Task> work, string context) => Task.Run(async () =>
    {
        try { await work(); }
        catch (Exception ex) { _errorLogger.Log(nameof(WorklistIndustryViewModel), context, ex); }
    });

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    private bool _loading;

    /// <summary>The park the last load planned against: the chosen one, or the starred one for
    /// &lt;Default&gt;. Compared when Indy Parks reports a change, to tell whether the plan moved.</summary>
    private int _plannedParkId;

    public async Task LoadAsync()
    {
        _loading = true;
        try
        {
            // Before anything is read, so a character authorised since the last build is in the
            // grid rather than missing until the next worklist refresh.
            await _assignment.EnrolMissingAsync();

            await using var db = await _dbFactory.CreateDbContextAsync();

            var parks = await db.IndyParks.AsNoTracking().OrderBy(p => p.Name).ToListAsync();

            // Two ids, deliberately. The dropdown shows what was *chosen* â <Default> stays
            // selected as <Default> â while every warning below describes the park actually
            // planned against.
            var chosenParkId = _settings.IndustryParkId;
            var parkId       = await WorklistSettings.ResolveParkIdAsync(db, chosenParkId);
            _plannedParkId   = parkId;
            var defaultName  = chosenParkId > 0
                ? ""
                : parks.FirstOrDefault(p => p.Id == parkId)?.Name ?? "";

            var unlinked = parkId > 0
                ? await db.IndyStructures.AsNoTracking()
                    .Where(s => s.ParkId == parkId && s.RealStructureId == null)
                    .Select(s => s.DisplayName)
                    .ToListAsync()
                : [];

            var linkedCount = parkId > 0
                ? await db.IndyStructures.CountAsync(s => s.ParkId == parkId && s.RealStructureId != null)
                : 0;

            var buyLocId = _settings.IndustryBuyLocationId;
            var buyAlt   = buyLocId > 0
                ? (await _marketAlts.GetByLocationAsync()).GetValueOrDefault(buyLocId)
                : null;

            var extraStations = await db.WorklistIndyScopeStations.AsNoTracking().ToListAsync();

            // Slot figures come from the assignment service so the tab and the generator can
            // never disagree about how many slots a character has free.
            var candidates = await _assignment.LoadCandidatesAsync();

            // The scope box names its region or system in the interface language, as the buy box
            // and the extra stations name theirs, and this runs at start: wait for the names once
            // rather than fill them in English.
            await SdeNames.EnsureLoadedAsync();

            // Named and ordered as the screen names them. What is saved keeps the English, and a
            // chip is removed by its id.
            var scopeStations = extraStations
                .Select(s => new ScopeStationRow(s.Id, SdeNames.Location(s.LocationId, s.LocationName)))
                .OrderBy(s => s.LocationName, StringComparer.CurrentCulture)
                .ToList();

            var rows = candidates
                .OrderBy(c => c.Config.CharacterName)
                .Select(c => new IndyCharRow(
                    c.Config,
                    string.Format(WorklistText.SlotsFreeOfTotal,
                        c.FreeSlots[IndustryPool.Manufacturing], c.Capacity[IndustryPool.Manufacturing],
                        c.FreeSlots[IndustryPool.Reaction],      c.Capacity[IndustryPool.Reaction],
                        c.FreeSlots[IndustryPool.Science],       c.Capacity[IndustryPool.Science]),
                    SaveCharAsync))
                .ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Chars.Clear();
                foreach (var r in rows) Chars.Add(r);

                Parks.Clear();
                // Id 0 is the sentinel: follow whichever park carries the star, resolved each
                // time work is planned rather than pinned here.
                Parks.Add(new ParkOption { Id = 0, Name = DefaultParkLabel });
                foreach (var p in parks) Parks.Add(new ParkOption { Id = p.Id, Name = p.Name });
                _selectedPark = Parks.FirstOrDefault(p => p.Id == chosenParkId) ?? Parks[0];
                this.RaisePropertyChanged(nameof(SelectedPark));

                // Blank rather than "0" for no limit: an empty box reads as unset, where a zero
                // reads as a cap of nothing.
                _maxJobDaysMfg = Text(_settings.MaxJobDaysManufacturing);
                _maxJobDaysRxn = Text(_settings.MaxJobDaysReaction);
                _maxJobDaysSci = Text(_settings.MaxJobDaysScience);
                this.RaisePropertyChanged(nameof(MaxJobDaysMfg));
                this.RaisePropertyChanged(nameof(MaxJobDaysRxn));
                this.RaisePropertyChanged(nameof(MaxJobDaysSci));
                _holdForBusyPrintHours = _settings.HoldForBusyPrintHours.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                this.RaisePropertyChanged(nameof(HoldForBusyPrintHours));

                // Shown in the interface language; the setting keeps the English. Nothing reads
                // the box's text back â a pick saves the result's English.
                _buyLocationText = SdeNames.Location(buyLocId, _settings.IndustryBuyLocationName);
                this.RaisePropertyChanged(nameof(BuyLocationText));

                _includeNonPersonalCorps = _settings.IncludeNonPersonalCorps;
                this.RaisePropertyChanged(nameof(IncludeNonPersonalCorps));

                _buyRefined = _settings.BuyRefined;
                this.RaisePropertyChanged(nameof(BuyRefined));
                _buyHaulIskPerM3 = _settings.BuyHaulIskPerM3?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "";
                this.RaisePropertyChanged(nameof(BuyHaulIskPerM3));
                _leftoverValuePercent = _settings.LeftoverValuePercent.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                this.RaisePropertyChanged(nameof(LeftoverValuePercent));

                _selectedScope  = _settings.IndustryScope;
                // Shown in the interface language; the setting keeps the English.
                _scopePlaceText = InvLevelService.ScopePlaceName(
                    _settings.IndustryScope, _settings.IndustryScopeId, _settings.IndustryScopeName);
                this.RaisePropertyChanged(nameof(SelectedScope));
                this.RaisePropertyChanged(nameof(NeedsScopePlace));
                this.RaisePropertyChanged(nameof(ScopePlaceText));

                ScopeStations.Clear();
                foreach (var s in scopeStations) ScopeStations.Add(s);

                BuyWarning = buyLocId <= 0
                    ? WorklistText.BuyNoLocation
                    : buyAlt is null
                        ? string.Format(WorklistText.BuyNoAlt, SdeNames.Location(buyLocId, _settings.IndustryBuyLocationName))
                        : "";
                this.RaisePropertyChanged(nameof(HasBuyWarning));

                ParkWarning = parkId <= 0
                    ? string.Format(WorklistText.ParkNoDefault, DefaultParkLabel)
                    : unlinked.Count > 0
                        ? string.Format(WorklistText.ParkUnlinked, unlinked.Count, UnlinkedNames(unlinked))
                        : linkedCount == 0
                            ? WorklistText.ParkNoStructures
                            : "";
                this.RaisePropertyChanged(nameof(HasParkWarning));

                // Which park <Default> currently points at. Shown because the dropdown says
                // "<Default>" and nothing else on screen would say what that resolved to.
                ParkResolvedText = defaultName.Length > 0 ? $"â {defaultName}" : "";
            });
        }
        catch (Exception ex)
        {
            // â ï¸ Every field on this tab is assigned at the end of the try above, so anything that
            // throws part-way leaves the whole tab blank â park, job lengths, asset scope and the
            // character grid all at once, with no clue why. That happened. Say so instead.
            _errorLogger.Log(nameof(WorklistIndustryViewModel), nameof(LoadAsync), ex);
            Status = string.Format(WorklistText.IndustryLoadFailed, ex.Message);
        }
        finally { _loading = false; }
    }

    private static string Text(double days) =>
        days > 0 ? days.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>The first few unlinked structures, for the park warning's parentheses.</summary>
    private static string UnlinkedNames(List<string> unlinked) =>
        string.Join(CommonText.ListSeparator, unlinked.Take(3)) + (unlinked.Count > 3 ? CommonText.ListSeparator + "â¦" : "");

    /// <summary>
    /// Writes one character's activity switches back.
    ///
    /// <para>No reload afterwards. Rebuilding the grid would re-query every character's slots and
    /// replace the row under the cursor mid-click; the worklist behind the tab is refreshed
    /// instead, which is the part that actually changes.</para>
    /// </summary>
    private async Task SaveCharAsync(IndyCharRow row)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            // â ï¸ Every box on this grid must be listed here. ExecuteUpdate writes exactly the
            // properties named and nothing else, so a new column added to the row above and left
            // out below saves silently and reverts on the next load â which is what the Skill
            // queue box did on the day it was added.
            await db.WorklistIndyChars
                .Where(x => x.Id == row.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Manufacturing, row.Config.Manufacturing)
                    .SetProperty(x => x.Reactions,     row.Config.Reactions)
                    .SetProperty(x => x.Science,       row.Config.Science)
                    .SetProperty(x => x.SkillQueue,    row.Config.SkillQueue)
                    .SetProperty(x => x.PlanetaryIndustry, row.Config.PlanetaryIndustry));

            if (IndustryChanged is not null) await IndustryChanged();
        }
        catch (Exception ex)
        {
            // The grid has no status line of its own â the box the user just clicked is the
            // feedback. A failed save is a real fault, so it goes to the error log rather than
            // being swallowed to keep the panel quiet.
            _errorLogger.Log(nameof(WorklistIndustryViewModel), nameof(SaveCharAsync), ex);
        }
    }

}
