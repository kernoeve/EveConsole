using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Reactive;
using Avalonia.Threading;
using EveConsole.Localization;
using EveConsole.Data;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Services;
using EveConsole.Services.Jabber;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using Avalonia.Media;
using EveConsole.Alarms;
using EveConsole.Api;

namespace EveConsole.ViewModels;

public record TokenOption(long Id, string OwnerType, string DisplayName);

/// <summary>
/// One of the status bar's labels: a background process's name, what it is doing in a few words,
/// and the tab of the Background Processes tool that says more. "ESI Calls: 3 active, 12 queued".
/// </summary>
public sealed class StatusBarItem(string name, string tab) : ReactiveObject
{
    public string Name { get; } = name;
    public string Tab  { get; } = tab;

    private string _text = BackgroundStatus.Idle.Text;
    public string Text
    {
        get => _text;
        private set { this.RaiseAndSetIfChanged(ref _text, value); this.RaisePropertyChanged(nameof(Label)); }
    }

    private bool _running;
    /// <summary>Busy right now: what colours the label.</summary>
    public bool Running { get => _running; private set => this.RaiseAndSetIfChanged(ref _running, value); }

    public string Label => string.Format(DataText.StatusBarLabel, Name, Text);

    public void Set(BackgroundStatus.Line line) { Text = line.Text; Running = line.Running; }

    private string _warning = "";
    /// <summary>Something beside the line the user has to act on, in red — "2 bad tokens" — or "" for nothing.</summary>
    public string Warning
    {
        get => _warning;
        set { this.RaiseAndSetIfChanged(ref _warning, value); this.RaisePropertyChanged(nameof(HasWarning)); }
    }
    public bool HasWarning => _warning.Length > 0;
}

// Live per-region row for the price-history sweep monitor.
public class HistoryRegionRowVm : ReactiveObject
{
    private readonly string _englishName;

    public int    RegionId   { get; }

    /// <summary>Display only, in the interface language, looked up as it is drawn: the row is kept
    /// for as long as the region is swept, and is often made before the names have loaded.</summary>
    public string RegionName => SdeNames.Region(RegionId, _englishName);

    public HistoryRegionRowVm(int regionId, string name) { RegionId = regionId; _englishName = name; }

    /// <summary>Draws the name again, once names in the interface language have (re)loaded.</summary>
    public void NamesChanged() => this.RaisePropertyChanged(nameof(RegionName));

    private int _refreshed;
    public int Refreshed
    {
        get => _refreshed;
        set { this.RaiseAndSetIfChanged(ref _refreshed, value); RaiseDerived(); }
    }

    private int _queue;
    public int Queue
    {
        get => _queue;
        set { this.RaiseAndSetIfChanged(ref _queue, value); RaiseDerived(); }
    }

    private void RaiseDerived()
    {
        this.RaisePropertyChanged(nameof(Total));
        this.RaisePropertyChanged(nameof(CountsText));
        this.RaisePropertyChanged(nameof(StatusText));
        this.RaisePropertyChanged(nameof(StatusColor));
    }

    public int    Total      => Refreshed + Queue;
    public string CountsText => $"{Refreshed:N0} / {Total:N0}";

    // Current = fully refreshed; Filling = partial; Empty = nothing fresh yet.
    public string StatusText => Total == 0 ? DataText.HistoryNoTrackedItems
                              : Queue == 0 ? DataText.HistoryCurrent
                              : Refreshed == 0 ? DataText.HistoryEmpty
                              : DataText.HistoryFilling;

    public IBrush StatusColor => Total == 0 ? Palette.TextDim
                               : Queue == 0 ? Palette.Good
                               : Refreshed == 0 ? Palette.Bad
                               : Palette.Accent;
}

public class ScheduleRowVm
{
    public string         DisplayName  { get; init; } = "";
    public string         Endpoint     { get; init; } = "";
    public DateTimeOffset? LastCalledAt { get; init; }
    public DateTimeOffset? NextCallAt   { get; init; }

    public string LastCalledText => LastCalledAt.HasValue
        ? LastCalledAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : DataText.TimeNever;

    public string NextCallText => NextCallAt.HasValue
        ? NextCallAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "—";

    public string TimeUntilText
    {
        get
        {
            if (!NextCallAt.HasValue) return "—";
            var remaining = NextCallAt.Value - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) return DataText.ScheduleDue;
            if (remaining.TotalHours >= 1)   return string.Format(DataText.DurationHoursMinutes, (int)remaining.TotalHours, remaining.Minutes);
            if (remaining.TotalMinutes >= 1) return string.Format(DataText.DurationMinutesSeconds, (int)remaining.TotalMinutes, remaining.Seconds);
            return string.Format(DataText.DurationSeconds, (int)remaining.TotalSeconds);
        }
    }
}

public class ApiActivityViewModel : ReactiveObject
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BackgroundStatusSampler _sampler;
    private readonly AlarmConditionRegistry  _conditions;
    private readonly EsiPollingService    _polling;
    private readonly JabberService        _jabber;
    private readonly EsiClient            _esi;
    private readonly TimerSettingsService _timerSettings;
    private readonly MarketHistoryService _history;
    private readonly ContractsService     _contracts;
    private readonly LpStoreService       _lpStore;

    private readonly ZkillboardSettings         _zkbSettings;
    private readonly ZkillboardPollingService    _zkbPolling;
    private readonly ZkillboardFirehoseService   _zkbFirehose;
    private readonly ZkillboardBackfillService   _zkbBackfill;
    private readonly ZkillboardPostService       _zkbPost;
    private readonly IntelService                _intel;
    private readonly MonitoringSettings          _monitoring;
    private readonly EntityNameBackfillService   _nameCache;
    private readonly AlarmService                _alarms;
    private readonly OrderFulfilmentService      _orderFulfilment;

    public ObservableCollection<ActivityEntry>       Entries        { get; }
    public ObservableCollection<InFlightCall>        InFlight       { get; }

    // ── Filters over the log ───────────────────────────────────────────────────
    //
    // A character and an endpoint, each a dropdown of every value the log currently holds,
    // "All" first. The list shows the entries that pass both. Unfiltered, the window binds the
    // log's own collection; filtered, a copy kept in step entry by entry, because the log inserts
    // at the front in bursts and trims from the back.

    // The value of an entry is the name or endpoint as the log holds it; "All" has the empty value,
    // which none of those can be (Offer passes an empty one by), and a label of its own.
    private const string AllValue = "";
    private static readonly Choice<string> AllOption = new(AllValue, DataText.FilterAll);

    public ObservableCollection<Choice<string>> CharacterOptions { get; } = [AllOption];
    public ObservableCollection<Choice<string>> EndpointOptions  { get; } = [AllOption];

    private string _characterFilter = AllValue;
    public Choice<string> CharacterFilter
    {
        get => CharacterOptions.FirstOrDefault(o => o.Value == _characterFilter) ?? AllOption;
        set
        {
            if (value is null || value.Value == _characterFilter) return;
            _characterFilter = value.Value;
            this.RaisePropertyChanged();
            Refilter();
        }
    }

    private string _endpointFilter = AllValue;
    public Choice<string> EndpointFilter
    {
        get => EndpointOptions.FirstOrDefault(o => o.Value == _endpointFilter) ?? AllOption;
        set
        {
            if (value is null || value.Value == _endpointFilter) return;
            _endpointFilter = value.Value;
            this.RaisePropertyChanged();
            Refilter();
        }
    }

    private ObservableCollection<ActivityEntry> _visible = null!;
    /// <summary>What the list shows: the log itself, or the entries that pass the filters.</summary>
    public ObservableCollection<ActivityEntry> VisibleEntries
    {
        get => _visible;
        private set => this.RaiseAndSetIfChanged(ref _visible, value);
    }

    public bool LogFiltered => _characterFilter != AllValue || _endpointFilter != AllValue;

    private string _countText = "";
    public string CountText { get => _countText; private set => this.RaiseAndSetIfChanged(ref _countText, value); }

    public ReactiveCommand<Unit, Unit> ClearLogFiltersCommand { get; }

    private bool Passes(ActivityEntry e)
        => (_characterFilter == AllValue || e.OwnerName == _characterFilter)
        && (_endpointFilter  == AllValue || e.Endpoint  == _endpointFilter);

    private void Refilter()
    {
        VisibleEntries = LogFiltered ? new ObservableCollection<ActivityEntry>(Entries.Where(Passes)) : Entries;
        this.RaisePropertyChanged(nameof(LogFiltered));
        UpdateCountText();
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (ActivityEntry entry in e.NewItems) Offer(entry);

        if (LogFiltered)
            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add when e.NewStartingIndex == 0 && e.NewItems is { Count: 1 }:
                {
                    var added = (ActivityEntry)e.NewItems[0]!;
                    if (Passes(added)) _visible.Insert(0, added);
                    break;
                }
                case NotifyCollectionChangedAction.Remove when e.OldItems is { Count: 1 }:
                {
                    // Trimming takes the oldest, which is the filtered list's last when it is there at all.
                    var gone = (ActivityEntry)e.OldItems[0]!;
                    if (_visible.Count > 0 && ReferenceEquals(_visible[^1], gone)) _visible.RemoveAt(_visible.Count - 1);
                    else _visible.Remove(gone);
                    break;
                }
                default:
                    Refilter();
                    return;
            }
        UpdateCountText();
    }

    /// <summary>A name or endpoint seen for the first time joins its dropdown, in order after "All".
    /// ⚠️ A name only if it is one of ours — see <see cref="_ours"/>.</summary>
    private void Offer(ActivityEntry entry)
    {
        if (_ours.Contains(entry.OwnerName)) Offer(CharacterOptions, entry.OwnerName);
        Offer(EndpointOptions, entry.Endpoint);
    }

    /// <summary>
    /// The user's own characters and corporations, by name — the only names the Entity filter
    /// offers.
    ///
    /// <para>⚠️ A log line carries only a name, and calls made on behalf of a region or a system
    /// (market history, public contracts) log under that region's or system's name. Offering every
    /// name seen let the list, which starts as the user's own characters and corporations, fill up
    /// with regions and systems as those calls ran. They still show in the log; they just do not
    /// crowd the filter.</para>
    /// </summary>
    private HashSet<string> _ours = new(StringComparer.Ordinal);

    /// <summary>Reads who is ours, then brings the filter's list in line with it — in place, so the
    /// chosen entry stays chosen. Again whenever a character or corporation is added or removed.</summary>
    private async Task LoadOursAsync()
    {
        try
        {
            var names = await Task.Run(async () =>
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var chars = await db.Characters.AsNoTracking().Select(c => c.Name).ToListAsync();
                var corps = await db.Corporations.AsNoTracking().Select(c => c.Name).ToListAsync();
                return chars.Concat(corps).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
            });

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _ours = names;
                var wanted = Entries.Select(e => e.OwnerName).Where(_ours.Contains).Distinct()
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .Select(n => new Choice<string>(n, n))
                    .Prepend(AllOption).ToList();
                ListSync.Sync(CharacterOptions, wanted, o => o.Value);
                if (!CharacterOptions.Any(o => o.Value == _characterFilter)) CharacterFilter = AllOption;
            });
        }
        catch { /* the filter keeps what it had; the log itself is unaffected */ }
    }

    private static void Offer(ObservableCollection<Choice<string>> options, string value)
    {
        if (string.IsNullOrEmpty(value) || options.Any(o => o.Value == value)) return;
        var at = 1;
        while (at < options.Count && string.Compare(options[at].Value, value, StringComparison.OrdinalIgnoreCase) < 0) at++;
        options.Insert(at, new Choice<string>(value, value));
    }

    private void UpdateCountText()
        => CountText = LogFiltered
            ? string.Format(DataText.LogCountFiltered, _visible.Count, Entries.Count)
            : Plurals.Format(DataText.ResourceManager, nameof(DataText.LogCountOther), Entries.Count);
    public ObservableCollection<TokenOption>         TokenOptions   { get; } = [];
    public ObservableCollection<ScheduleRowVm>       Schedule       { get; } = [];
    public ObservableCollection<ScheduleRowVm>       MarketSchedule { get; } = [];
    public ObservableCollection<HistoryRegionRowVm>  HistoryRegions { get; } = [];

    private string _historyState = "";
    public string HistoryState
    {
        get => _historyState;
        private set => this.RaiseAndSetIfChanged(ref _historyState, value);
    }

    // ── Contract-items monitor ──────────────────────────────────────────────────
    private string _contractsState = "";
    public string ContractsState { get => _contractsState; private set => this.RaiseAndSetIfChanged(ref _contractsState, value); }

    private string _contractsPublicText = "—";
    public string ContractsPublicText { get => _contractsPublicText; private set => this.RaiseAndSetIfChanged(ref _contractsPublicText, value); }

    private string _contractsOwnedText = "—";
    public string ContractsOwnedText { get => _contractsOwnedText; private set => this.RaiseAndSetIfChanged(ref _contractsOwnedText, value); }

    private string _contractsDeferredText = "—";
    public string ContractsDeferredText { get => _contractsDeferredText; private set => this.RaiseAndSetIfChanged(ref _contractsDeferredText, value); }

    private bool _hasNoInFlight = true;
    public bool HasNoInFlight
    {
        get => _hasNoInFlight;
        private set => this.RaiseAndSetIfChanged(ref _hasNoInFlight, value);
    }

    private TokenOption? _selectedToken;
    public TokenOption? SelectedToken
    {
        get => _selectedToken;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedToken, value);
            if (value != null)
                _ = LoadScheduleAsync(value);
        }
    }

    // ── Loops that may be running in a different client ───────────────────────

    private readonly WorkerActivityService _activity;
    private readonly WorkerLease           _lease;

    /// <summary>
    /// What a leader-only loop is doing: this process's own value while it holds the lease, and
    /// otherwise whatever the client that does hold it has published.
    ///
    /// <para>⚠️ Keyed on the lease, not on whether a board row happens to exist. On a client that
    /// is not the worker these services are stopped, so the local value is not merely stale — it
    /// is the state of a loop that is not running, which reads as "Idle" and is indistinguishable
    /// from one that has broken.</para>
    /// </summary>
    private string Relay(string key, Func<string> local)
    {
        if (_lease.IsHolder) return local();

        return _activity.Get(key)?.Status is { Length: > 0 } status
            ? status
            : DataText.RelayNothingReported;
    }

    private bool RelayRunning(string key, Func<bool> local)
        => _lease.IsHolder ? local() : _activity.Get(key)?.Running ?? false;

    private int RelayCount(string key, Func<int> local)
        => _lease.IsHolder ? local() : _activity.Get(key)?.Count ?? 0;

    private DateTimeOffset? RelayTime(string key, Func<DateTimeOffset?> local, bool next)
    {
        if (_lease.IsHolder) return local();

        var row = _activity.Get(key);
        return next ? row?.NextRunUtc : row?.LastRunUtc;
    }

    /// <summary>The ESI limits tab: the error budget, the rate-limit groups, errors by route and
    /// the governor, from EsiBudget.Shared. Refreshed on the view's tick.</summary>
    public EsiLimitsViewModel Limits { get; } = new();

    public ApiActivityViewModel(
        ApiActivityLog        log,
        IServiceScopeFactory  scopeFactory,
        BackgroundStatusSampler sampler,
        AlarmConditionRegistry  conditions,
        EsiPollingService     polling,
        EsiClient             esi,
        TimerSettingsService  timerSettings,
        MarketHistoryService  history,
        ContractsService      contracts,
        WorkerActivityService activity,
        WorkerLease           lease,
        ZkillboardSettings        zkbSettings,
        ZkillboardPollingService  zkbPolling,
        ZkillboardFirehoseService zkbFirehose,
        ZkillboardBackfillService zkbBackfill,
        ZkillboardPostService     zkbPost,
        IntelService              intel,
        MonitoringSettings        monitoring,
        EntityNameBackfillService nameCache,
        AlarmService              alarms,
        OrderFulfilmentService    orderFulfilment,
        LpStoreService            lpStore,
        JabberService             jabber)
    {
        _jabber        = jabber;
        Entries        = log.Entries;
        InFlight       = log.InFlightCalls;
        _visible       = Entries;
        foreach (var entry in Entries) Offer(entry);
        Entries.CollectionChanged += OnEntriesChanged;
        // Who is ours, for the Entity filter: now, and again as characters come and go.
        OwnerList.Changed += () => _ = LoadOursAsync();
        ClearLogFiltersCommand = ReactiveCommand.Create(() => { CharacterFilter = AllOption; EndpointFilter = AllOption; });
        UpdateCountText();
        _scopeFactory  = scopeFactory;
        _ = LoadOursAsync();
        _sampler       = sampler;
        _conditions    = conditions;
        _polling       = polling;
        _esi           = esi;
        StatusBarItems  = [BarLpStore, BarKillmails, BarContractItems, BarPriceHistory, BarEsiCalls];
        KillmailStages  = [KillmailFetchRow, KillmailLiveRow, KillmailBackfillRow, KillmailPostRow];
        StructureSweeps = [StructureSweepRow, StructurePublicRow];
        ContractSources = [ContractPublicRow, ContractOwnedRow, ContractDeferredRow];
        _timerSettings = timerSettings;
        _history       = history;
        _contracts     = contracts;
        _lpStore       = lpStore;
        _zkbSettings   = zkbSettings;
        _zkbPolling    = zkbPolling;
        _zkbFirehose   = zkbFirehose;
        _zkbBackfill   = zkbBackfill;
        _zkbPost       = zkbPost;
        _intel         = intel;
        _monitoring    = monitoring;
        _nameCache     = nameCache;
        _alarms        = alarms;
        _orderFulfilment = orderFulfilment;
        _activity      = activity;
        _lease         = lease;

        // ⚠️ Pushed, not polled. The worker signals whenever one of its loops says something new,
        // so a window on a client that is not the worker keeps pace with one that is — about a
        // millisecond behind rather than however long a poll interval happened to be.
        activity.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            SyncStatusBar();
            SyncBackgroundProcesses();
            SyncHistorySweep();
        });

        // The price-history regions and the LP store's NPC corporations keep their rows, so names
        // in the interface language that load after a row was made — the first load, an SDE
        // import — are drawn again in place. Raised on a background thread.
        SdeNames.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            foreach (var r in HistoryRegions) r.NamesChanged();
            foreach (var r in LpStoreCorps)   r.NamesChanged();
        });

        // And read once, because a window opened after the last change has no signal coming: the
        // channel has no replay, which is exactly why the board is also a table.
        _ = activity.LoadAsync();

        // Fire-and-forget: the sweep reports its own progress through StructureSweepRunning and
        // the summary lines, so the command does not need to await it to keep the UI honest.
        RunStructureSweep = ReactiveCommand.Create(() =>
        {
            _ = _polling.Structures.ResolveAllAsync();
        });

        RunStructureSweep.ThrownExceptions.Subscribe(_ => { });

        InFlight.CollectionChanged += (_, _) => HasNoInFlight = InFlight.Count == 0;
    }

    // ── The status bar's lines ────────────────────────────────────────────────

    // ⚠️ The tab is found by its header, so it is named by the same resource the header is built
    // from — the English words would find nothing in any other language.
    public StatusBarItem BarEsiCalls      { get; } = new(DataText.BarEsiCalls,      DataText.TabEsiActivityLog);
    public StatusBarItem BarPriceHistory  { get; } = new(DataText.BarPriceHistory,  DataText.TabPriceHistory);
    public StatusBarItem BarContractItems { get; } = new(DataText.BarContractItems, DataText.TabContractItems);
    public StatusBarItem BarLpStore       { get; } = new(DataText.BarLpStore,       DataText.TabLpStore);
    public StatusBarItem BarKillmails     { get; } = new(DataText.BarKillmails,     DataText.TabKillmails);

    /// <summary>The five, in the order the bar shows them.</summary>
    public IReadOnlyList<StatusBarItem> StatusBarItems { get; }

    private string? _requestedTab;
    /// <summary>The tab a status-bar label asked for. The view selects it when it next shows and
    /// clears it, so the tool otherwise opens where it was left. Raised even when unchanged: a
    /// second click on the same label must select the tab again.</summary>
    public string? RequestedTab
    {
        get => _requestedTab;
        set { _requestedTab = value; this.RaisePropertyChanged(); }
    }

    /// <summary>
    /// Cheap, in memory: once a second from the main window whatever is open, and on every change
    /// the worker signals. Each line is this client's own when it holds the lease, else the
    /// worker's as it arrived. ESI calls are the one process every client runs some of — the
    /// user's own clicks — so a client that is not the worker still shows its own calls while
    /// the worker has none.
    /// </summary>
    public void SyncStatusBar()
    {
        var ownCalls = _sampler.EsiCalls();
        var esi      = BarLine(WorkerActivityService.BarEsiCalls, ownCalls);
        BarEsiCalls.Set(!_lease.IsHolder && ownCalls.Running && !esi.Running ? ownCalls : esi);
        BarPriceHistory.Set(BarLine(WorkerActivityService.BarPriceHistory,   _sampler.PriceHistory()));
        BarContractItems.Set(BarLine(WorkerActivityService.BarContractItems, _sampler.ContractItems()));
        BarLpStore.Set(BarLine(WorkerActivityService.BarLpStore,             _sampler.LpStore()));
        BarKillmails.Set(BarLine(WorkerActivityService.BarKillmails,         _sampler.Killmails()));
        MaybeCountBadTokens();
    }

    // ── Bad tokens ────────────────────────────────────────────────────────────

    private static readonly TimeSpan BadTokenCheckEvery = TimeSpan.FromSeconds(30);
    private DateTimeOffset _badTokensCheckedAt = DateTimeOffset.MinValue;
    private int            _revokedSeen;
    private bool           _badTokensCounting;

    /// <summary>
    /// Owners whose refresh token the SSO refused, counted from the database rather than this
    /// client's memory, because the refusal may have been seen by the worker on another machine
    /// and the re-authorisation that clears it may happen on a third. Half a minute apart, since
    /// this runs off the once-a-second bar tick; at once when this client itself has just been
    /// refused, so the label appears with the refusal rather than up to thirty seconds after.
    /// </summary>
    private void MaybeCountBadTokens()
    {
        var revoked = _esi.RevokedThisSession;
        var now     = DateTimeOffset.UtcNow;
        if (_badTokensCounting) return;
        if (revoked == _revokedSeen && now - _badTokensCheckedAt < BadTokenCheckEvery) return;
        var justRefused     = revoked != _revokedSeen;
        _revokedSeen        = revoked;
        _badTokensCheckedAt = now;
        _badTokensCounting  = true;

        _ = Task.Run(async () =>
        {
            int count;
            try
            {
                // The refusal's own database write is fire-and-forget; give it a moment to land.
                if (justRefused) await Task.Delay(1500);
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                count = await db.Characters.CountAsync(c => c.TokenError != "")
                      + await db.Corporations.CountAsync(c => c.TokenError != "");
            }
            catch { count = -1; }
            Dispatcher.UIThread.Post(() =>
            {
                _badTokensCounting = false;
                if (count < 0) return;
                BarEsiCalls.Warning = count == 0 ? "" : Plurals.Format(DataText.ResourceManager, nameof(DataText.BadTokensOther), count);
            });
        });
    }

    /// <summary>This client's own line when it is the worker; else the worker's as published, or
    /// a dash while nothing has been heard — an older worker, or none — rather than an "Idle" that
    /// would read the same as a process genuinely at rest.</summary>
    private BackgroundStatus.Line BarLine(string key, BackgroundStatus.Line local)
    {
        if (_lease.IsHolder) return local;
        var row = _activity.Get(key);
        return row is null ? Unheard : new BackgroundStatus.Line(row.Status, row.Running);
    }

    private static readonly BackgroundStatus.Line Unheard = new("—", false);

    // ── The tables ────────────────────────────────────────────────────────────
    //
    // Fixed rows are made once and updated in place; the two that grow — corporations swept,
    // alarms defined — are keyed, so a refresh changes what changed and a grid keeps its sort
    // and scroll. ⚠️ A first fill goes in as one collection rather than row by row: a bound
    // collection filled item by item is how a grid of a few hundred rows freezes the window.

    public StageRowVm KillmailFetchRow    { get; } = new(DataText.StageKillmailDetails);
    public StageRowVm KillmailLiveRow     { get; } = new(DataText.StageLiveCapture);
    public StageRowVm KillmailBackfillRow { get; } = new(DataText.StageDailyDumpBackfill);
    public StageRowVm KillmailPostRow     { get; } = new(DataText.StagePostingToZkb);
    public IReadOnlyList<StageRowVm> KillmailStages { get; }

    public StageRowVm StructureSweepRow  { get; } = new(DataText.StageHourlySweep);
    public StageRowVm StructurePublicRow { get; } = new(DataText.StagePublicListDaily);
    public IReadOnlyList<StageRowVm> StructureSweeps { get; }

    public ContractSourceRowVm ContractPublicRow   { get; } = new(DataText.SourcePublicListings);
    public ContractSourceRowVm ContractOwnedRow    { get; } = new(DataText.SourceCharacterAndCorporation);
    public ContractSourceRowVm ContractDeferredRow { get; } = new(DataText.SourceRefused);
    public IReadOnlyList<ContractSourceRowVm> ContractSources { get; }

    private ObservableCollection<LpStoreCorpRowVm> _lpStoreCorps = [];
    /// <summary>Every NPC corporation the LP store sweep has checked, with what it found.</summary>
    public ObservableCollection<LpStoreCorpRowVm> LpStoreCorps { get => _lpStoreCorps; private set => this.RaiseAndSetIfChanged(ref _lpStoreCorps, value); }

    private ObservableCollection<AlarmMonitorRowVm> _alarmRows = [];
    /// <summary>Every alarm defined, with its schedule and what it last did.</summary>
    public ObservableCollection<AlarmMonitorRowVm> AlarmRows { get => _alarmRows; private set => this.RaiseAndSetIfChanged(ref _alarmRows, value); }

    /// <summary>The Killmails and Structures rows: in memory, so on every tick.</summary>
    private void SyncStageTables()
    {
        var fetch = BarLine(WorkerActivityService.KillMailFetch, _sampler.KillmailFetch());
        KillmailFetchRow.Set(fetch.Running ? DataText.StateFetching : DataText.StateIdle, fetch.Running, fetch.Text);

        var enabled  = _zkbSettings.Enabled;
        var allScope = _zkbSettings.Scope == ZkbScope.All;
        KillmailLiveRow.Set(!enabled ? DataText.StateOff : allScope ? DataText.StateFirehose : DataText.StateIntervalPoll, enabled, ZkbLiveDetail);

        var backfilling = RelayRunning(WorkerActivityService.ZkbBackfill, () => _zkbBackfill.IsImporting);
        KillmailBackfillRow.Set(!enabled ? DataText.StateOff : backfilling ? DataText.StateImporting : DataText.StateIdle, backfilling, ZkbBackfillDetail);

        var posting = enabled && _zkbSettings.PostEnabled;
        KillmailPostRow.Set(posting ? DataText.StateOn : DataText.StateOff, posting, ZkbPostDetail);

        StructureSweepRow.Set(StructureSweepRunning ? DataText.StateSweeping : DataText.StateWatching, StructureSweepRunning,
                              StructureCountsText, StructureSweepText, StructureNextText);
        StructurePublicRow.Set(DataText.StateWatching, false, PublicStructureText, "", DataText.NextRunOnceADay);
    }

    /// <summary>The alarms as the loop sees them, from the table: on the slower tick.</summary>
    public async Task RefreshAlarmsAsync()
    {
        List<Alarm> alarms;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            alarms = await db.Alarms.AsNoTracking().OrderBy(a => a.Name).ToListAsync();
        }
        catch { return; /* best-effort monitor */ }

        var rows = AlarmRows;
        if (rows.Count == 0 && alarms.Count > 0)
        {
            AlarmRows = new ObservableCollection<AlarmMonitorRowVm>(alarms.Select(a => Filled(new AlarmMonitorRowVm(a.Id, a.Name), a)));
            return;
        }
        foreach (var a in alarms)
        {
            var row = rows.FirstOrDefault(r => r.Id == a.Id);
            if (row is null || row.Name != a.Name) { if (row is not null) rows.Remove(row); rows.Add(Filled(new AlarmMonitorRowVm(a.Id, a.Name), a)); }
            else Filled(row, a);
        }
        foreach (var gone in rows.Where(r => alarms.All(a => a.Id != r.Id)).ToList()) rows.Remove(gone);

        AlarmMonitorRowVm Filled(AlarmMonitorRowVm row, Alarm a)
        {
            row.Set(_conditions.Find(a.ConditionType)?.ScreenName ?? a.ConditionType, a.Enabled, a.PollSeconds,
                    a.LastCheckedAt, a.LastFiredAt, a.FireCount, a.LastError);
            return row;
        }
    }

    // ── Background process monitors (zKillboard, name cache) ────────────────────
    //
    // Each service already publishes a StatusText it maintains as it works; this just
    // mirrors them onto the UI thread so the window can show what is running versus idle
    // without any of them having to know a window exists.

    private string _zkbLiveState = "";
    public string ZkbLiveState { get => _zkbLiveState; private set => this.RaiseAndSetIfChanged(ref _zkbLiveState, value); }

    private string _zkbLiveDetail = "";
    public string ZkbLiveDetail { get => _zkbLiveDetail; private set => this.RaiseAndSetIfChanged(ref _zkbLiveDetail, value); }

    private string _zkbBackfillDetail = "";
    public string ZkbBackfillDetail { get => _zkbBackfillDetail; private set => this.RaiseAndSetIfChanged(ref _zkbBackfillDetail, value); }

    private string _zkbPostDetail = "";
    public string ZkbPostDetail { get => _zkbPostDetail; private set => this.RaiseAndSetIfChanged(ref _zkbPostDetail, value); }

    private string _zkbScopeText = "";
    public string ZkbScopeText { get => _zkbScopeText; private set => this.RaiseAndSetIfChanged(ref _zkbScopeText, value); }

    private string _zkbCoverageText = "";
    public string ZkbCoverageText { get => _zkbCoverageText; private set => this.RaiseAndSetIfChanged(ref _zkbCoverageText, value); }

    private string _nameCacheState = "";
    public string NameCacheState { get => _nameCacheState; private set => this.RaiseAndSetIfChanged(ref _nameCacheState, value); }

    private string _intelState = "—";
    public string IntelState { get => _intelState; private set => this.RaiseAndSetIfChanged(ref _intelState, value); }

    private string _intelChannelsText = "—";
    public string IntelChannelsText { get => _intelChannelsText; private set => this.RaiseAndSetIfChanged(ref _intelChannelsText, value); }

    private string _intelDetail = "—";
    public string IntelDetail { get => _intelDetail; private set => this.RaiseAndSetIfChanged(ref _intelDetail, value); }

    private string _intelBacklogText = "—";
    public string IntelBacklogText { get => _intelBacklogText; private set => this.RaiseAndSetIfChanged(ref _intelBacklogText, value); }

    private string _nameCacheCountText = "—";
    public string NameCacheCountText { get => _nameCacheCountText; private set => this.RaiseAndSetIfChanged(ref _nameCacheCountText, value); }

    private string _alarmState = "—";
    public string AlarmState { get => _alarmState; private set => this.RaiseAndSetIfChanged(ref _alarmState, value); }

    private string _alarmDetail = "—";
    public string AlarmDetail { get => _alarmDetail; private set => this.RaiseAndSetIfChanged(ref _alarmDetail, value); }

    private string _alarmNextText = "—";
    public string AlarmNextText { get => _alarmNextText; private set => this.RaiseAndSetIfChanged(ref _alarmNextText, value); }

    // ── Order fulfilment ──────────────────────────────────────────────────────

    private string _orderFulfilState = "";
    public string OrderFulfilState
    { get => _orderFulfilState; private set => this.RaiseAndSetIfChanged(ref _orderFulfilState, value); }

    private string _orderFulfilLast = "";
    public string OrderFulfilLast
    { get => _orderFulfilLast; private set => this.RaiseAndSetIfChanged(ref _orderFulfilLast, value); }

    private string _orderFulfilNext = "";
    public string OrderFulfilNext
    { get => _orderFulfilNext; private set => this.RaiseAndSetIfChanged(ref _orderFulfilNext, value); }

    private string _alarmLastFireText = "—";
    public string AlarmLastFireText { get => _alarmLastFireText; private set => this.RaiseAndSetIfChanged(ref _alarmLastFireText, value); }

    // ── Structures ───────────────────────────────────────────────────────────

    private string _structureState = "—";
    public string StructureState { get => _structureState; private set => this.RaiseAndSetIfChanged(ref _structureState, value); }

    private string _structureSweepText = "—";
    public string StructureSweepText { get => _structureSweepText; private set => this.RaiseAndSetIfChanged(ref _structureSweepText, value); }

    private string _structureNextText = "—";
    public string StructureNextText { get => _structureNextText; private set => this.RaiseAndSetIfChanged(ref _structureNextText, value); }

    private string _structureCountsText = "—";
    public string StructureCountsText { get => _structureCountsText; private set => this.RaiseAndSetIfChanged(ref _structureCountsText, value); }

    private string _publicStructureText = "—";
    public string PublicStructureText { get => _publicStructureText; private set => this.RaiseAndSetIfChanged(ref _publicStructureText, value); }

    private bool _structureSweepRunning;
    /// <summary>Mirrors the polling service, so the Sweep now button disables while one runs.</summary>
    public bool StructureSweepRunning { get => _structureSweepRunning; private set => this.RaiseAndSetIfChanged(ref _structureSweepRunning, value); }

    /// <summary>Runs the structure sweep now rather than waiting for the hour to come round.</summary>
    public ReactiveCommand<Unit, Unit> RunStructureSweep { get; }

    // ── Jabber ───────────────────────────────────────────────────────────────

    private string _jabberWhere = "";
    private string _jabberWorkerHost = "";
    private IReadOnlyList<JabberConversationActivity> _jabberActivity = [];
    private readonly Dictionary<string, StageRowVm> _jabberRowsByKey = [];

    /// <summary>Which client holds the connections, or why there is nothing to show.</summary>
    public string JabberWhere { get => _jabberWhere; private set => this.RaiseAndSetIfChanged(ref _jabberWhere, value); }

    /// <summary>Each account, then its direct messages and its rooms. As shown on this client, whichever holds the connection.</summary>
    public ObservableCollection<StageRowVm> JabberRows { get; } = [];

    /// <summary>Whether what is saved has been read yet, for the tab to read it as soon as it shows.</summary>
    public bool JabberActivityRead { get; private set; }

    /// <summary>What is saved, and who holds the connections. Asks the database, so for the tab while it is showing.</summary>
    public async Task RefreshJabberActivityAsync()
    {
        JabberActivityRead = true;
        var activity = await Task.Run(() => _jabber.ActivityAsync());
        var worker = _lease.IsHolder ? null : await WorkerLease.ReadStatusAsync();

        _jabberActivity = activity;
        _jabberWorkerHost = worker is not null && WorkerLease.IsLive(worker) ? worker.HostName : "";
        SyncJabber();
    }

    private void SyncJabber()
    {
        var sessions = _jabber.Sessions;

        JabberWhere = sessions.Count == 0 ? DataText.JabberNoAccounts
            : _lease.IsHolder ? DataText.JabberRunsHere
            : _jabberWorkerHost.Length > 0 ? string.Format(CultureInfo.CurrentCulture, DataText.JabberRunsOn, _jabberWorkerHost)
            : DataText.JabberRunsNowhere;

        static string Last(IEnumerable<JabberConversationActivity> of) =>
            of.Select(a => a.LastAt).DefaultIfEmpty("").Max(StringComparer.Ordinal) is { Length: > 0 } last ? ChatTime.Of(last) : "";
        static string Count(IEnumerable<JabberConversationActivity> of) => of.Sum(a => a.LastDay).ToString("N0", CultureInfo.CurrentCulture);

        var wanted = new List<StageRowVm>();
        StageRowVm Row(string key, string name)
        {
            if (!_jabberRowsByKey.TryGetValue(key, out var row)) _jabberRowsByKey[key] = row = new StageRowVm(name);
            wanted.Add(row);
            return row;
        }

        foreach (var session in sessions)
        {
            var id = session.Account.Id;
            var mine = _jabberActivity.Where(a => a.AccountId == id).ToList();
            Row($"account:{id}", session.Account.Address)
                .Set(JabberViewModel.StateText(session), session.State == JabberState.Connected, session.Detail, Last(mine), Count(mine));

            var direct = mine.Where(a => !a.IsRoom).ToList();
            Row($"direct:{id}", "    " + DataText.JabberDirectMessages).Set("", false, "", Last(direct), Count(direct));

            foreach (var state in session.Rooms.Where(r => !r.Room.Left).OrderBy(r => JabberViewModel.DisplayRoom(r.Room), StringComparer.CurrentCultureIgnoreCase))
            {
                var room = mine.Where(a => a.IsRoom && a.Conversation == state.Room.RoomJid).ToList();
                var present = session.Locked(_ => state.Occupants.Count);
                var detail = state.Failure is { } failure ? JabberViewModel.RoomFailureText(failure, state.FailureText)
                    : state.Joined ? string.Format(CultureInfo.CurrentCulture, DataText.JabberPresent, present)
                    : "";
                if (state.Room.RoomType == JabberRoomType.Intel) detail = detail.Length > 0 ? $"{DataText.TabIntel} · {detail}" : DataText.TabIntel;

                Row($"room:{id}:{state.Room.RoomJid}", "    " + JabberViewModel.DisplayRoom(state.Room))
                    .Set(state.Joined ? DataText.JabberJoined : DataText.JabberNotJoined, state.Joined, detail, Last(room), Count(room));
            }
        }

        ListSync.Sync(JabberRows, wanted, r => r);
    }

    /// <summary>Cheap, in-memory only — safe to call on the window's 2s tick.</summary>
    public void SyncBackgroundProcesses()
    {
        SyncJabber();

        var enabled = _zkbSettings.Enabled;
        var allScope = _zkbSettings.Scope == ZkbScope.All;

        ZkbLiveState = !enabled
            ? DataText.ZkbLiveDisabled
            : allScope
                ? DataText.ZkbLiveAllKills
                : DataText.ZkbLiveMine;

        ZkbScopeText     = allScope ? DataText.ZkbScopeAll : DataText.ZkbScopeMine;
        ZkbLiveDetail    = allScope ? Relay(WorkerActivityService.ZkbFirehose, () => _zkbFirehose.StatusText)
                                 : Relay(WorkerActivityService.ZkbPolling,  () => _zkbPolling.StatusText);
        ZkbBackfillDetail = Relay(WorkerActivityService.ZkbBackfill, () => _zkbBackfill.StatusText);
        ZkbPostDetail    = _zkbSettings.PostEnabled ? Relay(WorkerActivityService.ZkbPost, () => _zkbPost.StatusText) : DataText.ZkbPostOff;
        ZkbCoverageText  = _zkbSettings.LastFullDay is { } d
            ? string.Format(DataText.ZkbCoverageThrough, d)
            : DataText.ZkbCoverageNone;

        // Intel. Chat import is the gate for the channels ticked: parsing runs off its loop, so with
        // chat off nothing of theirs reaches the parser. A Jabber room marked Intel does not need it.
        IReadOnlyList<string> intelChannels = _monitoring.ChatEnabled
            ? [.. _monitoring.ChatIntelChannels, .. _intel.RoomChannels]
            : _intel.RoomChannels;
        IntelState = !_monitoring.ChatEnabled && intelChannels.Count == 0
            ? DataText.IntelDisabled
            : intelChannels.Count == 0
                ? DataText.IntelNoChannels
                : RelayRunning(WorkerActivityService.Intel, () => _intel.IsRunning)
                    ? DataText.IntelParsing
                    : DataText.IntelWatching;

        // ⚠️ The worker's, relayed: only the worker parses, so this client's own parser is idle by design.
        var intelBacklog  = RelayCount(WorkerActivityService.Intel, () => _intel.Backlog);
        IntelChannelsText = intelChannels.Count == 0 ? DataText.IntelChannelsNone : string.Join(", ", intelChannels);
        IntelDetail       = Relay(WorkerActivityService.Intel, () => _intel.StatusText);
        IntelBacklogText  = intelBacklog > 0
            ? string.Format(DataText.IntelBacklogCount, intelBacklog)
            : DataText.IntelCaughtUp;

        NameCacheState = Relay(WorkerActivityService.NameCache, () => _nameCache.StatusText);

        // Structures. The work is a side task of the polling loop rather than a declared
        // endpoint, so without this it appears in neither the call schedule nor the activity log
        // except during the brief bursts when it is actually resolving.
        StructureState = RelayRunning(WorkerActivityService.Structures, () => _polling.Structures.SweepRunning)
            ? DataText.StructuresSweeping
            : DataText.StructuresWatching;

        StructureSweepText = RelayTime(WorkerActivityService.Structures, () => _polling.Structures.SweepAt, next: false) is { } at
            ? $"{at.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
            : DataText.StructuresNotYet;

        var next = RelayTime(WorkerActivityService.Structures, () => _polling.Structures.SweepNextAt, next: true) ?? DateTimeOffset.UtcNow;
        StructureNextText = next <= DateTimeOffset.UtcNow
            ? DataText.StructuresDueNow
            : string.Format(DataText.StructuresNextAt, next.ToLocalTime(), (next - DateTimeOffset.UtcNow).TotalMinutes);

        StructureCountsText   = Relay(WorkerActivityService.Structures, () => _polling.Structures.SweepSummary);
        PublicStructureText   = Relay(WorkerActivityService.PublicStructs, () => _polling.Structures.PublicSummary);
        StructureSweepRunning = RelayRunning(WorkerActivityService.Structures, () => _polling.Structures.SweepRunning);

        // Alarms. Nothing is defined out of the box, so "no alarms" is the normal resting
        // state rather than a fault.
        var armed = RelayCount(WorkerActivityService.Alarms, () => _alarms.ArmedCount);
        AlarmState = armed == 0
            ? DataText.AlarmsNoneArmed
            : string.Format(DataText.AlarmsWatching, armed);

        OrderFulfilState = Relay(WorkerActivityService.OrderFulfilment, () => _orderFulfilment.StatusText);
        OrderFulfilLast  = RelayTime(WorkerActivityService.OrderFulfilment,
                                     () => _orderFulfilment.LastRunAt, next: false) is { } ran
            ? ran.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : DataText.TimeNever;
        OrderFulfilNext  = RelayTime(WorkerActivityService.OrderFulfilment,
                                     () => _orderFulfilment.NextRunAt, next: true) is { } nextRun
            ? nextRun.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : "—";

        AlarmDetail   = Relay(WorkerActivityService.Alarms, () => _alarms.StatusText);
        AlarmNextText = RelayTime(WorkerActivityService.Alarms, () => _alarms.NextDueAt, next: true) is { } due
            ? due.ToLocalTime().ToString("HH:mm:ss")
            : "—";
        AlarmLastFireText = RelayTime(WorkerActivityService.Alarms, () => _alarms.LastFireAt, next: false) is { } fired
            ? fired.ToLocalTime().ToString(CommonText.DateDayTimeSeconds)
            : DataText.AlarmsNothingFired;

        SyncStageTables();
    }

    /// <summary>Hits the DB for the cached-name total, so it runs on the slower tick.</summary>
    public async Task RefreshNameCacheAsync()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var total = await db.UniverseNames.CountAsync();
            NameCacheCountText = string.Format(DataText.NameCacheCount, total);
        }
        catch { /* best-effort monitor */ }
    }

    // ── Contract-items monitor ──────────────────────────────────────────────────

    public async Task RefreshContractsAsync()
    {
        ContractsService.ContractItemsStatus s;
        try { s = await _contracts.GetItemsStatusAsync(); }
        catch { return; /* best-effort monitor */ }

        int pubQueue   = s.PublicTotal - s.PublicPulled;
        int ownedQueue = s.OwnedTotal  - s.OwnedPulled;

        ContractsPublicText   = string.Format(DataText.ContractsPulledQueued, s.PublicPulled, s.PublicTotal, pubQueue);
        ContractsOwnedText    = string.Format(DataText.ContractsPulledQueued, s.OwnedPulled, s.OwnedTotal, ownedQueue);
        ContractsDeferredText = string.Format(DataText.ContractsRefusedCount, s.Refused);
        ContractsState = s.Running
            ? string.Format(DataText.ContractsRunning, pubQueue + ownedQueue)
            : (pubQueue + ownedQueue) > 0
                ? string.Format(DataText.ContractsIdleQueued, pubQueue + ownedQueue)
                : DataText.ContractsIdleComplete;

        ContractPublicRow.Set($"{s.PublicTotal:N0}", $"{s.PublicPulled:N0}", $"{pubQueue:N0}", DataText.ContractsNotePublic);
        ContractOwnedRow.Set($"{s.OwnedTotal:N0}", $"{s.OwnedPulled:N0}", $"{ownedQueue:N0}", DataText.ContractsNoteOwned);
        ContractDeferredRow.Set($"{s.Refused:N0}", "—", "—", DataText.ContractsNoteRefused);
    }

    // ── LP store monitor ────────────────────────────────────────────────────────

    private string _lpStoreState = "";
    public string LpStoreState { get => _lpStoreState; private set => this.RaiseAndSetIfChanged(ref _lpStoreState, value); }

    private string _lpStoreProgressText = "—";
    public string LpStoreProgressText { get => _lpStoreProgressText; private set => this.RaiseAndSetIfChanged(ref _lpStoreProgressText, value); }

    private string _lpStoreOffersText = "—";
    public string LpStoreOffersText { get => _lpStoreOffersText; private set => this.RaiseAndSetIfChanged(ref _lpStoreOffersText, value); }

    private string _lpStoreLastText = "—";
    public string LpStoreLastText { get => _lpStoreLastText; private set => this.RaiseAndSetIfChanged(ref _lpStoreLastText, value); }

    private string _lpStoreDetail = "";
    public string LpStoreDetail { get => _lpStoreDetail; private set => this.RaiseAndSetIfChanged(ref _lpStoreDetail, value); }

    public async Task RefreshLpStoreAsync()
    {
        LpStoreService.LpStoreStatus s;
        try { s = await _lpStore.GetStatusAsync(); }
        catch { return; /* best-effort monitor */ }

        int remaining = Math.Max(0, s.CorpsTotal - s.CorpsChecked);

        LpStoreProgressText = string.Format(DataText.LpStoreProgress, s.CorpsChecked, s.CorpsTotal, remaining);
        LpStoreOffersText   = string.Format(DataText.LpStoreOffers, s.Offers, s.CorpsWithStore);
        LpStoreLastText     = s.LastCheckedAt is { } t
            ? t.ToLocalTime().ToString(CommonText.DateDayTimeSeconds)
            : DataText.TimeNeverLower;
        LpStoreDetail       = Relay(WorkerActivityService.LpStore, () => _lpStore.StatusText);

        // The first pass is the one worth watching: until it finishes, an item with no LP
        // tab is indistinguishable from one that simply has not been fetched yet.
        LpStoreState = s.Running
            ? string.Format(DataText.LpStoreSweeping, remaining)
            : s.CorpsChecked == 0
                ? DataText.LpStoreIdleNoneChecked
                : remaining > 0
                    ? string.Format(DataText.LpStoreIdleIncomplete, remaining)
                    : DataText.LpStoreIdleComplete;

        await RefreshLpStoreCorpsAsync();
    }

    /// <summary>One row per corporation the sweep has checked, named from the SDE.</summary>
    private async Task RefreshLpStoreCorpsAsync()
    {
        List<(int Id, string Name, bool HasStore, int Offers, DateTime? At)> corps;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var read = await db.EsiLpStoreCorps.AsNoTracking()
                .Join(db.SdeNpcCorporations.AsNoTracking(), c => c.CorporationId, n => n.CorporationId,
                      (c, n) => new { c.CorporationId, n.Name, c.HasStore, c.OfferCount, c.LastCheckedAt })
                .ToListAsync();

            // Ordered by the name the grid shows, so the names are waited for once first. The rows
            // keep the English: they look up the shown name themselves (LpStoreCorpRowVm.Name).
            await SdeNames.EnsureLoadedAsync();
            corps = read
                .Select(x => (x.CorporationId, x.Name, x.HasStore, x.OfferCount, x.LastCheckedAt))
                .OrderByDescending(x => x.HasStore)
                .ThenBy(x => SdeNames.NpcCorporation(x.CorporationId, x.Name), StringComparer.CurrentCulture)
                .ToList();
        }
        catch { return; /* best-effort monitor */ }

        var rows = LpStoreCorps;
        if (rows.Count == 0 && corps.Count > 0)
        {
            LpStoreCorps = new ObservableCollection<LpStoreCorpRowVm>(corps.Select(c => { var r = new LpStoreCorpRowVm(c.Id, c.Name); r.Set(c.HasStore, c.Offers, c.At); return r; }));
            return;
        }
        var byId = rows.ToDictionary(r => r.CorporationId);
        foreach (var c in corps)
        {
            if (byId.TryGetValue(c.Id, out var row)) row.Set(c.HasStore, c.Offers, c.At);
            else { var r = new LpStoreCorpRowVm(c.Id, c.Name); r.Set(c.HasStore, c.Offers, c.At); rows.Add(r); }
        }
        var keep = corps.Select(c => c.Id).ToHashSet();
        foreach (var gone in rows.Where(r => !keep.Contains(r.CorporationId)).ToList()) rows.Remove(gone);
    }

    // ── Price-history sweep monitor ─────────────────────────────────────────────

    // Recomputes accurate per-region counts from the DB (no ESI), then syncs the rows.
    public async Task RefreshHistorySweepAsync()
    {
        try { await _history.RefreshStatusesAsync(); } catch { /* best-effort monitor */ }
        SyncHistorySweep();
    }

    // Copies the service's in-memory counts into the bound collection. Call on the UI thread.
    public void SyncHistorySweep()
    {
        var snap = _history.SweepStatuses;

        // New rows join in the order of the names they show (the sweep lists them by English).
        foreach (var s in snap.OrderBy(x => SdeNames.Region(x.RegionId, x.RegionName), StringComparer.CurrentCulture))
        {
            var row = HistoryRegions.FirstOrDefault(r => r.RegionId == s.RegionId);
            if (row is null)
            {
                row = new HistoryRegionRowVm(s.RegionId, s.RegionName);
                HistoryRegions.Add(row);
            }
            row.Refreshed = s.Refreshed;
            row.Queue     = s.Queue;
        }
        foreach (var row in HistoryRegions.Where(r => snap.All(s => s.RegionId != r.RegionId)).ToList())
            HistoryRegions.Remove(row);

        int totalQueue = snap.Sum(s => s.Queue);
        HistoryState = RelayRunning(WorkerActivityService.MarketHistory, () => _history.IsSweeping)
            ? Plurals.Format(DataText.ResourceManager, nameof(DataText.HistoryRunningQueuedOther), totalQueue)
            : totalQueue > 0
                ? Plurals.Format(DataText.ResourceManager, nameof(DataText.HistoryIdleQueuedOther), totalQueue)
                : DataText.HistoryIdleCurrent;
    }

    public async Task LoadTokenOptionsAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var chars = await db.Characters.AsNoTracking()
            .Where(c => c.RefreshToken != "")
            .OrderBy(c => c.Name)
            .ToListAsync();

        var corps = await db.Corporations.AsNoTracking()
            .Where(c => c.RefreshToken != "")
            .OrderBy(c => c.Name)
            .ToListAsync();

        Limits.CharacterNames = chars.ToDictionary(c => c.Id, c => c.Name);

        TokenOptions.Clear();
        foreach (var c in chars)
            TokenOptions.Add(new TokenOption(c.Id, "character", c.Name));
        foreach (var corp in corps)
            TokenOptions.Add(new TokenOption(corp.Id, "corporation", string.Format(DataText.TokenCorpName, corp.Name)));

        if (_selectedToken is null && TokenOptions.Count > 0)
            SelectedToken = TokenOptions[0];
    }

    public async Task LoadMarketScheduleAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var configs = await db.MarketPricingConfigs.AsNoTracking()
            .Where(c => c.IsEnabled)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
            .ToListAsync();

        int intervalSec = _timerSettings.GetInterval("market.refresh", 3600);

        var rows = configs.Select(cfg =>
        {
            DateTimeOffset? lastCalled = cfg.LastRefreshed;
            DateTimeOffset? nextCall   = lastCalled.HasValue
                ? lastCalled.Value.AddSeconds(intervalSec)
                : null;
            return new ScheduleRowVm
            {
                DisplayName  = cfg.LocationName,
                Endpoint     = cfg.Method,
                LastCalledAt = lastCalled,
                NextCallAt   = nextCall,
            };
        }).ToList();

        MarketSchedule.Clear();
        foreach (var row in rows)
            MarketSchedule.Add(row);
    }

    private async Task LoadScheduleAsync(TokenOption token)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var records = await db.EsiCallRecords.AsNoTracking()
            .Where(r => r.OwnerId == token.Id && r.OwnerType == token.OwnerType)
            .ToListAsync();

        var recordMap = records.ToDictionary(r => r.Endpoint);

        var endpointInfos = token.OwnerType == "character"
            ? _polling.CharacterEndpointInfos
            : _polling.CorpEndpointInfos;

        var rows = endpointInfos.Select(ep =>
        {
            recordMap.TryGetValue(ep.Key, out var rec);
            DateTimeOffset? lastCalled = rec?.LastCalledAt;

            // ⚠️ Asked, not re-derived. This used to be last-called plus the interval, which
            // ignores the expiry the server sent — so a copy lapsing in twenty-nine minutes
            // was shown as an hour away, and a manual poll looked like it had pushed the next
            // call back when it had not.
            DateTimeOffset? nextCall =
                _polling.NextDueAt(ep.Key, ep.MinSeconds, ep.DefaultSeconds, lastCalled, rec?.ExpiresAt);
            return new ScheduleRowVm
            {
                DisplayName  = ep.DisplayName,
                Endpoint     = ep.Key,
                LastCalledAt = lastCalled,
                NextCallAt   = nextCall,
            };
        }).ToList();

        Schedule.Clear();
        foreach (var row in rows)
            Schedule.Add(row);
    }
}
