using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using EveConsole.Services;
using ReactiveUI;
using EveConsole.Localization;

namespace EveConsole.ViewModels;

/// <summary>
/// One entity tab: a name search that feeds a dropdown, and a set of sub-tabs describing
/// whatever gets picked.
///
/// The same class serves all six tabs across both tools. They differ only in which kind
/// they search and which sub-tabs apply, and six near-identical view models would drift
/// apart the first time one of them was fixed.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "Owned by an entities view model for the app's lifetime; the token source is cancelled and replaced per load and holds no unmanaged resources.")]
public class EntityTabViewModel : ReactiveObject, IOpensSystemMap
{
    private readonly EntityBrowserService  _service;
    private readonly KillmailBrowserService _killmails;
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public EntityKind Kind { get; }

    /// <summary>Kills / Losses only means anything for entities that appear on killmails.</summary>
    public bool HasKills => Kind is EntityKind.Pilot or EntityKind.PlayerCorp or EntityKind.Alliance;

    /// <summary>Intel sightings are recorded per character.</summary>
    public bool HasIntel => Kind is EntityKind.Pilot;

    /// <summary>The Contracts, Market and Corp Taxes tabs, and the history summary. Null in the NPC
    /// viewer, which has none of them.</summary>
    private readonly PlayerActivityService? _activity;

    public EntityTabViewModel(EntityBrowserService service, KillmailBrowserService killmails, EntityKind kind,
                              PlayerActivityService? activity = null)
    {
        _service   = service;
        _killmails = killmails;
        _activity  = activity;
        Kind       = kind;
        OpenFactCommand    = ReactiveCommand.Create<EntityFact>(OpenFact);
        OpenMemberCommand  = ReactiveCommand.Create<EntityMemberRow>(r => Open(MemberLinkKind, r.Id));
        OpenHistoryCommand = ReactiveCommand.Create<EntityHistoryRow>(r => Open(HistoryLinkKind, r.LinkId));
        OpenItemCommand    = ReactiveCommand.Create<int>(id => NavigateToItemAction?.Invoke(id));
        OpenSystemMapCommand = ReactiveCommand.Create<int>(id => { if (id > 0) NavigateToSystemAction?.Invoke(id); });
        OpenStationCommand   = ReactiveCommand.Create<long>(id => Open(EntityKind.Station, id));
        LoadMoreKillsCommand = ReactiveCommand.Create(LoadMoreKills);
    }

    // ── Search ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Feeds the AutoCompleteBox. Also records how many matched in total, so the tab can
    /// say when the dropdown was truncated rather than letting 300 look like all of them.
    ///
    /// <para>The tab's own search: NPC names as the game shows them in the interface language,
    /// found by those or by the English. Awaits the names first, so the very first search
    /// after start does not list English.</para>
    /// </summary>
    public Func<string?, CancellationToken, Task<IEnumerable<object>>> Populator =>
        async (text, ct) =>
        {
            await SdeNames.EnsureLoadedAsync(ct);
            var hits = await _service.SearchShownAsync(Kind, text ?? "", ct);

            if (hits.Count >= EntityBrowserService.MaxMatches)
            {
                var total = await _service.CountMatchesAsync(Kind, text ?? "", ct);
                await Dispatcher.UIThread.InvokeAsync(() =>
                    SearchNote = string.Format(CorpText.EntitySearchTruncated, hits.Count, total));
            }
            else await Dispatcher.UIThread.InvokeAsync(() => SearchNote = "");

            return hits.Cast<object>().ToList();
        };

    private string _searchText = "";
    public string SearchText { get => _searchText; set => this.RaiseAndSetIfChanged(ref _searchText, value); }

    private string _searchNote = "";
    public string SearchNote { get => _searchNote; private set => this.RaiseAndSetIfChanged(ref _searchNote, value); }

    /// <summary>What is on screen. Guards against reloading the same entity.</summary>
    private long _loadedId;

    private object? _selectedMatch;
    public object? SelectedMatch
    {
        get => _selectedMatch;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedMatch, value);

            // Switching tabs re-attaches the AutoCompleteBox, which pushes this binding
            // through again with whatever was last picked. Without the id guard that
            // re-load overwrote an entity a link had just opened.
            if (value is EntityMatch m && m.Id != _loadedId) _ = LoadAsync(m.Id);
        }
    }

    // ── Selection state ───────────────────────────────────────────────────────

    private bool _hasSelection;
    public bool HasSelection { get => _hasSelection; private set => this.RaiseAndSetIfChanged(ref _hasSelection, value); }

    public bool NoSelection => !HasSelection;

    private string _status = "";
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }

    // ── About ─────────────────────────────────────────────────────────────────

    private string _name = "";

    /// <summary>The entity as the header shows it — an NPC's in the interface language.</summary>
    public string Name { get => _name; private set => this.RaiseAndSetIfChanged(ref _name, value); }

    /// <summary>The same name in English, as the local tables hold it: what ESI's answer is
    /// compared with. ⚠️ Never <see cref="Name"/>, which is only for reading.</summary>
    private string _englishName = "";

    private string _subtitle = "";
    public string Subtitle { get => _subtitle; private set => this.RaiseAndSetIfChanged(ref _subtitle, value); }

    private string _description = "";
    public string Description { get => _description; private set => this.RaiseAndSetIfChanged(ref _description, value); }

    public bool HasDescription => Description.Length > 0;

    private Bitmap? _image;
    public Bitmap? Image { get => _image; private set => this.RaiseAndSetIfChanged(ref _image, value); }

    public ObservableCollection<EntityFact>       Facts { get; } = [];
    public ObservableCollection<KillmailListRowVm> Kills { get; } = [];
    public ObservableCollection<IntelSightingRow> Intel   { get; } = [];
    public ObservableCollection<EntityMemberRow>  Members { get; } = [];
    public ObservableCollection<EntityHistoryRow> History { get; } = [];

    public ObservableCollection<EntityStationRow>   Stations  { get; } = [];
    public ObservableCollection<NpcOrderItemRow>    Sells     { get; } = [];
    public ObservableCollection<NpcOrderItemRow>    Buys      { get; } = [];
    public ObservableCollection<LpOfferRow>         LpOffers  { get; } = [];
    public ObservableCollection<FactionWarfareRow>  Warfare   { get; } = [];

    /// <summary>Alliances list their member corporations; corporations list where they have been.</summary>
    /// Members: an alliance lists its corporations, an NPC corporation its agents, a
    /// faction its corporations — three different rosters, one grid.
    public bool HasMembers  => Kind is EntityKind.Alliance or EntityKind.NpcCorp or EntityKind.Faction
                                    or EntityKind.Station;
    public bool HasHistory  => Kind is EntityKind.PlayerCorp or EntityKind.Pilot;
    public bool HasStations => Kind is EntityKind.NpcCorp;

    /// <summary>
    /// Orders are an NPC corporation's, but the Player Entities viewer can land on one — every
    /// capsuleer starts in an NPC corp and plenty stay — so this is settled per entity when it
    /// loads rather than by Kind alone.
    /// </summary>
    private bool _hasOrders;
    public bool HasOrders { get => _hasOrders; private set => this.RaiseAndSetIfChanged(ref _hasOrders, value); }
    public bool HasLpOffers => Kind is EntityKind.NpcCorp;
    public bool HasWarfare  => Kind is EntityKind.Faction;

    public string MembersHeader => Kind switch
    {
        EntityKind.Alliance => CorpText.TabMemberCorps,
        EntityKind.NpcCorp  => CorpText.TabAgents,
        EntityKind.Station  => CorpText.TabAgents,
        _                   => CorpText.TabCorporations,
    };

    /// <summary>The agent roster gets real columns; the other rosters have one detail line.</summary>
    public bool ShowAgentColumns    => Kind is EntityKind.NpcCorp or EntityKind.Station;

    /// <summary>Every agent on a station tab is at that station — the column would repeat it.</summary>
    public bool ShowAgentStation    => Kind is EntityKind.NpcCorp;
    public bool ShowMemberSubtitle  => Kind is not EntityKind.NpcCorp;

    public string HistoryHeader => Kind is EntityKind.Pilot ? CorpText.TabCorpHistory : CorpText.TabAllianceHistory;

    /// <summary>The column heading over the history grid's first column.</summary>
    public string HistoryEntityHeader => Kind is EntityKind.Pilot ? CorpText.ColHistoryCorporation : CorpText.ColHistoryAlliance;

    /// <summary>Where a click in the members or history grid should go.</summary>
    public EntityKind MemberLinkKind => Kind switch
    {
        EntityKind.Alliance => EntityKind.PlayerCorp,
        EntityKind.NpcCorp  => EntityKind.Agent,
        EntityKind.Station  => EntityKind.Agent,
        _                   => EntityKind.NpcCorp,
    };

    public EntityKind HistoryLinkKind => Kind is EntityKind.Pilot ? EntityKind.PlayerCorp : EntityKind.Alliance;

    /// <summary>Set by the owning tool — switches to another tab and loads an entity there.</summary>
    public Action<EntityKind, long>? NavigateTo { get; set; }

    public void Open(EntityKind kind, long id)
    {
        if (id > 0) NavigateTo?.Invoke(kind, id);
    }

    private Bitmap? _corpLogo;
    public Bitmap? CorpLogo { get => _corpLogo; private set => this.RaiseAndSetIfChanged(ref _corpLogo, value); }

    private Bitmap? _allianceLogo;
    public Bitmap? AllianceLogo { get => _allianceLogo; private set => this.RaiseAndSetIfChanged(ref _allianceLogo, value); }

    private bool _hasAffiliation;
    public bool HasAffiliation { get => _hasAffiliation; private set => this.RaiseAndSetIfChanged(ref _hasAffiliation, value); }

    public ReactiveCommand<EntityFact, System.Reactive.Unit>        OpenFactCommand    { get; }
    public ReactiveCommand<EntityMemberRow, System.Reactive.Unit>  OpenMemberCommand  { get; }
    public ReactiveCommand<EntityHistoryRow, System.Reactive.Unit> OpenHistoryCommand { get; }
    public ReactiveCommand<int, System.Reactive.Unit>              OpenItemCommand    { get; }
    public ReactiveCommand<long, System.Reactive.Unit>             OpenStationCommand { get; }

    /// <summary>Named to match the killmail row template, which binds a system button to
    /// whatever DataContext it finds — the Killmail Browser has the same command.</summary>
    public ReactiveCommand<int, System.Reactive.Unit>              OpenSystemMapCommand { get; }

    /// <summary>Set by MainWindowViewModel — opens the Universe map on a system.</summary>
    public Action<int>? NavigateToSystemAction { get; set; }

    /// <summary>Set by MainWindowViewModel — opens the Item Browser on a type.</summary>
    public Action<int>? NavigateToItemAction { get; set; }

    public void OpenFact(EntityFact fact)
    {
        if (fact.IsEntityLink) Open(fact.LinkKind!.Value, fact.LinkId);
        else if (fact.IsSystemLink) NavigateToSystemAction?.Invoke(fact.SystemId);
        else if (fact.IsRegionLink) EntityNavigator.Instance.Region(fact.RegionId);
        else if (fact.IsUrlLink) OpenUrl(fact.Url!);
    }

    /// <summary>Corporation URLs open in the system browser, not in the app.</summary>
    /// <summary>A URL out of a corporation or alliance description — somebody else's text — so
    /// it goes through the confirmation every content link gets.</summary>
    public static void OpenUrl(string url) => ExternalLinks.Open(url);

    private string _stationsStatus = "";
    public string StationsStatus { get => _stationsStatus; private set => this.RaiseAndSetIfChanged(ref _stationsStatus, value); }

    private string _ordersStatus = "";
    public string OrdersStatus { get => _ordersStatus; private set => this.RaiseAndSetIfChanged(ref _ordersStatus, value); }

    private string _lpOffersStatus = "";
    public string LpOffersStatus { get => _lpOffersStatus; private set => this.RaiseAndSetIfChanged(ref _lpOffersStatus, value); }

    private string _warfareStatus = "";
    public string WarfareStatus { get => _warfareStatus; private set => this.RaiseAndSetIfChanged(ref _warfareStatus, value); }

    /// <summary>
    /// The corporation's NPC stations, and the reason when there are none.
    ///
    /// <para>⚠️ "No stations found." reads like a fault in the data, and for ten corporations
    /// running a loyalty store it is the correct answer: a faction's MILITIA corporation has a
    /// store and owns nowhere to run it from. Malakim Zealots sell the only Azariel blueprint in
    /// the game and have no station anywhere, which is worth saying rather than leaving as an
    /// empty grid under a line that sounds like something went wrong.</para>
    /// </summary>
    private async Task LoadStationsAsync(long id, CancellationToken ct)
    {
        try
        {
            var rows    = await _service.NpcCorpStationsAsync(id, ct);
            var militia = rows.Count == 0 ? await _service.MilitiaFactionAsync(id, ct) : null;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Stations.Clear();
                foreach (var r in rows) Stations.Add(r);

                StationsStatus =
                    rows.Count > 0  ? string.Format(CorpText.StationsCount, rows.Count)
                  : militia is null ? CorpText.NoStationsFound
                  : string.Format(CorpText.NoStationsMilitia, militia);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StationsStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    /// <summary>
    /// Loads a straightforward list into a collection and reports the count. The remaining
    /// panes differ only in their source and their wording, which is not enough to justify a
    /// method each.
    /// </summary>
    /// <param name="none">What the pane says when the list is empty.</param>
    /// <param name="count">What it says otherwise, with the number as {0}.</param>
    /// <remarks>⚠️ Two whole sentences rather than one noun: "No {noun}s found." only works in
    /// English.</remarks>
    private async Task LoadListAsync<T>(ObservableCollection<T> target, Func<Task<List<T>>> load,
                                        Action<string> setStatus, string none, string count)
    {
        try
        {
            var rows = await load();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                target.Clear();
                foreach (var r in rows) target.Add(r);
                setStatus(rows.Count == 0 ? none : string.Format(count, rows.Count));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { setStatus(string.Format(CommonText.ErrorWithMessage, ex.Message)); }
    }

    /// <summary>
    /// The NPC corporation's own market orders. Unlike the other panes this one decides
    /// whether it applies at all — a player corporation has none — and it reports how much of
    /// the corporation's territory the local market data actually covers, because an empty
    /// list otherwise reads as "this corp sells nothing" when it means "you have not pulled
    /// that region".
    /// </summary>
    private async Task LoadOrdersAsync(long id, CancellationToken ct)
    {
        try
        {
            if (!await _service.IsNpcCorpAsync(id, ct))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    { Sells.Clear(); Buys.Clear(); HasOrders = false; });
                return;
            }

            var rows = await _service.NpcCorpOrdersAsync(id, ct);
            var (covered, total) = await _service.NpcCorpOrderCoverageAsync(id, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Sells.Clear();
                Buys.Clear();
                foreach (var r in rows)
                    (r.IsBuyOrder ? Buys : Sells).Add(r);
                HasOrders = true;

                var buys  = Buys.Count;
                var sells = Sells.Count;
                var scope = total == 0      ? ""
                          : covered == 0    ? CorpText.OrdersScopeNoMarketData
                          : covered < total ? string.Format(CorpText.OrdersScopeCoverage, covered, total)
                          : "";

                OrdersStatus = rows.Count == 0
                    ? scope.Length > 0
                        ? string.Format(CorpText.NoOrdersFoundScoped, scope)
                        : CorpText.NoOrdersFound
                    : scope.Length > 0
                        ? string.Format(CorpText.OrdersCountScoped, sells, buys, scope)
                        : string.Format(CorpText.OrdersCount, sells, buys);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { OrdersStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    private string _membersStatus = "";
    public string MembersStatus { get => _membersStatus; private set => this.RaiseAndSetIfChanged(ref _membersStatus, value); }

    private string _historyStatus = "";
    public string HistoryStatus { get => _historyStatus; private set => this.RaiseAndSetIfChanged(ref _historyStatus, value); }

    private string _killsStatus = "";
    public string KillsStatus { get => _killsStatus; private set => this.RaiseAndSetIfChanged(ref _killsStatus, value); }

    private string _intelStatus = "";
    public string IntelStatus { get => _intelStatus; private set => this.RaiseAndSetIfChanged(ref _intelStatus, value); }

    private string _lastSeenText = "";
    /// <summary>"Last seen in X, 3 h ago · Sabre · Reported": where intel last placed the pilot, from any
    /// source. Empty when it never did.</summary>
    public string LastSeenText
    {
        get => _lastSeenText;
        private set { this.RaiseAndSetIfChanged(ref _lastSeenText, value); this.RaisePropertyChanged(nameof(HasLastSeen)); }
    }
    public bool HasLastSeen => LastSeenText.Length > 0;
    private int _lastSeenSystemId;

    /// <summary>The system intel last placed the pilot in, opened from the "Last seen" line.</summary>
    public void OpenLastSeenSystem() => EntityNavigator.Instance.System(_lastSeenSystemId);

    // ── Contracts, Market, Corp Taxes, and the history summary ────────────────
    //
    // What the app's own data says the pilot or corporation did: public contracts from the region
    // sweep and ours, trades our wallets hold, taxes our corporations' journals hold.

    /// <summary>Contracts and Market: a pilot or a player corporation, in the Player Entities viewer.</summary>
    public bool HasActivity => _activity is not null && Kind is EntityKind.Pilot or EntityKind.PlayerCorp;

    public ObservableCollection<EntityContractRowVm> EntityContracts { get; } = [];
    public ObservableCollection<EntityTradeRowVm>    Trades          { get; } = [];
    public ObservableCollection<EntityTaxMonthRowVm> Taxes           { get; } = [];

    private string _contractsStatus = "";
    public string ContractsStatus { get => _contractsStatus; private set => this.RaiseAndSetIfChanged(ref _contractsStatus, value); }

    private string _tradesStatus = "";
    public string TradesStatus { get => _tradesStatus; private set => this.RaiseAndSetIfChanged(ref _tradesStatus, value); }

    private string _taxesStatus = "";
    public string TaxesStatus { get => _taxesStatus; private set => this.RaiseAndSetIfChanged(ref _taxesStatus, value); }

    /// <summary>Corp Taxes shows only for a pilot or corporation one of our corporations' journals has taxes from.</summary>
    private bool _hasTaxes;
    public bool HasTaxes { get => _hasTaxes; private set => this.RaiseAndSetIfChanged(ref _hasTaxes, value); }

    // The Contracts and Market tabs' dates: the past twelve months unless changed, kept across
    // entities so a wider range set for one stays for the next.
    private DateTime? _activityFrom = DateTime.Today.AddMonths(-12);
    private DateTime? _activityThru;
    public DateTime? ActivityFrom
    {
        get => _activityFrom;
        set { if (value == _activityFrom) return; this.RaiseAndSetIfChanged(ref _activityFrom, value); ReloadActivity(); }
    }
    public DateTime? ActivityThru
    {
        get => _activityThru;
        set { if (value == _activityThru) return; this.RaiseAndSetIfChanged(ref _activityThru, value); ReloadActivity(); }
    }

    private void ReloadActivity()
    {
        if (HasActivity && HasSelection && _loadedId > 0) _ = LoadActivityAsync(_loadedId, _cts.Token);
    }

    /// <summary>Local midnight to local midnight, the Thru day included.</summary>
    private (DateTimeOffset? From, DateTimeOffset? Thru) ActivityRange() =>
        (_activityFrom is { } f ? new DateTimeOffset(f.Date) : null,
         _activityThru is { } t ? new DateTimeOffset(t.Date.AddDays(1)) : null);

    private async Task LoadActivityAsync(long id, CancellationToken ct)
    {
        if (_activity is null) return;
        var (from, thru) = ActivityRange();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ContractsStatus = CorpText.Loading;
            TradesStatus    = CorpText.Loading;
        });
        await Task.WhenAll(
            LoadInto(EntityContracts, async () => (await _activity.ContractsAsync(Kind, id, from, thru, ct))
                         .Select(d => new EntityContractRowVm(d)).ToList(),
                     v => ContractsStatus = v, CorpText.EntityContractsNone, CorpText.EntityContractsCount, ct),
            LoadInto(Trades, async () => (await _activity.TradesAsync(Kind, id, from, thru, ct))
                         .Select(d => new EntityTradeRowVm(d)).ToList(),
                     v => TradesStatus = v, CorpText.EntityTradesNone, CorpText.EntityTradesCount, ct));
    }

    /// <summary><see cref="LoadListAsync"/> with the entity's token checked before anything is shown,
    /// so a slow load for the last pick cannot land on the next.</summary>
    private static async Task LoadInto<T>(ObservableCollection<T> target, Func<Task<List<T>>> load,
                                          Action<string> setStatus, string none, string count, CancellationToken ct)
    {
        try
        {
            var rows = await Task.Run(load, ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                target.Clear();
                foreach (var r in rows) target.Add(r);
                setStatus(rows.Count == 0 ? none : string.Format(count, rows.Count));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => setStatus(string.Format(CommonText.ErrorWithMessage, ex.Message)));
        }
    }

    private async Task LoadTaxesAsync(long id, CancellationToken ct)
    {
        if (_activity is null) return;
        try
        {
            var months = await Task.Run(() => _activity.TaxesAsync(id, ct), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                Taxes.Clear();
                foreach (var m in months) Taxes.Add(new EntityTaxMonthRowVm(m));
                HasTaxes    = months.Count > 0;
                TaxesStatus = months.Count == 0 ? "" : string.Format(CorpText.EntityTaxesSummary,
                    months.Sum(m => m.Ratting), months.Sum(m => m.Industry),
                    months.Select(m => (m.Year, m.Month)).Distinct().Count());
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                HasTaxes    = true;
                TaxesStatus = string.Format(CommonText.ErrorWithMessage, ex.Message);
            });
        }
    }

    /// <summary>The pilot's corporation history row picked; its summary loads below the grid.</summary>
    private EntityHistoryRow? _selectedHistory;
    public EntityHistoryRow? SelectedHistory
    {
        get => _selectedHistory;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedHistory, value);
            if (value is not null && Kind is EntityKind.Pilot && _activity is not null && _loadedId > 0)
                _ = LoadStintAsync(_loadedId, value, _cts.Token);
        }
    }

    public bool HasStintSummaries => _activity is not null && Kind is EntityKind.Pilot;

    private EntityStintSummaryVm? _stint;
    public EntityStintSummaryVm? Stint { get => _stint; private set => this.RaiseAndSetIfChanged(ref _stint, value); }

    private string _stintStatus = "";
    public string StintStatus { get => _stintStatus; private set => this.RaiseAndSetIfChanged(ref _stintStatus, value); }

    private async Task LoadStintAsync(long id, EntityHistoryRow row, CancellationToken ct)
    {
        if (_activity is null) return;
        Stint       = null;
        StintStatus = CorpText.Loading;
        try
        {
            var s = await Task.Run(() => _activity.StintSummaryAsync(id, row.LinkId, row.Start, row.End, ct), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || !ReferenceEquals(_selectedHistory, row)) return;
                Stint       = new EntityStintSummaryVm(row, s);
                StintStatus = "";
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => StintStatus = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    // Each selection cancels the last, so switching quickly cannot leave a slower load
    // writing its results over a newer one.
    private CancellationTokenSource _cts = new();

    public async Task LoadAsync(long id)
    {
        var prev = _cts;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try { prev.Cancel(); prev.Dispose(); } catch { }   // NOSONAR - Cancel, not CancelAsync: done before this method yields, so no other call runs in between.

        try
        {
            // Everything below words SDE names in the interface language — the header here, the
            // facts and every list in the service — so the names are awaited once, first.
            await SdeNames.EnsureLoadedAsync(ct);

            var detail = await _service.DetailAsync(Kind, id, ct);
            if (detail is null || ct.IsCancellationRequested) return;

            var shown = EntityBrowserService.ShownName(Kind, id, detail.Name);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _loadedId = id;

                // Keep the picker in step with what a link loaded, so the box does not
                // still read the previous entity. It reads what the dropdown would have shown.
                _selectedMatch = new EntityMatch(id, shown, "");
                this.RaisePropertyChanged(nameof(SelectedMatch));
                _searchText = shown;
                this.RaisePropertyChanged(nameof(SearchText));

                _englishName = detail.Name;
                Name         = shown;
                Subtitle    = detail.Subtitle;
                Description = detail.Description;
                Image = null; CorpLogo = null; AllianceLogo = null; HasAffiliation = false;

                Facts.Clear();
                foreach (var f in detail.Facts)
                    if (!string.IsNullOrWhiteSpace(f.Value)) Facts.Add(f);

                HasSelection = true;
                this.RaisePropertyChanged(nameof(NoSelection));
                this.RaisePropertyChanged(nameof(HasDescription));
                Status = "";

                // A new entity starts its zKillboard pages from nothing — and at once, if its
                // Kills / Losses tab is the one already open.
                _zkbFor     = id;
                _zkbPages   = 0;
                _zkbOldest  = null;
                _zkbDone    = false;
                _zkbStored  = 0;
                _zkbStarted = false;
                CanLoadMoreKills  = false;
                LoadMoreKillsText = MoreKillsText;
                StartZkbIfWanted();

                ZkbStats       = null;
                ZkbStatsStatus = HasKills ? CorpText.ZkbStatsLoading : "";

                EntityContracts.Clear(); Trades.Clear(); Taxes.Clear();
                HasTaxes = false;
                _selectedHistory = null; this.RaisePropertyChanged(nameof(SelectedHistory));
                Stint = null; StintStatus = HasStintSummaries ? CorpText.StintPickRow : "";
            });

            // Everything below is optional detail — the About pane is already usable, so
            // none of it blocks the others.
            if (detail.ImageUrl is { } url) _ = LoadImageAsync(url, ct);
            _ = EnrichAsync(id, ct);
            if (HasKills) _ = LoadZkbStatsAsync(id, ct);
            if (HasKills) _ = LoadKillsAsync(id, ct);
            if (HasIntel)   _ = LoadIntelAsync(id, ct);
            if (HasMembers) _ = LoadMembersAsync(id, ct);
            if (HasHistory)  _ = LoadHistoryAsync(id, ct);
            if (HasActivity) _ = LoadActivityAsync(id, ct);
            if (HasActivity) _ = LoadTaxesAsync(id, ct);
            if (HasStations) _ = LoadStationsAsync(id, ct);
            if (Kind is EntityKind.NpcCorp or EntityKind.PlayerCorp) _ = LoadOrdersAsync(id, ct);
            if (HasLpOffers) _ = LoadListAsync(LpOffers, () => _service.NpcCorpLpOffersAsync(id, ct),
                                               v => LpOffersStatus = v,
                                               CorpText.NoLpOffersFound,
                                               CorpText.LpOffersCount);
            if (HasWarfare)  _ = LoadListAsync(Warfare, () => _service.FactionWarfareAsync(id, ct),
                                               v => WarfareStatus = v,
                                               CorpText.NoWarfareSystemsFound,
                                               CorpText.WarfareSystemsCount);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => Status = string.Format(CommonText.ErrorWithMessage, ex.Message));
        }
    }

    /// <summary>
    /// Public ESI detail, folded in once it arrives. Appended rather than replacing the
    /// local facts, and only after they are already on screen — the pane must not sit empty
    /// waiting on a network call.
    /// </summary>
    private async Task EnrichAsync(long id, CancellationToken ct)
    {
        try
        {
            var (facts, description, esiName) = await _service.EnrichAsync(Kind, id, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;

                // The local name cache can have no row for an entity reached by id alone, in
                // which case the header is showing "Unknown 90000001". ESI just told us what it
                // is actually called. ⚠️ Compared in English — ESI's is English, and the header
                // is not, for an NPC corporation.
                if (!string.IsNullOrWhiteSpace(esiName) && _englishName != esiName)
                {
                    _englishName = esiName!;
                    var shown    = EntityBrowserService.ShownName(Kind, id, esiName!);
                    Name = shown;

                    // The picker was filled from the same unknown name, so it has to follow —
                    // otherwise the box still reads "Unknown 3004245" beside a header that now
                    // has the real one.
                    _selectedMatch = new EntityMatch(id, shown, "");
                    this.RaisePropertyChanged(nameof(SelectedMatch));
                    _searchText = shown;
                    this.RaisePropertyChanged(nameof(SearchText));
                }

                foreach (var f in facts)
                    if (!string.IsNullOrWhiteSpace(f.Value)) Facts.Add(f);

                foreach (var f in facts)
                {
                    // ⚠️ Not by the fact's label ("Corporation"), which is words on the screen and
                    // will not be English in every language. A pilot's corporation is the only
                    // player-corp fact outside an alliance, whose creator and executor corps are
                    // not an affiliation (see HasAffiliation below).
                    if (f.LinkKind == EntityKind.PlayerCorp && Kind is not EntityKind.Alliance)
                        _ = LoadLogoAsync(EntityBrowserService.ImageUrlFor(EntityKind.PlayerCorp, f.LinkId),
                                          v => CorpLogo = v, ct);
                    if (f.LinkKind == EntityKind.Alliance)
                        _ = LoadLogoAsync(EntityBrowserService.ImageUrlFor(EntityKind.Alliance, f.LinkId),
                                          v => AllianceLogo = v, ct);
                }
                // Not for an alliance: its creator and executor corps are links, but they
                // are not an affiliation of the alliance and a logo stack implies they are.
                HasAffiliation = Kind is not EntityKind.Alliance
                              && facts.Any(f => f.LinkKind is EntityKind.PlayerCorp or EntityKind.Alliance);

                if (description.Length > 0)
                {
                    Description = description;
                    this.RaisePropertyChanged(nameof(HasDescription));
                }
            });
        }
        catch (OperationCanceledException) { }
        catch { /* additive only */ }
    }

    private async Task LoadMembersAsync(long id, CancellationToken ct)
    {
        try
        {
            var rows = Kind switch
            {
                EntityKind.Alliance => await _service.AllianceCorpsAsync(id, ct),
                EntityKind.NpcCorp  => await _service.NpcCorpAgentsAsync(id, ct),
                EntityKind.Station  => await _service.StationAgentsAsync(id, ct),
                _                   => await _service.FactionCorpsAsync(id, ct),
            };
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                Members.Clear();
                foreach (var r in rows) Members.Add(r);
                var agents = Kind is EntityKind.NpcCorp or EntityKind.Station;
                MembersStatus = rows.Count == 0
                    ? Kind is EntityKind.Alliance
                        ? CorpText.NoMemberCorpsReturned
                        : agents
                            ? CorpText.NoAgentsFound
                            : CorpText.NoMemberCorpsFound
                    : agents
                        ? string.Format(CorpText.AgentsCount, rows.Count)
                        : string.Format(CorpText.MemberCorpsCount, rows.Count);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { MembersStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    private async Task LoadHistoryAsync(long id, CancellationToken ct)
    {
        try
        {
            var rows = Kind is EntityKind.Pilot
                ? await _service.CharacterCorpHistoryAsync(id, ct)
                : await _service.CorpAllianceHistoryAsync(id, ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                History.Clear();
                foreach (var r in rows) History.Add(r);
                HistoryStatus = rows.Count == 0
                    ? Kind is EntityKind.Pilot ? CorpText.NoCorpHistory : CorpText.NoAllianceHistory
                    : string.Format(CorpText.HistoryPeriodsCount, rows.Count);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { HistoryStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    private async Task LoadLogoAsync(string? url, Action<Bitmap> set, CancellationToken ct)
    {
        if (url is null) return;
        try
        {
            var bytes = await _http.GetByteArrayAsync(url, ct);
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            await Dispatcher.UIThread.InvokeAsync(() => { if (!ct.IsCancellationRequested) set(bmp); });
        }
        catch { /* decoration */ }
    }

    private async Task LoadImageAsync(string url, CancellationToken ct)
    {
        try
        {
            var bytes = await _http.GetByteArrayAsync(url, ct);
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            await Dispatcher.UIThread.InvokeAsync(() => { if (!ct.IsCancellationRequested) Image = bmp; });
        }
        catch { /* portraits are decoration — a missing one is not worth reporting */ }
    }

    private async Task LoadKillsAsync(long id, CancellationToken ct)
    {
        try
        {
            var page = await _killmails.GetListAsync(0, EntityBrowserService.MaxDetailRows,
                entityKind: Kind, entityId: id, ct: ct);
            var rows = page.Rows.Select(r => new KillmailListRowVm(r)).ToList();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // ⚠️ Nor once a zKillboard page is on screen: that list is complete back to its
                // oldest kill, and this one is only what happened to be stored.
                if (ct.IsCancellationRequested || _zkbPages > 0) return;
                Kills.Clear();
                foreach (var r in rows) Kills.Add(r);
                _ = Task.WhenAll(rows.Select(r => r.LoadImagesAsync()));
                // While zKillboard is being asked, its own status stands.
                if (_zkbBusyFor == id) return;
                KillsStatus = rows.Count == 0
                    ? CorpText.NoKillmailsForEntity
                    : rows.Count >= EntityBrowserService.MaxDetailRows
                        ? string.Format(CorpText.RecentKillmailsCapped, rows.Count)
                        : string.Format(CorpText.RecentKillmailsCount, rows.Count);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { KillsStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    // ── zKillboard stats, in the header ───────────────────────────────────────

    /// <summary>The panel, once zKillboard has answered for the entity on screen.</summary>
    private ZkbStatsVm? _zkbStats;
    public ZkbStatsVm? ZkbStats
    {
        get => _zkbStats;
        private set
        {
            this.RaiseAndSetIfChanged(ref _zkbStats, value);
            this.RaisePropertyChanged(nameof(HasZkbStats));
        }
    }
    public bool HasZkbStats => ZkbStats is not null;

    /// <summary>Loading, why there are none, or "" once the panel is filled.</summary>
    private string _zkbStatsStatus = "";
    public string ZkbStatsStatus { get => _zkbStatsStatus; private set => this.RaiseAndSetIfChanged(ref _zkbStatsStatus, value); }

    /// <summary>
    /// The entity's summary from zKillboard, asked for as it is picked — the header shows on
    /// every tab, so unlike the kill pages this is not left until a tab opens. One request, kept
    /// ten minutes by the service. On the entity's token, like everything else it loads.
    /// </summary>
    private async Task LoadZkbStatsAsync(long id, CancellationToken ct)
    {
        try
        {
            var answer = await Task.Run(() => _killmails.ZkbStatsAsync(Kind, id, ct), ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || _loadedId != id) return;
                if (answer.Problem is { } problem)
                {
                    ZkbStatsStatus = string.Format(CorpText.ZkbStatsProblem, problem);
                    return;
                }
                if (answer.Stats is not { } stats)
                {
                    ZkbStatsStatus = CorpText.ZkbStatsNone;
                    return;
                }
                ZkbStats       = new ZkbStatsVm(stats, ZkbUrl(Kind, id));
                ZkbStatsStatus = "";
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_loadedId == id) ZkbStatsStatus = string.Format(CorpText.ZkbStatsFailed, ex.Message);
            });
        }
    }

    private static string ZkbUrl(EntityKind kind, long id) => kind switch
    {
        EntityKind.Pilot      => $"https://zkillboard.com/character/{id}/",
        EntityKind.PlayerCorp => $"https://zkillboard.com/corporation/{id}/",
        _                     => $"https://zkillboard.com/alliance/{id}/",
    };

    // ── Kills: everything zKillboard has, a page at a time ────────────────────
    //
    // The database holds only the kills something brought in — our own, a feed, a backfill — so
    // for anyone else it is a sample. zKillboard has them all, 200 to a page, newest first. A
    // page is pulled and stored when asked for, and the tab then shows every stored kill back to
    // that page's oldest: complete down to there, since anything this database had that zKillboard
    // did not is in the same window.

    /// <summary>
    /// Bound to the Kills / Losses tab. zKillboard is only asked once the tab is open — it is a
    /// network round trip per page, and most entities are looked at for their About pane.
    /// </summary>
    private bool _killsTabSelected;
    public bool KillsTabSelected
    {
        get => _killsTabSelected;
        set
        {
            this.RaiseAndSetIfChanged(ref _killsTabSelected, value);
            if (value) StartZkbIfWanted();
        }
    }

    private static string MoreKillsText  => CorpText.KillsLoadMore;
    private static string RetryKillsText => CorpText.KillsTryAgain;

    /// <summary>The Load more button: shown while zKillboard may hold older kills.</summary>
    private bool _canLoadMoreKills;
    public bool CanLoadMoreKills { get => _canLoadMoreKills; private set => this.RaiseAndSetIfChanged(ref _canLoadMoreKills, value); }

    private string _loadMoreKillsText = MoreKillsText;
    public string LoadMoreKillsText { get => _loadMoreKillsText; private set => this.RaiseAndSetIfChanged(ref _loadMoreKillsText, value); }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LoadMoreKillsCommand { get; }

    // Which entity the pages belong to, how many are in, the oldest kill they cover, whether
    // zKillboard has run out, and how many kills they brought that were not stored before.
    // Touched on the UI thread only.
    private long            _zkbFor;
    private int             _zkbPages;
    private DateTimeOffset? _zkbOldest;
    private bool            _zkbDone;
    private int             _zkbStored;
    private bool            _zkbStarted;

    /// <summary>The entity a pull is running for, or zero. Per entity, so a pull for the last one
    /// finishing late cannot mark the new one's as done.</summary>
    private long _zkbBusyFor;

    /// <summary>The first page, the first time this entity's tab is open — once, so a failure is
    /// retried from the button rather than on every return to the tab.</summary>
    private void StartZkbIfWanted()
    {
        if (!HasKills || !KillsTabSelected || !HasSelection || _zkbStarted || _zkbFor != _loadedId || _loadedId == 0)
            return;
        _zkbStarted = true;
        _ = PullZkbPageAsync(_loadedId, 1, _cts.Token);
    }

    private void LoadMoreKills()
    {
        if (!HasSelection || _zkbDone || _zkbBusyFor != 0 || _zkbFor != _loadedId) return;
        _zkbStarted = true;
        _ = PullZkbPageAsync(_loadedId, _zkbPages + 1, _cts.Token);
    }

    /// <summary>
    /// One zKillboard page: pulled, stored, and its window added to the list.
    ///
    /// <para>⚠️ On the token of the entity it is for, so choosing another record mid-load cancels
    /// it — the HTTP call, and the save with it, since nothing is written until the whole page is
    /// staged. Every write back to the screen checks it is still that record's.</para>
    /// </summary>
    private async Task PullZkbPageAsync(long id, int page, CancellationToken ct)
    {
        _zkbBusyFor      = id;
        CanLoadMoreKills = false;
        KillsStatus      = page == 1
            ? CorpText.KillsAsking
            : string.Format(CorpText.KillsLoadingPage, Kills.Count, page);

        // Where the last page stopped; page one runs to the present.
        var previous = _zkbOldest;

        try
        {
            // ⚠️ Off the UI thread. A page stages some four thousand rows and SQLite has no real
            // async I/O, so saving it from here would freeze the window for as long as it took.
            var (result, rows) = await Task.Run(async () =>
            {
                var pulled = await _killmails.PullEntityPageAsync(Kind, id, page, ct);
                if (!pulled.Reached || pulled.Kills == 0) return (pulled, new List<KillmailListRowVm>());

                // Everything stored in this page's window: the kills it brought, and any this
                // database held that zKillboard does not.
                var window = await _killmails.GetListAsync(0, 5_000, entityKind: Kind, entityId: id, ct: ct,
                    since: pulled.Oldest, before: previous);
                return (pulled, window.Rows.Select(r => new KillmailListRowVm(r)).ToList());
            }, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || _loadedId != id || _zkbFor != id) return;

                if (!result.Reached)
                {
                    var why = result.Problem ?? DataText.ZkbUnreachable;
                    KillsStatus = page == 1
                        ? string.Format(CorpText.KillsProblemStoredOnly, why)
                        : string.Format(CorpText.KillsProblemPage, why, Kills.Count, page);
                    LoadMoreKillsText = RetryKillsText;
                    CanLoadMoreKills  = true;
                    return;
                }

                LoadMoreKillsText = MoreKillsText;
                if (result.Kills == 0)
                {
                    _zkbDone = true;
                    CanLoadMoreKills = false;
                    KillsStatus = page == 1
                        ? (Kills.Count == 0
                            ? CorpText.KillsNoneAnywhere
                            : string.Format(CorpText.KillsStoredNoneOnZkb, Kills.Count))
                        : string.Format(CorpText.KillsEverything, Kills.Count);
                    return;
                }

                _zkbPages   = page;
                _zkbOldest  = result.Oldest;
                _zkbStored += result.Stored;

                if (page == 1) Kills.Clear();
                var shown = Kills.Select(k => k.KillMailId).ToHashSet();
                var added = rows.Where(r => shown.Add(r.KillMailId)).ToList();
                foreach (var r in added) Kills.Add(r);
                _ = Task.WhenAll(added.Select(r => r.LoadImagesAsync()));

                // ⚠️ zKillboard refuses page 101, so the button stops at 100 — saying so, rather
                // than leaving a reader to wonder where it went.
                var last = page >= ZkillboardApiClient.MaxEntityPage;
                CanLoadMoreKills = !last;
                KillsStatus = Sentences.Join(
                    string.Format(CorpText.KillsBackTo, Kills.Count, result.Oldest!.Value.ToLocalTime(), _zkbStored),
                    last ? string.Format(CorpText.KillsPageLimit, ZkillboardApiClient.MaxEntityPage) : "");
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_loadedId != id) return;
                KillsStatus       = string.Format(CorpText.KillsPageFailed, ex.Message);
                LoadMoreKillsText = RetryKillsText;
                CanLoadMoreKills  = true;
            });
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => { if (_zkbBusyFor == id) _zkbBusyFor = 0; });
        }
    }

    private async Task LoadIntelAsync(long id, CancellationToken ct)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { LastSeenText = ""; _lastSeenSystemId = 0; });
            var seen = await _service.LastSeenAsync(id, ct);
            if (seen is { } s && !ct.IsCancellationRequested)
            {
                var line = LastSeenLine(s.Row, s.System, DateTimeOffset.UtcNow);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    LastSeenText = line;
                    _lastSeenSystemId = s.Row.SystemId;
                });
            }

            var rows = await _service.IntelAsync(id, ct);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                Intel.Clear();
                foreach (var r in rows) Intel.Add(r);
                IntelStatus = rows.Count == 0
                    ? CorpText.NoIntelSightings
                    : string.Format(CorpText.IntelSightingsCount, rows.Count);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { IntelStatus = string.Format(CommonText.ErrorWithMessage, ex.Message); }
    }

    /// <summary>"Last seen in X, 3 h ago · Sabre · Reported", from the pilot's last-seen row.</summary>
    public static string LastSeenLine(EveConsole.Models.IntelLastSeen row, string system, DateTimeOffset now)
    {
        var at = EveConsole.Services.Intel.IntelSnapshotBuilder.TryParse(row.SeenAt, out var t) ? t : now;
        var parts = new List<string>
        {
            string.Format(System.Globalization.CultureInfo.CurrentCulture, IntelText.PilotLastSeen, system, IntelWords.LongAge(at, now)),
        };
        if (row.ShipTypeId is > 0 and int type) parts.Add(SdeNames.Type(type, row.ShipName ?? ""));
        else if (row.ShipName is { Length: > 0 } ship) parts.Add(ship);
        parts.Add(row.Source switch
        {
            EveConsole.Models.IntelLastSeenSource.LocalPaste   => IntelText.PilotSourceLocal,
            EveConsole.Models.IntelLastSeenSource.KillAttacker => IntelText.PilotSourceAttacker,
            EveConsole.Models.IntelLastSeenSource.KillVictim   => IntelText.PilotSourceVictim,
            _                                                  => IntelText.PilotSourceReport,
        });
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }
}
