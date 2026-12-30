using EveConsole.Agent;
using EveConsole.Alarms;
using EveConsole.Api;
using EveConsole.Auth;
using EveConsole.Data;
using EveConsole.Companion;
using EveConsole.Mcp;
using EveConsole.Models;
using EveConsole.Monitoring;
using EveConsole.Services;
using EveConsole.Services.Online;
using EveConsole.Services.Polling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EveConsole.Hosting;

/// <summary>
/// Everything the app is made of that has no screen: the same for a worker and for the desktop app, which adds its
/// windows and view models on top (see <c>App.AddScreens</c>).
/// </summary>
public static class ServiceRegistration
{
    public static IServiceCollection AddEveConsole(this IServiceCollection services)
    {
        ReactiveStart.Ensure();   // some of the services below are ReactiveUI's, with or without a window
        AddDatabase(services);
        services.AddSingleton<DatabaseStartup>();
        services.AddSingleton<SignalRouter>();
        services.AddSingleton<ServiceWiring>();
        services.AddSingleton<EsiTokenStore>();

        // Named HTTP client for the ESI API (used by singleton EsiClient)
        services.AddHttpClient("esi", client =>
        {
            client.BaseAddress = new Uri("https://esi.evetech.net/latest/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");

            // Pins the ESI schema version. Without it the API answers as of its own default
            // date and newer fields are simply absent from the payload — achievement_score
            // on /characters/{id}/ is the case that surfaced this. Raise it deliberately
            // when adopting a newer field, having checked nothing else in that release
            // changes shape underneath us.
            client.DefaultRequestHeaders.Add("X-Compatibility-Date", "2026-08-01");
        })
        // Every response into the shared record of ESI's limits, and background calls held back
        // by its governor as they run low — see EsiBudget.
        .AddHttpMessageHandler(() => new EsiBudgetHandler());

        // Separate client for the public /status/ check. Kept apart from "esi" on purpose:
        // it is the one call that must still run while everything else is paused for
        // downtime, and it needs a short timeout so a hung request cannot stall detection.
        services.AddHttpClient("esi-public", client =>
        {
            client.BaseAddress = new Uri("https://esi.evetech.net/latest/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
            client.Timeout = TimeSpan.FromSeconds(15);
        })
        // Recorded, never governed: this is how downtime is noticed, whatever the budget says.
        .AddHttpMessageHandler(() => new EsiBudgetHandler(governed: false));

        // Named HTTP client for Fuzzwork market aggregates
        services.AddHttpClient("fuzzwork", client =>
        {
            client.BaseAddress = new Uri("https://market.fuzzwork.co.uk/aggregates/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        });

        // Named HTTP client for the Slack Web API (posts as the user via their xoxp- token)
        services.AddHttpClient("slack", client =>
        {
            client.BaseAddress = new Uri("https://slack.com/api/");
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        });

        // Named HTTP client for the online services on eveconsole.com. A timeout of its own: an
        // image upload is a few megabytes at most, and a scheduled post should not hang on one.
        services.AddHttpClient(OnlineServices.ClientName, client =>
        {
            client.BaseAddress = new Uri("https://api.eveconsole.com/");
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        });

        // The same for a server the user added: no BaseAddress, since each has its own.
        // ⚠️ Redirects are not followed, for the reason the connector's are not. Nor is an answer read
        // without end: the server is somebody else's, and the longest list is a small part of this.
        services.AddHttpClient(OnlineServices.ServerClientName, client =>
        {
            client.MaxResponseContentBufferSize = 32 * 1024 * 1024;
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        }).ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false });

        // Named HTTP client for the connector the user runs. No BaseAddress: the address is a setting,
        // and every call is made absolute from it. A timeout of its own, so a connector that has hung
        // fails the refresh rather than holding it.
        //
        // ⚠️ Redirects are not followed. A 307 would post a sign-in's poll secret again to wherever it pointed,
        // and any redirect could take the key to a host it was never issued by, or to plain http on a network
        // after the address was checked. A connector that has moved is typed in again.
        services.AddHttpClient(EveConsole.Services.Connector.ConnectorService.ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (EVE Online companion app)");
        }).ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false });

        // Named HTTP client for Discord channel webhooks. No BaseAddress: every webhook is its own
        // absolute URL, and no Authorization header — the link is the whole credential. A timeout
        // of its own, since a chart upload is a request somebody is sitting in front of.
        services.AddHttpClient("discord", client =>
        {
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (https://github.com/kernoeve/EveConsole)");
            client.Timeout = TimeSpan.FromSeconds(30);
        });

        // Named HTTP client for ntfy. No BaseAddress: a topic names its own server. ⚠️ Redirects are not followed: the
        // access token would go along to wherever the server points.
        services.AddHttpClient(NtfyService.HttpClientName, client =>
        {
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (https://github.com/kernoeve/EveConsole)");
            client.Timeout = TimeSpan.FromSeconds(30);
        }).ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false });

        // Named HTTP client for zKillboard (zkillboard.com + r2z2.zkillboard.com). No
        // BaseAddress — the API and history/firehose endpoints live on different hosts,
        // so callers use absolute URLs. Automatic gzip decompression since daily dumps
        // and killmail bodies benefit from it; zKillboard's own etiquette asks for a
        // User-Agent identifying the app/maintainer.
        services.AddHttpClient("zkillboard", client =>
        {
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (https://github.com/kernoeve/EveConsole)");
            client.Timeout = TimeSpan.FromSeconds(30);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        });

        // ⚠️ The entity viewer's pages, on a client of their own for the timeout. A page
        // zKillboard has not served lately is built on request: measured on a large alliance,
        // page 1 answered in 0.14s and page 10 in 36.7s — past the 30s above, which cut it off
        // and read as the list simply ending.
        services.AddHttpClient("zkillboard-pages", client =>
        {
            client.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (https://github.com/kernoeve/EveConsole)");
            client.Timeout = TimeSpan.FromMinutes(2);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        });

        // Services — EsiClient is singleton so it can hold per-character token state
        services.AddSingleton<EsiClient>();
        services.AddSingleton<EsiAuthService>();
        services.AddSingleton<SdeImportService>();
        services.AddSingleton<HoboImportService>();
        services.AddSingleton<SdeAutoUpdateService>();
        services.AddSingleton<ApiActivityLog>();
        services.AddSingleton<AppErrorLogger>();

        // A store's web site: the catalogue it is pushed and the loop that pushes it.
        services.AddSingleton<EveConsole.Services.WebStore.StoreCatalogueBuilder>();
        services.AddSingleton<EveConsole.Services.WebStore.WebStoreSyncService>();
        services.AddSingleton<EveConsole.Services.WebStore.CloudflareDeployService>();

        services.AddSingleton<StructureSyncService>();
        services.AddSingleton<IndyStructureLinkService>();
        services.AddSingleton<IndyBulkAddService>();
        services.AddSingleton<EveRefStructureService>();
        services.AddSingleton<FittingOptionService>();
        services.AddSingleton<TimerSettingsService>();
        services.AddSingleton<AppPreferencesService>();
        services.AddSingleton<SlackAuthService>();
        services.AddSingleton<SlackService>();
        services.AddSingleton<OnlineSignInService>();
        services.AddSingleton<OnlineServices>();
        services.AddSingleton<CommunityService>();
        services.AddSingleton<OnlineServers>();
        services.AddSingleton<ServerSetup>();
        services.AddSingleton<GroupDirectory>();
        services.AddSingleton<SubjectNames>();
        services.AddSingleton<SharedFits>();
        services.AddSingleton<OnlinePresence>();
        services.AddSingleton<EveChatService>();
        services.AddSingleton<DiscordService>();
        services.AddSingleton<SellingCosts>();
        services.AddSingleton<IndustryOpportunitiesService>();
        // Indy Parks Compare and the System Index tool, on screen and in scheduled posts.
        services.AddSingleton<CostIndexHistoryService>();
        services.AddSingleton<ParkComparisonService>();
        services.AddSingleton<ScheduledBlockRenderer>();
        services.AddSingleton<SchedulerService>();
        services.AddSingleton<DatabaseBackupService>();

        // Decides whether this process does background work at all. Registered beside the
        // services it gates, though nothing resolves it until startup wires the lease events.
        services.AddSingleton<WorkerLease>();
        services.AddSingleton<EveConsole.Services.ClientLayouts.ClientLayoutStore>();
        services.AddSingleton<EveConsole.Services.ClientLayouts.ClientLayoutService>();
        // Planetary Industry: tax defaults and per-planet rates, and the one door the PI tool,
        // its alerts and its worklist tasks read colonies through.
        services.AddSingleton<EveConsole.Services.Pi.PiTaxService>();
        services.AddSingleton<EveConsole.Services.Pi.PiSettings>();
        services.AddSingleton<EveConsole.Services.Pi.PiService>();
        services.AddSingleton<EveConsole.Services.Pi.PiVisitService>();
        services.AddSingleton<EveConsole.Services.Pi.PiPlanetFinderService>();
        services.AddSingleton<EveConsole.Services.Pi.PiTemplateLibrary>();
        services.AddSingleton<EveConsole.Services.Pi.PiPlannerService>();
        services.AddSingleton<PollingState>();
        services.AddSingleton<StructureLookup>();
        services.AddSingleton<SkillsFeed>();
        services.AddSingleton<WalletFeed>();
        services.AddSingleton<IndustryFeed>();
        services.AddSingleton<MarketOrdersFeed>();
        services.AddSingleton<AssetsFeed>();
        services.AddSingleton<ContractsFeed>();
        services.AddSingleton<ClonesFeed>();
        services.AddSingleton<SessionFeed>();
        services.AddSingleton<MercenaryFeed>();
        services.AddSingleton<MiningFeed>();
        services.AddSingleton<MessagesFeed>();
        services.AddSingleton<ContactsFeed>();
        services.AddSingleton<KillMailsFeed>();
        services.AddSingleton<PlanetsFeed>();
        services.AddSingleton<CharacterRecordFeed>();
        services.AddSingleton<CorporationFeed>();
        services.AddSingleton<CorpStructuresFeed>();
        services.AddSingleton<CorpProjectsFeed>();
        services.AddSingleton<EsiEndpoints>();
        services.AddSingleton<EsiPollingService>();
        services.AddSingleton<NetWorthService>();
        services.AddSingleton<TypePriceHistoryService>();
        services.AddSingleton<MarketPricingService>();
        services.AddSingleton<MarketHistoryService>();
        services.AddSingleton<ContractsService>();
        services.AddSingleton<LpStoreService>();
        services.AddSingleton<LpValueService>();
        services.AddSingleton<BuildCostService>();
        services.AddSingleton<ReprocessingYields>();
        services.AddSingleton<ReprocessingValueService>();
        services.AddSingleton<ProductionCalculatorService>();
        services.AddSingleton<ProductionPlanner>();
        services.AddSingleton<ProductionPlanStore>();
        services.AddSingleton<Services.Skills.SkillService>();
        services.AddSingleton<Services.Skills.SkillPlanStore>();
        // ⚠️ Telemetry is set here rather than after startup because AgentService.Initialize is
        // what builds the tool list, and the decorator can only wrap tools that do not exist yet.
        // A telemetry service attached later would measure token usage and no tool calls at all.
        services.AddSingleton<AgentTelemetryService>();

        // ⚠️ Built once from the entity model, not per question: reflecting over 200 entity types
        // is not free, and the model cannot change while the app is running.
        services.AddSingleton<AgentSchema>(sp => AgentSchema.Build(sp));

        services.AddSingleton<McpSettings>();
        services.AddSingleton<McpCallLog>();
        services.AddSingleton<McpTools>();
        services.AddSingleton<McpServerService>();

        // The phone app's: the key phones know this EVE Console by, the phones let in, and the server they ask.
        services.AddSingleton<CompanionIdentity>();
        services.AddSingleton<CompanionDevices>();
        services.AddSingleton<CompanionSettings>();
        services.AddSingleton<CompanionFeed>();
        services.AddSingleton<CompanionAlerts>();
        services.AddSingleton<CompanionNews>();
        services.AddSingleton<CompanionCompare>();
        services.AddSingleton<CompanionAway>();
        services.AddSingleton<CompanionRelay>();
        // In the order of the phone's menu: the first three are at the bottom of its screen, and the rest are grouped as the PC's own.
        services.AddSingleton<ICompanionScreen, AlarmsScreen>();
        services.AddSingleton<ICompanionScreen, WorklistScreen>();
        services.AddSingleton<ICompanionScreen, JobsScreen>();
        services.AddSingleton<ICompanionScreen, CharactersScreen>();
        services.AddSingleton<ICompanionScreen, SkillPlansScreen>();
        services.AddSingleton<ICompanionScreen, ChatScreen>();
        services.AddSingleton<ICompanionScreen, AgentScreen>();
        services.AddSingleton<ICompanionScreen, MailScreen>();
        services.AddSingleton<ICompanionScreen, NotificationsScreen>();
        services.AddSingleton<ICompanionScreen, AssetsScreen>();
        services.AddSingleton<ICompanionScreen, ItemsScreen>();
        services.AddSingleton<ICompanionScreen, LevelsScreen>();
        services.AddSingleton<ICompanionScreen, OrdersScreen>();
        services.AddSingleton<ICompanionScreen, SalesScreen>();
        services.AddSingleton<ICompanionScreen, StandingOrdersScreen>();
        services.AddSingleton<ICompanionScreen, OrderTrackerScreen>();
        services.AddSingleton<ICompanionScreen, ContractsScreen>();
        services.AddSingleton<ICompanionScreen, TradeScreen>();
        services.AddSingleton<ICompanionScreen, MarketLevelsScreen>();
        services.AddSingleton<ICompanionScreen, StoresScreen>();
        services.AddSingleton<ICompanionScreen, LpValuesScreen>();
        services.AddSingleton<ICompanionScreen, WalletScreen>();
        services.AddSingleton<ICompanionScreen, NetWorthScreen>();
        services.AddSingleton<ICompanionScreen, IncomeScreen>();
        services.AddSingleton<ICompanionScreen, ProductionScreen>();
        services.AddSingleton<ICompanionScreen, PlanetsScreen>();
        services.AddSingleton<ICompanionScreen, IndustryOppsScreen>();
        services.AddSingleton<ICompanionScreen, SystemIndexScreen>();
        services.AddSingleton<ICompanionScreen, MapScreen>();
        services.AddSingleton<ICompanionScreen, IntelScreen>();
        services.AddSingleton<ICompanionScreen, FittingsScreen>();
        services.AddSingleton<ICompanionScreen, CorpActivityScreen>();
        services.AddSingleton<ICompanionScreen, StructuresScreen>();
        services.AddSingleton<ICompanionScreen, DensScreen>();
        services.AddSingleton<ICompanionScreen, KillmailsScreen>();
        services.AddSingleton<ICompanionScreen, BattlesScreen>();
        services.AddSingleton<ICompanionScreen, PeopleScreen>();
        services.AddSingleton<LookUpConversation>();
        services.AddSingleton<CompanionServer>();

        services.AddSingleton<AgentService>(sp =>
        {
            // ⚠️ The schema is optional and its failure must not be fatal. It is built by
            // reflecting over the model during container construction, and this runs on the
            // startup path — an exception here would stop the whole application from opening over
            // a feature that only makes the assistant better at finding tables. Without it the
            // agent keeps every tool it had before; it simply cannot discover new ones.
            AgentSchema? schema = null;
            try   { schema = sp.GetRequiredService<AgentSchema>(); }
            catch (Exception ex)
            {
                sp.GetRequiredService<AppErrorLogger>()
                  .Log("AgentSchema", "Build", ex);
            }

            var agent = new AgentService
            {
                Telemetry   = sp.GetRequiredService<AgentTelemetryService>(),
                Schema      = schema,
                Preferences = sp.GetRequiredService<AppPreferencesService>(),
            };
            // The watcher that brings a role back to its own model reports what it did not expect.
            agent.Roles.Errors = sp.GetRequiredService<AppErrorLogger>();
            return agent;
        });
        // Speech in and out are billable too, and on their own units — characters for a voice,
        // audio seconds for a transcriber — so they record into the same ledger as the LLM.
        services.AddSingleton<TtsService>(sp => new TtsService
        {
            Telemetry = sp.GetRequiredService<AgentTelemetryService>(),
            Errors    = sp.GetRequiredService<AppErrorLogger>(),
        });
        services.AddSingleton<SpeechInputService>(sp => new SpeechInputService
        {
            Telemetry = sp.GetRequiredService<AgentTelemetryService>(),
            Errors    = sp.GetRequiredService<AppErrorLogger>(),
        });
        services.AddSingleton<GlobalHotkeyService>();
        services.AddSingleton<KillMailService>();
        services.AddSingleton<EveMailService>();
        services.AddSingleton<NewsService>();
        services.AddSingleton<MarketLevelService>();
        services.AddSingleton<InvLevelService>();
        services.AddSingleton<SalePostingService>();
        services.AddSingleton<BatchAddService>();
        services.AddSingleton<CorpActivityService>();
        services.AddSingleton<CharacterSummaryService>();
        services.AddSingleton<KillmailBrowserService>();
        services.AddSingleton<EveConsole.Services.Battle.BattleReportService>();
        services.AddSingleton<CorpTop10ExcludeService>();
        services.AddSingleton<CorpReportTitles>();
        services.AddSingleton<MarketCompetitionService>();
        services.AddSingleton<MarketOrdersService>();
        services.AddSingleton<StandingBuyOrderService>();

        // Worklist. Generators register as IWorklistGenerator so WorklistService picks up new
        // ones without being edited — the list of sources is the DI registrations.
        services.AddSingleton<EveConsole.Services.Worklist.WorklistMarketAltService>();
        services.AddSingleton<EveConsole.Services.Worklist.WorklistSettings>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.StandingBuyOrderGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.InventoryLevelGenerator>();
        // Customer orders no longer raise their own purchases. They and the inventory targets are
        // additive demand on one pool of stock, and each netting that stock against its own
        // shortfall meant neither ever asked for the real figure — so both feed
        // MaterialPurchaseGenerator instead.
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.MaterialPurchaseGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.WorklistCorpAltService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryAssignmentService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryBlueprintService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryTimeService>();
        services.AddSingleton<EveConsole.Services.Worklist.IndustryDemandService>();
        services.AddSingleton<StoreNeedService>();
        services.AddSingleton<AssetActivity>();
        services.AddSingleton<EveConsole.Services.Worklist.MaterialSubstitutionService>();
        services.AddSingleton<EveConsole.Services.Worklist.OutbidOrderService>();
        services.AddSingleton<EveConsole.Services.Worklist.JumpDistanceService>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.LogisticsGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.StandingProjectGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.IndustryJobGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.CompletedJobsGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.SkillQueueGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.AssetSafetyGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.TransferGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.PiGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.RefiningGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.StructureTaskGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.InventionService>();
        services.AddSingleton<EveConsole.Services.Worklist.IWorklistGenerator,
                              EveConsole.Services.Worklist.InventionGenerator>();
        services.AddSingleton<EveConsole.Services.Worklist.WorklistService>();
        services.AddSingleton<EveConsole.Services.Worklist.WorklistRules>();
        services.AddSingleton<EveConsole.Services.Worklist.HaulOptions>();
        services.AddSingleton<EveConsole.Services.Worklist.FinalProductsService>();
        services.AddSingleton<IndyFacilityCheckService>();

        // Game log import — reads EVE's own logs into GameLogEvents for tools to
        // query. Read-only; nothing is ever written back to an EVE-owned file.
        services.AddSingleton<MonitoringSettings>();
        services.AddSingleton<GameLogImportService>();
        // Chat import is off by default and additionally gated on a per-channel
        // allowlist — it stores other people's messages.
        services.AddSingleton<ChatLogImportService>();
        services.AddSingleton<IntelService>();
        // Where each pilot was last seen, from the kills every importer stores, and its one-time seed.
        services.AddSingleton<EveConsole.Services.Intel.IntelLastSeenFeed>();

        // The read side of intel: one snapshot per process, read from the shared database while
        // anything shows intel, and the standings and distances every view projects it through.
        // The bridge list is one instance for the map and the distances alike, so a bridge added on
        // the map reaches travel distances at once.
        services.AddSingleton<EveConsole.Services.Intel.IntelSettings>();
        services.AddSingleton<EveConsole.Services.Intel.IntelStandingService>();
        services.AddSingleton(sp => new JumpBridgeService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<EsiClient>().GetSovSystemsAsync,
            sp.GetRequiredService<CorpActivityService>()));
        services.AddSingleton(sp => new EveConsole.Services.Intel.IntelDistanceService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<SystemGraph>(),
            sp.GetRequiredService<EveScoutService>(),
            sp.GetRequiredService<JumpBridgeService>(),
            sp.GetRequiredService<AppErrorLogger>()));
        services.AddSingleton(sp => new EveConsole.Services.Intel.IntelSnapshotService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelStandingService>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelDistanceService>(),
            sp.GetRequiredService<IntelService>(),
            sp.GetRequiredService<CorpActivityService>(),
            sp.GetRequiredService<AppPreferencesService>(),
            sp.GetRequiredService<AppErrorLogger>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelWatchList>()));
        // The intel watch list: pilots, corporations, alliances, hulls and groups always alerted for, or ignored.
        services.AddSingleton<EveConsole.Services.Intel.IntelWatchList>();
        // A pasted Local or d-scan, stored by the PC where it was pasted. Names through the parser's own
        // resolver (the name cache, then ESI), and every PC told when it is written.
        services.AddSingleton(sp =>
        {
            var intel = sp.GetRequiredService<IntelService>();
            var names = sp.GetRequiredService<CorpActivityService>();
            return new EveConsole.Services.Intel.IntelPasteService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                intel.ResolveCharactersAsync,
                intel.FetchAffiliationsAsync,
                async (ids, ct) => await names.ResolveNamesAsync(ids, ct),
                sp.GetRequiredService<ClientSignals>(),
                sp.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>(),
                sp.GetRequiredService<AppErrorLogger>());
        });
        // The map's long-standing reader, now an adapter over the snapshot.
        services.AddSingleton(sp => new LiveIntelService(
            sp.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>(),
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<AppErrorLogger>()));

        // zKillboard integration — optional supplement to the ESI-based kill pull (see
        // ZkillboardPollingService/ZkillboardFirehoseService for why the "Mine + Corp"
        // and "All kills" scopes each use a different live mechanism). Off by default.
        services.AddSingleton<ZkillboardSettings>();
        services.AddSingleton<ZkillboardApiClient>();
        services.AddSingleton<ZkillboardKillImportService>();
        services.AddSingleton<ZkillboardPollingService>();
        services.AddSingleton<ZkillboardFirehoseService>();
        services.AddSingleton<ZkillboardBackfillService>();
        services.AddSingleton<ZkillboardPostService>();

        // Map statistics for the Universe tool. ESI serves only the current hour for these
        // endpoints, so the EVE Ref archive is the backbone and the poller only keeps the
        // newest bucket fresh — see MapStatsPollingService.
        services.AddHttpClient("everef", c =>
        {
            c.BaseAddress = new Uri(EveRefArchiveClient.BaseUrl);
            c.DefaultRequestHeaders.Add("User-Agent", "EveConsole/1.0 (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(60);
        });
        // The store web sites the owner hosts. Not ESI: its own client, so an ESI gate or a
        // slow poll cannot hold up a buyer's confirmation.
        services.AddHttpClient("webstore", c =>
        {
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(60);
        });
        // Cloudflare's API and the site's releases on GitHub, for the store's Deploy and Check
        // buttons. The token rides in each Cloudflare request's own header, never on the client.
        services.AddHttpClient("cloudflare", c =>
        {
            c.BaseAddress = new Uri("https://api.cloudflare.com/client/v4/");
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(120);
        });
        services.AddHttpClient("github", c =>
        {
            c.BaseAddress = new Uri("https://api.github.com/");
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
            c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            c.Timeout = TimeSpan.FromSeconds(120);
        });


        services.AddSingleton<MapStatsSettings>();
        services.AddSingleton<EveRefArchiveClient>();
        services.AddSingleton<MapStatsService>();
        services.AddSingleton<MapStatsBackfillService>();
        services.AddSingleton<MapStatsPollingService>();
        services.AddSingleton<EveScoutService>();
        services.AddSingleton(sp => new LinkedCharacterStore(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), sp.GetRequiredService<AppErrorLogger>()));
        services.AddSingleton(sp => new EveConsole.Services.Connector.ConnectorService(
            sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<LinkedCharacterStore>(), sp.GetRequiredService<AppErrorLogger>()));
        services.AddSingleton<SovCampaignService>();
        services.AddSingleton<RaidableSkyhookService>();
        services.AddHttpClient("eve-scout", c =>
        {
            c.BaseAddress = new Uri(EveScoutService.BaseUrl);
            c.DefaultRequestHeaders.Add("User-Agent", $"EveConsole/{AppVersion.Number} (+https://github.com/kernoeve/EveConsole)");
            c.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddSingleton<SystemViewService>();

        // Alarms. Nothing is defined out of the box — every alarm is one the user (or the agent
        // on their behalf) creates. See AlarmService for why firing is keyed on match identity
        // rather than on a condition merely being true.
        // Jump planning. Holds the reachable-system list once loaded, so it is a singleton.
        services.AddSingleton<JumpPlannerService>();

        services.AddSingleton<AlarmSoundService>();
        services.AddSingleton<SystemGraph>();
        // The intel check reads the shared intel snapshot and measures threat distances.
        services.AddSingleton(sp => AlarmConditionRegistry.CreateDefault(
            sp.GetRequiredService<SystemGraph>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelSnapshotService>(),
            sp.GetRequiredService<EveConsole.Services.Intel.IntelDistanceService>()));
        services.AddSingleton<AlarmMuteState>();
        services.AddSingleton<EveConsole.Services.Jabber.JabberService>();
        services.AddSingleton<EveConsole.Services.Jabber.EmoteService>();
        services.AddSingleton<AvatarService>();
        services.AddSingleton<EveConsole.Services.Mumble.MumbleService>();
        services.AddSingleton<EveConsole.Services.Messages.IDmSource, EveConsole.Services.Messages.JabberDmSource>();
        services.AddSingleton<EveConsole.Services.Messages.IDmSource, EveConsole.Services.Messages.MumbleDmSource>();
        services.AddSingleton<EveConsole.Services.Irc.IrcService>();
        services.AddSingleton<EveConsole.Services.Messages.IDmSource, EveConsole.Services.Messages.IrcDmSource>();
        services.AddSingleton<EveConsole.Services.Messages.IDmSource, EveConsole.Services.Messages.EveChatDmSource>();
        services.AddSingleton<EveConsole.Services.Messages.DirectMessagesService>();
        services.AddSingleton<ClientSignals>();
        services.AddSingleton<NtfyService>();
        services.AddSingleton<AlarmPoster>();
        services.AddSingleton<AlarmActionRunner>();

        // What each leader-only loop is doing, relayed to the other clients' monitoring windows.
        //
        // ⚠️ The sampler resolves lazily, inside the lambda. Resolving these at registration time
        // would reach into a container that is still being built, and several of them are
        // themselves produced by factories.
        //
        // Intel parsing is here too: every client stores its own chat, but only the worker parses.
        services.AddSingleton<BackgroundStatusSampler>();
        services.AddSingleton(sp => new WorkerActivityService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<AppErrorLogger>(),
            sp.GetRequiredService<ClientSignals>(),
            sp.GetRequiredService<ApiActivityLog>(),
            sp.GetRequiredService<WorkerLease>(),
            () =>
            {
                var order   = sp.GetRequiredService<OrderFulfilmentService>();
                var polling = sp.GetRequiredService<EsiPollingService>();
                var alarms  = sp.GetRequiredService<AlarmService>();
                return
                [
                    // The status bar's five lines, so a client that is not the worker shows them live.
                    .. sp.GetRequiredService<BackgroundStatusSampler>().All()
                         .Select(b => new WorkerActivity { Key = b.Key, Status = b.Line.Text, Running = b.Line.Running }),
                    new WorkerActivity { Key    = WorkerActivityService.Polling,
                                         Status = polling.StatusText },
                    new WorkerActivity { Key        = WorkerActivityService.Structures,
                                         Status     = polling.Structures.SweepSummary,
                                         Running    = polling.Structures.SweepRunning,
                                         LastRunUtc = polling.Structures.SweepAt,
                                         NextRunUtc = polling.Structures.SweepNextAt },
                    new WorkerActivity { Key    = WorkerActivityService.PublicStructs,
                                         Status = polling.Structures.PublicSummary },
                    new WorkerActivity { Key     = WorkerActivityService.MarketHistory,
                                         Running = sp.GetRequiredService<MarketHistoryService>().IsSweeping },
                    new WorkerActivity { Key    = WorkerActivityService.ZkbPolling,
                                         Status = sp.GetRequiredService<ZkillboardPollingService>().StatusText },
                    new WorkerActivity { Key    = WorkerActivityService.ZkbFirehose,
                                         Status = sp.GetRequiredService<ZkillboardFirehoseService>().StatusText },
                    new WorkerActivity { Key     = WorkerActivityService.ZkbBackfill,
                                         Status  = sp.GetRequiredService<ZkillboardBackfillService>().StatusText,
                                         Running = sp.GetRequiredService<ZkillboardBackfillService>().IsImporting },
                    new WorkerActivity { Key    = WorkerActivityService.ZkbPost,
                                         Status = sp.GetRequiredService<ZkillboardPostService>().StatusText },
                    new WorkerActivity { Key    = WorkerActivityService.NameCache,
                                         Status = sp.GetRequiredService<EntityNameBackfillService>().StatusText },
                    new WorkerActivity { Key    = WorkerActivityService.LpStore,
                                         Status = sp.GetRequiredService<LpStoreService>().StatusText },
                    new WorkerActivity { Key        = WorkerActivityService.Alarms,
                                         Status     = alarms.StatusText,
                                         Count      = alarms.ArmedCount,
                                         LastRunUtc = alarms.LastFireAt,
                                         NextRunUtc = alarms.NextDueAt },
                    new WorkerActivity { Key     = WorkerActivityService.Intel,
                                         Status  = sp.GetRequiredService<IntelService>().StatusText,
                                         Running = sp.GetRequiredService<IntelService>().IsRunning,
                                         Count   = sp.GetRequiredService<IntelService>().Backlog },
                    new WorkerActivity { Key        = WorkerActivityService.OrderFulfilment,
                                         Status     = order.StatusText,
                                         LastRunUtc = order.LastRunAt == default ? null : order.LastRunAt,
                                         NextRunUtc = order.NextRunAt == default ? null : order.NextRunAt },
                ];
            }));
        services.AddSingleton(sp =>
        {
            var factory = sp.GetRequiredService<IDbContextFactory<AppDbContext>>();
            using var db = factory.CreateDbContext();
            return new AlarmService(
                factory,
                db.Database.GetConnectionString()!,
                sp.GetRequiredService<AlarmConditionRegistry>(),
                sp.GetRequiredService<AlarmActionRunner>(),
                sp.GetRequiredService<AppErrorLogger>(),
                sp.GetRequiredService<ClientSignals>());
        });

        services.AddSingleton<EntityNameBackfillService>();
        services.AddSingleton<EveServerStatusService>();
        services.AddSingleton<UiLinkSettings>();
        services.AddSingleton<DataRetentionService>();
        services.AddSingleton<DatabaseHealthService>();
        services.AddSingleton<OrderFulfilmentService>();
        services.AddSingleton<MailBudget>();
        services.AddSingleton<OrderLabelService>();
        services.AddSingleton<StoreMailService>();
        services.AddSingleton<WalCheckpointService>();
        services.AddSingleton<TimerForceService>();
        services.AddSingleton<ExportFormatSettings>();

        services.AddSingleton<GameData>();
        services.AddSingleton<IndustryJobBrowser>();
        services.AddSingleton<CorpStructureStore>();
        services.AddSingleton<AlertSettingsStore>();
        services.AddSingleton<MercenaryDenStore>();
        services.AddSingleton<ScheduledTaskStore>();
        services.AddSingleton<AlarmStore>();
        services.AddSingleton<EveConsole.Alarms.AlarmNames>();
        services.AddSingleton<OwnerDirectory>();
        services.AddSingleton<IndyParkStore>();
        services.AddSingleton<MarketSources>();
        services.AddSingleton<MarketTotalsService>();
        services.AddSingleton<ItemDetailsService>();
        services.AddSingleton<ContractsStore>();
        services.AddSingleton<ContractNameResolver>();
        services.AddSingleton<CourierCargoStore>();
        services.AddSingleton<TrackedOrderStore>();
        services.AddSingleton<OrderContractFinder>();
        services.AddSingleton<SalesHistory>();
        services.AddSingleton<StoreDirectory>();
        services.AddSingleton<InvLevelCollectionTransfer>();
        services.AddSingleton<EveConsole.Services.Fitting.FittingWorkshop>();
        services.AddSingleton<WalletLedger>();
        services.AddSingleton<LogHistory>();
        services.AddSingleton<UsageHistory>();
        services.AddSingleton<NotificationLog>();
        services.AddSingleton<MonitorData>();
        services.AddSingleton<OverviewData>();
        services.AddSingleton<AlertRows>();
        services.AddSingleton<OverviewAlerts>();
        services.AddSingleton<OwnerAccounts>();
        services.AddSingleton<CharacterWhereabouts>();
        services.AddSingleton<Autopilot>();
        services.AddSingleton<GameDataBuilds>();
        services.AddSingleton<Services.Intel.IntelLookup>();
        services.AddSingleton<TableBrowser>();
        services.AddSingleton<AssetList>();
        services.AddSingleton<SavedFilterStore>();
        services.AddSingleton<SavedRouteStore>();
        services.AddSingleton<SignatureStore>();
        services.AddSingleton<StructureStore>();
        services.AddSingleton<AppraisalService>();
        services.AddSingleton<MarketGroupLists>();
        services.AddSingleton<TradeOpportunitiesService>();
        services.AddSingleton<MarketDetailsService>();
        services.AddSingleton<CharacterSheet>();
        services.AddSingleton<FittingsService>();
        services.AddSingleton<EntityBrowserService>();
        services.AddSingleton<GlobalSearch>();
        services.AddSingleton<PlayerActivityService>();
        services.AddSingleton<PriceOverrideService>();
        services.AddSingleton<SlackPictureSearch>();
        services.AddSingleton<UniverseMapService>();
        services.AddSingleton<RoutePlannerService>();
        services.AddSingleton<EveConsole.Services.Intel.IntelZoneService>();
        services.AddSingleton<EveConsole.Services.Worklist.BottleneckService>();
        // The two explain the hauling the logistics generator plans, so they ask that one.
        services.AddSingleton(sp => new EveConsole.Services.Worklist.ItemContentionService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), sp.GetRequiredService<EveConsole.Services.Worklist.WorklistSettings>(), Logistics(sp)));
        services.AddSingleton(sp => new EveConsole.Services.Worklist.HaulPressureService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(), sp.GetRequiredService<EveConsole.Services.Worklist.WorklistSettings>(), Logistics(sp)));
        return services;
    }

    /// <summary>
    /// SQLite by default; a server when the user has pointed the app at one.
    ///
    /// <para>⚠️ Asked for when the first context is made, not here: a worker's database may still be moved, restored
    /// or shrunk after this has run, and a path read now would be the one it was moved from.</para>
    /// </summary>
    private static EveConsole.Services.Worklist.LogisticsGenerator? Logistics(IServiceProvider sp) =>
        sp.GetRequiredService<EveConsole.Services.Worklist.WorklistService>().Generators
          .OfType<EveConsole.Services.Worklist.LogisticsGenerator>().FirstOrDefault();

    private static void AddDatabase(IServiceCollection services) =>
        services.AddDbContextFactory<AppDbContext>((sp, options) =>
        {
            if (DbEngine.IsPostgres)
            {
                var conn = AppConfig.GetPostgresConnection()
                    ?? throw new InvalidOperationException(
                        "The database is set to PostgreSQL but no connection string is configured. "
                        + "Fix or remove \"postgresConnection\" in config.json.");

                // ⚠️ Neither interceptor below comes along, and that is the point of the separate branch
                // rather than a shared one. Both exist for SQLite alone: one overrides the foreign-key
                // pragma EF re-issues on every connection open, the other reports SQLITE_BUSY write
                // contention. Postgres has neither problem, and PRAGMA is not SQL it will parse.
                options.UseNpgsql(AppDb.PostgresConnectionString(conn), AppDb.KeepCollectionParameter)
                       .AddInterceptors(new PostgresParameterInterceptor());
                return;
            }

            var dbPath = AppConfig.GetDbPath();
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

            // ⚠️ The provider is used only for the error logger the contention interceptor reports
            // through. It is a singleton whose own dependency is IServiceScopeFactory, so there is no
            // cycle back into this factory.
            options.UseSqlite($"Data Source={dbPath}", AppDb.KeepCollectionParameter)
                   .AddInterceptors(
                       new DisableForeignKeysInterceptor(),
                       new WriteContentionInterceptor(sp.GetRequiredService<AppErrorLogger>()));
        });
}
