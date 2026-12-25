using System.Collections.ObjectModel;
using System.Reactive;
using System.Reactive.Linq;
using Avalonia.Threading;
using EveConsole.Agent;
using EveConsole.Data;
using EveConsole.Api;
using EveConsole.Auth;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using Avalonia.Media;

namespace EveConsole.ViewModels;

/// <summary>One line of the online-characters hover in the header.</summary>
public sealed class OnlineCharacterVm(string name, string location, string ship, bool isDocked,
                                      long characterId, int shipTypeId) : ReactiveObject
{
    public string Name     => name;
    public string Location => location;
    public string Ship     => ship;
    public bool   IsDocked => isDocked;

    private Avalonia.Media.Imaging.Bitmap? _portrait, _shipIcon;
    public Avalonia.Media.Imaging.Bitmap? Portrait { get => _portrait; private set => this.RaiseAndSetIfChanged(ref _portrait, value); }
    public Avalonia.Media.Imaging.Bitmap? ShipIcon { get => _shipIcon; private set => this.RaiseAndSetIfChanged(ref _shipIcon, value); }

    /// <summary>
    /// The pictures: kept from the row this replaces where they still apply, fetched where not.
    ///
    /// <para>⚠️ Kept, because the list is rebuilt every thirty seconds. Fetched afresh, even from
    /// the cache, every picture blanked for a moment under anyone reading the tooltip.</para>
    /// </summary>
    public void LoadIcons(OnlineCharacterVm? was)
    {
        if (was is not null && was.CharacterId == characterId) Portrait = was.Portrait;
        if (was is not null && was.ShipTypeId == shipTypeId)   ShipIcon = was.ShipIcon;

        if (Portrait is null) _ = LoadPortraitAsync();
        if (ShipIcon is null) _ = ItemIcons.LoadAsync(shipTypeId, b => ShipIcon = b);
    }

    private long CharacterId => characterId;
    private int  ShipTypeId  => shipTypeId;

    private async Task LoadPortraitAsync()
    {
        var bmp = await EveImageCache.GetAsync($"https://images.evetech.net/characters/{characterId}/portrait?size=32");
        if (bmp is not null) Dispatcher.UIThread.Post(() => Portrait = bmp);
    }
}

public class MainWindowViewModel : ReactiveObject
{
    public OverviewViewModel              OverviewVm             { get; }
    public AlertSettingsViewModel         AlertSettingsVm        { get; }
    public CharacterViewModel             CharacterVm            { get; }
    public SdeViewModel                   SdeVm                  { get; }
    public UpdateViewModel                UpdateVm               { get; }

    // ── Which database this window is talking to ──────────────────────────────

    /// <summary>"PostgreSQL" or "SQLite", for the title bar.</summary>
    public string DbEngineLabel => DbEngine.DisplayName;

    /// <summary>Drives the icon's colour, so the two are told apart before the word is read.</summary>
    public bool DbIsPostgres => DbEngine.IsPostgres;

    private string _dbEngineTip = "";
    /// <summary>
    /// Where the data actually lives, on hover.
    ///
    /// <para>⚠️ Refreshed every ten minutes, not filled once. The size is the part worth hovering
    /// for and it is the part that moves — an import, a copy, a month of polling — so a figure fixed
    /// at startup goes on quoting what the database was when the window opened, which on a client
    /// left running for days is simply wrong.</para>
    ///
    /// <para>Still not on hover: a tooltip is no reason to touch the database every time a pointer
    /// crosses it. Ten minutes is often enough to never be far out and rare enough to cost nothing
    /// — the SQLite figure is a file length, the PostgreSQL one a single pg_database_size call.</para>
    /// </summary>
    public string DbEngineTip
    {
        get => _dbEngineTip;
        private set => this.RaiseAndSetIfChanged(ref _dbEngineTip, value);
    }

    // ⚠️ Read on the thread pool, the tip set back here. This runs every ten minutes from a UI
    // timer, and opening a PostgreSQL connection does real work before its first await — the
    // window froze for 3.7 s on it (AppErrors 2026-10-14, "Db.TipRefresh"). Only the assignment
    // belongs on the UI thread.
    private async Task LoadDbEngineTipAsync() => DbEngineTip = await Task.Run(ReadDbEngineTipAsync);

    private static async Task<string> ReadDbEngineTipAsync()
    {
        try
        {
            if (DbEngine.IsPostgres)
            {
                var cs = AppConfig.GetPostgresConnection() ?? "";
                var b  = new Npgsql.NpgsqlConnectionStringBuilder(cs);

                await using var conn = new Npgsql.NpgsqlConnection(AppDb.PostgresConnectionString(cs));
                await conn.OpenAsync().ConfigureAwait(false);
                await using var cmd = new Npgsql.NpgsqlCommand(
                    "SELECT pg_size_pretty(pg_database_size(current_database()))", conn);
                var size = (await cmd.ExecuteScalarAsync().ConfigureAwait(false))?.ToString() ?? ShellText.DbSizeUnknown;

                return string.Format(ShellText.TipDbPostgres, b.Host, b.Database, size);
            }

            var path = AppConfig.GetDbPath();
            var fileSize = File.Exists(path)
                ? $"{new FileInfo(path).Length / 1024d / 1024d:N0} MB"
                : ShellText.DbFileNotFound;
            return string.Format(ShellText.TipDbSqlite, path, fileSize);
        }
        catch (Exception ex)
        {
            // The label still names the engine; only the detail is missing.
            return string.Format(ShellText.TipDbUnreadable, DbEngine.DisplayName, ex.Message.Split('\n')[0]);
        }
    }

    // ── Which client is doing the background work ─────────────────────────────

    private readonly WorkerLease    _workerLease;
    private readonly AlarmMuteState _mute;
    private readonly DispatcherTimer _workerTimer;

    private string _workerOwner = "…";
    /// <summary>
    /// Who holds the lease, in as few words as the bar has room for: <c>this client</c>, the
    /// other client's host name, or <c>none</c>.
    /// </summary>
    public string WorkerOwner
    {
        get => _workerOwner;
        private set => this.RaiseAndSetIfChanged(ref _workerOwner, value);
    }

    private WorkerOwnership _workerState = WorkerOwnership.Unknown;
    /// <summary>Drives the colour, so "nobody is polling" reads before the word does.</summary>
    public WorkerOwnership WorkerState
    {
        get => _workerState;
        private set => this.RaiseAndSetIfChanged(ref _workerState, value);
    }

    private string _workerTip = ShellText.TipWorkerChecking;
    /// <summary>Host, pid and version of the holder, on hover.</summary>
    public string WorkerTip
    {
        get => _workerTip;
        private set => this.RaiseAndSetIfChanged(ref _workerTip, value);
    }

    /// <summary>⚠️ The lease raises its events from its own loop, never the UI thread.</summary>
    private void OnLeaseChanged() => Dispatcher.UIThread.Post(() => _ = RefreshWorkerAsync());

    /// <summary>
    /// Re-reads who holds the lease.
    ///
    /// <para>⚠️ Polled as well as event-driven. Gained and Lost describe THIS process, which is
    /// only half the question — another client taking over, or dying, changes the answer with
    /// nothing here to notice it.</para>
    /// </summary>
    private async Task RefreshWorkerAsync()
    {
        // One process, no contest, nothing to report but itself.
        if (!DbEngine.IsPostgres)
        {
            WorkerOwner = ShellText.WorkerThisClient;
            WorkerState = WorkerOwnership.Mine;
            WorkerTip   = string.Format(ShellText.TipWorkerSqlite, ShellText.WorkerHeadlineMine,
                                        Environment.MachineName, Environment.ProcessId, AppVersion.Number);
            return;
        }

        var s = await WorkerLease.ReadStatusAsync();

        // ⚠️ IsHolder decides "mine", not a host name match. Two clients on one machine report the
        // same host, and just after a handover the row can still name the previous holder — the
        // lock is the only thing that actually knows.
        if (_workerLease.IsHolder)
        {
            WorkerOwner = ShellText.WorkerThisClient;
            WorkerState = WorkerOwnership.Mine;
            WorkerTip   = s is null
                ? ShellText.WorkerHeadlineMine
                : Describe(ShellText.WorkerHeadlineMine, s);
            return;
        }

        if (s is null)
        {
            WorkerOwner = ShellText.WorkerNone;
            WorkerState = WorkerOwnership.None;
            WorkerTip   = ShellText.TipWorkerUnclaimed;
            return;
        }

        if (!WorkerLease.IsLive(s))
        {
            WorkerOwner = ShellText.WorkerNone;
            WorkerState = WorkerOwnership.None;
            WorkerTip   = Describe(ShellText.WorkerHeadlineStale, s);
            return;
        }

        WorkerOwner = s.HostName;
        WorkerState = WorkerOwnership.Other;
        WorkerTip   = Describe(ShellText.WorkerHeadlineOther, s);
    }

    private static string Describe(string headline, BackgroundWorkerStatus s) =>
        string.Format(ShellText.TipWorkerDetails, headline,
                      s.Headless ? string.Format(ShellText.WorkerHostHeadless, s.HostName) : s.HostName,
                      s.ProcessId, s.Version, s.LeaseTakenUtc.ToLocalTime(),
                      Ago(DateTimeOffset.UtcNow - s.HeartbeatUtc));

    private static string Ago(TimeSpan t) =>
        t < TimeSpan.FromMinutes(1) ? string.Format(ShellText.AgoSeconds, Math.Max(0, (int)t.TotalSeconds))
      : t < TimeSpan.FromHours(1)   ? string.Format(ShellText.AgoMinutes, (int)t.TotalMinutes)
      :                               string.Format(ShellText.AgoHours, (int)t.TotalHours);

    // ── Whether this machine stays quiet for alarms ───────────────────────────

    /// <summary>
    /// Silences the alarm actions that interrupt someone here — sound, dialog, and the agent
    /// speaking — without touching what gets recorded.
    ///
    /// <para>⚠️ Backed by the shared <see cref="AlarmMuteState"/>, not a field of its own. The
    /// Alarms tool has its own button for this, and two copies would let one of them go on saying
    /// "on" after the other muted — with the beacon un-struck and the operator believing they are
    /// silent when they are not.</para>
    /// </summary>
    public bool AlarmsMuted
    {
        get => _mute.Muted;
        set => _mute.Muted = value;
    }

    /// <summary>The action a click would take, for a menu item or a button that toggles.</summary>
    public string AlarmsMuteMenuText => _mute.ToggleText;

    private void OnMuteChanged()
    {
        this.RaisePropertyChanged(nameof(AlarmsMuted));
        this.RaisePropertyChanged(nameof(AlarmsMuteMenuText));
        RefreshAlarmsTip();
    }

    public ApiActivityViewModel           ActivityVm             { get; }
    public EsiExplorerViewModel           ExplorerVm             { get; }
    public ErrorLogViewModel              ErrorLogVm             { get; }
    public AgentUsageViewModel            AgentUsageVm           { get; }
    public GameLogViewerViewModel         GameLogViewerVm        { get; }
    public ChatLogViewerViewModel         ChatLogViewerVm        { get; }
    public AssetBrowserViewModel          AssetBrowserVm         { get; }
    public IndustryBrowserViewModel       IndustryBrowserVm      { get; }
    public CharacterViewerViewModel       CharacterViewerVm      { get; }
    public ItemBrowserViewModel           ItemBrowserVm          { get; }
    public NetWorthViewModel              NetWorthVm             { get; }
    public IncomeExpenseViewModel         IncomeExpenseVm        { get; }
    /// <summary>The Income &amp; Expense tool. Not <see cref="IncomeExpenseVm"/>, which is the
    /// Overview's section: the tool's owner and dates must not move the Overview.</summary>
    public IncomeExpenseToolViewModel     IncomeExpenseToolVm    { get; }
    public TradeOpportunitiesViewModel    TradeOpportunitiesVm   { get; }
    public IndustryOpportunitiesViewModel IndustryOpportunitiesVm { get; }
    public IndyParksViewModel             IndyParksVm            { get; }
    public SystemIndexViewModel           SystemIndexVm          { get; }
    public JabberViewModel                JabberVm               { get; }
    public MumbleViewModel                MumbleVm               { get; }
    public IrcViewModel                   IrcVm                  { get; }
    public MessagesViewModel              MessagesVm             { get; }
    public GroupChatViewModel             GroupChatVm            { get; }

    /// <summary>The top bar's icon: the Messages tool, on what most needs reading if anything does.</summary>
    public ReactiveCommand<Unit, Unit> OpenMessagesCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenGroupChatCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenEveMailCommand { get; }
    public ProductionCalculatorViewModel  ProductionCalcVm       { get; }
    public FittingViewModel               FittingVm              { get; }
    public PriceOverrideViewModel         PriceOverrideVm        { get; }
    public StructureBrowserViewModel      StructureBrowserVm     { get; }
    public PlanetaryIndustryViewModel     PlanetaryIndustryVm    { get; }
    /// <summary>Planetary Industry's one door to the data, for the Settings window's PI boxes.</summary>
    public EveConsole.Services.Pi.PiService Pi                   { get; }
    public MapToolViewModel                MapVm                  { get; }

    /// <summary>The Intel tool: live intel by system, the feed, and pastes.</summary>
    public IntelViewModel                  IntelVm                { get; }

    /// <summary>
    /// What the Intel tool is given to reach beyond itself: Settings (the kill-feed warning's link), the
    /// map, and who parses intel. A copy inherits the same.
    /// </summary>
    private IntelViewModel WireIntel(IntelViewModel intel)
    {
        intel.OpenSettingsTab = tab => OpenSettingsTab?.Invoke(tab);
        intel.ShowOnMap = id =>
        {
            ShowTool("universe");
            MapVm.ShowUniverseTab().Map.FocusSystems([id]);
        };
        intel.WorkerLine = () => WorkerState switch
        {
            WorkerOwnership.Mine  => IntelText.WorkerHere,
            WorkerOwnership.Other => string.Format(System.Globalization.CultureInfo.CurrentCulture, IntelText.WorkerOn, WorkerOwner),
            WorkerOwnership.None  => IntelText.WorkerNone,
            _                     => "",
        };
        return intel;
    }
    public AlarmsViewModel                AlarmsVm               { get; }
    public SchedulerViewModel             SchedulerVm            { get; }
    public JumpPlannerViewModel           JumpPlannerVm          { get; }
    public AlarmActionRunner              AlarmActions           { get; }
    public WalletViewModel                WalletVm               { get; }
    public ContractsViewModel             ContractsVm            { get; }
    public NotificationsViewModel         NotificationsVm        { get; }
    public MarketViewerViewModel          MarketViewerVm         { get; }
    public SalesTrackerViewModel          SalesTrackerVm         { get; }
    public SaleListingViewModel           SaleListingBuildVm     { get; }
    public SaleListingViewModel           SaleListingMarketVm    { get; }
    public OrderTrackerViewModel          OrderTrackerVm         { get; }
    public StandingBuyOrdersViewModel     StandingBuyOrdersVm    { get; }
    public WorklistViewModel              WorklistVm             { get; }
    public LpMarketValuesViewModel        LpMarketValuesVm       { get; }
    public ItemValuationViewModel         ItemValuationVm        { get; }
    public PlayerEntitiesViewModel        PlayerEntitiesVm       { get; }
    public NpcEntitiesViewModel           NpcEntitiesVm          { get; }
    public MarketSettingsViewModel        MarketVm               { get; }
    public TimerSettingsViewModel         TimerVm                { get; }
    public AgentPanelViewModel            AgentVm                { get; }
    public MarketLevelViewModel           MarketLevelVm          { get; }
    public InvLevelViewModel              InvLevelVm             { get; }
    public SalePostingViewModel           SalePostingVm          { get; }
    public StoresViewModel                StoresVm               { get; }
    public CorpActivityViewModel          CorpActivityVm         { get; }
    public CorpStructuresViewModel        CorpStructuresVm       { get; }
    public MercenaryDensViewModel         MercenaryDensVm        { get; }
    public ClientLayoutsViewModel         ClientLayoutsVm        { get; }
    public KillmailBrowserViewModel       KillmailBrowserVm      { get; }
    public BattleReportViewModel          BattleReportVm         { get; }
    public EveMailViewModel               EveMailVm              { get; }
    public PriceHistorySettingsViewModel  PriceHistorySettingsVm { get; }
    public PollingSettingsViewModel       PollingSettingsVm      { get; }
    public CorpTop10SettingsViewModel     CorpTop10SettingsVm    { get; }
    public SlackSettingsViewModel         SlackSettingsVm        { get; }
    public OnlineServicesSettingsViewModel OnlineServicesSettingsVm { get; }
    public ConnectorSettingsViewModel     ConnectorSettingsVm    { get; }
    public DiscordSettingsViewModel       DiscordSettingsVm      { get; }
    public GameLogSettingsViewModel       GameLogSettingsVm      { get; }
    public ChatLogSettingsViewModel       ChatLogSettingsVm      { get; }
    public ZkillboardSettingsViewModel    ZkbSettingsVm          { get; }
    public IntelSettingsViewModel         IntelSettingsVm        { get; }

    /// <summary>The one shared read side of intel, and the jumps it is measured in: for the panels' Intel controls.</summary>
    public EveConsole.Services.Intel.IntelSnapshotService IntelSnapshots { get; }
    public EveConsole.Services.Intel.IntelDistanceService IntelDistances { get; }

    /// <summary>The intel watch list, for "Always alert" and "Ignore" on a pilot in a panel.</summary>
    public EveConsole.Services.Intel.IntelWatchList       IntelWatch     { get; }
    public MapStatsSettingsViewModel      MapStatsSettingsVm     { get; }
    public SlackService                   Slack                  { get; }
    public TtsService                     TtsService             { get; }
    public SpeechInputService             SpeechInputService     { get; }
    public GlobalHotkeyService            HotkeyService          { get; }
    public AppPreferencesService          AppPrefs               { get; }
    public DatabaseBackupService          DbBackup               { get; }

    public EveMailService MailSvc { get; }

    private readonly EsiPollingService  _pollingService;
    private readonly BuildCostService   _buildCostService;

    private string _eveTimeText = "";
    public string EveTimeText
    {
        get => _eveTimeText;
        private set => this.RaiseAndSetIfChanged(ref _eveTimeText, value);
    }

    private string _localTimeText = "";
    /// <summary>Shown only by the panel item of that name; the main screen has just the EVE clock.</summary>
    public string LocalTimeText
    {
        get => _localTimeText;
        private set => this.RaiseAndSetIfChanged(ref _localTimeText, value);
    }

    /// <summary>For Mumble controls on panels, which can be for a server that isn't connected.</summary>
    public EveConsole.Services.Mumble.MumbleService MumbleService { get; }

    /// <summary>Opens Settings without blocking anything, centered on the monitor given, at a tab by its header (null for the first).</summary>
    public Action<Avalonia.PixelRect, string?>? OpenSettingsOnMonitor { get; set; }

    private void StartEveTimeClock()
    {
        void Tick()
        {
            EveTimeText = DateTimeOffset.UtcNow.ToString("HH:mm:ss");
            LocalTimeText = DateTimeOffset.Now.ToString("HH:mm:ss");
        }

        Tick();
        var timer = new System.Timers.Timer(1000) { AutoReset = true };
        timer.Elapsed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Tick);
        timer.Start();
    }

    // ── Alarm light (shown beside the settings gear) ────────────────────────────

    private int _activeAlarmCount;
    public int ActiveAlarmCount
    {
        get => _activeAlarmCount;
        private set => this.RaiseAndSetIfChanged(ref _activeAlarmCount, value);
    }

    private bool _hasActiveAlarms;
    public bool HasActiveAlarms
    {
        get => _hasActiveAlarms;
        private set => this.RaiseAndSetIfChanged(ref _hasActiveAlarms, value);
    }

    private IBrush _alarmLightColor = Palette.SurfaceRaised;
    public IBrush AlarmLightColor
    {
        get => _alarmLightColor;
        private set => this.RaiseAndSetIfChanged(ref _alarmLightColor, value);
    }

    private IBrush _alarmLightRing = Palette.SurfaceRaised;
    public IBrush AlarmLightRing
    {
        get => _alarmLightRing;
        private set => this.RaiseAndSetIfChanged(ref _alarmLightRing, value);
    }

    /// <summary>The gleam on the dome dims with the lamp — a bright highlight on a dark dome
    /// reads as a lit bulb that is not lit.</summary>
    private double _alarmGleamOpacity = 0.18;
    public double AlarmGleamOpacity
    {
        get => _alarmGleamOpacity;
        private set => this.RaiseAndSetIfChanged(ref _alarmGleamOpacity, value);
    }

    private string _alarmsTip = ShellText.TabAlarms;
    public string AlarmsTip
    {
        get => _alarmsTip;
        private set => this.RaiseAndSetIfChanged(ref _alarmsTip, value);
    }

    /// <summary>
    /// The light follows the alarm loop's own armed count, which it republishes on every tick,
    /// so this needs no timer of its own and no query.
    /// </summary>
    /// <summary>
    /// Lights the beacon from whichever client is actually evaluating alarms.
    ///
    /// <para>⚠️ Not from the local service. Alarms are leader-only, so on a client that is not the
    /// worker AlarmService is never started and its ArmedCount stays nought — the beacon went dark
    /// and the badge vanished while the Alarms tab, which relays the worker, correctly said one was
    /// armed. Two readouts of the same fact, disagreeing, and the more prominent one wrong.</para>
    /// </summary>
    private void SetAlarmLight(int count) => Dispatcher.UIThread.Post(() =>
    {
        ActiveAlarmCount = count;
        HasActiveAlarms  = count > 0;

        AlarmLightColor   = count > 0 ? Palette.BadSurface : Palette.SurfaceRaised;
        AlarmLightRing    = count > 0 ? Palette.Bad : Palette.SurfaceRaised;
        AlarmGleamOpacity = count > 0 ? 0.55 : 0.18;

        _armedCount = count;
        RefreshAlarmsTip();
    });

    private void BindAlarmLight(AlarmService alarms, WorkerActivityService activity)
    {
        // This client's own service — right only while this client is the worker.
        alarms.WhenAnyValue(x => x.ArmedCount)
            .Subscribe(count => { if (_workerLease.IsHolder) SetAlarmLight(count); });

        // And the worker's, for when it is somebody else. Pushed on the same signal the Alarms tab
        // uses, so the beacon and the tab cannot disagree about how many are armed.
        activity.Changed += () =>
        {
            if (_workerLease.IsHolder) return;
            if (activity.Get(WorkerActivityService.Alarms)?.Count is { } armed) SetAlarmLight(armed);
        };
    }

    private int _armedCount;

    /// <summary>
    /// ⚠️ Armed and audible are different questions, and the tooltip answers both. Muted alarms
    /// stay armed and go on being recorded, so the count alone would let somebody read "3 armed"
    /// off a machine that will not make a sound about any of them.
    /// </summary>
    private void RefreshAlarmsTip()
    {
        var armed = _armedCount == 0
            ? ShellText.AlarmsNoneArmed
            : Plurals.Format(ShellText.ResourceManager, nameof(ShellText.AlarmsArmedOther), _armedCount);

        AlarmsTip = armed + "\n\n" + (AlarmsMuted ? ShellText.AlarmsMutedNote : ShellText.AlarmsMuteHint);
    }

    // ── My characters online (shown beside the EVE clock) ───────────────────────

    private string _onlineCharactersText = "";
    public string OnlineCharactersText
    {
        get => _onlineCharactersText;
        private set => this.RaiseAndSetIfChanged(ref _onlineCharactersText, value);
    }

    /// <summary>
    /// Who is online, for the hover: one row each, replaced wholesale on every refresh so the
    /// tooltip's columns re-measure together. Docked rows read green and in-space rows orange
    /// in the view, because that is the one thing worth seeing at a glance.
    /// </summary>
    private IReadOnlyList<OnlineCharacterVm> _onlineCharacters = [];
    public IReadOnlyList<OnlineCharacterVm> OnlineCharacters
    {
        get => _onlineCharacters;
        private set
        {
            this.RaiseAndSetIfChanged(ref _onlineCharacters, value);
            this.RaisePropertyChanged(nameof(HasOnlineCharacters));
        }
    }

    public bool HasOnlineCharacters => OnlineCharacters.Count > 0;

    /// <summary>Green while anyone is online, grey otherwise — same convention as the TQ dot.</summary>
    private IBrush _onlineCharactersColor = Palette.BorderStrong;
    public IBrush OnlineCharactersColor
    {
        get => _onlineCharactersColor;
        private set => this.RaiseAndSetIfChanged(ref _onlineCharactersColor, value);
    }

    /// <summary>
    /// Reads the online/location/ship state the poller keeps in CharacterStatuses. On its own
    /// timer rather than the clock's, because it costs a query — and off the UI thread, since
    /// SQLite has no real async I/O and awaiting it here would freeze the window.
    /// </summary>
    /// <summary>
    /// Keeps the Overview's alert in step with unread Jabber messages. It re-reads a lot, so a burst of
    /// messages gets one refresh, and it never waits for its minute: a ping should show when it lands,
    /// and reading one should clear it.
    /// </summary>
    private void WatchJabberAlerts(EveConsole.Services.Jabber.JabberService jabber, EveConsole.Services.Messages.DirectMessagesService messages)
    {
        var queued = 0;
        jabber.UnreadChanged += Reload;
        messages.UnreadChanged += Reload;

        void Reload()
        {
            if (Interlocked.Exchange(ref queued, 1) == 1) return;
            _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ =>
            {
                Interlocked.Exchange(ref queued, 0);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    foreach (var overview in AllTabs.Select(t => t.ViewModel).OfType<OverviewViewModel>().Append(OverviewVm).Distinct())
                        _ = overview.LoadAsync();
                });
            }, TaskScheduler.Default);
        }
    }

    private Task OpenMessagesAsync()
    {
        if (MessagesVm.HasUnread) return MessagesVm.ShowUnreadAsync();

        MessagesVm.Show();
        return Task.CompletedTask;
    }

    /// <summary>The envelope: Eve Mail, on the unread mail when there is some, as the Overview's alert opens it.</summary>
    public void OpenEveMail()
    {
        OpenTool("eve_mail");
        if (EveMailVm.HasUnread) EveMailVm.ShowUnread();
    }

    private Task OpenGroupChatAsync()
    {
        OpenTool("group_chat");
        return GroupChatVm.HasUnread ? GroupChatVm.ShowUnreadAsync() : Task.CompletedTask;
    }

    private void StartOnlineCharactersWatch(IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errorLogger)
    {
        _ = RefreshOnlineCharactersAsync(dbFactory, errorLogger);

        var timer = new System.Timers.Timer(TimeSpan.FromSeconds(30)) { AutoReset = true };
        timer.Elapsed += (_, _) => _ = RefreshOnlineCharactersAsync(dbFactory, errorLogger);
        timer.Start();
    }

    /// <summary>The last failure logged, so one that repeats every thirty seconds is written once.</summary>
    private string? _onlineCharactersError;

    /// <summary>One of your characters as the header reads it: online or not, and for one who
    /// is, where and in what — any of which a poll may not have filled in yet. The names are the
    /// English; the ids are for naming them in the interface language.</summary>
    internal sealed record OnlineCharacterRow(
        string Name, bool Online, bool Docked, string? System, string? Place, string? Hull, string? ShipName,
        int? SolarSystemId = null, long? StationId = null, int? ShipTypeId = null, long CharacterId = 0,
        long CorporationId = 0, long AllianceId = 0);

    /// <summary>
    /// Every character with a status row, with names looked up for the ones online.
    ///
    /// <para>⚠️ A plain join and then a lookup per name, never correlated left joins. Written as
    /// "from x in table.Where(matches s).DefaultIfEmpty()" once per name, this needed SQL's
    /// APPLY, which SQLite does not have: on every SQLite database the query threw, the catch in
    /// the caller swallowed it, and the header showed a dot with no words beside it. Only
    /// PostgreSQL, which has APPLY, ever saw it work.</para>
    /// </summary>
    internal static async Task<List<OnlineCharacterRow>> ReadOnlineCharactersAsync(
        AppDbContext db, CancellationToken ct = default)
    {
        var statuses = await (
            from s in db.CharacterStatuses.AsNoTracking()
            join c in db.Characters.AsNoTracking() on s.CharacterId equals c.Id
            select new
            {
                c.Id, c.Name, s.Online, s.SolarSystemId, s.StationId, s.StructureId, s.ShipTypeId, s.ShipName,
                c.CorporationId, c.AllianceId,
            }).ToListAsync(ct);

        // Names only for who is online — nothing else is shown. A character who has just logged
        // in may not have had a location or ship poll yet, and is still counted.
        var here = statuses.Where(s => s.Online).ToList();
        var systemIds    = here.Where(s => s.SolarSystemId is not null).Select(s => s.SolarSystemId!.Value).Distinct().ToList();
        var shipIds      = here.Where(s => s.ShipTypeId is not null).Select(s => s.ShipTypeId!.Value).Distinct().ToList();
        var stationIds   = here.Where(s => s.StationId is not null).Select(s => (int)s.StationId!.Value).Distinct().ToList();
        var structureIds = here.Where(s => s.StructureId is not null).Select(s => s.StructureId!.Value).Distinct().ToList();

        var systems  = await db.SdeSolarSystems.AsNoTracking().Where(x => systemIds.Contains(x.SolarSystemId))
            .ToDictionaryAsync(x => x.SolarSystemId, x => x.Name, ct);
        var ships    = await db.SdeTypes.AsNoTracking().Where(x => shipIds.Contains(x.TypeId))
            .ToDictionaryAsync(x => x.TypeId, x => x.Name, ct);
        var stations = await db.SdeStations.AsNoTracking().Where(x => stationIds.Contains(x.StationId))
            .ToDictionaryAsync(x => (long)x.StationId, x => x.Name, ct);

        // The docked place from every table that names one — three for player structures — so a
        // pilot in a Keepstar reads as being in it rather than merely in its system. The first
        // table to name it wins, in the order these were always read.
        var structures = new Dictionary<long, string>();
        void Name(IEnumerable<(long Id, string Name)> found)
        {
            foreach (var (id, name) in found)
                if (!string.IsNullOrEmpty(name)) structures.TryAdd(id, name);
        }
        if (structureIds.Count > 0)
        {
            Name((await db.Structures.AsNoTracking().Where(x => structureIds.Contains(x.StructureId))
                .Select(x => new { x.StructureId, x.Name }).ToListAsync(ct)).Select(x => (x.StructureId, x.Name)));
            Name((await db.EsiStructureNames.AsNoTracking().Where(x => structureIds.Contains(x.StructureId))
                .Select(x => new { x.StructureId, x.Name }).ToListAsync(ct)).Select(x => (x.StructureId, x.Name)));
            Name((await db.EsiCorpStructures.AsNoTracking().Where(x => structureIds.Contains(x.StructureId))
                .Select(x => new { x.StructureId, x.Name }).ToListAsync(ct)).Select(x => (x.StructureId, x.Name)));
        }

        return statuses.Select(s => new OnlineCharacterRow(
            s.Name,
            s.Online,
            Docked: s.StationId != null || s.StructureId != null,
            System: s.SolarSystemId is int sys ? systems.GetValueOrDefault(sys) : null,
            Place:  s.StationId is long sta && stations.TryGetValue(sta, out var station) ? station
                  : s.StructureId is long str ? structures.GetValueOrDefault(str) : null,
            Hull:   s.ShipTypeId is int hull ? ships.GetValueOrDefault(hull) : null,
            s.ShipName,
            SolarSystemId: s.SolarSystemId, StationId: s.StationId, ShipTypeId: s.ShipTypeId, CharacterId: s.Id,
            CorporationId: s.CorporationId, AllianceId: s.AllianceId ?? 0)).ToList();
    }

    /// <summary>Who each row of <see cref="OnlineCharacters"/> is, in the same order.</summary>
    private List<long> _onlineCharacterIds = [];

    private async Task RefreshOnlineCharactersAsync(IDbContextFactory<AppDbContext> dbFactory, AppErrorLogger errorLogger)
    {
        try
        {
            // Off the UI thread: SQLite has no real async I/O, and awaiting it here would freeze
            // the window.
            var rows = await Task.Run(async () =>
            {
                await using var db = await dbFactory.CreateDbContextAsync();
                return await ReadOnlineCharactersAsync(db);
            });

            var online = rows.Where(r => r.Online).OrderBy(r => r.Name).ToList();

            // Nobody on is worth saying in words: "0 of 24 Online" makes the reader do the sum.
            var text = online.Count > 0 ? string.Format(ShellText.OnlineOfTotal, online.Count, rows.Count) : ShellText.NoCharactersOnline;

            var list = online.Select(r =>
            {
                // The system, an NPC station and the hull in the interface language. A player
                // structure stays as its owner named it.
                var system = string.IsNullOrWhiteSpace(r.System) ? ShellText.LocationUnknown
                           : SdeNames.SolarSystem(r.SolarSystemId ?? 0, r.System);

                // Docked: the station or structure, which says more than its system does. In
                // space: the system, which is all there is to say.
                var where = !r.Docked                              ? system
                          : !string.IsNullOrWhiteSpace(r.Place)    ? (r.StationId is { } station ? SdeNames.Station(station, r.Place) : r.Place)
                          :                                          string.Format(ShellText.StructureInSystem, system);

                // The hull is what the ship IS; ShipName is what the pilot called it. Show
                // both only when the pilot bothered to rename it — judged on the English hull,
                // never on the translated one shown.
                var hull = string.IsNullOrWhiteSpace(r.Hull) ? r.Hull : SdeNames.Type(r.ShipTypeId ?? 0, r.Hull);
                var ship = string.IsNullOrWhiteSpace(hull) ? ShellText.ShipUnknown : hull;
                if (!string.IsNullOrWhiteSpace(r.ShipName)
                    && !string.Equals(r.ShipName, r.Hull, StringComparison.OrdinalIgnoreCase))
                    ship = $"{hull} \"{r.ShipName}\"";

                return new OnlineCharacterVm(r.Name, where, ship, r.Docked, r.CharacterId, r.ShipTypeId ?? 0);
            }).ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var was = OnlineCharacters.Zip(_onlineCharacterIds).ToDictionary(x => x.Second, x => x.First);
                _onlineCharacterIds = [.. online.Select(r => r.CharacterId)];
                foreach (var (vm, id) in list.Zip(_onlineCharacterIds)) vm.LoadIcons(was.GetValueOrDefault(id));

                OnlineCharactersText  = text;
                OnlineCharacters      = list;
                OnlineCharactersColor = online.Count > 0 ? Palette.Good : Palette.BorderStrong;
            });
            _onlineCharactersError = null;
        }
        catch (Exception ex)
        {
            // A header ornament must never be the thing that takes the window down — but it must
            // not fail in silence either: this one was broken on SQLite with nothing to show for
            // it. Logged once per distinct failure, not every thirty seconds.
            if (ex.Message != _onlineCharactersError)
            {
                _onlineCharactersError = ex.Message;
                errorLogger.Log(nameof(MainWindowViewModel), "online characters", ex);
            }
        }
    }

    /// <summary>Where clicking the EVE clock goes. Read at click time rather than cached,
    /// so a change in Settings takes effect without reopening the window.</summary>
    private UiLinkSettings? _uiLinks;

    /// <summary>Held here because SettingsViewModel is built by hand when the window is
    /// opened rather than resolved from DI.</summary>
    public OtherSettingsViewModel OtherSettingsVm { get; private set; } = null!;
    public DataRetentionSettingsViewModel DataRetentionVm { get; private set; } = null!;

    public string EveTimeUrl    => _uiLinks?.EveTimeUrl ?? UiLinkSettings.EveOnlineTimeUrl;
    public string EveTimeLinkTip => string.Format(ShellText.TipEveTimeLink, EveTimeUrl);

    // ── Theme (shown on the title bar, beside the alarm beacon) ─────────────────

    /// <summary>
    /// The theme's name, for the label that also picks it.
    ///
    /// <para>Read from ThemeService rather than stored, so the bar and the Settings window can
    /// never disagree about what is on — either can change it, and both follow the event.</para>
    /// </summary>
    public string ThemeName => ThemeService.All
        .FirstOrDefault(t => t.Key == ThemeService.Current)?.Name ?? ShellText.ThemeFallback;

    public string ThemeTip => string.Format(ShellText.TipTheme, ThemeName);

    private void OnThemeChanged()
    {
        this.RaisePropertyChanged(nameof(ThemeName));
        this.RaisePropertyChanged(nameof(ThemeTip));
    }

    /// <summary>The UI scale as the status bar shows it, "100%", read from the service like the
    /// theme so the bar and the Settings window can never disagree.</summary>
    public string UiScaleName => UiScaleService.Label;

    public string UiScaleTip => string.Format(ShellText.TipUiScale, UiScaleName);

    private void OnUiScaleChanged()
    {
        this.RaisePropertyChanged(nameof(UiScaleName));
        this.RaisePropertyChanged(nameof(UiScaleTip));
    }

    // ── Tranquility status (shown beside the EVE clock) ─────────────────────────

    private string _serverStatusText = ShellText.ServerOnline;
    public string ServerStatusText { get => _serverStatusText; private set => this.RaiseAndSetIfChanged(ref _serverStatusText, value); }

    private IBrush _serverStatusColor = Palette.Good;
    public IBrush ServerStatusColor { get => _serverStatusColor; private set => this.RaiseAndSetIfChanged(ref _serverStatusColor, value); }

    private string _serverPlayersText = "";
    public string ServerPlayersText { get => _serverPlayersText; private set => this.RaiseAndSetIfChanged(ref _serverPlayersText, value); }

    private string _serverStatusTip = ShellText.TipServerStatus;
    public string ServerStatusTip { get => _serverStatusTip; private set => this.RaiseAndSetIfChanged(ref _serverStatusTip, value); }

    /// <summary>Mirrors EveServerStatusService onto the UI thread. The service raises
    /// changes from its own polling task, so everything here is marshalled explicitly.</summary>
    private void BindServerStatus(EveServerStatusService status)
    {
        void Apply() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ServerStatusText   = status.StatusText;
            ServerStatusColor  = status.StatusColor;
            ServerPlayersText  = status.PlayersText;
            ServerStatusTip    = !status.IsOnline ? ShellText.TipTranquilityOffline
                               : status.Players > 0
                                   ? Plurals.Format(ShellText.ResourceManager, nameof(ShellText.TipTranquilityOnlinePlayersOther), status.Players)
                                   : ShellText.TipTranquilityOnline;
        });

        status.PropertyChanged += (_, _) => Apply();
        Apply();
    }


    // ── ESI governor (shown beside the Tranquility status while it holds work back) ──

    private bool _esiThrottled;
    /// <summary>The governor is holding background work back: the error budget is low, or a
    /// rate-limit group is being paced. See EsiBudget.</summary>
    public bool EsiThrottled { get => _esiThrottled; private set => this.RaiseAndSetIfChanged(ref _esiThrottled, value); }

    private string _esiThrottleTip = "";
    public string EsiThrottleTip { get => _esiThrottleTip; private set => this.RaiseAndSetIfChanged(ref _esiThrottleTip, value); }

    /// <summary>Once a second: the ESI limits panel's figures, and the header's word on them.</summary>
    private void SyncEsiThrottle()
    {
        var limits = ActivityVm.Limits;
        limits.Refresh();
        var s = EveConsole.Api.EsiBudget.Shared;
        EsiThrottled   = s.Level != EveConsole.Api.EsiGovernorLevel.Normal || s.Snapshot().Groups.Any(g => g.Paced);
        EsiThrottleTip = EsiThrottled ? string.Format(ShellText.TipEsiThrottled, limits.GovernorText, limits.BudgetText) : "";
    }

    /// <summary>The header's "ESI slowed": opens the Background Processes tool on its ESI limits tab.</summary>
    public void OpenEsiLimits() => OpenBackgroundProcesses(DataText.TabEsiLimits);

    private string _buildCostStatusText = ShellText.BuildCostsNotYet;
    public string BuildCostStatusText
    {
        get => _buildCostStatusText;
        private set => this.RaiseAndSetIfChanged(ref _buildCostStatusText, value);
    }

    // ── Navigation ────────────────────────────────────────────────────────────

    public IReadOnlyList<NavGroup>       NavGroups { get; }

    private readonly NavItem[] _allNavItems;

    // ── Tabs: the main window's, and the windows tabs are dragged out into ───

    /// <summary>The main window's tabs.</summary>
    public TabWorkspace Main { get; } = new(isMain: true);

    /// <summary>Every window a tab has been dragged out into, each with tabs of its own. The main
    /// window opens a window for each one added and closes it when it is removed.</summary>
    public ObservableCollection<TabWorkspace> Hosts { get; } = [];

    /// <summary>The Tool Containers on the panels of client layouts, while they're on screen.</summary>
    public IReadOnlyList<TabWorkspace> Containers => _containerList;
    private readonly List<TabWorkspace> _containerList = [];

    public IEnumerable<TabWorkspace> Workspaces => Hosts.Prepend(Main).Concat(_containerList);

    // The main window's own, as it and the agent read them.
    public ToolPane LeftPane  => Main.LeftPane;
    public ToolPane RightPane => Main.RightPane;
    public bool     IsSplit   => Main.IsSplit;
    public ToolPane ActivePane { get => Main.ActivePane; set => Main.ActivePane = value; }
    public ToolTab? OtherSideTab => Main.OtherSideTab;
    /// <summary>The main window's tabs.</summary>
    public IEnumerable<ToolTab> OpenTabs => Main.OpenTabs;
    /// <summary>Every tab, in every window.</summary>
    public IEnumerable<ToolTab> AllTabs  => Workspaces.SelectMany(w => w.OpenTabs);

    /// <summary>The tool being worked in in the main window. Setting it shows a tab wherever it
    /// is — bringing its window forward if that is not the main one.</summary>
    public ToolTab? SelectedTab
    {
        get => Main.SelectedTab;
        set { if (value is not null) Show(value); }
    }

    public TabWorkspace? WorkspaceOf(ToolTab tab) => Workspaces.FirstOrDefault(w => w.Contains(tab));
    public ToolPane?     PaneOf(ToolTab tab)      => WorkspaceOf(tab)?.PaneOf(tab);

    /// <summary>Asks the view to bring a window of tabs forward.</summary>
    public event Action<TabWorkspace>? ShowWorkspaceRequested;

    /// <summary>Shows <paramref name="tab"/> in whichever window holds it.</summary>
    public void Show(ToolTab tab)
    {
        BringOutOfHidden(tab);
        if (WorkspaceOf(tab) is not { } ws) return;
        ws.SelectedTab = tab;
        if (!ws.IsMain || IsMainHidden) ShowWorkspaceRequested?.Invoke(ws);
        this.RaisePropertyChanged(nameof(SelectedTab));
    }

    /// <summary>
    /// Puts <paramref name="tab"/> on <paramref name="to"/>, in this window or another, before
    /// position <paramref name="index"/> (at the end when null). A window left with no tabs closes.
    /// The Overview stays in the main window.
    /// </summary>
    public void MoveTab(ToolTab tab, ToolPane to, int? index = null)
    {
        if (WorkspaceOf(tab) is not { } from || to.Workspace is not { } dest) return;
        if (from == dest) { from.Move(tab, to, index); return; }
        if (!TabWorkspace.CanMove(tab, from, dest)) return;
        from.Remove(tab);
        dest.Add(tab, to, index);
        DropIfEmpty(from);
        this.RaisePropertyChanged(nameof(SelectedTab));
    }

    /// <summary>Takes <paramref name="tab"/> out into a window of its own; the view opens the window.</summary>
    public TabWorkspace? DetachTab(ToolTab tab)
    {
        if (WorkspaceOf(tab) is not { } from || !TabWorkspace.CanDetach(tab, from)) return null;
        from.Remove(tab);
        var ws = new TabWorkspace(isMain: false);
        ws.Add(tab);
        Hosts.Add(ws);
        DropIfEmpty(from);
        this.RaisePropertyChanged(nameof(SelectedTab));
        return ws;
    }

    /// <summary>A window of tabs was closed: its tools close with it, as closing a tab does.</summary>
    public void CloseWorkspace(TabWorkspace ws)
    {
        if (!ws.IsFloating) return;
        foreach (var tab in ws.OpenTabs.ToList())
        {
            ws.Remove(tab);
            Forget(tab);
        }
        Hosts.Remove(ws);
    }

    private void DropIfEmpty(TabWorkspace ws)
    {
        if (ws.IsFloating && ws.IsEmpty) Hosts.Remove(ws);
    }

    // ── Tool Containers, and where a menu opens tools ─────────────────────────

    private sealed class ContainerEntry(string key, TabWorkspace workspace, string spec)
    {
        public string Key { get; } = key;
        public TabWorkspace Workspace { get; } = workspace;
        public string Spec { get; } = spec;
        public int Claims { get; set; } = 1;
        /// <summary>Tools taken out while the panel was hidden, and whether each was pinned here.</summary>
        public Dictionary<string, bool> LeftWhileHidden { get; } = [];
    }

    /// <summary>By monitor and control id: a layout used on two monitors has a container on each.</summary>
    private readonly Dictionary<string, ContainerEntry> _containers = [];

    private static string ContainerKey(string monitorKey, string controlId) => monitorKey + "|" + controlId;

    /// <summary>Tools that open as a tab, and so can go in a container: not those that open
    /// somewhere else now (the Map's own tabs, Settings). The Overview in a container is one of
    /// its own (<see cref="ContainerOverviewId"/>), not the main window's.</summary>
    public IReadOnlyList<NavItem> ContainerToolChoices =>
        [.. _allNavItems.Where(i => i.ToolId is not ("jump_planner" or "route_planner" or "jabber" or "mumble"))];

    private readonly Func<string?, string?, OverviewViewModel> _newOverview;

    /// <summary>
    /// An Overview of its own showing one section, for a panel control: it loads that section only,
    /// once the main Overview has loaded. Disposed by the control when it goes.
    /// </summary>
    public OverviewViewModel NewSectionOverview(string sectionKey) => _newOverview(null, sectionKey);

    /// <summary>
    /// A container's Overview loads once the main one has. At startup all of them load together,
    /// each reading the same things, and the main window waits for its own: the others only made
    /// that wait longer.
    /// </summary>
    private async Task LoadAfterMainAsync(OverviewViewModel overview)
    {
        try { await OverviewVm.EnsureLoadedAsync(); }
        catch (Exception) { /* the main one's failure is its own; this one still loads */ }
        await overview.LoadAsync();
    }
    private int _containerOverviews;

    /// <summary>
    /// The tab id of an Overview made for a container. Never "overview", which is the main window's:
    /// opening the Overview from the navigation still finds that one.
    /// </summary>
    private string ContainerOverviewId() => "overview#" + Interlocked.Increment(ref _containerOverviews);

    /// <summary>
    /// A tab closed for good: the navigation no longer marks it open, and an Overview made for a
    /// container stops refreshing.
    /// </summary>
    private void Forget(ToolTab tab)
    {
        var navItem = _allNavItems.FirstOrDefault(i => i.ToolId == tab.Id);
        if (navItem is not null) navItem.IsOpen = false;
        if (tab.ViewModel is OverviewViewModel overview && overview != OverviewVm) overview.Dispose();
        // Another copy of a tool goes with its tab; the app's own stays for next time.
        else if (tab.IsCopy && tab.ViewModel is IDisposable copy) copy.Dispose();
    }

    /// <summary>
    /// The tabs of the Tool Container that control <paramref name="controlId"/> shows on a monitor,
    /// made with its starting tools when it first shows. A panel built again keeps the one it had,
    /// unless what the container is set to hold has changed. Each claim is given back with
    /// <see cref="ReleaseContainer"/>.
    /// </summary>
    public TabWorkspace ClaimContainer(string monitorKey, string controlId, Services.ClientLayouts.ControlOptions? options)
    {
        var key = ContainerKey(monitorKey, controlId);
        var tools = Services.ClientLayouts.PanelControls.ToolsOf(options);
        var spec = string.Join(";", tools.Select(t => t.ToolId + (t.CanClose ? "" : "!") + (t.Layout is { Length: > 0 } l ? "@" + l : "")))
                   + "|" + Services.ClientLayouts.PanelControls.HoldsTabs(options) + Services.ClientLayouts.PanelControls.Splits(options);
        if (_containers.TryGetValue(key, out var entry))
        {
            if (entry.Spec == spec)
            {
                entry.Claims++;
                return entry.Workspace;
            }
            CloseContainer(entry);
        }

        var ws = TabWorkspace.Container(Services.ClientLayouts.PanelControls.HoldsTabs(options), Services.ClientLayouts.PanelControls.Splits(options));
        _containers[key] = new ContainerEntry(key, ws, spec);
        _containerList.Add(ws);

        var choices = ContainerToolChoices.Select(i => i.ToolId).ToHashSet();
        ToolTab? first = null;
        foreach (var tool in tools.Where(t => choices.Contains(t.ToolId)))
        {
            // The Overview here is one of the container's own, showing the layout it sets; the
            // main window's is left where it is.
            if (tool.ToolId == "overview")
            {
                var overview = new ToolTab(ContainerOverviewId(), ShellText.NavOverview, _newOverview(tool.Layout, null));
                ws.Add(overview);
                if (!tool.CanClose) overview.PinnedIn = ws;
                first ??= overview;
                continue;
            }

            var tab = AllTabs.FirstOrDefault(t => t.Id == tool.ToolId);
            if (tab is null)
            {
                OpenToolIn(tool.ToolId, ws);
                tab = ws.OpenTabs.FirstOrDefault(t => t.Id == tool.ToolId);
            }
            // Already open elsewhere, it comes here, unless it's kept where it is.
            else if (tab.PinnedIn is null && WorkspaceOf(tab) is { } from && from != ws)
            {
                from.Remove(tab);
                ws.Add(tab);
                DropIfEmpty(from);
            }
            else continue;
            if (tab is null || !ws.Contains(tab)) continue;
            if (!tool.CanClose) tab.PinnedIn = ws;
            first ??= tab;
        }
        if (first is not null) ws.SelectedTab = first;
        this.RaisePropertyChanged(nameof(SelectedTab));
        return ws;
    }

    /// <summary>
    /// A container's control has gone. Its tools close with it, as a window's do, unless the panel
    /// was only built again and claimed it back in the meantime.
    /// </summary>
    public void ReleaseContainer(TabWorkspace ws)
    {
        if (_containers.Values.FirstOrDefault(e => e.Workspace == ws) is not { } entry) return;
        entry.Claims--;
        if (entry.Claims > 0) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (entry.Claims <= 0 && _containers.TryGetValue(entry.Key, out var now) && now == entry) CloseContainer(entry);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void CloseContainer(ContainerEntry entry)
    {
        _containers.Remove(entry.Key);
        _containerList.Remove(entry.Workspace);
        foreach (var tab in entry.Workspace.OpenTabs.ToList())
        {
            tab.PinnedIn = null;
            entry.Workspace.Remove(tab);
            Forget(tab);
        }
        if (_lastUsed == entry.Workspace) _lastUsed = null;
        this.RaisePropertyChanged(nameof(SelectedTab));
    }

    private TabWorkspace? _lastUsed;

    /// <summary>
    /// Where a tool opens when nothing says where: the window of tabs worked in last (the main
    /// window, a window of its own, or a container of tabs), or failing that any window of tabs.
    /// Null when there is none, and a tool then opens in a window of its own.
    /// <para>⚠️ Not simply the main window: the main window is to become optional.</para>
    /// </summary>
    public TabWorkspace? LastUsedWorkspace
    {
        get => _lastUsed is { } ws && TakesTools(ws) && Workspaces.Contains(ws) ? ws : Workspaces.FirstOrDefault(TakesTools);
        set { if (value is { ShowsTabs: true }) _lastUsed = value; }
    }

    /// <summary>
    /// The main window closed with the app kept running in the notification area. It holds its
    /// tabs, but takes no new ones: a tool opened then goes to another window of tabs, or one of
    /// its own. Asking for a tool that's in it brings it back.
    /// </summary>
    public bool IsMainHidden { get; set; }

    private bool TakesTools(TabWorkspace ws) => ws.ShowsTabs && !ws.IsHidden && !(ws.IsMain && IsMainHidden);

    /// <summary>
    /// A container's panel was hidden or shown again. Hidden, it takes no tools. Shown again, the
    /// tools that left it while it was hidden come back, as the layout has them there.
    /// </summary>
    public void SetContainerShown(TabWorkspace ws, bool shown)
    {
        if (ws.IsHidden == !shown) return;
        ws.IsHidden = !shown;
        if (!shown || _containers.Values.FirstOrDefault(e => e.Workspace == ws) is not { } entry) return;

        foreach (var (toolId, pinned) in entry.LeftWhileHidden.ToList())
        {
            var tab = AllTabs.FirstOrDefault(t => t.Id == toolId);
            // Another copy closed meanwhile is gone for good.
            if (tab is null && toolId.Contains('#')) continue;
            if (tab is null)
            {
                OpenToolIn(toolId, ws);
                tab = ws.OpenTabs.FirstOrDefault(t => t.Id == toolId);
            }
            else if (tab.PinnedIn is null && WorkspaceOf(tab) is { } from && from != ws)
            {
                from.Remove(tab);
                ws.Add(tab);
                DropIfEmpty(from);
            }
            if (pinned && tab is not null && ws.Contains(tab)) tab.PinnedIn = ws;
        }
        entry.LeftWhileHidden.Clear();
        this.RaisePropertyChanged(nameof(SelectedTab));
    }

    /// <summary>
    /// A tool asked for while its container's panel is hidden goes to a window on screen: the one
    /// worked in last, or one of its own. Even a pinned one or a container's only tool, since
    /// otherwise it can't be seen at all.
    /// </summary>
    private void BringOutOfHidden(ToolTab tab, bool ownWindow = false)
    {
        if (WorkspaceOf(tab) is not { IsHidden: true } from) return;
        // A container's own Overview has no place anywhere else.
        if (tab.ToolId == "overview") return;
        if (_containers.Values.FirstOrDefault(e => e.Workspace == from) is { } entry)
            entry.LeftWhileHidden[tab.Id] = tab.PinnedIn == from;
        tab.PinnedIn = null;
        from.Remove(tab);
        if ((ownWindow ? null : LastUsedWorkspace) is { } into)
        {
            into.Add(tab, into.ActivePane);
            return;
        }
        var ws = new TabWorkspace(isMain: false);
        ws.Add(tab);
        Hosts.Add(ws);
    }

    private TabWorkspace? _openInto;
    private bool _openInNewWindow;

    /// <summary>Opens a tool that isn't open yet in <paramref name="into"/> rather than the main window.</summary>
    private void OpenToolIn(string toolId, TabWorkspace into)
    {
        var was = _openInto;
        _openInto = into;
        try { OpenTool(toolId); }
        finally { _openInto = was; }
    }

    /// <summary>
    /// Where a tool opened just now goes: where it was asked for, else the window of tabs used
    /// last, else any, else a window of its own.
    /// </summary>
    private void PlaceNewTab(ToolTab tab)
    {
        var into = _openInNewWindow ? null : _openInto is { } target && Workspaces.Contains(target) ? target : LastUsedWorkspace;
        if (into is null)
        {
            var ws = new TabWorkspace(isMain: false);
            ws.Add(tab);
            Hosts.Add(ws);
            return;
        }
        into.Add(tab);
    }

    /// <summary>
    /// What a panel's menu does: opens a tool in a window of its own, in the window worked in last,
    /// or in a Tool Container, preferring the one on the menu's own monitor. A tool already open
    /// moves there, unless it's kept where it is (the Overview, a pinned tab), when it's just shown.
    /// A container that isn't on screen falls back to the window worked in last.
    /// </summary>
    public void OpenToolAt(string toolId, string target, string? monitorKey, bool copy = false)
    {
        var existing = AllTabs.FirstOrDefault(t => t.Id == toolId);
        // Shift: another copy, in the same place a tool not open yet would go; one that has no
        // copies moves there instead (OpenCopy).
        if (copy && existing is not null)
        {
            var tab = target == Services.ClientLayouts.ToolTargets.NewWindow
                ? OpenCopy(toolId, ownWindow: true)
                : OpenCopy(toolId, target == Services.ClientLayouts.ToolTargets.LastUsed ? LastUsedWorkspace : ContainerById(target, monitorKey) ?? LastUsedWorkspace);
            if (tab is not null) BringForwardWindowOf(tab.Id);
            return;
        }
        if (target == Services.ClientLayouts.ToolTargets.NewWindow)
        {
            if (existing is not null && WorkspaceOf(existing) is { IsHidden: true })
            {
                BringOutOfHidden(existing, ownWindow: true);
                Show(existing);
            }
            else if (existing is null)
            {
                _openInNewWindow = true;
                try { OpenTool(toolId); }
                finally { _openInNewWindow = false; }
            }
            else if (WorkspaceOf(existing) is { } from && !(from.IsFloating && from.OpenTabs.Count() == 1) && TabWorkspace.CanDetach(existing, from))
                DetachTab(existing);
            else Show(existing);
            return;
        }

        var into = target == Services.ClientLayouts.ToolTargets.LastUsed ? LastUsedWorkspace : ContainerById(target, monitorKey) ?? LastUsedWorkspace;
        if (existing is null)
        {
            if (into is null) OpenTool(toolId);   // nowhere to go: a window of its own
            else OpenToolIn(toolId, into);
        }
        else
        {
            if (into is not null && WorkspaceOf(existing) is { } from && from != into && TabWorkspace.CanMove(existing, from, into))
                MoveTab(existing, into.ActivePane);
            Show(existing);
        }
        BringForwardWindowOf(toolId);
    }

    /// <summary>
    /// Opens a tool from a panel the usual way, shown where it is if it's open already, and brings
    /// whichever window shows it forward, the main one too.
    /// </summary>
    public void ShowTool(string toolId)
    {
        OpenTool(toolId);
        BringForwardWindowOf(toolId);
    }

    // ── Copies of a tool ──────────────────────────────────────────────────────

    /// <summary>
    /// How another copy of each tool is made: with what the app's own was made with, wired the
    /// same way. A tool not here has only the one: it edits something two copies would both save
    /// over, or it is the app's own record of something (the background work, chat that plays sounds).
    /// </summary>
    private readonly Dictionary<string, Func<object>> _newCopy = [];

    public bool CanCopy(string toolId) => toolId == "overview" || _newCopy.ContainsKey(toolId);

    /// <summary>The app's own of a tool and every open copy of it, for whatever has to reach them all.</summary>
    public IEnumerable<T> AllOf<T>(T own) where T : class =>
        AllTabs.Select(t => t.ViewModel).OfType<T>().Prepend(own).Distinct().ToList();

    /// <summary>
    /// What the app's own tool was given to call, here and by the main window (open the Item
    /// Browser, add to the buy orders...), a copy is given too, unless it set its own. None of it
    /// is about the tool it was given to, so a copy uses it as it is.
    /// <para>⚠️ Only what's still unset on the copy: a tool that sets one of these itself keeps its own.</para>
    /// </summary>
    private static void InheritCallbacks(object own, object copy)
    {
        foreach (var property in own.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!typeof(Delegate).IsAssignableFrom(property.PropertyType) || !property.CanRead || property.GetSetMethod() is null
                || property.GetIndexParameters().Length > 0) continue;
            if (property.GetValue(copy) is null && property.GetValue(own) is { } given) property.SetValue(copy, given);
        }
    }

    /// <summary>
    /// Parks added, deleted or renamed in Indy Parks, the app's own or a copy. They're chosen in
    /// Compare, the Production Calculator and the Worklist's Industry tab, which each fill their
    /// dropdown only once, so every one of them, in every copy, reads them again.
    /// </summary>
    private void ParksChanged()
    {
        foreach (var parks in AllOf(IndyParksVm)) if (parks.Compare is { } compare) _ = compare.LoadParksAsync();
        foreach (var calc in AllOf(ProductionCalcVm)) _ = calc.LoadParksAsync();
        foreach (var worklist in AllOf(WorklistVm)) _ = worklist.IndustryVm.ReloadParksAsync();
    }

    /// <summary>A copy made by <paramref name="make"/>, given what <paramref name="own"/> was given.</summary>
    private void CopyOf<T>(string toolId, Func<T> own, Func<T> make, Action<T>? wire = null) where T : class
    {
        _newCopy[toolId] = () =>
        {
            var copy = make();
            InheritCallbacks(own(), copy);
            wire?.Invoke(copy);
            return copy;
        };
    }

    /// <summary>
    /// Another copy of a tool, in <paramref name="into"/> if given, else where a new tool goes, or in a
    /// window of its own. A tool not open yet opens the usual way instead, the first of it, as does one
    /// that can't be copied (shown where it is). Returns its tab.
    /// </summary>
    public ToolTab? OpenCopy(string toolId, TabWorkspace? into = null, bool ownWindow = false)
    {
        // One that has no copies goes where the copy would have, rather than nothing happening there.
        if (!CanCopy(toolId) && AllTabs.FirstOrDefault(t => t.Id == toolId) is { } only)
        {
            MoveTo(only, into, ownWindow);
            Show(only);
            return only;
        }
        if (!CanCopy(toolId) || AllTabs.All(t => t.Id != toolId))
        {
            if (ownWindow && AllTabs.All(t => t.Id != toolId))
            {
                _openInNewWindow = true;
                try { OpenTool(toolId); }
                finally { _openInNewWindow = false; }
            }
            else if (into is not null && AllTabs.All(t => t.Id != toolId)) OpenToolIn(toolId, into);
            else OpenTool(toolId);
            return AllTabs.FirstOrDefault(t => t.Id == toolId);
        }

        var vm = toolId == "overview" ? _newOverview(null, null) : _newCopy[toolId]();
        if (vm is IPeriodicRefresh periodic) periodic.AutoRefreshEnabled = true;
        var tab = new ToolTab(NewCopyId(toolId), CopyTitle(toolId), vm);
        if (ownWindow)
        {
            var ws = new TabWorkspace(isMain: false);
            ws.Add(tab);
            Hosts.Add(ws);
        }
        else if (into is not null && Workspaces.Contains(into) && TakesTools(into)) into.Add(tab, into.ActivePane);
        else PlaceNewTab(tab);
        LoadOnOpen(vm);
        Show(tab);
        return tab;
    }

    /// <summary>
    /// A tool picked from a Tool Container's own menu: shown if it's in these tabs already, wherever
    /// else it's open; otherwise it comes here, another copy if it's open elsewhere. With
    /// <paramref name="copy"/>, another copy whatever. One that can't be copied moves here.
    /// </summary>
    public void OpenToolInContainer(string toolId, TabWorkspace ws, bool copy)
    {
        LastUsedWorkspace = ws;
        // Tabs of the Map and of Settings: they open where they live.
        if (toolId is "jump_planner" or "route_planner" or "jabber" or "mumble")
        {
            OpenTool(toolId);
            return;
        }
        if (!copy && ws.OpenTabs.FirstOrDefault(t => t.ToolId == toolId) is { } here)
        {
            Show(here);
            return;
        }
        OpenCopy(toolId, ws);
    }

    /// <summary>
    /// Moves a tool that has no copies to where one was asked for: into <paramref name="into"/>,
    /// a window of its own, or else the window worked in last. Even out of a container it was
    /// pinned in, or one showing only it, since that is where it was asked to go. Never the main
    /// window's Overview, nor into a container that shows only one tool.
    /// </summary>
    private void MoveTo(ToolTab tab, TabWorkspace? into, bool ownWindow)
    {
        if (tab.Id == "overview" || WorkspaceOf(tab) is not { } from) return;
        var dest = ownWindow ? null
                 : into is not null && Workspaces.Contains(into) && TakesTools(into) ? into
                 : LastUsedWorkspace;
        if (dest == from) return;
        if (dest is null)
        {
            if (!ownWindow || (from.IsFloating && from.OpenTabs.Count() == 1)) return;
            tab.PinnedIn = null;
            from.Remove(tab);
            var ws = new TabWorkspace(isMain: false);
            ws.Add(tab);
            Hosts.Add(ws);
        }
        else
        {
            if (!dest.ShowsTabs) return;
            tab.PinnedIn = null;
            from.Remove(tab);
            dest.Add(tab, dest.ActivePane);
        }
        DropIfEmpty(from);
        this.RaisePropertyChanged(nameof(SelectedTab));
    }

    private string NewCopyId(string toolId) => toolId + "#" + Interlocked.Increment(ref _containerOverviews);

    /// <summary>"Worklist 2", or the lowest number not showing on another of its tabs.</summary>
    private string CopyTitle(string toolId)
    {
        var title = ToolOf(toolId).Title;
        var taken = AllTabs.Where(t => t.ToolId == toolId).Select(t => t.Title).ToHashSet();
        for (var n = 2; ; n++)
            if (!taken.Contains($"{title} {n}")) return $"{title} {n}";
    }

    private string? _lastOpenedTool;

    /// <summary>
    /// For a link on a panel that opens a tool by way of something else, such as an alert: the
    /// window showing whichever tool was opened last comes forward, the main one too.
    /// </summary>
    public void BringForwardLastOpened()
    {
        if (_lastOpenedTool is { } toolId) BringForwardWindowOf(toolId);
    }

    /// <summary>Asked for from a panel, so whichever window shows the tool comes forward, the main one too.</summary>
    private void BringForwardWindowOf(string toolId)
    {
        if (AllTabs.FirstOrDefault(t => t.Id == toolId) is { } shown && WorkspaceOf(shown) is { IsMain: true } main)
            ShowWorkspaceRequested?.Invoke(main);
    }

    /// <summary>A container of tabs: one holding a single tool never takes another.</summary>
    private TabWorkspace? ContainerById(string controlId, string? monitorKey)
    {
        if (monitorKey is not null && _containers.TryGetValue(ContainerKey(monitorKey, controlId), out var here) && TakesTools(here.Workspace))
            return here.Workspace;
        return _containers.Values.Where(e => e.Key.EndsWith("|" + controlId, StringComparison.Ordinal) && TakesTools(e.Workspace))
            .Select(e => e.Workspace).FirstOrDefault();
    }

    public ReactiveCommand<string,  Unit> OpenToolCommand { get; }
    public ReactiveCommand<ToolTab, Unit> CloseTabCommand { get; }

    private const string NavVisibleKey = "nav.visible";
    private bool _isNavVisible = ReadNavVisible();
    private static bool ReadNavVisible() { try { return UiState.GetBool(NavVisibleKey, true); } catch { return true; } }

    /// <summary>The navigation on the left, hidden to give the tools the width. Remembered on this
    /// machine; the button at the left of the title bar brings it back.</summary>
    public bool IsNavVisible
    {
        get => _isNavVisible;
        set
        {
            this.RaiseAndSetIfChanged(ref _isNavVisible, value);
            try { UiState.SetBool(NavVisibleKey, value); } catch { }
        }
    }
    public ReactiveCommand<Unit, Unit> ToggleNavCommand => _toggleNav ??= ReactiveCommand.Create(() => { IsNavVisible = !IsNavVisible; });
    private ReactiveCommand<Unit, Unit>? _toggleNav;

    /// <summary>Opens Settings at the tab with this header. The window's to do.</summary>
    public Action<string>? OpenSettingsTab { get; set; }

    public void OpenTool(string toolId)
    {
        // Tools of their own once, tabs of the map tool now: a saved tab, the agent and old links
        // still name them.
        if (toolId is "jump_planner" or "route_planner")
        {
            OpenTool("universe");
            if (toolId == "jump_planner") MapVm.ShowJumpPlannerTab();
            else                          MapVm.ShowRouteTab();
            return;
        }

        // Tools once, tabs of Settings now, for anything that still names them.
        if (toolId is "jabber" or "mumble")
        {
            OpenSettingsTab?.Invoke(toolId == "jabber" ? ShellText.NavJabber : ShellText.NavMumble);
            return;
        }

        _lastOpenedTool = toolId;
        var existing = AllTabs.FirstOrDefault(t => t.Id == toolId);
        if (existing is not null)
        {
            Show(existing);
            // Returning to an already-open tab has to refresh too, or an alarm that fired while
            // the tab sat in the background shows nothing until something else triggers a load.
            if (toolId == "alarms")    _ = AlarmsVm.LoadAsync();
            if (toolId == "scheduler") _ = SchedulerVm.LoadAsync();

            // ⚠️ The error log is NOT refreshed here. Returning to a tab already open should not
            // re-read five thousand rows; the list is as old as the moment it was opened, and the
            // Refresh button says so.
            return;
        }

        var (title, vm, canClose) = ToolOf(toolId);

        // From here the tool is on screen, so its own refresh timer is allowed to run. A latch,
        // not a visibility check — see IPeriodicRefresh.
        if (vm is IPeriodicRefresh periodic) periodic.AutoRefreshEnabled = true;
        var tab = new ToolTab(toolId, title, vm, canClose);
        PlaceNewTab(tab);
        this.RaisePropertyChanged(nameof(SelectedTab));
        LoadOnOpen(vm);

        var navItem = _allNavItems.FirstOrDefault(i => i.ToolId == toolId);
        if (navItem is not null) navItem.IsOpen = true;
    }

    /// <summary>
    /// What a tool loads as it opens, the first of it or another copy.
    /// </summary>
    private void LoadOnOpen(object vm)
    {
        // Loaded on open rather than at construction — nothing else needs the alarm list, and
        // a fresh read also picks up anything the agent created since the tab was last shown.
        if (vm is AlarmsViewModel alarms)       _ = alarms.LoadAsync();
        if (vm is SchedulerViewModel scheduler) _ = scheduler.LoadAsync();

        // ⚠️ Same reasoning, and it mattered more here. The error log used to read at application
        // start, so opening it showed a list from whenever the app was launched — which looks
        // current and is not. Reading on open means closing the tab and opening it again reads
        // afresh, which is what somebody doing that is asking for.
        if (vm is ErrorLogViewModel errorLog)    errorLog.Reload();
        if (vm is AgentUsageViewModel agentUsage) agentUsage.Reload();
        if (vm is PlanetaryIndustryViewModel pi) _ = pi.RefreshAsync();
        if (vm is ContractsViewModel contracts)  contracts.Owned.Polls.Opened();
        if (vm is KillmailBrowserViewModel kills) kills.Polls.Opened();
    }

    private bool IsOpen(object vm) => AllTabs.Any(t => ReferenceEquals(t.ViewModel, vm));

    /// <summary>The tool the app keeps for an id: its tab's title, its view model, and whether it closes.</summary>
    private (string Title, object Vm, bool CanClose) ToolOf(string toolId)
    {
        return toolId switch
        {
            "overview"   => (ShellText.NavOverview,       (object)OverviewVm,       false),
            "characters" => (ShellText.NavCharacters,      CharacterViewerVm,        true),
            "assets"     => (ShellText.NavAssets,          AssetBrowserVm,           true),
            "items"      => (ShellText.NavItemBrowser,    ItemBrowserVm,            true),
            "industry"   => (ShellText.NavIndustryJobs,   IndustryBrowserVm,        true),
            "indy_parks" => (ShellText.NavIndyParks,      IndyParksVm,              true),
            "system_index" => (ShellText.NavSystemIndex,  SystemIndexVm,            true),
            "prod_calc"  => (ShellText.NavProductionCalc, ProductionCalcVm,         true),
            "fitting"    => (ShellText.NavFitting,        FittingVm,                true),
            "price_overrides" => (ShellText.NavPriceOverrides, PriceOverrideVm,     true),
            "structure_browser" => (ShellText.NavStructureBrowser, StructureBrowserVm, true),
            "planetary_industry" => (ShellText.NavPlanetaryIndustry, PlanetaryIndustryVm, true),
            "universe"        => (ShellText.TabUniverse,        MapVm,             true),
            "intel"           => (ShellText.NavIntel,           IntelVm,           true),
            "alarms"          => (ShellText.TabAlarms,          AlarmsVm,          true),
            "scheduler"       => (ShellText.TabScheduler,       SchedulerVm,       true),
            "trade"           => (ShellText.TabTrade,           TradeOpportunitiesVm,     true),
            "industry_opps"   => (ShellText.TabIndustryOpps,   IndustryOpportunitiesVm,  true),
            "market_levels"   => (ShellText.NavMarketLevels,   MarketLevelVm,            true),
            "inv_levels"      => (ShellText.TabInvLevels,     InvLevelVm,               true),
            "sale_posting"    => (ShellText.NavSalePosting,    SalePostingVm,            true),
            "stores"          => (ShellText.NavStores,          StoresVm,                 true),
            "net_worth"  => (ShellText.NavNetWorth,       NetWorthVm,               true),
            "income_expense" => (ShellText.NavIncomeExpense, IncomeExpenseToolVm, true),
            "wallet"         => (ShellText.NavWallet,          WalletVm,          true),
            "contracts"      => (ShellText.NavContracts,       ContractsVm,       true),
            "market_viewer"  => (ShellText.NavMarketOverview, MarketViewerVm,    true),
            "sales_tracker"  => (ShellText.NavSalesTracker,   SalesTrackerVm,    true),
            "sale_list_build"  => (ShellText.TabSaleListingBuild,  SaleListingBuildVm,  true),
            "sale_list_market" => (ShellText.TabSaleListingMarket, SaleListingMarketVm, true),
            "order_tracker"  => (ShellText.NavOrderTracker,   OrderTrackerVm,    true),
            "standing_buy_orders" => (ShellText.NavStandingBuyOrders, StandingBuyOrdersVm, true),
            "worklist"       => (ShellText.NavWorklist,       WorklistVm,        true),
            "lp_market_values" => (ShellText.NavLpMarketValues, LpMarketValuesVm, true),
            "item_valuation"   => (ShellText.NavItemValuation,   ItemValuationVm,  true),
            "player_entities"  => (ShellText.NavPlayerEntities, PlayerEntitiesVm, true),
            "npc_entities"     => (ShellText.NavNpcEntities,    NpcEntitiesVm,    true),
            "corp_activity"  => (ShellText.NavCorpActivity,  CorpActivityVm,    true),
            "corp_structures" => (ShellText.NavCorpStructures, CorpStructuresVm, true),
            "mercenary_dens" => (ShellText.NavMercenaryDens,  MercenaryDensVm,   true),
            "client_layouts" => (ShellText.NavClientLayouts,  ClientLayoutsVm,   true),
            "killmails"      => (ShellText.NavKillmails,      KillmailBrowserVm, true),
            "battle_report"  => (ShellText.NavBattleReport,   BattleReportVm,    true),
            "eve_mail"       => (ShellText.NavEveMail,       EveMailVm,         true),
            "messages"       => (ShellText.NavMessages,      MessagesVm,        true),
            "group_chat"     => (ShellText.NavGroupChat,     GroupChatVm,       true),
            "notifications"  => (ShellText.NavNotifications,  NotificationsVm,   true),
            "background"     => (ShellText.NavBackgroundProcesses, ActivityVm,  true),
            "data"           => (ShellText.NavEsiExplorer,   ExplorerVm,        true),
            "error_log"      => (ShellText.NavErrorLog,      ErrorLogVm,        true),
            "ai_usage"       => (ShellText.NavAiUsage,       AgentUsageVm,      true),
            "game_log"       => (ShellText.NavGameLog,       GameLogViewerVm,   true),
            "chat_log"       => (ShellText.NavChatLog,       ChatLogViewerVm,   true),
            _                => throw new ArgumentException($"Unknown tool: {toolId}")
        };
    }

    /// <summary>
    /// Opens a tool if it is not open, without moving off the tab being worked in. A tool already
    /// open is left where it is.
    /// </summary>
    public void OpenToolInBackground(string toolId)
    {
        if (AllTabs.Any(t => t.Id == toolId)) return;
        var showing = LastUsedWorkspace?.SelectedTab;
        OpenTool(toolId);
        if (showing is not null) Show(showing);
    }

    /// <summary>Opens the Background Processes tool at the tab named — what a status-bar label does.
    /// The ask goes to the view model first, so a view already showing acts on it at once and one
    /// built by the open finds it waiting.</summary>
    public void OpenBackgroundProcesses(string tab)
    {
        ActivityVm.RequestedTab = tab;
        OpenTool("background");
    }

    /// <summary>
    /// Distinguishes agent-opened tabs, which are many, from tools, which are one each.
    /// </summary>
    public const string AgentTabPrefix = "agent_output:";

    private int _agentTabCounter;

    /// <summary>
    /// Opens a tab holding something the agent produced, and selects it.
    ///
    /// <para>⚠️ Separate from OpenTool, and deliberately so. OpenTool maps a fixed id to a
    /// singleton view model — asking for the Worklist twice returns to the one Worklist. These
    /// are answers to particular questions, so every call gets an id of its own and a tab of its
    /// own; the previous answer stays open beside it.</para>
    ///
    /// <para>They are reachable ONLY this way. There is no nav entry, because there is nothing to
    /// open — an empty one of these would have no content and no reason to exist.</para>
    ///
    /// <para>⚠️ Marshalled to the UI thread by the caller's Dispatcher.Invoke. Agent tools run on
    /// a background thread and the panes' tabs are bound to the tab strips.</para>
    /// </summary>
    public string OpenAgentTab(string title, object viewModel)
    {
        var id  = AgentTabPrefix + Interlocked.Increment(ref _agentTabCounter);
        var tab = new ToolTab(id, title, viewModel, canClose: true);
        PlaceNewTab(tab);
        this.RaisePropertyChanged(nameof(SelectedTab));
        return id;
    }

    public void CloseTab(ToolTab tab)
    {
        if (!tab.CanClose || WorkspaceOf(tab) is not { } ws) return;
        ws.Remove(tab);

        Forget(tab);
        DropIfEmpty(ws);
        this.RaisePropertyChanged(nameof(SelectedTab));
    }

    /// <summary>
    /// Closes the tabs on <paramref name="tab"/>'s side of its window — the whole window when it is
    /// not split — all of them, or all but <paramref name="tab"/>. The Overview stays; a window of
    /// tabs left with none closes.
    /// </summary>
    public void CloseTabsBeside(ToolTab tab, bool keepIt)
    {
        if (WorkspaceOf(tab) is not { } ws || ws.PaneOf(tab) is not { } pane) return;
        foreach (var t in pane.Tabs.Where(t => t.CanClose && !(keepIt && t == tab)).ToList())
            CloseTab(t);
        if (keepIt) Show(tab);
    }

    // ── Constructor ───────────────────────────────────────────────────────────

    public MainWindowViewModel(
        EsiAuthService                  auth,
        EsiClient                       esi,
        IDbContextFactory<AppDbContext> dbFactory,
        SdeImportService                sdeService,
        HoboImportService               hoboService,
        EsiPollingService               pollingService,
        WorkerLease                     workerLease,
        Services.ClientLayouts.ClientLayoutStore clientLayoutStore,
        Services.ClientLayouts.ClientLayoutService clientLayoutService,
        WorkerActivityService           workerActivity,
        ApiActivityViewModel            activityVm,
        AlarmMuteState                  alarmMute,
        ApiActivityLog                  activityLog,
        MarketPricingService            marketPricing,
        MarketLevelService              marketLevelService,
        InvLevelService                 invLevelService,
        SalePostingService              salePostingService,
        StoreNeedService                storeNeeds,
        StoreMailService                storeMailService,
        EveConsole.Services.WebStore.WebStoreSyncService webStoreSync,
        EveConsole.Services.WebStore.CloudflareDeployService cloudflareDeploy,

        OrderLabelService               orderLabels,
        BatchAddService                 batchAddService,
        CorpActivityService             corpActivityService,
        CharacterSummaryService         characterSummaryService,
        StandingBuyOrderService         standingBuyOrderService,
        EveConsole.Services.Worklist.WorklistService worklistService,
        EveConsole.Services.Worklist.WorklistMarketAltService worklistMarketAltService,
        EveConsole.Services.Worklist.WorklistCorpAltService worklistCorpAltService,
        EveConsole.Services.Worklist.IndustryAssignmentService industryAssignmentService,
        EveConsole.Services.Worklist.IndustryBlueprintService  industryBlueprintService,
        EveConsole.Services.Worklist.WorklistSettings worklistSettings,
        IndyFacilityCheckService        indyFacilityCheck,
        IndyStructureLinkService        indyStructureLink,
        IndyBulkAddService              indyBulkAdd,
        KillmailBrowserService          killmailBrowserService,
        EveConsole.Services.Battle.BattleReportService battleReportService,
        BuildCostService                buildCostService,
        ProductionCalculatorService     prodCalcService,
        EveConsole.Services.Jabber.JabberService jabberService,
        EveConsole.Services.Jabber.EmoteService emoteService,
        EveConsole.Services.Mumble.MumbleService mumbleService,
        EveConsole.Services.Irc.IrcService ircService,
        EveConsole.Services.Messages.DirectMessagesService directMessages,
        IServiceScopeFactory            scopeFactory,
        TimerSettingsService            timerSettings,
        TimerForceService               timerForce,
        AgentService                    agentService,
        AppErrorLogger                  errorLogger,
        KillMailService                 killMailService,
        EveMailService                  eveMailService,
        TtsService                      ttsService,
        SpeechInputService              speechInputService,
        GlobalHotkeyService             hotkeyService,
        NewsService                     newsService,
        AppPreferencesService           appPrefs,
        DatabaseBackupService           dbBackup,
        CorpTop10ExcludeService         corpTop10Exclude,
        CorpReportTitles                 corpReportTitles,
        MarketHistoryService            historyService,
        ContractsService                contractsService,
        SlackService                    slackService,
        DiscordService                  discordService,
        OnlineServices                  onlineServices,
        EveConsole.Services.Connector.ConnectorService connectorService,
        LinkedCharacterStore            linkedCharacterStore,
        MonitoringSettings              monitoringSettings,
        GameLogImportService            gameLogImport,
        ChatLogImportService            chatLogImport,
        IntelService                    intelService,
        ZkillboardSettings              zkillboardSettings,
        ZkillboardPollingService        zkbPolling,
        ZkillboardFirehoseService       zkbFirehose,
        ZkillboardBackfillService       zkbBackfill,
        MapStatsSettings                mapStatsSettings,
        MapStatsBackfillService         mapStatsBackfill,
        MapStatsPollingService          mapStatsPolling,
        MapStatsService                 mapStatsService,
        SystemViewService               systemViewService,
        ZkillboardPostService           zkbPost,
        EntityNameBackfillService       entityNames,
        EveServerStatusService          serverStatus,
        UiLinkSettings                  uiLinks,
        DataRetentionService        dataRetention,
        OrderFulfilmentService      orderFulfilment,
        ExportFormatSettings            exportFormat,
        AlarmService                    alarmService,
        AlarmSoundService               alarmSounds,
        AlarmActionRunner               alarmActions,
        JumpPlannerService              jumpPlanner,
        LpStoreService                  lpStoreService,
        LpValueService                  lpValueService,
        SchedulerService                schedulerService,
        ScheduledBlockRenderer          blockRenderer,
        EveScoutService                 eveScout,
        SystemGraph                     systemGraph,
        SovCampaignService              sovCampaigns,
        EveConsole.Services.Pi.PiService piService,
        ParkComparisonService           parkCompare,
        CostIndexHistoryService         costIndexHistory,
        LiveIntelService                liveIntel,
        JumpBridgeService               jumpBridges,
        EveConsole.Services.Intel.IntelSettings        intelSettings,
        EveConsole.Services.Intel.IntelSnapshotService intelSnapshots,
        EveConsole.Services.Intel.IntelDistanceService intelDistances,
        EveConsole.Services.Intel.IntelPasteService    intelPaste,
        EveConsole.Services.Intel.IntelWatchList       intelWatch)
    {
        StartupTrace.Step("main view model: its services resolved, body starts");
        // The main window's selection, as those who ask the main view model for it see it.
        Main.WhenAnyValue(w => w.SelectedTab).Subscribe(_ => this.RaisePropertyChanged(nameof(SelectedTab)));

        AlarmActions = alarmActions;
        _uiLinks        = uiLinks;
        StartupTrace.Step("new OtherSettingsVm");
        OtherSettingsVm = new OtherSettingsViewModel(uiLinks);
        StartupTrace.Step("new DataRetentionVm");
        DataRetentionVm = new DataRetentionSettingsViewModel(dataRetention);
        BindServerStatus(serverStatus);
        ThemeService.Changed   += OnThemeChanged;
        UiScaleService.Changed += OnUiScaleChanged;

        Slack             = slackService;
        StartupTrace.Step("new SlackSettingsVm");
        SlackSettingsVm   = new SlackSettingsViewModel(slackService);
        StartupTrace.Step("new OnlineServicesSettingsVm");
        OnlineServicesSettingsVm = new OnlineServicesSettingsViewModel(onlineServices);
        ConnectorSettingsVm      = new ConnectorSettingsViewModel(connectorService, linkedCharacterStore);
        StartupTrace.Step("new DiscordSettingsVm");
        DiscordSettingsVm = new DiscordSettingsViewModel(discordService);
        StartupTrace.Step("new GameLogSettingsVm");
        GameLogSettingsVm = new GameLogSettingsViewModel(monitoringSettings, gameLogImport);
        StartupTrace.Step("new ChatLogSettingsVm");
        ChatLogSettingsVm = new ChatLogSettingsViewModel(monitoringSettings, chatLogImport, intelService);
        StartupTrace.Step("new ZkbSettingsVm");
        ZkbSettingsVm     = new ZkillboardSettingsViewModel(zkillboardSettings, zkbPolling, zkbFirehose, zkbBackfill, zkbPost);
        IntelSettingsVm   = new IntelSettingsViewModel(intelSettings, intelSnapshots, dbFactory);
        IntelSnapshots    = intelSnapshots;
        IntelDistances    = intelDistances;
        IntelWatch        = intelWatch;
        StartupTrace.Step("new MapStatsSettingsVm");
        MapStatsSettingsVm = new MapStatsSettingsViewModel(mapStatsSettings, mapStatsBackfill, mapStatsPolling, mapStatsService, eveScout);
        StartupTrace.Step("new AlertSettingsVm");
        AlertSettingsVm   = new AlertSettingsViewModel(dbFactory);
        StartupTrace.Step("new OverviewVm");
        OverviewVm        = new OverviewViewModel(dbFactory.CreateDbContext(), AlertSettingsVm, errorLogger, newsService, appPrefs, corpActivityService, dbFactory, esi, standingBuyOrderService, indyFacilityCheck);
        // Another Overview, for a Tool Container: its own layout, everything else as the main one (WireLike).
        _newOverview = (layoutKey, section) =>
        {
            var overview = new OverviewViewModel(dbFactory.CreateDbContext(), AlertSettingsVm, errorLogger, newsService, appPrefs, corpActivityService,
                dbFactory, esi, standingBuyOrderService, indyFacilityCheck, isMain: false, layoutKey: layoutKey);
            overview.WireLike(OverviewVm);
            if (section is not null) overview.ShowOnlySection(section, load: false);
            _ = LoadAfterMainAsync(overview);
            return overview;
        };
        StartupTrace.Step("new CharacterVm");
        CharacterVm       = new CharacterViewModel(auth, esi, dbFactory.CreateDbContext(), errorLogger);
        StartupTrace.Step("new SdeVm");
        SdeVm             = new SdeViewModel(sdeService, hoboService, dbFactory.CreateDbContext(), appPrefs, errorLogger);

        // Not awaited: the engine name is right immediately, and only the hover detail is late.
        _ = LoadDbEngineTipAsync();

        // And kept current, because the size in it grows. See DbEngineTip for why ten minutes
        // rather than on hover.
        Observable.Interval(TimeSpan.FromMinutes(10))
            .ObserveOnUi("Db.TipRefresh")
            .Subscribe(tick => { _ = LoadDbEngineTipAsync(); });

        _mute            = alarmMute;
        alarmMute.Changed += OnMuteChanged;

        // Who is doing the background work, now and as it changes.
        _workerLease        = workerLease;
        workerLease.Gained += OnLeaseChanged;
        workerLease.Lost   += OnLeaseChanged;
        _ = RefreshWorkerAsync();

        // ⚠️ Polled as well as event-driven, at the lease's own tick, because the events say
        // nothing about what another client did.
        _workerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _workerTimer.Tick += (_, _) => _ = RefreshWorkerAsync();
        _workerTimer.Start();
        ActivityVm        = activityVm;
        StartupTrace.Step("new CharacterViewerVm");
        CharacterViewerVm = new CharacterViewerViewModel(dbFactory.CreateDbContext(), CharacterVm.Characters,
            characterSummaryService);
        StartupTrace.Step("new NetWorthVm");
        NetWorthVm        = new NetWorthViewModel(dbFactory);
        StartupTrace.Step("new IncomeExpenseVm");
        IncomeExpenseVm   = new IncomeExpenseViewModel(dbFactory, errorLogger);
        StartupTrace.Step("new IncomeExpenseToolVm");
        IncomeExpenseToolVm = new IncomeExpenseToolViewModel(dbFactory, errorLogger);
        StartupTrace.Step("new MarketVm");
        MarketVm          = new MarketSettingsViewModel(dbFactory, marketPricing, esi, CharacterVm.Characters, buildCostService, appPrefs);
        var fittingsService = new FittingsService(esi);
        StartupTrace.Step("new FittingVm");
        FittingVm         = new FittingViewModel(dbFactory, fittingsService, CharacterVm.Characters, esi);
        // When an SDE import finishes — by hand, by itself, or on another PC sharing the database — the
        // fitting tool reads the new game data; one that loaded during the import gets its second try.
        SdeVm.WhenAnyValue(x => x.IsUpdating).Skip(1).Where(busy => !busy)
            .Subscribe(idle => { foreach (var fitting in AllOf(FittingVm)) _ = fitting.ReloadGameDataAsync(); });
        StartupTrace.Step("new MarketLevelVm");
        MarketLevelVm     = new MarketLevelViewModel(marketLevelService, dbFactory, fittingsService,
            CharacterVm.Characters, batchAddService, prodCalcService);
        // appPrefs is the constructor parameter, not the AppPrefs property — that is not assigned
        // until far below this line, and passing it here handed the view model a null.
        StartupTrace.Step("new InvLevelVm");
        InvLevelVm        = new InvLevelViewModel(invLevelService, dbFactory, appPrefs,
            batchAddService, prodCalcService, fittingsService,
            CharacterVm.Characters);
        StartupTrace.Step("new SalePostingVm");
        SalePostingVm     = new SalePostingViewModel(salePostingService, dbFactory, batchAddService, slackService, exportFormat, discordService, esi, storeNeeds);
        StartupTrace.Step("new StoresVm");
        StoresVm          = new StoresViewModel(dbFactory, salePostingService, storeMailService, orderLabels, errorLogger, webStoreSync, workerLease, cloudflareDeploy, esi);

        StartupTrace.Step("new CorpActivityVm");
        CorpActivityVm    = new CorpActivityViewModel(corpActivityService, CharacterVm.Corporations, corpTop10Exclude, corpReportTitles, slackService, exportFormat, errorLogger, discordService);
        StartupTrace.Step("new CorpStructuresVm");
        CorpStructuresVm  = new CorpStructuresViewModel(dbFactory, CharacterVm.Corporations, errorLogger);
        StartupTrace.Step("new MercenaryDensVm");
        MercenaryDensVm   = new MercenaryDensViewModel(dbFactory, errorLogger);
        MumbleService     = mumbleService;
        StartupTrace.Step("new ClientLayoutsVm");
        ClientLayoutsVm   = new ClientLayoutsViewModel(clientLayoutStore, clientLayoutService, dbFactory, errorLogger,
            () => [.. mumbleService.Sessions.Select(s => new MumbleServerChoice(s.Server.Id, s.Server.Name.Length > 0 ? s.Server.Name : s.Server.Host))],
            () => [.. ContainerToolChoices.Select(i => new ToolChoice(i.ToolId, i.Title))],
            // ⚠️ Asked for when the editor needs it: Group Chat is made after this.
            () => [.. (GroupChatVm?.PanelRooms() ?? []).Select(r => new PanelRoomChoice(r.Id, r.Name))]);
        StartupTrace.Step("new KillmailBrowserVm");
        KillmailBrowserVm = new KillmailBrowserViewModel(killmailBrowserService, CharacterVm.Characters);
        StartupTrace.Step("new BattleReportVm");
        BattleReportVm    = new BattleReportViewModel(battleReportService,
            ids => corpActivityService.ResolveNamesAsync(ids), zkillboardSettings, dbFactory);
        MailSvc           = eveMailService;
        StartupTrace.Step("new EveMailVm");
        EveMailVm         = new EveMailViewModel(eveMailService, CharacterVm.Characters);
        StartupTrace.Step("new JabberVm");
        JabberVm          = new JabberViewModel(jabberService, appPrefs, emoteService);
        StartupTrace.Step("new MumbleVm");
        MumbleVm          = new MumbleViewModel(mumbleService, appPrefs);
        StartupTrace.Step("new IrcVm");
        IrcVm             = new IrcViewModel(ircService);
        StartupTrace.Step("new MessagesVm");
        MessagesVm        = new MessagesViewModel(directMessages, appPrefs, alarmSounds, alarmMute, emoteService);
        StartupTrace.Step("new GroupChatVm");
        GroupChatVm       = new GroupChatViewModel(jabberService, mumbleService, appPrefs, alarmSounds, alarmMute, emoteService, ircService);
        OpenMessagesCommand = ReactiveCommand.CreateFromTask(OpenMessagesAsync);
        OpenGroupChatCommand = ReactiveCommand.CreateFromTask(OpenGroupChatAsync);
        OpenEveMailCommand = ReactiveCommand.Create(OpenEveMail);
        MessagesVm.ShowRequested += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => OpenTool("messages"));
        GroupChatVm.OpenDirect = (account, peer, name) => MessagesVm.Open(new EveConsole.Services.Messages.DmKey(EveConsole.Services.Messages.JabberDmSource.Name, account, peer), name);
        MumbleVm.OpenDirect = (server, peer, name) => MessagesVm.Open(new EveConsole.Services.Messages.DmKey(EveConsole.Services.Messages.MumbleDmSource.Name, server, peer), name);
        GroupChatVm.OpenIrcDirect = (server, nick) => MessagesVm.Open(new EveConsole.Services.Messages.DmKey(EveConsole.Services.Messages.IrcDmSource.Name, server,
            ircService.SessionOf(server)?.Fold(nick) ?? EveConsole.Services.Irc.IrcSupport.Fold(nick, "rfc1459")), nick);
        CorpActivityVm.RequestOpenKillmail = killMailId =>
        {
            OpenTool("killmails");
            KillmailBrowserVm.SelectById(killMailId);
        };

        OverviewVm.NavigateToCharacterSkills = characterName =>
        {
            OpenTool("characters");
            CharacterViewerVm.ShowSkillsFor(characterName);
        };
        OverviewVm.NavigateToStandingProjects = () =>
        {
            OpenTool("corp_activity");
            CorpActivityVm.ShowStandingProjectsTab();
        };
        OverviewVm.NavigateToStandingBuyOrders = () => OpenTool("standing_buy_orders");
        OverviewVm.NavigateToIndustryJobs      = () => OpenTool("industry");
        // ContractsVm is built further down; the lambda runs long after, so the flow analysis is the only thing objecting.
        OverviewVm.NavigateToActiveContracts   = () => { OpenTool("contracts"); ContractsVm!.ShowActivePersonal(); };
        OverviewVm.NavigateToOrderTracker      = () => OpenTool("order_tracker");
        OverviewVm.NavigateToEveMail           = () => { OpenTool("eve_mail"); EveMailVm.ShowUnread(); };
        OverviewVm.NavigateToGroupChat         = () => { OpenTool("group_chat"); _ = GroupChatVm.ShowUnreadAsync(); };
        OverviewVm.NavigateToMessages          = () => _ = MessagesVm.ShowUnreadAsync();
        WatchJabberAlerts(jabberService, directMessages);
        OverviewVm.RequestOpenKillmail = killMailId =>
        {
            OpenTool("killmails");
            KillmailBrowserVm.SelectById(killMailId);
        };
        OverviewVm.OpenToolRequested = OpenTool;
        StartupTrace.Step("new TimerVm");
        TimerVm           = new TimerSettingsViewModel(pollingService, timerSettings, timerForce);
        _pollingService   = pollingService;
        _buildCostService = buildCostService;

        StartupTrace.Step("new PriceHistorySettingsVm");
        PriceHistorySettingsVm = new PriceHistorySettingsViewModel(dbFactory.CreateDbContext());
        StartupTrace.Step("new PollingSettingsVm");
        PollingSettingsVm      = new PollingSettingsViewModel(appPrefs);
        StartupTrace.Step("new CorpTop10SettingsVm");
        CorpTop10SettingsVm    = new CorpTop10SettingsViewModel(corpTop10Exclude, corpReportTitles);
        StartupTrace.Step("new ItemBrowserVm");
        ItemBrowserVm          = new ItemBrowserViewModel(dbFactory.CreateDbContext(), historyService, dbFactory, appPrefs);
        StartupTrace.Step("new IndyParksVm");
        IndyParksVm            = new IndyParksViewModel(dbFactory, corpActivityService, errorLogger,
                                                        indyStructureLink, indyBulkAdd, pollingService);
        // Indy Parks, Compare, and the System Index tool: one record of cost indices for both.
        IndyParksVm.Compare = new ParkComparisonViewModel(parkCompare, costIndexHistory, dbFactory);
        StartupTrace.Step("new SystemIndexVm");
        SystemIndexVm       = new SystemIndexViewModel(dbFactory, costIndexHistory);
        StartupTrace.Step("new WalletVm");
        WalletVm               = new WalletViewModel(dbFactory, errorLogger);
        StartupTrace.Step("new ContractsVm");
        ContractsVm            = new ContractsViewModel(dbFactory, esi, errorLogger, contractsService);
        StartupTrace.Step("new NotificationsVm");
        NotificationsVm        = new NotificationsViewModel(dbFactory, esi, errorLogger);
        StartupTrace.Step("new MarketViewerVm");
        MarketViewerVm         = new MarketViewerViewModel(dbFactory, errorLogger);
        StartupTrace.Step("new SalesTrackerVm");
        SalesTrackerVm         = new SalesTrackerViewModel(dbFactory, errorLogger, corpActivityService, orderLabels);
        StartupTrace.Step("new SaleListingBuildVm");
        SaleListingBuildVm     = new SaleListingViewModel(dbFactory, errorLogger, corpActivityService, SaleCostBasis.BuildCost);
        StartupTrace.Step("new SaleListingMarketVm");
        SaleListingMarketVm    = new SaleListingViewModel(dbFactory, errorLogger, corpActivityService, SaleCostBasis.MarketValue);
        OverviewVm.SaleListingBuild  = SaleListingBuildVm;   // let the Overview embed them as sections
        OverviewVm.SaleListingMarket = SaleListingMarketVm;
        OverviewVm.IncomeExpense     = IncomeExpenseVm;
        SaleListingBuildVm.OpenSalesTracker  = () => OpenTool("sales_tracker");
        SaleListingMarketVm.OpenSalesTracker = () => OpenTool("sales_tracker");
        // Built here rather than further down: the order tracker's buyer picker needs it, and a
        // service constructed after its first consumer is a null nobody notices until the box is
        // typed into.
        var entityBrowser      = new EntityBrowserService(dbFactory, esi);

        StartupTrace.Step("new OrderTrackerVm");
        OrderTrackerVm         = new OrderTrackerViewModel(dbFactory, orderLabels, entityBrowser, errorLogger, orderFulfilment);
        StartupTrace.Step("new StandingBuyOrdersVm");
        StandingBuyOrdersVm    = new StandingBuyOrdersViewModel(standingBuyOrderService, corpActivityService);
        StartupTrace.Step("new WorklistVm");
        WorklistVm             = new WorklistViewModel(worklistService,
                                     new WorklistMarketAltsViewModel(worklistMarketAltService, corpActivityService, dbFactory),
                                     new WorklistInvRulesViewModel(dbFactory, corpActivityService, worklistMarketAltService),
                                     new WorklistCorpAltsViewModel(dbFactory, worklistCorpAltService),
                                     new WorklistIndustryViewModel(dbFactory, industryAssignmentService, worklistSettings, errorLogger, corpActivityService, worklistMarketAltService),
                                     new WorklistStationLevelsViewModel(dbFactory, corpActivityService, worklistSettings),
                                     new WorklistFinalProductsViewModel(dbFactory, appPrefs, errorLogger),
                                     new WorklistHaulingViewModel(dbFactory, worklistSettings, errorLogger),
                                     new EveConsole.Services.Worklist.BottleneckService(dbFactory, industryAssignmentService,
                                                           industryBlueprintService, worklistSettings),
                                     new EveConsole.Services.Worklist.ItemContentionService(dbFactory, worklistSettings,
                                         worklistService.Generators.OfType<EveConsole.Services.Worklist.LogisticsGenerator>().FirstOrDefault()),
                                     new EveConsole.Services.Worklist.HaulPressureService(dbFactory, worklistSettings,
                                         worklistService.Generators.OfType<EveConsole.Services.Worklist.LogisticsGenerator>().FirstOrDefault()));

        // ⚠️ After construction, not with the other Overview wiring above — WorklistVm does not
        // exist until this line, so assigning it earlier set null and left every worklist section
        // on the Overview permanently blank.
        OverviewVm.Worklist = WorklistVm;

        // Adding, renaming or deleting an inventory group changes what the Worklist's group
        // pickers should offer. They load once, so without this a new group is missing until a
        // restart and a renamed one keeps its old label — making a rule look like it points at a
        // group that no longer exists.
        InvLevelVm.GroupsChanged = async () =>
        {
            foreach (var worklist in AllOf(WorklistVm))
            {
                await worklist.RulesVm.LoadAsync();
                await worklist.StationLevelsVm.LoadAsync();
                await worklist.CharacterLevelsVm.LoadAsync();
            }
        };

        StartupTrace.Step("new LpMarketValuesVm");
        LpMarketValuesVm       = new LpMarketValuesViewModel(dbFactory, lpValueService);
        StartupTrace.Step("new ItemValuationVm");
        ItemValuationVm        = new ItemValuationViewModel(dbFactory);
        StartupTrace.Step("new PlayerEntitiesVm");
        PlayerEntitiesVm       = new PlayerEntitiesViewModel(entityBrowser, killmailBrowserService,
                                     new PlayerActivityService(dbFactory, corpActivityService));
        StartupTrace.Step("new NpcEntitiesVm");
        NpcEntitiesVm          = new NpcEntitiesViewModel(entityBrowser, killmailBrowserService);
        StartupTrace.Step("new ProductionCalcVm");
        ProductionCalcVm       = new ProductionCalculatorViewModel(dbFactory, prodCalcService, appPrefs);
        StartupTrace.Step("new PriceOverrideVm");
        PriceOverrideVm        = new PriceOverrideViewModel(new PriceOverrideService(dbFactory), buildCostService);
        StartupTrace.Step("new StructureBrowserVm");
        StructureBrowserVm     = new StructureBrowserViewModel(
                                     dbFactory, pollingService, esi, new FittingOptionService(dbFactory),
                                     appPrefs, indyStructureLink);
        Pi                     = piService;
        StartupTrace.Step("new PlanetaryIndustryVm");
        PlanetaryIndustryVm    = new PlanetaryIndustryViewModel(piService, errorLogger);
        // Refresh in the PI tool reads the colonies from ESI on the poll's next pass, and the
        // tool shows what that brings as soon as the layouts are in.
        PlanetaryIndustryVm.AskEsi = () =>
        {
            pollingService.ResetCallTime("char.planets");
            pollingService.ResetCallTime("char.planets.layouts");
        };
        pollingService.EndpointPolled += key =>
        {
            if (key == "char.planets.layouts")
                Dispatcher.UIThread.Post(() => { foreach (var pi in AllOf(PlanetaryIndustryVm)) pi.EsiPolled(); });
            if (key is "char.contracts" or "corp.contracts")
                Dispatcher.UIThread.Post(() => { foreach (var contracts in AllOf(ContractsVm)) contracts.Owned.Polls.Polled(IsOpen(contracts)); });
        };
        killMailService.Stored += () =>
            Dispatcher.UIThread.Post(() => { foreach (var kills in AllOf(KillmailBrowserVm)) kills.Polls.Polled(IsOpen(kills)); });
        // The Overview's PI alerts open the colony they are about, or the list for several.
        OverviewVm.Pi                     = piService;
        OverviewVm.NavigateToPi           = (character, planet) => { OpenTool("planetary_industry"); PlanetaryIndustryVm.ShowColony(character, planet); };
        OverviewVm.NavigateToPiCharacters = () => { OpenTool("planetary_industry"); PlanetaryIndustryVm.ShowCharacters(); };
        // The structure alerts open Corp Structures on the corporation, and the structure they name.
        OverviewVm.NavigateToCorpStructures = (corp, structure) => { OpenTool("corp_structures"); CorpStructuresVm.Show(corp, structure); };
        OverviewVm.NavigateToMercenaryDens  = den => { OpenTool("mercenary_dens"); MercenaryDensVm.Show(den); };
        var universeMapService = new UniverseMapService(dbFactory);
        // Each system tab gets a page of its own, wired to the Item Browser like the rest.
        SystemPageViewModel NewSystemPage() => new(systemViewService, killmailBrowserService)
        {
            NavigateToItemAction = typeId =>
            {
                OpenTool("items");
                _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
            },
        };
        // The jump planner and the route planner are tabs of the map tool.
        StartupTrace.Step("new JumpPlannerVm");
        JumpPlannerVm          = new JumpPlannerViewModel(jumpPlanner);
        StartupTrace.Step("new MapVm");
        // The intel alarms' reach, for the map's alert zone outline: one for every copy of the map.
        var intelZones         = new EveConsole.Services.Intel.IntelZoneService(dbFactory, systemGraph, errorLogger,
                                                                                intelDistances, intelSnapshots);
        MapVm                  = new MapToolViewModel(
            universeMapService, mapStatsService, appPrefs, NewSystemPage,
            liveIntel, errorLogger, jumpBridges,
            new RoutePlannerService(dbFactory, systemGraph, jumpBridges, esi, eveScout),
            JumpPlannerVm, dbFactory, eveScout, sovCampaigns, intelZones);
        StartupTrace.Step("new IntelVm");
        IntelVm                = WireIntel(new IntelViewModel(intelSnapshots, intelDistances, intelPaste, universeMapService,
                                                              dbFactory, CharacterVm.Characters, intelWatch));
        StartupTrace.Step("new AlarmsVm");
        AlarmsVm               = new AlarmsViewModel(dbFactory, alarmService, alarmSounds, alarmMute);
        StartupTrace.Step("new SchedulerVm");
        SchedulerVm            = new SchedulerViewModel(dbFactory, schedulerService, blockRenderer, slackService, discordService,
                                                        corpActivityService, salePostingService, errorLogger, batchAddService,
                                                        parkCompare, onlineServices,
                                                        new SlackPictureSearch(entityBrowser, dbFactory));
        // Parks are added, deleted and renamed in Indy Parks but chosen in the Production
        // Calculator and the Worklist's Industry tab, which each fill their dropdown only once.
        IndyParksVm.ParksChanged += ParksChanged;

        // One wiring for every killmail row in the app — browser, corp activity, system
        // page, entity viewers.
        EntityNavigator.Instance.OpenEntity = (kind, id) =>
        {
            var player = kind is EntityKind.Pilot or EntityKind.PlayerCorp or EntityKind.Alliance;
            OpenTool(player ? "player_entities" : "npc_entities");
            if (player) PlayerEntitiesVm.Open(kind, id);
            else        NpcEntitiesVm.Open(kind, id);
        };
        EntityNavigator.Instance.OpenSystem   = id => { OpenTool("universe"); MapVm.OpenSystem(id); };
        EntityNavigator.Instance.OpenItem     = id => { OpenTool("items"); _ = ItemBrowserVm.NavigateToItemCommand.Execute(id).Subscribe(); };
        EntityNavigator.Instance.OpenKillmail = id => { OpenTool("killmails"); KillmailBrowserVm.SelectById(id); };
        EntityNavigator.Instance.OpenBattleReport = id => { OpenTool("battle_report"); _ = BattleReportVm.OpenFromKillAsync(id); };
        EntityNavigator.Instance.OpenStructure = id => { OpenTool("structure_browser"); StructureBrowserVm.Open(id); };
        EntityNavigator.Instance.OpenContract  = id => { OpenTool("contracts"); ContractsVm.SelectById(id); };
        EntityNavigator.Instance.OpenPublicContract = id => { OpenTool("contracts"); ContractsVm.SelectPublicById(id); };
        EntityNavigator.Instance.OpenNotification = id => { OpenTool("notifications"); NotificationsVm.ShowNotification(id); };
        // A region or constellation is territory you zoom to on a map: the map tab used last,
        // framed on it, or a new map tab if none is open.
        EntityNavigator.Instance.OpenRegion   = id => { OpenTool("universe"); _ = MapVm.FocusRegionAsync(id); };
        EntityNavigator.Instance.OpenConstellation =
            name => { OpenTool("universe"); _ = MapVm.FocusConstellationAsync(name); };

        // Resolve the overlay here rather than in the agent tool: this is the list's home, so
        // an overlay added to the map is reachable by name without touching the tool.
        EntityNavigator.Instance.SetOverlay = text =>
        {
            var wanted = (text ?? "").Trim();
            OpenTool("universe");
            var map  = MapVm.ShowUniverseTab().Map;
            var mode = map.OverlayModes.FirstOrDefault(m =>
                           m.Key.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
                           m.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                    ?? map.OverlayModes.FirstOrDefault(m =>
                           m.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase));
            if (mode is null) return "";

            map.SelectedOverlay = mode;
            return $"Map overlay set to {mode.Name}.";
        };

        Action<int> showSystem = systemId =>
        {
            OpenTool("universe");
            MapVm.OpenSystem(systemId);
        };
        PlayerEntitiesVm.NavigateToSystem = showSystem;
        NpcEntitiesVm.NavigateToSystem    = showSystem;

        NpcEntitiesVm.NavigateToItem = typeId =>
        {
            OpenTool("items");
            _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
        };
        PlayerEntitiesVm.NavigateToNpc = (kind, id) =>
        {
            OpenTool("npc_entities");
            NpcEntitiesVm.Open(kind, id);
        };
        ProductionCalcVm.NavigateToItemAction = typeId =>
        {
            OpenTool("items");
            _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
        };
        CharacterViewerVm.NavigateToItemAction = typeId =>
        {
            OpenTool("items");
            _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
        };
        LpMarketValuesVm.NavigateToItemAction = typeId =>
        {
            OpenTool("items");
            _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
        };
        ItemValuationVm.NavigateToItemAction = typeId =>
        {
            OpenTool("items");
            _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
        };
        KillmailBrowserVm.NavigateToItemAction = typeId =>
        {
            OpenTool("items");
            _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
        };

        KillmailBrowserVm.NavigateToSystemAction = systemId =>
        {
            OpenTool("universe");
            MapVm.OpenSystem(systemId);
        };

        using var tmpDb      = dbFactory.CreateDbContext();
        var connString       = tmpDb.Database.GetConnectionString()!;
        StartupTrace.Step("new ExplorerVm");
        ExplorerVm           = new EsiExplorerViewModel(connString);
        StartupTrace.Step("new ErrorLogVm");
        ErrorLogVm           = new ErrorLogViewModel(dbFactory, errorLogger);
        StartupTrace.Step("new AgentUsageVm");
        AgentUsageVm         = new AgentUsageViewModel(dbFactory, errorLogger);
        // A model a paid service has added gets a rate row of its own when the tool is opened.
        AgentUsageVm.SyncListedRates = ct => agentService.Telemetry is { } telemetry
            ? EveConsole.Agent.ListedRates.SyncAsync(agentService.Settings, telemetry, ct)
            : Task.FromResult(0);
        StartupTrace.Step("new GameLogViewerVm");
        GameLogViewerVm      = new GameLogViewerViewModel(dbFactory, errorLogger);
        StartupTrace.Step("new ChatLogViewerVm");
        ChatLogViewerVm      = new ChatLogViewerViewModel(dbFactory, errorLogger, monitoringSettings);
        StartupTrace.Step("new AssetBrowserVm");
        AssetBrowserVm       = new AssetBrowserViewModel(connString);
        StartupTrace.Step("new IndustryBrowserVm");
        IndustryBrowserVm    = new IndustryBrowserViewModel(connString, indyFacilityCheck, new Services.Worklist.InventionService(dbFactory));
        StartupTrace.Step("new TradeOpportunitiesVm");
        TradeOpportunitiesVm = new TradeOpportunitiesViewModel(connString, historyService, batchAddService);
        StartupTrace.Step("new IndustryOpportunitiesVm");
        IndustryOpportunitiesVm = new IndustryOpportunitiesViewModel(connString, historyService, batchAddService);

        // ── Copies: each tool made again as its own was above, given what its own was given ──
        // A copy is released when its tab closes (Forget), so each of these undoes what it follows.
        // Not Client Layouts or Indy Parks: two editors would save their own stale copy of the same
        // layout or park over each other. Not Background Processes, Messages or Group Chat, the
        // app's one record of what they show (and chat plays its sounds once per copy). Asked for
        // another of one of these, the one there is moves to where it was asked for (MoveTo).
        CopyOf("characters", () => CharacterViewerVm, () => new CharacterViewerViewModel(dbFactory.CreateDbContext(), CharacterVm.Characters, characterSummaryService));
        CopyOf("assets", () => AssetBrowserVm, () => new AssetBrowserViewModel(connString));
        CopyOf("items", () => ItemBrowserVm, () => new ItemBrowserViewModel(dbFactory.CreateDbContext(), historyService, dbFactory, appPrefs));
        CopyOf("industry", () => IndustryBrowserVm, () => new IndustryBrowserViewModel(connString, indyFacilityCheck, new Services.Worklist.InventionService(dbFactory)));
        CopyOf("system_index", () => SystemIndexVm, () => new SystemIndexViewModel(dbFactory, costIndexHistory));
        CopyOf("prod_calc", () => ProductionCalcVm, () => new ProductionCalculatorViewModel(dbFactory, prodCalcService, appPrefs));
        CopyOf("fitting", () => FittingVm, () => new FittingViewModel(dbFactory, fittingsService, CharacterVm.Characters, esi));
        CopyOf("price_overrides", () => PriceOverrideVm, () => new PriceOverrideViewModel(new PriceOverrideService(dbFactory), buildCostService));
        CopyOf("structure_browser", () => StructureBrowserVm,
            () => new StructureBrowserViewModel(dbFactory, pollingService, esi, new FittingOptionService(dbFactory), appPrefs, indyStructureLink));
        CopyOf("planetary_industry", () => PlanetaryIndustryVm, () => new PlanetaryIndustryViewModel(piService, errorLogger));
        // A jump planner of its own too: the map's tabs are its own.
        CopyOf("universe", () => MapVm, () => new MapToolViewModel(
            universeMapService, mapStatsService, appPrefs, NewSystemPage,
            liveIntel, errorLogger, jumpBridges,
            new RoutePlannerService(dbFactory, systemGraph, jumpBridges, esi, eveScout),
            new JumpPlannerViewModel(jumpPlanner), dbFactory, eveScout, sovCampaigns, intelZones));
        // Another Intel tool, on another monitor perhaps: it opens with the filters kept on this PC.
        CopyOf("intel", () => IntelVm, () => new IntelViewModel(intelSnapshots, intelDistances, intelPaste, universeMapService,
                                                               dbFactory, CharacterVm.Characters, intelWatch));
        CopyOf("alarms", () => AlarmsVm, () => new AlarmsViewModel(dbFactory, alarmService, alarmSounds, alarmMute));
        CopyOf("scheduler", () => SchedulerVm, () => new SchedulerViewModel(dbFactory, schedulerService, blockRenderer, slackService, discordService,
            corpActivityService, salePostingService, errorLogger, batchAddService, parkCompare, onlineServices,
            new SlackPictureSearch(entityBrowser, dbFactory)));
        CopyOf("trade", () => TradeOpportunitiesVm, () => new TradeOpportunitiesViewModel(connString, historyService, batchAddService));
        CopyOf("industry_opps", () => IndustryOpportunitiesVm, () => new IndustryOpportunitiesViewModel(connString, historyService, batchAddService));
        CopyOf("market_levels", () => MarketLevelVm, () => new MarketLevelViewModel(marketLevelService, dbFactory, fittingsService,
            CharacterVm.Characters, batchAddService, prodCalcService));
        CopyOf("inv_levels", () => InvLevelVm, () => new InvLevelViewModel(invLevelService, dbFactory, appPrefs,
            batchAddService, prodCalcService, fittingsService, CharacterVm.Characters));
        CopyOf("sale_posting", () => SalePostingVm, () => new SalePostingViewModel(salePostingService, dbFactory, batchAddService, slackService, exportFormat, discordService, esi, storeNeeds));
        CopyOf("stores", () => StoresVm, () => new StoresViewModel(dbFactory, salePostingService, storeMailService, orderLabels, errorLogger, webStoreSync, workerLease, cloudflareDeploy, esi));
        CopyOf("net_worth", () => NetWorthVm, () => new NetWorthViewModel(dbFactory));
        CopyOf("income_expense", () => IncomeExpenseToolVm, () => new IncomeExpenseToolViewModel(dbFactory, errorLogger));
        CopyOf("wallet", () => WalletVm, () => new WalletViewModel(dbFactory, errorLogger));
        CopyOf("contracts", () => ContractsVm, () => new ContractsViewModel(dbFactory, esi, errorLogger, contractsService));
        CopyOf("market_viewer", () => MarketViewerVm, () => new MarketViewerViewModel(dbFactory, errorLogger));
        CopyOf("sales_tracker", () => SalesTrackerVm, () => new SalesTrackerViewModel(dbFactory, errorLogger, corpActivityService, orderLabels));
        CopyOf("sale_list_build", () => SaleListingBuildVm, () => new SaleListingViewModel(dbFactory, errorLogger, corpActivityService, SaleCostBasis.BuildCost));
        CopyOf("sale_list_market", () => SaleListingMarketVm, () => new SaleListingViewModel(dbFactory, errorLogger, corpActivityService, SaleCostBasis.MarketValue));
        CopyOf("order_tracker", () => OrderTrackerVm, () => new OrderTrackerViewModel(dbFactory, orderLabels, entityBrowser, errorLogger, orderFulfilment));
        CopyOf("standing_buy_orders", () => StandingBuyOrdersVm, () => new StandingBuyOrdersViewModel(standingBuyOrderService, corpActivityService));
        CopyOf("worklist", () => WorklistVm, () => new WorklistViewModel(worklistService,
            new WorklistMarketAltsViewModel(worklistMarketAltService, corpActivityService, dbFactory),
            new WorklistInvRulesViewModel(dbFactory, corpActivityService, worklistMarketAltService),
            new WorklistCorpAltsViewModel(dbFactory, worklistCorpAltService),
            new WorklistIndustryViewModel(dbFactory, industryAssignmentService, worklistSettings, errorLogger, corpActivityService, worklistMarketAltService),
            new WorklistStationLevelsViewModel(dbFactory, corpActivityService, worklistSettings),
            new WorklistFinalProductsViewModel(dbFactory, appPrefs, errorLogger),
            new WorklistHaulingViewModel(dbFactory, worklistSettings, errorLogger),
            new EveConsole.Services.Worklist.BottleneckService(dbFactory, industryAssignmentService, industryBlueprintService, worklistSettings),
            new EveConsole.Services.Worklist.ItemContentionService(dbFactory, worklistSettings,
                worklistService.Generators.OfType<EveConsole.Services.Worklist.LogisticsGenerator>().FirstOrDefault()),
            new EveConsole.Services.Worklist.HaulPressureService(dbFactory, worklistSettings,
                worklistService.Generators.OfType<EveConsole.Services.Worklist.LogisticsGenerator>().FirstOrDefault())));
        CopyOf("lp_market_values", () => LpMarketValuesVm, () => new LpMarketValuesViewModel(dbFactory, lpValueService));
        CopyOf("item_valuation", () => ItemValuationVm, () => new ItemValuationViewModel(dbFactory));
        CopyOf("player_entities", () => PlayerEntitiesVm, () => new PlayerEntitiesViewModel(entityBrowser, killmailBrowserService,
            new PlayerActivityService(dbFactory, corpActivityService)));
        CopyOf("npc_entities", () => NpcEntitiesVm, () => new NpcEntitiesViewModel(entityBrowser, killmailBrowserService));
        CopyOf("corp_activity", () => CorpActivityVm, () => new CorpActivityViewModel(corpActivityService, CharacterVm.Corporations, corpTop10Exclude,
            corpReportTitles, slackService, exportFormat, errorLogger, discordService));
        CopyOf("corp_structures", () => CorpStructuresVm, () => new CorpStructuresViewModel(dbFactory, CharacterVm.Corporations, errorLogger));
        CopyOf("mercenary_dens", () => MercenaryDensVm, () => new MercenaryDensViewModel(dbFactory, errorLogger));
        CopyOf("killmails", () => KillmailBrowserVm, () => new KillmailBrowserViewModel(killmailBrowserService, CharacterVm.Characters));
        CopyOf("battle_report", () => BattleReportVm, () => new BattleReportViewModel(battleReportService,
            ids => corpActivityService.ResolveNamesAsync(ids), zkillboardSettings, dbFactory));
        CopyOf("eve_mail", () => EveMailVm, () => new EveMailViewModel(eveMailService, CharacterVm.Characters));
        CopyOf("notifications", () => NotificationsVm, () => new NotificationsViewModel(dbFactory, esi, errorLogger));
        CopyOf("data", () => ExplorerVm, () => new EsiExplorerViewModel(connString));
        CopyOf("error_log", () => ErrorLogVm, () => new ErrorLogViewModel(dbFactory, errorLogger));
        CopyOf("ai_usage", () => AgentUsageVm, () => new AgentUsageViewModel(dbFactory, errorLogger));
        CopyOf("game_log", () => GameLogViewerVm, () => new GameLogViewerViewModel(dbFactory, errorLogger));
        CopyOf("chat_log", () => ChatLogViewerVm, () => new ChatLogViewerViewModel(dbFactory, errorLogger, monitoringSettings));

        agentService.AlarmToolFactory =
            () => new EveConsole.Agent.Tools.Actions.ManageAlarmsTool(
                dbFactory, alarmService.Registry, alarmService);
        // Set before Initialize — that is where the tool list is built.
        agentService.EntityBrowser = entityBrowser;
        agentService.MapService    = universeMapService;
        agentService.Esi           = esi;
        // The preferences were loaded during startup, before this view model exists; the
        // capsuleer's shared settings are laid over the local file here, before the first prompt
        // is built from them.
        agentService.ApplyShared();
        agentService.Initialize(connString);
        TtsService         = ttsService;
        SpeechInputService = speechInputService;
        HotkeyService      = hotkeyService;
        AppPrefs           = appPrefs;
        StartupTrace.Step("new UpdateVm");
        UpdateVm           = new UpdateViewModel(appPrefs, errorLogger);
        DbBackup           = dbBackup;

        var s = agentService.Settings;
        ttsService.Configure(s);
        speechInputService.Configure(s.SpeechInputProvider, s.OpenAiApiKey,
                                     s.WhisperLocalModel, s.MicrophoneDeviceName, s.WhisperLanguage,
                                     s.OpenAiTranscriptionModel ?? "");

        StartupTrace.Step("new AgentVm");
        AgentVm = new AgentPanelViewModel(agentService, ttsService, speechInputService, hotkeyService);

        StartEveTimeClock();
        StartOnlineCharactersWatch(dbFactory, errorLogger);
        BindAlarmLight(alarmService, workerActivity);

        // The status bar's lines on the background processes, once a second whatever tab is
        // open — cheap, since each is an in-memory read here or the board a worker elsewhere
        // publishes — and at once whenever that worker signals a change (the view model listens).
        Observable.Interval(TimeSpan.FromSeconds(1))
            .ObserveOnUi("MainWindow.BackgroundStatus")
            .Subscribe(_ => { ActivityVm.SyncStatusBar(); SyncEsiThrottle(); });
        ActivityVm.SyncStatusBar();

        // BuildCostService.StatusText is set from a background thread — poll it via a timer.
        Observable.Interval(TimeSpan.FromSeconds(3))
            .ObserveOnUi("MainWindow.BuildCostStatus")
            .Subscribe(_ => BuildCostStatusText = _buildCostService.StatusText);

        // ── Navigation setup ──────────────────────────────────────────────────

        NavGroup[] groups =
        [
            new("general", ShellText.NavGroupGeneral,
            [
                new NavItem("overview",    ShellText.NavOverview),
                new NavItem("worklist",    ShellText.NavWorklist),
                new NavItem("characters",  ShellText.NavCharacters),
                // Only Windows gives us the game's windows, so nowhere else is it offered.
                .. (Services.ClientLayouts.ClientLayoutService.IsSupported
                    ? new[] { new NavItem("client_layouts", ShellText.NavClientLayouts) }
                    : []),
            ]),
            new("assets", ShellText.NavGroupAssets,
            [
                new NavItem("assets",     ShellText.NavAssets),
                new NavItem("items",      ShellText.NavItemBrowser),
                new NavItem("inv_levels", ShellText.NavInventoryLevels),
            ]),
            new("ships", ShellText.NavGroupShips,
            [
                new NavItem("fitting", ShellText.NavFitting),
            ]),
            new("structures", ShellText.NavGroupStructures,
            [
                new NavItem("structure_browser", ShellText.NavStructureBrowser),
                new NavItem("universe",          ShellText.NavUniverseMap),
                new NavItem("intel",             ShellText.NavIntel),
            ]),
            new("industry", ShellText.NavGroupIndustry,
            [
                new NavItem("industry",      ShellText.NavIndustryJobs),
                new NavItem("indy_parks",    ShellText.NavIndyParks),
                new NavItem("system_index",  ShellText.NavSystemIndex),
                new NavItem("prod_calc",     ShellText.NavProductionCalc),
                new NavItem("planetary_industry", ShellText.NavPlanetaryIndustry),
                new NavItem("price_overrides", ShellText.NavPriceOverrides),
                new NavItem("industry_opps", ShellText.NavIndustryOpportunities),
            ]),
            new("market", ShellText.NavGroupMarket,
            [
                new NavItem("market_viewer", ShellText.NavMarketOverview),
                new NavItem("item_valuation", ShellText.NavItemValuation),
                new NavItem("lp_market_values", ShellText.NavLpMarketValues),
                new NavItem("market_levels", ShellText.NavMarketLevels),
                new NavItem("contracts",     ShellText.NavContracts),
                new NavItem("trade",         ShellText.NavTradeOpportunities),
                new NavItem("standing_buy_orders", ShellText.NavStandingBuyOrders),
                new NavItem("order_tracker", ShellText.NavOrderTracker),
                new NavItem("sales_tracker", ShellText.NavSalesTracker),
                new NavItem("sale_posting",  ShellText.NavSalePosting),
                new NavItem("stores",        ShellText.NavStores),
            ]),
            new("finance", ShellText.NavGroupFinance,
            [
                new NavItem("net_worth",     ShellText.NavNetWorth),
                new NavItem("income_expense",ShellText.NavIncomeExpense),
                new NavItem("wallet",        ShellText.NavWallet),
            ]),
            new("corp", ShellText.NavGroupCorp,
            [
                new NavItem("corp_activity", ShellText.NavCorpActivity),
                new NavItem("corp_structures", ShellText.NavCorpStructures),
                new NavItem("mercenary_dens",  ShellText.NavMercenaryDens),
                new NavItem("killmails",     ShellText.NavKillmails),
                new NavItem("battle_report", ShellText.NavBattleReport),
                new NavItem("player_entities", ShellText.NavPlayerEntities),
                new NavItem("npc_entities",    ShellText.NavNpcEntities),
            ]),
            new("communication", ShellText.NavGroupCommunication,
            [
                // Group Chat is reached from its icon at the top of the window, which carries its counts.
                new NavItem("messages", ShellText.NavMessages),
                new NavItem("eve_mail", ShellText.NavEveMail),
                new NavItem("notifications", ShellText.NavNotifications),
            ]),
            new("data", ShellText.NavGroupData,
            [
                // Alarms is reached from the alarm light beside the settings gear, not from
                // here — it is a status indicator first and a tool second.
                new NavItem("background", ShellText.NavBackgroundProcesses),
                new NavItem("data", ShellText.NavEsiExplorer),
                new NavItem("error_log", ShellText.NavErrorLog),
                new NavItem("ai_usage",  ShellText.NavAiUsage),
                new NavItem("game_log", ShellText.NavGameLog),
                new NavItem("chat_log", ShellText.NavChatLog),
            ]),
        ];

        NavGroups    = groups;
        _allNavItems = groups.SelectMany(g => g.Items).ToArray();

        OpenToolCommand = ReactiveCommand.Create<string>(OpenTool);
        CloseTabCommand = ReactiveCommand.Create<ToolTab>(CloseTab);

        OpenTool("overview");
    }

    public Task ForceResolveNamesAsync() =>
        _pollingService.ForceResolveStructureNamesAsync();
}

/// <summary>Who is doing the background work, as far as the title bar cares.</summary>
public enum WorkerOwnership
{
    /// <summary>Not yet read. Shown as neither running nor missing — saying "none" before
    /// looking would raise an alarm about a worker that is very likely fine.</summary>
    Unknown,
    Mine,
    Other,
    None,
}
