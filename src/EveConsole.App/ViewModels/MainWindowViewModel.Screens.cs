using System.Runtime.CompilerServices;
using Avalonia.Threading;
using EveConsole.Localization;
using EveConsole.Services;

namespace EveConsole.ViewModels;

/// <summary>
/// The screens, each made when it is first asked for and kept after that, with what it is given to
/// reach the others. Those the main window itself shows something of (the Overview, the chat and mail
/// badges, the agent panel) are made as the app starts, in the constructor.
/// <para>⚠️ Asking for one makes it, and it starts loading. What only has to reach a screen that is
/// there goes through <see cref="AllOf{T}"/>, and what has to be given to it once it is, through
/// <see cref="WhenMade{T}"/>.</para>
/// </summary>
public partial class MainWindowViewModel
{
    private readonly Dictionary<string, object> _screens = [];
    private readonly List<(Type Screen, Action<object> Wire)> _wiring = [];

    private T Screen<T>(Func<T> make, [CallerMemberName] string name = "") where T : class
    {
        if (_screens.TryGetValue(name, out var there)) return (T)there;

        // What a screen is made of belongs to the UI thread, and two threads could make two of it.
        Dispatcher.UIThread.VerifyAccess();
        StartupTrace.Mark("new " + name);
        var screen = make();
        _screens[name] = screen;
        foreach (var (type, wire) in _wiring) if (type == typeof(T)) wire(screen);
        return screen;
    }

    /// <summary>The app's own screens of a kind that have been made. Not the copies: see <see cref="AllOf{T}"/>.</summary>
    public IEnumerable<T> Made<T>() where T : class => _screens.Values.OfType<T>().ToList();

    /// <summary>Gives a screen what it needs from outside: now if it is there, else as it is made.</summary>
    public void WhenMade<T>(Action<T> wire) where T : class
    {
        foreach (var screen in Made<T>()) wire(screen);
        _wiring.Add((typeof(T), screen => wire((T)screen)));
    }

    // ── Tools ─────────────────────────────────────────────────────────────────

    public EsiExplorerViewModel ExplorerVm => Screen(() => Make<EsiExplorerViewModel>());
    public ErrorLogViewModel ErrorLogVm => Screen(() => Make<ErrorLogViewModel>());

    public AgentUsageViewModel AgentUsageVm => Screen(() =>
    {
        var vm = Make<AgentUsageViewModel>();
        // A model a paid service has added gets a rate row of its own when the tool is opened.
        vm.SyncListedRates = ct => _agent.Telemetry is { } telemetry
            ? EveConsole.Agent.ListedRates.SyncAsync(_agent.Settings, telemetry, ct)
            : Task.FromResult(0);
        return vm;
    });

    public GameLogViewerViewModel GameLogViewerVm => Screen(() => Make<GameLogViewerViewModel>());
    public ChatLogViewerViewModel ChatLogViewerVm => Screen(() => Make<ChatLogViewerViewModel>());
    public AssetBrowserViewModel AssetBrowserVm => Screen(() => Make<AssetBrowserViewModel>());
    public IndustryBrowserViewModel IndustryBrowserVm => Screen(() => Make<IndustryBrowserViewModel>());

    public CharacterViewerViewModel CharacterViewerVm => Screen(() =>
    {
        var vm = Make<CharacterViewerViewModel>(CharacterVm.Characters);
        vm.NavigateToItemAction = OpenInItemBrowser;
        return vm;
    });

    public ItemBrowserViewModel ItemBrowserVm => Screen(() => Make<ItemBrowserViewModel>());
    public NetWorthViewModel NetWorthVm => Screen(() => Make<NetWorthViewModel>());
    public IncomeExpenseViewModel IncomeExpenseVm => Screen(() => Make<IncomeExpenseViewModel>());
    public IncomeExpenseToolViewModel IncomeExpenseToolVm => Screen(() => Make<IncomeExpenseToolViewModel>());
    public TradeOpportunitiesViewModel TradeOpportunitiesVm => Screen(() => Make<TradeOpportunitiesViewModel>());
    public IndustryOpportunitiesViewModel IndustryOpportunitiesVm => Screen(() => Make<IndustryOpportunitiesViewModel>());

    public IndyParksViewModel IndyParksVm => Screen(() =>
    {
        var vm = Make<IndyParksViewModel>();
        // Compare is a tab of it: one record of cost indices for both, and for the System Index tool.
        vm.Compare = Make<ParkComparisonViewModel>();
        return vm;
    });

    public SystemIndexViewModel SystemIndexVm => Screen(() => Make<SystemIndexViewModel>());

    public ProductionCalculatorViewModel ProductionCalcVm => Screen(() =>
    {
        var vm = Make<ProductionCalculatorViewModel>();
        vm.NavigateToItemAction = OpenInItemBrowser;
        return vm;
    });

    public FittingViewModel FittingVm => Screen(() => Make<FittingViewModel>(CharacterVm.Characters));
    public PriceOverrideViewModel PriceOverrideVm => Screen(() => Make<PriceOverrideViewModel>());
    public StructureBrowserViewModel StructureBrowserVm => Screen(() => Make<StructureBrowserViewModel>());

    public PlanetaryIndustryViewModel PlanetaryIndustryVm => Screen(() =>
    {
        var vm = Make<PlanetaryIndustryViewModel>();
        // Refresh reads the colonies from ESI on the poll's next pass, and the tool shows what
        // that brings as soon as the layouts are in.
        vm.AskEsi = () =>
        {
            _pollingService.ResetCallTime("char.planets");
            _pollingService.ResetCallTime("char.planets.layouts");
        };
        return vm;
    });

    public MapToolViewModel MapVm => Screen(() => NewMap(JumpPlannerVm));

    /// <summary>The Intel tool: live intel by system, the feed, and pastes.</summary>
    public IntelViewModel IntelVm => Screen(() => WireIntel(Make<IntelViewModel>(CharacterVm.Characters)));

    public AlarmsViewModel AlarmsVm => Screen(() => Make<AlarmsViewModel>());
    public SchedulerViewModel SchedulerVm => Screen(() => Make<SchedulerViewModel>());
    public JumpPlannerViewModel JumpPlannerVm => Screen(() => Make<JumpPlannerViewModel>());
    public WalletViewModel WalletVm => Screen(() => Make<WalletViewModel>());
    public ContractsViewModel ContractsVm => Screen(() => Make<ContractsViewModel>());
    public NotificationsViewModel NotificationsVm => Screen(() => Make<NotificationsViewModel>());
    public MarketViewerViewModel MarketViewerVm => Screen(() => Make<MarketViewerViewModel>());
    public SalesTrackerViewModel SalesTrackerVm => Screen(() => Make<SalesTrackerViewModel>());

    public SaleListingViewModel SaleListingBuildVm => Screen(() =>
    {
        var vm = Make<SaleListingViewModel>(SaleCostBasis.BuildCost);
        vm.OpenSalesTracker = () => OpenTool("sales_tracker");
        OverviewVm.SaleListingBuild = vm;   // whose period it follows, whether a section shows it or not
        return vm;
    });

    public SaleListingViewModel SaleListingMarketVm => Screen(() =>
    {
        var vm = Make<SaleListingViewModel>(SaleCostBasis.MarketValue);
        vm.OpenSalesTracker = () => OpenTool("sales_tracker");
        OverviewVm.SaleListingMarket = vm;   // whose period it follows, whether a section shows it or not
        return vm;
    });

    public OrderTrackerViewModel OrderTrackerVm => Screen(() => Make<OrderTrackerViewModel>());
    public MarketOrdersViewModel MarketOrdersVm => Screen(() => Make<MarketOrdersViewModel>());
    public SkillPlansViewModel SkillPlansVm => Screen(() => Make<SkillPlansViewModel>());
    public StandingBuyOrdersViewModel StandingBuyOrdersVm => Screen(() => Make<StandingBuyOrdersViewModel>());
    public WorklistViewModel WorklistVm => Screen(NewWorklist);

    public LpMarketValuesViewModel LpMarketValuesVm => Screen(() =>
    {
        var vm = Make<LpMarketValuesViewModel>();
        vm.NavigateToItemAction = OpenInItemBrowser;
        return vm;
    });

    public ItemValuationViewModel ItemValuationVm => Screen(() =>
    {
        var vm = Make<ItemValuationViewModel>();
        vm.NavigateToItemAction = OpenInItemBrowser;
        return vm;
    });

    public PlayerEntitiesViewModel PlayerEntitiesVm => Screen(() =>
    {
        var vm = Make<PlayerEntitiesViewModel>();
        vm.NavigateToSystem = ShowSystemOnMap;
        vm.NavigateToNpc = (kind, id) =>
        {
            OpenTool("npc_entities");
            NpcEntitiesVm.Open(kind, id);
        };
        return vm;
    });

    public NpcEntitiesViewModel NpcEntitiesVm => Screen(() =>
    {
        var vm = Make<NpcEntitiesViewModel>();
        vm.NavigateToSystem = ShowSystemOnMap;
        vm.NavigateToItem   = OpenInItemBrowser;
        return vm;
    });

    public MarketLevelViewModel MarketLevelVm => Screen(() => Make<MarketLevelViewModel>(CharacterVm.Characters));
    public InvLevelViewModel InvLevelVm => Screen(() => Make<InvLevelViewModel>(CharacterVm.Characters));
    public SalePostingViewModel SalePostingVm => Screen(() => Make<SalePostingViewModel>());
    public StoresViewModel StoresVm => Screen(() => Make<StoresViewModel>());

    public CorpActivityViewModel CorpActivityVm => Screen(() =>
    {
        var vm = Make<CorpActivityViewModel>(CharacterVm.Corporations);
        vm.RequestOpenKillmail = killMailId =>
        {
            OpenTool("killmails");
            KillmailBrowserVm.SelectById(killMailId);
        };
        return vm;
    });

    public CorpStructuresViewModel CorpStructuresVm => Screen(() => Make<CorpStructuresViewModel>(CharacterVm.Corporations));
    public MercenaryDensViewModel MercenaryDensVm => Screen(() => Make<MercenaryDensViewModel>());

    public CommunityViewModel CommunityVm => Screen(() => Make<CommunityViewModel>());
    public ArticlesViewModel ArticlesVm => Screen(() => Make<ArticlesViewModel>());
    public WebPageViewModel WebPageVm => Screen(WebPageViewModel.FromLast);

    public ClientLayoutsViewModel ClientLayoutsVm => Screen(() =>
    {
        Func<IReadOnlyList<MumbleServerChoice>> mumbleServers =
            () => [.. MumbleService.Sessions.Select(s => new MumbleServerChoice(s.Server.Id, s.Server.Name.Length > 0 ? s.Server.Name : s.Server.Host))];
        Func<IReadOnlyList<ToolChoice>> toolChoices = () => [.. ContainerToolChoices.Select(i => new ToolChoice(i.ToolId, i.Title))];
        Func<IReadOnlyList<PanelRoomChoice>> groupRooms = () => [.. GroupChatVm.PanelRooms().Select(r => new PanelRoomChoice(r.Id, r.Name))];
        return Make<ClientLayoutsViewModel>(mumbleServers, toolChoices, groupRooms);
    });

    public KillmailBrowserViewModel KillmailBrowserVm => Screen(() =>
    {
        var vm = Make<KillmailBrowserViewModel>(CharacterVm.Characters);
        vm.NavigateToItemAction = OpenInItemBrowser;
        vm.NavigateToSystemAction = ShowSystemOnMap;
        return vm;
    });

    public BattleReportViewModel BattleReportVm => Screen(NewBattleReport);

    // ── Tabs of the Settings window ───────────────────────────────────────────

    public MarketSettingsViewModel MarketVm => Screen(() => Make<MarketSettingsViewModel>(CharacterVm.Characters));
    public ReprocessingSettingsViewModel ReprocessingVm => Screen(() => Make<ReprocessingSettingsViewModel>());
    public TimerSettingsViewModel TimerVm => Screen(() => Make<TimerSettingsViewModel>());
    public PriceHistorySettingsViewModel PriceHistorySettingsVm => Screen(() => Make<PriceHistorySettingsViewModel>());
    public PollingSettingsViewModel PollingSettingsVm => Screen(() => Make<PollingSettingsViewModel>());
    public CorpTop10SettingsViewModel CorpTop10SettingsVm => Screen(() => Make<CorpTop10SettingsViewModel>());
    public SlackSettingsViewModel SlackSettingsVm => Screen(() => Make<SlackSettingsViewModel>());
    public McpSettingsViewModel McpSettingsVm => Screen(() => Make<McpSettingsViewModel>());
    public CompanionSettingsViewModel CompanionSettingsVm => Screen(() => Make<CompanionSettingsViewModel>());
    public OnlineServicesSettingsViewModel OnlineServicesSettingsVm => Screen(() => Make<OnlineServicesSettingsViewModel>());
    public ConnectorSettingsViewModel ConnectorSettingsVm => Screen(() => Make<ConnectorSettingsViewModel>());
    public DiscordSettingsViewModel DiscordSettingsVm => Screen(() => Make<DiscordSettingsViewModel>());
    public NtfySettingsViewModel NtfySettingsVm => Screen(() => Make<NtfySettingsViewModel>());
    public GameLogSettingsViewModel GameLogSettingsVm => Screen(() => Make<GameLogSettingsViewModel>());
    public ChatLogSettingsViewModel ChatLogSettingsVm => Screen(() => Make<ChatLogSettingsViewModel>());
    public ZkillboardSettingsViewModel ZkbSettingsVm => Screen(() => Make<ZkillboardSettingsViewModel>());
    public IntelSettingsViewModel IntelSettingsVm => Screen(() => Make<IntelSettingsViewModel>());
    public MapStatsSettingsViewModel MapStatsSettingsVm => Screen(() => Make<MapStatsSettingsViewModel>());
    public OtherSettingsViewModel OtherSettingsVm => Screen(() => Make<OtherSettingsViewModel>());
    public DataRetentionSettingsViewModel DataRetentionVm => Screen(() => Make<DataRetentionSettingsViewModel>());

    // ── What they are given ───────────────────────────────────────────────────

    private void OpenInItemBrowser(int typeId)
    {
        OpenTool("items");
        _ = ItemBrowserVm.NavigateToItemCommand.Execute(typeId).Subscribe();
    }

    private void ShowSystemOnMap(int systemId)
    {
        OpenTool("universe");
        MapVm.OpenSystem(systemId);
    }

    /// <summary>A map tool. Each of its system tabs gets a page of its own; the jump planner is a tab of it too.</summary>
    private MapToolViewModel NewMap(JumpPlannerViewModel jumpPlanner)
    {
        Func<SystemPageViewModel> newSystemPage = () =>
        {
            var page = Make<SystemPageViewModel>();
            page.NavigateToItemAction = OpenInItemBrowser;
            return page;
        };
        return Make<MapToolViewModel>(newSystemPage, jumpPlanner);
    }

    private BattleReportViewModel NewBattleReport()
    {
        Func<IReadOnlyList<long>, Task<Dictionary<long, string>>> nameLookup = ids => _corpActivity.ResolveNamesAsync(ids);
        return Make<BattleReportViewModel>(nameLookup);
    }

    /// <summary>
    /// What the Intel tool is given to reach beyond itself: Settings (the kill-feed warning's link), the
    /// map, and who parses intel. A copy inherits the same.
    /// </summary>
    private IntelViewModel WireIntel(IntelViewModel intel)
    {
        intel.OpenSettingsTab = tab => OpenSettingsTab?.Invoke(tab);
        intel.ShowOnMap = ShowOnUniverseMap;
        intel.WorkerLine = () => WorkerState switch
        {
            WorkerOwnership.Mine  => IntelText.WorkerHere,
            WorkerOwnership.Other => string.Format(System.Globalization.CultureInfo.CurrentCulture, IntelText.WorkerOn, WorkerOwner),
            WorkerOwnership.None  => IntelText.WorkerNone,
            _                     => "",
        };
        return intel;
    }
}
