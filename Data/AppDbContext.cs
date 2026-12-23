using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    // ── Dynamic / user data ──────────────────────────────────────────────
    public DbSet<Character>   Characters   => Set<Character>();
    public DbSet<Corporation> Corporations => Set<Corporation>();

    // ── ESI polling tracking ─────────────────────────────────────────────
    public DbSet<ApiCallRecord>              EsiCallRecords          => Set<ApiCallRecord>();
    public DbSet<ApiTimerSetting>            ApiTimerSettings        => Set<ApiTimerSetting>();

    // ── Polled character data ─────────────────────────────────────────────
    public DbSet<CharacterWalletBalance>     EsiWalletBalances       => Set<CharacterWalletBalance>();
    public DbSet<StoredCharacterAttributes>  EsiCharacterAttributes  => Set<StoredCharacterAttributes>();
    public DbSet<CharacterCloneState>        EsiCloneStates          => Set<CharacterCloneState>();
    public DbSet<StoredCharacterFatigue>     EsiCharacterFatigues    => Set<StoredCharacterFatigue>();
    public DbSet<StoredSkill>                EsiSkills               => Set<StoredSkill>();
    public DbSet<StoredSkillQueueEntry>      EsiSkillQueue           => Set<StoredSkillQueueEntry>();
    public DbSet<StoredJumpClone>            EsiJumpClones           => Set<StoredJumpClone>();
    public DbSet<StoredJumpCloneImplant>     EsiJumpCloneImplants    => Set<StoredJumpCloneImplant>();
    public DbSet<StoredImplant>              EsiImplants             => Set<StoredImplant>();
    public DbSet<WalletJournalEntry>         EsiWalletJournal        => Set<WalletJournalEntry>();
    public DbSet<WalletTransaction>          EsiWalletTransactions   => Set<WalletTransaction>();
    public DbSet<IndustryJob>                EsiIndustryJobs         => Set<IndustryJob>();
    public DbSet<MarketOrder>                EsiMarketOrders         => Set<MarketOrder>();
    public DbSet<ContractRecord>             EsiContracts            => Set<ContractRecord>();
    public DbSet<ContractItem>               EsiContractItems        => Set<ContractItem>();
    public DbSet<ContractPrice>              ContractPrices          => Set<ContractPrice>();
    public DbSet<ContractBpcPrice>           ContractBpcPrices       => Set<ContractBpcPrice>();
    public DbSet<PriceOverride>              PriceOverrides          => Set<PriceOverride>();
    public DbSet<WalletBackfillState>        WalletBackfillStates    => Set<WalletBackfillState>();
    public DbSet<UniverseName>               UniverseNames           => Set<UniverseName>();
    public DbSet<CharacterAsset>             EsiAssets               => Set<CharacterAsset>();
    public DbSet<AssetSnapshot>              AssetSnapshots          => Set<AssetSnapshot>();
    public DbSet<MarketOrderSighting>        MarketOrderSightings    => Set<MarketOrderSighting>();
    public DbSet<CharacterBlueprint>         EsiBlueprints           => Set<CharacterBlueprint>();
    public DbSet<CharacterMiningEntry>       EsiMining               => Set<CharacterMiningEntry>();
    public DbSet<CharacterNotification>      EsiNotifications        => Set<CharacterNotification>();
    public DbSet<DismissedAlert>             DismissedAlerts         => Set<DismissedAlert>();
    public DbSet<ContactEntry>               EsiContacts             => Set<ContactEntry>();
    public DbSet<KillMailRef>                EsiKillMailRefs         => Set<KillMailRef>();
    public DbSet<KillMailDetail>             KillMailDetails         => Set<KillMailDetail>();
    public DbSet<ZkbKillFlag>                ZkbKillFlags            => Set<ZkbKillFlag>();
    public DbSet<KillMailAttacker>           KillMailAttackers       => Set<KillMailAttacker>();
    public DbSet<KillMailItem>               KillMailItems           => Set<KillMailItem>();
    public DbSet<PlanetaryColony>            EsiPlanetaryColonies    => Set<PlanetaryColony>();
    public DbSet<PlanetaryLayout>            EsiPlanetaryLayouts     => Set<PlanetaryLayout>();
    public DbSet<HaulMark>                   HaulMarks               => Set<HaulMark>();
    public DbSet<SavedBattle>                SavedBattles            => Set<SavedBattle>();
    public DbSet<ClientLayout>               ClientLayouts           => Set<ClientLayout>();
    public DbSet<ClientLayoutDevice>         ClientLayoutDevices     => Set<ClientLayoutDevice>();
    public DbSet<ClientLayoutProfile>        ClientLayoutProfiles    => Set<ClientLayoutProfile>();
    public DbSet<ClientLayoutMonitor>        ClientLayoutMonitors    => Set<ClientLayoutMonitor>();
    public DbSet<ClientLayoutCharacter>      ClientLayoutCharacters  => Set<ClientLayoutCharacter>();
    public DbSet<CourierCargo>               CourierCargo            => Set<CourierCargo>();
    public DbSet<PlanetaryPin>               EsiPlanetaryPins        => Set<PlanetaryPin>();
    public DbSet<PlanetaryPinContent>        EsiPlanetaryPinContents => Set<PlanetaryPinContent>();
    public DbSet<PlanetaryRoute>             EsiPlanetaryRoutes      => Set<PlanetaryRoute>();
    public DbSet<PlanetaryLink>              EsiPlanetaryLinks       => Set<PlanetaryLink>();
    public DbSet<PiColonyMovement>           PiColonyMovements       => Set<PiColonyMovement>();
    public DbSet<PiPlanetTaxRate>            PiPlanetTaxRates        => Set<PiPlanetTaxRate>();
    public DbSet<AgentResearch>              EsiAgentResearch        => Set<AgentResearch>();
    public DbSet<LoyaltyPoint>               EsiLoyaltyPoints        => Set<LoyaltyPoint>();
    public DbSet<NpcCorpProfile>             EsiNpcCorpProfiles      => Set<NpcCorpProfile>();
    public DbSet<LpStoreOffer>               EsiLpStoreOffers        => Set<LpStoreOffer>();
    public DbSet<LpStoreOfferItem>           EsiLpStoreOfferItems    => Set<LpStoreOfferItem>();
    public DbSet<LpStoreCorp>                EsiLpStoreCorps         => Set<LpStoreCorp>();
    public DbSet<LpCorpValue>                LpCorpValues            => Set<LpCorpValue>();
    public DbSet<LpCorpValueSnapshot>        LpCorpValueSnapshots    => Set<LpCorpValueSnapshot>();
    public DbSet<CharacterMedal>             EsiMedals               => Set<CharacterMedal>();
    public DbSet<StandingEntry>              EsiStandings            => Set<StandingEntry>();
    public DbSet<CharacterTitle>             EsiTitles               => Set<CharacterTitle>();
    public DbSet<CharacterRole>              EsiRoles                => Set<CharacterRole>();
    public DbSet<StoredFitting>              EsiFittings             => Set<StoredFitting>();
    public DbSet<FittingItem>                EsiFittingItems         => Set<FittingItem>();

    // ── Polled corporation data ───────────────────────────────────────────
    public DbSet<CorpDivision>          EsiCorpDivisions         => Set<CorpDivision>();
    public DbSet<CorpMember>            EsiCorpMembers           => Set<CorpMember>();
    public DbSet<CorpMemberTracking>    EsiCorpMemberTracking    => Set<CorpMemberTracking>();
    public DbSet<CorpMemberSession>     EsiCorpMemberSessions    => Set<CorpMemberSession>();
    public DbSet<CorpMemberRole>        EsiCorpMemberRoles       => Set<CorpMemberRole>();
    public DbSet<CorpTitle>             EsiCorpTitles            => Set<CorpTitle>();
    public DbSet<CorpMedal>             EsiCorpMedals            => Set<CorpMedal>();
    public DbSet<CorpStructure>         EsiCorpStructures        => Set<CorpStructure>();
    public DbSet<StructureName>         EsiStructureNames        => Set<StructureName>();
    public DbSet<StructureNameFailure>  EsiStructureNameFailures => Set<StructureNameFailure>();
    public DbSet<CorpStarbase>          EsiCorpStarbases         => Set<CorpStarbase>();
    public DbSet<CorpStructureService>  EsiCorpStructureServices => Set<CorpStructureService>();
    public DbSet<CorpStarbaseDetail>    EsiCorpStarbaseDetails   => Set<CorpStarbaseDetail>();
    public DbSet<CorpFuelBay>           EsiCorpFuelBays          => Set<CorpFuelBay>();
    public DbSet<CorpStructureFit>      CorpStructureFits        => Set<CorpStructureFit>();
    public DbSet<CorpSkyhook>           EsiCorpSkyhooks          => Set<CorpSkyhook>();
    public DbSet<CorpSkyhookReagent>    EsiCorpSkyhookReagents   => Set<CorpSkyhookReagent>();
    public DbSet<JabberAccount>         JabberAccounts           => Set<JabberAccount>();
    public DbSet<IrcServer>             IrcServers               => Set<IrcServer>();
    public DbSet<IrcChannel>            IrcChannels              => Set<IrcChannel>();
    public DbSet<IrcStoredMessage>      IrcMessages              => Set<IrcStoredMessage>();
    public DbSet<IrcReaction>           IrcReactions             => Set<IrcReaction>();
    public DbSet<IrcLiveState>          IrcLiveStates            => Set<IrcLiveState>();
    public DbSet<IrcCommand>            IrcCommands              => Set<IrcCommand>();
    public DbSet<MumbleServer>          MumbleServers            => Set<MumbleServer>();
    public DbSet<MumbleUserVolume>      MumbleUserVolumes        => Set<MumbleUserVolume>();
    public DbSet<MumbleDirectMessage>     MumbleDirectMessages       => Set<MumbleDirectMessage>();
    public DbSet<JabberRoom>            JabberRooms              => Set<JabberRoom>();
    public DbSet<JabberStoredMessage>   JabberMessages           => Set<JabberStoredMessage>();
    public DbSet<JabberLiveState>       JabberLiveStates         => Set<JabberLiveState>();
    public DbSet<JabberCommand>         JabberCommands           => Set<JabberCommand>();
    public DbSet<EmotePack>             EmotePacks               => Set<EmotePack>();
    public DbSet<EmoteImage>            EmoteImages              => Set<EmoteImage>();
    public DbSet<EmoteCode>             EmoteCodes               => Set<EmoteCode>();
    public DbSet<JabberEmotePack>       JabberEmotePacks         => Set<JabberEmotePack>();
    public DbSet<ChatAvatar>            ChatAvatars              => Set<ChatAvatar>();
    public DbSet<JabberReaction>        JabberReactions          => Set<JabberReaction>();
    public DbSet<ChatAvatarOwner>       ChatAvatarOwners         => Set<ChatAvatarOwner>();
    public DbSet<CharMercenaryDen>      EsiMercenaryDens         => Set<CharMercenaryDen>();
    public DbSet<CharMercenaryOperation> EsiMercenaryOperations  => Set<CharMercenaryOperation>();
    public DbSet<CorpFacility>          EsiCorpFacilities        => Set<CorpFacility>();
    public DbSet<CorpMiningExtraction>  EsiCorpMiningExtractions => Set<CorpMiningExtraction>();
    public DbSet<CorpMiningObserver>    EsiCorpMiningObservers   => Set<CorpMiningObserver>();
    public DbSet<CorpMiningLedgerEntry> EsiCorpMiningLedgerDays  => Set<CorpMiningLedgerEntry>();
    public DbSet<CorpProject>            EsiCorpProjects            => Set<CorpProject>();
    public DbSet<CorpProjectContributor> EsiCorpProjectContributors => Set<CorpProjectContributor>();
    public DbSet<CorpTop10Exclude>       CorpTop10Excludes          => Set<CorpTop10Exclude>();
    public DbSet<CorpStandingProject>    CorpStandingProjects       => Set<CorpStandingProject>();

    // ── Eve Mail ─────────────────────────────────────────────────────────────
    public DbSet<EveMailHeader>         EsiMailHeaders    => Set<EveMailHeader>();
    public DbSet<EveMailBody>           EsiMailBodies     => Set<EveMailBody>();
    public DbSet<EveMailRecipientEntry> EsiMailRecipients => Set<EveMailRecipientEntry>();
    public DbSet<EveMailLabelEntry>     EsiMailLabels     => Set<EveMailLabelEntry>();

    // ── Net worth history ────────────────────────────────────────────────
    public DbSet<NetWorthSnapshot> NetWorthSnapshots => Set<NetWorthSnapshot>();

    // ── Per-type price history ───────────────────────────────────────────
    public DbSet<TypePriceSnapshot> TypePriceSnapshots => Set<TypePriceSnapshot>();
    public DbSet<AcquisitionCost>   AcquisitionCosts   => Set<AcquisitionCost>();

    // ── Order Tracker (user-entered) ─────────────────────────────────────
    public DbSet<TrackedOrder> TrackedOrders => Set<TrackedOrder>();

    // ── Standing buy orders (user-defined intent) ────────────────────────
    public DbSet<StandingBuyOrder> StandingBuyOrders => Set<StandingBuyOrder>();
    public DbSet<WorklistMarketAlt>      WorklistMarketAlts      => Set<WorklistMarketAlt>();
    public DbSet<WorklistInvRule>   WorklistInvRules   => Set<WorklistInvRule>();
    public DbSet<WorklistCorpAlt>   WorklistCorpAlts   => Set<WorklistCorpAlt>();
    public DbSet<WorklistIndyChar>  WorklistIndyChars  => Set<WorklistIndyChar>();
    public DbSet<WorklistItemState> WorklistItemStates => Set<WorklistItemState>();
    public DbSet<WorklistIndyScopeStation> WorklistIndyScopeStations => Set<WorklistIndyScopeStation>();
    public DbSet<WorklistStationLevel>     WorklistStationLevels     => Set<WorklistStationLevel>();
    public DbSet<WorklistCharacterLevel>   WorklistCharacterLevels   => Set<WorklistCharacterLevel>();

    // ── Application error log ────────────────────────────────────────────
    public DbSet<AppErrorEntry> AppErrors => Set<AppErrorEntry>();

    // ── Client activity monitoring ───────────────────────────────────────
    public DbSet<CharacterStatus> CharacterStatuses => Set<CharacterStatus>();
    public DbSet<GameLogFile>     GameLogFiles      => Set<GameLogFile>();
    public DbSet<GameLogEvent>    GameLogEvents     => Set<GameLogEvent>();
    public DbSet<ChatLogFile>     ChatLogFiles      => Set<ChatLogFile>();
    public DbSet<ChatMessage>     ChatMessages      => Set<ChatMessage>();

    public DbSet<IntelReport>          IntelReports          => Set<IntelReport>();
    public DbSet<ManualJumpBridge>     ManualJumpBridges     => Set<ManualJumpBridge>();
    public DbSet<EveScoutConnection>   EveScoutConnections   => Set<EveScoutConnection>();
    public DbSet<EveScoutStorm>        EveScoutStorms        => Set<EveScoutStorm>();
    public DbSet<IntelReportCharacter> IntelReportCharacters => Set<IntelReportCharacter>();
    public DbSet<IntelLastSeen>        IntelLastSeens        => Set<IntelLastSeen>();
    public DbSet<IntelWatchEntry>      IntelWatchEntries     => Set<IntelWatchEntry>();
    public DbSet<CharacterRoute>       CharacterRoutes       => Set<CharacterRoute>();
    public DbSet<CharacterAffiliation> CharacterAffiliations  => Set<CharacterAffiliation>();

    // Which characters are one player's: see LinkedCharacterModels. Empty on most installs.
    public DbSet<LinkedSource>    LinkedSources    => Set<LinkedSource>();
    public DbSet<LinkedAccount>   LinkedAccounts   => Set<LinkedAccount>();
    public DbSet<LinkedCharacter> LinkedCharacters => Set<LinkedCharacter>();
    // The connectors the user set up, each with its key: see ConnectorModels.
    public DbSet<ConnectorEntry>  Connectors       => Set<ConnectorEntry>();
    public DbSet<NameLookupMiss>       NameLookupMisses       => Set<NameLookupMiss>();

    // ── Market pricing ───────────────────────────────────────────────
    public DbSet<MarketPricingConfig>   MarketPricingConfigs   => Set<MarketPricingConfig>();
    public DbSet<MarketItemPrice>       MarketItemPrices       => Set<MarketItemPrice>();
    public DbSet<MarketRawOrder>        MarketRawOrders        => Set<MarketRawOrder>();
    public DbSet<MarketDefaultSettings> MarketDefaultSettings  => Set<MarketDefaultSettings>();
    public DbSet<MarketTypeHistory>     MarketTypeHistories    => Set<MarketTypeHistory>();
    public DbSet<MarketHistoryFetch>    MarketHistoryFetches   => Set<MarketHistoryFetch>();
    public DbSet<PriceHistoryRegion>    PriceHistoryRegions    => Set<PriceHistoryRegion>();

    // ── SDE static data ──────────────────────────────────────────────────
    public DbSet<SdeBuildInfo>          SdeBuildInfos          => Set<SdeBuildInfo>();
    public DbSet<SdeCategory>           SdeCategories          => Set<SdeCategory>();
    public DbSet<SdeGroup>              SdeGroups              => Set<SdeGroup>();
    public DbSet<SdeType>               SdeTypes               => Set<SdeType>();
    public DbSet<SdeMarketGroup>        SdeMarketGroups        => Set<SdeMarketGroup>();
    public DbSet<SdeDogmaAttributeCategory> SdeDogmaAttributeCategories => Set<SdeDogmaAttributeCategory>();
    public DbSet<SdeDogmaAttribute>     SdeDogmaAttributes     => Set<SdeDogmaAttribute>();
    public DbSet<SdeDogmaEffect>        SdeDogmaEffects        => Set<SdeDogmaEffect>();
    public DbSet<SdeDogmaEffectModifier> SdeDogmaEffectModifiers => Set<SdeDogmaEffectModifier>();
    public DbSet<SdeFighterAbility>     SdeFighterAbilities    => Set<SdeFighterAbility>();
    public DbSet<SdeFighterTypeAbility> SdeFighterTypeAbilities => Set<SdeFighterTypeAbility>();
    public DbSet<SdeDbuff>              SdeDbuffs              => Set<SdeDbuff>();
    public DbSet<SdeDbuffModifier>      SdeDbuffModifiers      => Set<SdeDbuffModifier>();
    public DbSet<SavedFit>              SavedFits              => Set<SavedFit>();
    public DbSet<SdeTypeDogmaAttribute> SdeTypeDogmaAttributes => Set<SdeTypeDogmaAttribute>();
    public DbSet<SdeTypeDogmaEffect>    SdeTypeDogmaEffects    => Set<SdeTypeDogmaEffect>();
    public DbSet<SdeBlueprint>          SdeBlueprints          => Set<SdeBlueprint>();
    public DbSet<SdeBlueprintMaterial>  SdeBlueprintMaterials  => Set<SdeBlueprintMaterial>();
    public DbSet<SdeBlueprintProduct>   SdeBlueprintProducts   => Set<SdeBlueprintProduct>();
    public DbSet<SdeBlueprintSkill>     SdeBlueprintSkills     => Set<SdeBlueprintSkill>();
    // Map statistics — hourly buckets plus their daily rollup.
    public DbSet<MapSystemJump>     MapSystemJumps     => Set<MapSystemJump>();
    public DbSet<MapSystemKill>     MapSystemKills     => Set<MapSystemKill>();
    public DbSet<MapSystemDaily>    MapSystemDailies   => Set<MapSystemDaily>();
    public DbSet<MapSovereignty>    MapSovereignties   => Set<MapSovereignty>();
    public DbSet<MapSovStructure>   MapSovStructures   => Set<MapSovStructure>();
    public DbSet<MapIndustryIndex>  MapIndustryIndices => Set<MapIndustryIndex>();
    public DbSet<MapFactionWarfare> MapFactionWarfares => Set<MapFactionWarfare>();
    public DbSet<MapIncursion>      MapIncursions      => Set<MapIncursion>();
    public DbSet<MapStatBucket>     MapStatBuckets     => Set<MapStatBucket>();

    public DbSet<SdeRegion>             SdeRegions             => Set<SdeRegion>();
    public DbSet<SdeConstellation>      SdeConstellations      => Set<SdeConstellation>();
    public DbSet<SdeSolarSystem>        SdeSolarSystems        => Set<SdeSolarSystem>();
    public DbSet<SdeStargate>           SdeStargates           => Set<SdeStargate>();
    public DbSet<SdePlanetResource>     SdePlanetResources     => Set<SdePlanetResource>();
    public DbSet<SdeAgent>              SdeAgents              => Set<SdeAgent>();
    public DbSet<SdeAgentType>          SdeAgentTypes          => Set<SdeAgentType>();
    public DbSet<SdeCorpDivision>       SdeCorpDivisions       => Set<SdeCorpDivision>();
    public DbSet<SdeCelestial>          SdeCelestials          => Set<SdeCelestial>();
    public DbSet<SdeStation>            SdeStations            => Set<SdeStation>();
    public DbSet<SdeStationService>          SdeStationServices          => Set<SdeStationService>();
    public DbSet<SdeStationOperation>        SdeStationOperations        => Set<SdeStationOperation>();
    public DbSet<SdeStationOperationService> SdeStationOperationServices => Set<SdeStationOperationService>();
    public DbSet<SdeFaction>            SdeFactions            => Set<SdeFaction>();
    public DbSet<SdeNpcCorporation>     SdeNpcCorporations     => Set<SdeNpcCorporation>();
    public DbSet<SdeIndustryModifierSource> SdeIndustryModifierSources => Set<SdeIndustryModifierSource>();
    public DbSet<SdeRace>               SdeRaces               => Set<SdeRace>();
    public DbSet<SdeMetaGroup>          SdeMetaGroups          => Set<SdeMetaGroup>();
    public DbSet<SdeCertificate>        SdeCertificates        => Set<SdeCertificate>();
    public DbSet<SdeCertificateSkill>   SdeCertificateSkills   => Set<SdeCertificateSkill>();
    public DbSet<SdeCertificateRecommendation> SdeCertificateRecommendations => Set<SdeCertificateRecommendation>();
    public DbSet<SdeCompressibleType>   SdeCompressibleTypes   => Set<SdeCompressibleType>();
    public DbSet<SdeAccountingEntryType> SdeAccountingEntryTypes => Set<SdeAccountingEntryType>();
    public DbSet<SdeTypeMaterial>       SdeTypeMaterials       => Set<SdeTypeMaterial>();
    public DbSet<SdePlanetSchematic>    SdePlanetSchematics    => Set<SdePlanetSchematic>();
    public DbSet<SdePlanetSchematicType> SdePlanetSchematicTypes => Set<SdePlanetSchematicType>();
    public DbSet<SdePlanetSchematicPin>  SdePlanetSchematicPins  => Set<SdePlanetSchematicPin>();
    public DbSet<SdePlanetTypeResource>  SdePlanetTypeResources  => Set<SdePlanetTypeResource>();
    public DbSet<SdeDogmaUnit>          SdeDogmaUnits          => Set<SdeDogmaUnit>();
    public DbSet<SdeIcon>               SdeIcons               => Set<SdeIcon>();
    public DbSet<SdeGraphic>            SdeGraphics            => Set<SdeGraphic>();
    public DbSet<SdeSkin>               SdeSkins               => Set<SdeSkin>();
    public DbSet<SdeSkinType>           SdeSkinTypes           => Set<SdeSkinType>();
    public DbSet<SdeSkinLicense>        SdeSkinLicenses        => Set<SdeSkinLicense>();

    // The SDE's names in the client's other languages, for display. ⚠️ A new table: hand-written
    // CREATEs in both schema paths (SdeImportService.EnsureSdeSchema, PostgresSchema).
    public DbSet<SdeName>               SdeNames               => Set<SdeName>();

    // And its descriptions, which are too large to load the way the names are — read a row at a
    // time. The same two hand-written CREATEs.
    public DbSet<SdeText>               SdeTexts               => Set<SdeText>();

    // ── Which client is doing the background work ────────────────────────────
    public DbSet<BackgroundWorkerStatus> BackgroundWorkerStatuses => Set<BackgroundWorkerStatus>();
    public DbSet<WorkerActivity>         WorkerActivities         => Set<WorkerActivity>();

    // ── Hoboleaks complementary data ─────────────────────────────────────────
    public DbSet<HoboBuildInfo>          HoboBuildInfos          => Set<HoboBuildInfo>();
    public DbSet<HoboBlueprint>          HoboBlueprints          => Set<HoboBlueprint>();
    public DbSet<HoboBlueprintActivity>  HoboBlueprintActivities => Set<HoboBlueprintActivity>();
    public DbSet<HoboBlueprintMaterial>  HoboBlueprintMaterials  => Set<HoboBlueprintMaterial>();
    public DbSet<HoboBlueprintProduct>   HoboBlueprintProducts   => Set<HoboBlueprintProduct>();
    public DbSet<HoboBlueprintSkill>     HoboBlueprintSkills     => Set<HoboBlueprintSkill>();
    public DbSet<HoboTypeMaterial>       HoboTypeMaterials       => Set<HoboTypeMaterial>();
    public DbSet<HoboRepackagedVolume>   HoboRepackagedVolumes   => Set<HoboRepackagedVolume>();
    public DbSet<HoboCompressibleType>   HoboCompressibleTypes   => Set<HoboCompressibleType>();

    // ── Market Levels ────────────────────────────────────────────────────────
    public DbSet<MarketLevelCollection> MarketLevelCollections => Set<MarketLevelCollection>();
    public DbSet<MarketLevelGroup>      MarketLevelGroups      => Set<MarketLevelGroup>();
    public DbSet<MarketLevelItem>       MarketLevelItems       => Set<MarketLevelItem>();

    // ── Inventory Levels ─────────────────────────────────────────────────────
    public DbSet<InvLevelCollection> InvLevelCollections => Set<InvLevelCollection>();
    public DbSet<InvLevelGroup>      InvLevelGroups      => Set<InvLevelGroup>();
    public DbSet<InvLevelItem>       InvLevelItems       => Set<InvLevelItem>();

    // ── Sale Posting ─────────────────────────────────────────────────────────
    public DbSet<SalePosting>        SalePostings        => Set<SalePosting>();
    public DbSet<SalePostingSection> SalePostingSections => Set<SalePostingSection>();
    public DbSet<SalePostingItem>    SalePostingItems    => Set<SalePostingItem>();
    public DbSet<SalePostingPost>    SalePostingPosts    => Set<SalePostingPost>();
    // Places a posting lists whatever is found in. Mirrored by hand in App.axaml.cs (SQLite) and
    // PostgresSchema — EnsureCreated builds it only into a new database.
    public DbSet<SalePostingLocation> SalePostingLocations => Set<SalePostingLocation>();

    // ── Stores (EVE mail order desk) ────────────────────────────────────────
    public DbSet<Store>       Stores       => Set<Store>();
    public DbSet<SlackWebhook>  SlackWebhooks  => Set<SlackWebhook>();
    // ⚠️ A new table: hand-written CREATEs in both schema paths (App.axaml.cs, PostgresSchema).
    public DbSet<DiscordWebhook> DiscordWebhooks => Set<DiscordWebhook>();
    public DbSet<ScheduledTask> ScheduledTasks => Set<ScheduledTask>();
    public DbSet<StoreSender> StoreSenders => Set<StoreSender>();
    public DbSet<StorePosting> StorePostings => Set<StorePosting>();
    public DbSet<StoreMail>   StoreMails   => Set<StoreMail>();

    // The web channel's ledger and log. ⚠️ New tables: hand-written CREATEs in both schema paths.
    public DbSet<StoreWebPush>  StoreWebPushes => Set<StoreWebPush>();
    public DbSet<StoreWebEvent> StoreWebEvents => Set<StoreWebEvent>();
    public DbSet<StoreWebAsset> StoreWebAssets => Set<StoreWebAsset>();
    public DbSet<OrderLabel>  OrderLabels  => Set<OrderLabel>();
    public DbSet<SaleLabel>   SaleLabels   => Set<SaleLabel>();

    // ── Indy Parks ──────────────────────────────────────────────────────────
    public DbSet<IndyPark>               IndyParks               => Set<IndyPark>();
    public DbSet<IndyStructure>          IndyStructures          => Set<IndyStructure>();
    public DbSet<IndyStructureRig>       IndyStructureRigs       => Set<IndyStructureRig>();
    public DbSet<IndyCategoryAssignment> IndyCategoryAssignments => Set<IndyCategoryAssignment>();
    public DbSet<IndyItemException>      IndyItemExceptions      => Set<IndyItemException>();
    public DbSet<IndyStructureService>   IndyStructureServices   => Set<IndyStructureService>();

    // ── Structures ───────────────────────────────────────────────────────────
    // The app's own record, fed from EsiStructureNames and editable. Deliberately separate from
    // that table so the UI never writes into polled data.
    public DbSet<Structure>              Structures              => Set<Structure>();
    public DbSet<StructureFitting>       StructureFittings       => Set<StructureFitting>();

    // EVE Ref's published structure snapshot. A third source, kept apart from both the polled
    // table and our own — see EveRefStructure.
    public DbSet<EveRefStructure>        EveRefStructures        => Set<EveRefStructure>();

    // ── Build cost calculation ───────────────────────────────────────────────
    public DbSet<EsiAdjustedPrice>   EsiAdjustedPrices   => Set<EsiAdjustedPrice>();
    public DbSet<IndustryCostIndex>  IndustryCostIndices => Set<IndustryCostIndex>();
    public DbSet<BuildCost>              BuildCosts              => Set<BuildCost>();
    public DbSet<ReprocessingItemValue>  ReprocessingItemValues  => Set<ReprocessingItemValue>();

    // ── Sales ────────────────────────────────────────────────────────────────
    public DbSet<SaleExclusion> SaleExclusions => Set<SaleExclusion>();

    // ── Alarms ───────────────────────────────────────────────────────────────
    public DbSet<Alarm>        Alarms        => Set<Alarm>();
    public DbSet<AlarmAction>  AlarmActions  => Set<AlarmAction>();
    public DbSet<AlarmSeenKey> AlarmSeenKeys => Set<AlarmSeenKey>();
    public DbSet<AlarmSnooze>  AlarmSnoozes  => Set<AlarmSnooze>();
    public DbSet<AlarmEvent>   AlarmEvents   => Set<AlarmEvent>();
    public DbSet<AlarmAlert>   AlarmAlerts   => Set<AlarmAlert>();

    // ── Agent telemetry ──────────────────────────────────────────────────────
    //
    // ⚠️ New tables, so they need a hand-written CREATE in BOTH schema paths, not just the
    // model: PostgresSchema for a server, and AgentTelemetrySchema for a SQLite database that
    // already exists. EnsureCreated only ever builds a NEW file, so the model alone reaches
    // nobody who is upgrading — which is how 0.9.13 shipped a table no upgrading user received.
    public DbSet<AgentInteraction> AgentInteractions => Set<AgentInteraction>();
    public DbSet<AgentToolCall>    AgentToolCalls    => Set<AgentToolCall>();
    public DbSet<ServiceUsage>     ServiceUsage      => Set<ServiceUsage>();
    public DbSet<ServiceRate>      ServiceRates      => Set<ServiceRate>();

    // ── App settings ─────────────────────────────────────────────────────────
    public DbSet<AlertSettings>      AlertSettings       => Set<AlertSettings>();
    public DbSet<AppPreference>      AppPreferences      => Set<AppPreference>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        // ⚠️ An index the hand-written schema also creates — App.axaml.cs, AgentTelemetrySchema,
        // SdeImportService, PostgresSchema — takes that name here with HasDatabaseName. Left to
        // EF's own naming, a fresh database got the same index twice, since CREATE INDEX IF NOT
        // EXISTS compares names, not columns: 14 of them on either engine until 2026-09-27.
        // ── Dynamic tables ───────────────────────────────────────────────
        mb.Entity<Character>(e =>
        {
            e.HasKey(c => c.Id);
            e.Property(c => c.Name).IsRequired().HasMaxLength(100);
            e.Property(c => c.RefreshToken).IsRequired();
        });

        mb.Entity<Corporation>(e =>
        {
            e.HasKey(c => c.Id);
            e.Property(c => c.Name).IsRequired().HasMaxLength(100);
            e.Property(c => c.Ticker).HasMaxLength(10);
            // AuthCharacterId is a plain data column — no EF relationship configured.
            // EF has zero awareness of any Character↔Corporation link, so deleting a
            // Character entity never touches tracked Corporation entities.
        });

        // ── Market pricing ───────────────────────────────────────────────
        mb.Entity<MarketPricingConfig>(e => { e.HasKey(x => x.Id); });

        mb.Entity<MarketDefaultSettings>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        mb.Entity<AlertSettings>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        mb.Entity<AppPreference>(e => {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).ValueGeneratedNever(); });

        mb.Entity<MarketItemPrice>(e => {
            e.HasKey(x => new { x.ConfigId, x.TypeId });
            e.Property(x => x.ConfigId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<EsiAdjustedPrice>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<IndustryCostIndex>(e => {
            e.HasKey(x => new { x.SolarSystemId, x.Activity });
            e.Property(x => x.SolarSystemId).ValueGeneratedNever(); });

        mb.Entity<BuildCost>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<ReprocessingItemValue>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("ReprocessingValues"); });

        mb.Entity<MarketRawOrder>(e => {
            e.HasKey(x => new { x.ConfigId, x.OrderId });
            e.Property(x => x.ConfigId).ValueGeneratedNever();
            e.Property(x => x.OrderId).ValueGeneratedNever();
            e.HasIndex(x => new { x.ConfigId, x.TypeId, x.IsBuyOrder }).HasDatabaseName("IX_MarketRawOrders_TypeId"); });

        // ── SDE build metadata — single row, always Id = 1 ──────────────
        mb.Entity<SdeBuildInfo>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        // ── SDE tables — PKs are always supplied from YAML, never auto-generated ──
        mb.Entity<SdeCategory>(e => {
            e.HasKey(x => x.CategoryId);
            e.Property(x => x.CategoryId).ValueGeneratedNever(); });

        mb.Entity<SdeGroup>(e => {
            e.HasKey(x => x.GroupId);
            e.Property(x => x.GroupId).ValueGeneratedNever(); });

        mb.Entity<SdeType>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdeMarketGroup>(e => {
            e.HasKey(x => x.MarketGroupId);
            e.Property(x => x.MarketGroupId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaAttributeCategory>(e => {
            e.HasKey(x => x.CategoryId);
            e.Property(x => x.CategoryId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaAttribute>(e => {
            e.HasKey(x => x.AttributeId);
            e.Property(x => x.AttributeId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaEffect>(e => {
            e.HasKey(x => x.EffectId);
            e.Property(x => x.EffectId).ValueGeneratedNever(); });

        mb.Entity<SavedFit>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ShipTypeId); });

        mb.Entity<SdeFighterAbility>(e => {
            e.HasKey(x => x.AbilityId);
            e.Property(x => x.AbilityId).ValueGeneratedNever(); });
        mb.Entity<SdeFighterTypeAbility>(e => {
            e.HasKey(x => new { x.TypeId, x.Slot });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.Slot).ValueGeneratedNever(); });
        mb.Entity<SdeDbuff>(e => {
            e.HasKey(x => x.DbuffId);
            e.Property(x => x.DbuffId).ValueGeneratedNever(); });
        mb.Entity<SdeDbuffModifier>(e => {
            e.HasKey(x => new { x.DbuffId, x.Ordinal });
            e.Property(x => x.DbuffId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever(); });
        mb.Entity<SdeDogmaEffectModifier>(e => {
            e.HasKey(x => new { x.EffectId, x.Ordinal });
            e.Property(x => x.EffectId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever(); });

        mb.Entity<SdeTypeDogmaAttribute>(e => {
            e.HasKey(x => new { x.TypeId, x.AttributeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.AttributeId).ValueGeneratedNever(); });

        mb.Entity<SdeTypeDogmaEffect>(e => {
            e.HasKey(x => new { x.TypeId, x.EffectId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.EffectId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprint>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprintMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprintProduct>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.ProductTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.ProductTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeBlueprintSkill>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.SkillTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.SkillTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeRegion>(e => {
            e.HasKey(x => x.RegionId);
            e.Property(x => x.RegionId).ValueGeneratedNever(); });

        // Map statistics. Every hourly table is keyed by (Bucket, …) so that a row
        // written by the live ESI poll and the same row recovered later from the EVE Ref
        // archive collide on the primary key instead of duplicating.
        mb.Entity<MapSystemJump>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.ToTable("MapSystemJumps"); });

        mb.Entity<MapSystemKill>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.ToTable("MapSystemKills"); });

        mb.Entity<MapSystemDaily>(e => {
            e.HasKey(x => new { x.Day, x.SystemId });
            e.ToTable("MapSystemDailies"); });

        mb.Entity<MapSovereignty>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.ToTable("MapSovereignties"); });

        mb.Entity<MapSovStructure>(e => {
            e.HasKey(x => new { x.Bucket, x.StructureId });
            e.HasIndex(x => x.SystemId);
            e.ToTable("MapSovStructures"); });

        mb.Entity<MapIndustryIndex>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId, x.Activity });
            e.ToTable("MapIndustryIndices"); });

        mb.Entity<MapFactionWarfare>(e => {
            e.HasKey(x => new { x.Bucket, x.SystemId });
            e.ToTable("MapFactionWarfares"); });

        mb.Entity<MapIncursion>(e => {
            e.HasKey(x => new { x.Bucket, x.ConstellationId });
            e.ToTable("MapIncursions"); });

        mb.Entity<MapStatBucket>(e => {
            e.HasKey(x => new { x.Dataset, x.Bucket });
            e.ToTable("MapStatBuckets"); });

        mb.Entity<SdeConstellation>(e => {
            e.HasKey(x => x.ConstellationId);
            e.Property(x => x.ConstellationId).ValueGeneratedNever(); });

        mb.Entity<SdeSolarSystem>(e => {
            e.HasKey(x => x.SolarSystemId);
            e.Property(x => x.SolarSystemId).ValueGeneratedNever(); });

        mb.Entity<SdeAgent>(e => {
            e.HasKey(x => x.AgentId);
            e.Property(x => x.AgentId).ValueGeneratedNever();
            e.HasIndex(x => x.LocationId).HasDatabaseName("IX_SdeAgents_Location");
            e.ToTable("SdeAgents"); });

        mb.Entity<SdeAgentType>(e => {
            e.HasKey(x => x.AgentTypeId);
            e.Property(x => x.AgentTypeId).ValueGeneratedNever();
            e.ToTable("SdeAgentTypes"); });

        mb.Entity<SdeCorpDivision>(e => {
            e.HasKey(x => x.DivisionId);
            e.Property(x => x.DivisionId).ValueGeneratedNever();
            e.ToTable("SdeCorpDivisions"); });

        mb.Entity<SdePlanetResource>(e => {
            e.HasKey(x => x.PlanetId);
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.ToTable("SdePlanetResources"); });

        mb.Entity<SdeStargate>(e => {
            e.HasKey(x => x.StargateId);
            e.Property(x => x.StargateId).ValueGeneratedNever(); });

        mb.Entity<SdeCelestial>(e => {
            e.HasKey(x => x.ItemId);
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.HasIndex(x => x.SolarSystemId).HasDatabaseName("IX_SdeCelestials_System"); });

        mb.Entity<SdeStation>(e => {
            e.HasKey(x => x.StationId);
            e.Property(x => x.StationId).ValueGeneratedNever(); });

        mb.Entity<SdeStationService>(e => {
            e.HasKey(x => x.ServiceId);
            e.Property(x => x.ServiceId).ValueGeneratedNever(); });

        mb.Entity<SdeStationOperation>(e => {
            e.HasKey(x => x.OperationId);
            e.Property(x => x.OperationId).ValueGeneratedNever(); });

        mb.Entity<SdeStationOperationService>(e => {
            e.HasKey(x => new { x.OperationId, x.ServiceId });
            e.Property(x => x.OperationId).ValueGeneratedNever(); });

        mb.Entity<SdeFaction>(e => {
            e.HasKey(x => x.FactionId);
            e.Property(x => x.FactionId).ValueGeneratedNever(); });

        mb.Entity<SdeIndustryModifierSource>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.BonusKind, x.DogmaAttributeId });
            e.ToTable("SdeIndustryModifierSources"); });

        mb.Entity<SdeNpcCorporation>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever(); });

        mb.Entity<SdeRace>(e => {
            e.HasKey(x => x.RaceId);
            e.Property(x => x.RaceId).ValueGeneratedNever(); });

        mb.Entity<SdeMetaGroup>(e => {
            e.HasKey(x => x.MetaGroupId);
            e.Property(x => x.MetaGroupId).ValueGeneratedNever(); });

        mb.Entity<SdeCertificate>(e => {
            e.HasKey(x => x.CertificateId);
            e.Property(x => x.CertificateId).ValueGeneratedNever(); });
        mb.Entity<SdeCertificateSkill>(e => {
            e.HasKey(x => new { x.CertificateId, x.SkillTypeId });
            e.Property(x => x.CertificateId).ValueGeneratedNever();
            e.Property(x => x.SkillTypeId).ValueGeneratedNever(); });
        mb.Entity<SdeCertificateRecommendation>(e => {
            e.HasKey(x => new { x.CertificateId, x.ShipTypeId });
            e.Property(x => x.CertificateId).ValueGeneratedNever();
            e.Property(x => x.ShipTypeId).ValueGeneratedNever(); });
        mb.Entity<SdeCompressibleType>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });
        mb.Entity<SdeAccountingEntryType>(e => {
            e.HasKey(x => x.EntryTypeId);
            e.Property(x => x.EntryTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeTypeMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetSchematic>(e => {
            e.HasKey(x => x.SchematicId);
            e.Property(x => x.SchematicId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetSchematicType>(e => {
            e.HasKey(x => new { x.SchematicId, x.TypeId });
            e.Property(x => x.SchematicId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetSchematicPin>(e => {
            e.HasKey(x => new { x.SchematicId, x.PinTypeId });
            e.Property(x => x.SchematicId).ValueGeneratedNever();
            e.Property(x => x.PinTypeId).ValueGeneratedNever(); });

        mb.Entity<SdePlanetTypeResource>(e => {
            e.HasKey(x => new { x.PlanetTypeId, x.ResourceTypeId });
            e.Property(x => x.PlanetTypeId).ValueGeneratedNever();
            e.Property(x => x.ResourceTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeDogmaUnit>(e => {
            e.HasKey(x => x.UnitId);
            e.Property(x => x.UnitId).ValueGeneratedNever(); });

        mb.Entity<SdeIcon>(e => {
            e.HasKey(x => x.IconId);
            e.Property(x => x.IconId).ValueGeneratedNever(); });

        mb.Entity<SdeGraphic>(e => {
            e.HasKey(x => x.GraphicId);
            e.Property(x => x.GraphicId).ValueGeneratedNever(); });

        mb.Entity<SdeSkin>(e => {
            e.HasKey(x => x.SkinId);
            e.Property(x => x.SkinId).ValueGeneratedNever(); });

        mb.Entity<SdeSkinType>(e => {
            e.HasKey(x => new { x.SkinId, x.TypeId });
            e.Property(x => x.SkinId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<SdeSkinLicense>(e => {
            e.HasKey(x => x.LicenseTypeId);
            e.Property(x => x.LicenseTypeId).ValueGeneratedNever(); });

        mb.Entity<SdeName>(e => {
            e.HasKey(x => new { x.Kind, x.Id, x.Lang });
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("SdeNames"); });

        mb.Entity<SdeText>(e => {
            e.HasKey(x => new { x.Kind, x.Id, x.Lang });
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("SdeTexts"); });

        // ── Market Levels ────────────────────────────────────────────────
        mb.Entity<MarketLevelGroup>(e => { e.HasKey(x => x.Id); });
        mb.Entity<MarketLevelItem>(e =>  { e.HasKey(x => x.Id); });

        // ── Which client is doing the background work — single row, always Id = 1 ──

        // ⚠️ Named explicitly. EF takes the table name from the DbSet property, which would make
        // this "BackgroundWorkerStatuses" — while the DDL and every raw statement in WorkerLease
        // say "BackgroundWorkerStatus". A dev database hides that completely: PostgresSchema
        // created the singular one and the raw SQL finds it. A fresh EnsureCreated would build the
        // plural one beside it and leave the two halves of this feature reading different tables.
        mb.Entity<BackgroundWorkerStatus>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("BackgroundWorkerStatus"); });

        // ── What each background loop is doing, for windows on the other clients ──

        mb.Entity<WorkerActivity>(e => {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).ValueGeneratedNever();
            e.ToTable("WorkerActivity"); });

        // ── Hoboleaks tables ─────────────────────────────────────────────

        mb.Entity<HoboBuildInfo>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprint>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintActivity>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity });
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintProduct>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.ProductTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.ProductTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboBlueprintSkill>(e => {
            e.HasKey(x => new { x.TypeId, x.Activity, x.SkillTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.SkillTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboTypeMaterial>(e => {
            e.HasKey(x => new { x.TypeId, x.MaterialTypeId });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.MaterialTypeId).ValueGeneratedNever(); });

        mb.Entity<HoboRepackagedVolume>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever(); });

        mb.Entity<HoboCompressibleType>(e => {
            e.HasKey(x => x.SourceTypeId);
            e.Property(x => x.SourceTypeId).ValueGeneratedNever(); });

        // ── ESI polling entities ─────────────────────────────────────────

        mb.Entity<ApiCallRecord>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Endpoint });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiCallRecords"); });

        mb.Entity<ApiTimerSetting>(e => {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).ValueGeneratedNever();
            e.ToTable("ApiTimerSettings"); });

        mb.Entity<CharacterWalletBalance>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Division });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiWalletBalances"); });

        mb.Entity<StoredCharacterAttributes>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCharacterAttributes"); });

        mb.Entity<CharacterCloneState>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCloneStates"); });

        mb.Entity<StoredCharacterFatigue>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCharacterFatigues"); });

        mb.Entity<StoredSkill>(e => {
            e.HasKey(x => new { x.CharacterId, x.SkillId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.SkillId).ValueGeneratedNever();
            e.ToTable("EsiSkills"); });

        mb.Entity<StoredSkillQueueEntry>(e => {
            e.HasKey(x => new { x.CharacterId, x.QueuePosition });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiSkillQueue"); });

        mb.Entity<StoredJumpClone>(e => {
            e.HasKey(x => x.JumpCloneId);
            e.Property(x => x.JumpCloneId).ValueGeneratedNever();
            e.ToTable("EsiJumpClones"); });

        mb.Entity<StoredJumpCloneImplant>(e => {
            e.HasKey(x => new { x.JumpCloneId, x.TypeId });
            e.Property(x => x.JumpCloneId).ValueGeneratedNever();
            e.ToTable("EsiJumpCloneImplants"); });

        mb.Entity<StoredImplant>(e => {
            e.HasKey(x => new { x.CharacterId, x.TypeId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiImplants"); });

        mb.Entity<WalletJournalEntry>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.EsiId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.EsiId).ValueGeneratedNever();
            e.ToTable("EsiWalletJournal"); });

        mb.Entity<WalletTransaction>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.TransactionId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.TransactionId).ValueGeneratedNever();
            e.ToTable("EsiWalletTransactions"); });

        mb.Entity<IndustryJob>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.JobId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.JobId).ValueGeneratedNever();
            e.ToTable("EsiIndustryJobs"); });

        mb.Entity<MarketOrder>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.OrderId, x.IsHistory });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.OrderId).ValueGeneratedNever();
            e.ToTable("EsiMarketOrders"); });

        mb.Entity<ContractRecord>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ContractId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ContractId).ValueGeneratedNever();
            e.ToTable("EsiContracts"); });

        mb.Entity<ContractItem>(e => {
            e.HasKey(x => new { x.ContractId, x.RecordId });
            e.Property(x => x.ContractId).ValueGeneratedNever();
            e.Property(x => x.RecordId).ValueGeneratedNever();
            e.ToTable("EsiContractItems"); });

        mb.Entity<ContractPrice>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("ContractPrices"); });

        mb.Entity<ContractBpcPrice>(e => {
            e.HasKey(x => new { x.TypeId, x.Me });
            e.ToTable("ContractBpcPrices"); });

        mb.Entity<PriceOverride>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("PriceOverrides"); });

        mb.Entity<UniverseName>(e => {
            e.HasKey(x => x.EntityId);
            e.Property(x => x.EntityId).ValueGeneratedNever();
            e.ToTable("UniverseNames"); });

        mb.Entity<WalletBackfillState>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Kind, x.Division });
            e.ToTable("WalletBackfillState"); });

        mb.Entity<CharacterAsset>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ItemId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.ToTable("EsiAssets"); });

        // When each owner's assets were current, and what has been written on top since. An
        // entity that arrived after databases existed: created by hand in App.axaml.cs and
        // PostgresSchema as well.
        mb.Entity<AssetSnapshot>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Kind });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("AssetSnapshots"); });

        // When each order was first and last seen open. Created by hand in App.axaml.cs and
        // PostgresSchema as well.
        mb.Entity<MarketOrderSighting>(e => {
            e.HasKey(x => x.OrderId);
            e.Property(x => x.OrderId).ValueGeneratedNever();
            e.ToTable("MarketOrderSightings"); });

        mb.Entity<CharacterBlueprint>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ItemId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ItemId).ValueGeneratedNever();
            e.ToTable("EsiBlueprints"); });

        mb.Entity<CharacterMiningEntry>(e => {
            e.HasKey(x => new { x.CharacterId, x.Date, x.SolarSystemId, x.TypeId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiMining"); });

        mb.Entity<CharacterNotification>(e => {
            e.HasKey(x => new { x.CharacterId, x.NotificationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.NotificationId).ValueGeneratedNever();
            e.ToTable("EsiNotifications"); });

        mb.Entity<DismissedAlert>(e => {
            e.HasKey(x => new { x.CharacterId, x.NotificationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.NotificationId).ValueGeneratedNever();
            e.ToTable("DismissedAlerts"); });

        mb.Entity<ContactEntry>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.ContactId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.Property(x => x.ContactId).ValueGeneratedNever();
            e.ToTable("EsiContacts"); });

        mb.Entity<KillMailRef>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.KillMailId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiKillMailRefs"); });

        mb.Entity<KillMailDetail>(e => {
            e.HasKey(x => x.KillMailId);
            e.Property(x => x.KillMailId).ValueGeneratedNever();
            e.ToTable("KillMailDetails"); });

        mb.Entity<KillMailAttacker>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.ToTable("KillMailAttackers"); });

        mb.Entity<KillMailItem>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.ToTable("KillMailItems"); });

        mb.Entity<ZkbKillFlag>(e => {
            e.HasKey(x => x.KillMailId);
            e.Property(x => x.KillMailId).ValueGeneratedNever();
            e.ToTable("ZkbKillFlags"); });

        mb.Entity<PlanetaryColony>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryColonies"); });

        // The battles the user defined and kept. Mirrored by hand in App.axaml.cs (SQLite) and
        // PostgresSchema — EnsureCreated builds it only into a new database.
        mb.Entity<SavedBattle>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("SavedBattles"); });

        // Client layouts: the shapes, the desktops, their monitors and who runs where. Mirrored by
        // hand in App.axaml.cs (SQLite) and PostgresSchema — EnsureCreated builds them only into a
        // new database.
        mb.Entity<ClientLayout>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("ClientLayouts"); });
        mb.Entity<ClientLayoutDevice>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.ToTable("ClientLayoutDevices"); });
        mb.Entity<ClientLayoutProfile>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("ClientLayoutProfiles"); });
        mb.Entity<ClientLayoutMonitor>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DeviceId, x.ProfileId, x.HardwareKey }).IsUnique();
            e.ToTable("ClientLayoutMonitors"); });
        mb.Entity<ClientLayoutCharacter>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.MonitorId);
            e.ToTable("ClientLayoutCharacters"); });

        // Hauls ticked off at a loop's stops, until the asset poll catches up. Mirrored by hand in
        // App.axaml.cs (SQLite) and PostgresSchema — EnsureCreated builds it only into a new database.
        mb.Entity<HaulMark>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("HaulMarks"); });

        // What is in our courier contracts, entered by hand — ESI never lists it. Mirrored by hand
        // in App.axaml.cs (SQLite) and PostgresSchema — EnsureCreated builds it only into a new database.
        mb.Entity<CourierCargo>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ContractId);
            e.ToTable("CourierCargo"); });

        // Colony layouts, one colony replaced whole at a time. Mirrored by hand in App.axaml.cs
        // (SQLite) and PostgresSchema — EnsureCreated builds them only into a new database.
        mb.Entity<PlanetaryLayout>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryLayouts"); });

        mb.Entity<PlanetaryPin>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.PinId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.PinId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryPins"); });

        mb.Entity<PlanetaryPinContent>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.PinId, x.TypeId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.PinId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryPinContents"); });

        mb.Entity<PlanetaryRoute>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.RouteId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.RouteId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryRoutes"); });

        mb.Entity<PlanetaryLink>(e => {
            e.HasKey(x => new { x.CharacterId, x.PlanetId, x.SourcePinId, x.DestinationPinId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.Property(x => x.SourcePinId).ValueGeneratedNever();
            e.Property(x => x.DestinationPinId).ValueGeneratedNever();
            e.ToTable("EsiPlanetaryLinks"); });

        mb.Entity<PiColonyMovement>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("PiColonyMovements"); });

        mb.Entity<PiPlanetTaxRate>(e => {
            e.HasKey(x => x.PlanetId);
            e.Property(x => x.PlanetId).ValueGeneratedNever();
            e.ToTable("PiPlanetTaxRates"); });

        mb.Entity<AgentResearch>(e => {
            e.HasKey(x => new { x.CharacterId, x.AgentId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiAgentResearch"); });

        mb.Entity<LoyaltyPoint>(e => {
            e.HasKey(x => new { x.CharacterId, x.CorporationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiLoyaltyPoints"); });

        mb.Entity<NpcCorpProfile>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("EsiNpcCorpProfiles"); });

        mb.Entity<LpStoreOffer>(e => {
            e.HasKey(x => new { x.CorporationId, x.OfferId });
            e.Property(x => x.OfferId).ValueGeneratedNever();
            e.ToTable("EsiLpStoreOffers"); });

        mb.Entity<LpStoreOfferItem>(e => {
            e.HasKey(x => new { x.CorporationId, x.OfferId, x.TypeId });
            e.Property(x => x.OfferId).ValueGeneratedNever();
            e.ToTable("EsiLpStoreOfferItems"); });

        mb.Entity<LpStoreCorp>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("EsiLpStoreCorps"); });

        mb.Entity<LpCorpValue>(e => {
            e.HasKey(x => x.CorporationId);
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("LpCorpValues"); });

        mb.Entity<LpCorpValueSnapshot>(e => {
            e.HasKey(x => new { x.CorporationId, x.Date });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("LpCorpValueSnapshots"); });

        mb.Entity<CharacterMedal>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EsiMedals"); });

        mb.Entity<StandingEntry>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.FromId });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("EsiStandings"); });

        mb.Entity<CharacterTitle>(e => {
            e.HasKey(x => new { x.CharacterId, x.TitleId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiTitles"); });

        mb.Entity<CharacterRole>(e => {
            e.HasKey(x => new { x.CharacterId, x.Role, x.RoleType });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiRoles"); });

        mb.Entity<StoredFitting>(e => {
            e.HasKey(x => new { x.CharacterId, x.FittingId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.FittingId).ValueGeneratedNever();
            e.ToTable("EsiFittings"); });

        mb.Entity<FittingItem>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EsiFittingItems"); });

        // ── Corp entities ────────────────────────────────────────────────

        mb.Entity<CorpDivision>(e => {
            e.HasKey(x => new { x.CorporationId, x.Division, x.DivisionType });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.ToTable("EsiCorpDivisions"); });

        mb.Entity<CorpMember>(e => {
            e.HasKey(x => new { x.CorporationId, x.CharacterId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpMembers"); });

        mb.Entity<CorpMemberTracking>(e => {
            e.HasKey(x => new { x.CorporationId, x.CharacterId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpMemberTracking"); });

        mb.Entity<CorpMemberSession>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.CorporationId, x.CharacterId, x.LogonDate }).IsUnique()
             .HasDatabaseName("IX_EsiCorpMemberSessions_Key");
            e.ToTable("EsiCorpMemberSessions"); });

        mb.Entity<CorpMemberRole>(e => {
            e.HasKey(x => new { x.CorporationId, x.CharacterId, x.Role, x.RoleType });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpMemberRoles"); });

        mb.Entity<CorpTitle>(e => {
            e.HasKey(x => new { x.CorporationId, x.TitleId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.TitleId).ValueGeneratedNever();
            e.ToTable("EsiCorpTitles"); });

        mb.Entity<CorpMedal>(e => {
            e.HasKey(x => new { x.CorporationId, x.MedalId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.MedalId).ValueGeneratedNever();
            e.ToTable("EsiCorpMedals"); });

        mb.Entity<CorpStructure>(e => {
            e.HasKey(x => new { x.CorporationId, x.StructureId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiCorpStructures"); });

        mb.Entity<StructureName>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiStructureNames"); });

        mb.Entity<StructureNameFailure>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiStructureNameFailures"); });

        // The app's own structure record. StructureId is the in-game location id, so it is never
        // generated — a row's identity is the structure it describes.
        mb.Entity<Structure>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("Structures"); });

        mb.Entity<StructureFitting>(e => {
            e.HasKey(x => x.Id);
            // One module per slot: the unique index is what stops a double-click leaving two
            // modules in the same hole.
            e.HasIndex(x => new { x.StructureId, x.Band, x.SlotIndex }).IsUnique()
             .HasDatabaseName("IX_StructureFittings_Slot");
            e.ToTable("StructureFittings"); });

        mb.Entity<EveRefStructure>(e => {
            e.HasKey(x => x.StructureId);
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EveRefStructures"); });

        mb.Entity<IndyStructureService>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.StructureId);
            e.ToTable("IndyStructureServices"); });

        mb.Entity<CorpStarbase>(e => {
            e.HasKey(x => new { x.CorporationId, x.StarbaseId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StarbaseId).ValueGeneratedNever();
            e.ToTable("EsiCorpStarbases"); });

        mb.Entity<CorpStructureService>(e => {
            e.HasKey(x => new { x.CorporationId, x.StructureId, x.Name });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiCorpStructureServices"); });

        mb.Entity<CorpStarbaseDetail>(e => {
            e.HasKey(x => new { x.CorporationId, x.StarbaseId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StarbaseId).ValueGeneratedNever();
            e.ToTable("EsiCorpStarbaseDetails"); });

        mb.Entity<CorpFuelBay>(e => {
            e.HasKey(x => new { x.CorporationId, x.LocationId, x.TypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.LocationId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiCorpFuelBays"); });

        mb.Entity<CorpStructureFit>(e => {
            e.HasKey(x => new { x.CorporationId, x.StructureTypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.StructureTypeId).ValueGeneratedNever();
            e.ToTable("CorpStructureFits"); });

        mb.Entity<CorpSkyhook>(e => {
            e.HasKey(x => new { x.CorporationId, x.SkyhookId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.SkyhookId).ValueGeneratedNever();
            e.ToTable("EsiCorpSkyhooks"); });

        mb.Entity<CorpSkyhookReagent>(e => {
            e.HasKey(x => new { x.CorporationId, x.SkyhookId, x.TypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.SkyhookId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiCorpSkyhookReagents"); });

        mb.Entity<MumbleServer>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("MumbleServers"); });

        mb.Entity<MumbleUserVolume>(e => {
            e.HasKey(x => new { x.ServerId, x.UserKey });
            e.ToTable("MumbleUserVolumes"); });

        mb.Entity<MumbleDirectMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ServerId, x.PeerKey, x.Id }).HasDatabaseName("IX_MumbleDirectMessages_Peer");
            e.ToTable("MumbleDirectMessages"); });

        mb.Entity<JabberAccount>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("JabberAccounts"); });

        mb.Entity<JabberRoom>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AccountId, x.RoomJid }).IsUnique().HasDatabaseName("IX_JabberRooms_Room");
            e.ToTable("JabberRooms"); });

        mb.Entity<JabberStoredMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AccountId, x.DedupeKey }).IsUnique().HasDatabaseName("IX_JabberMessages_Dedupe");
            e.HasIndex(x => new { x.AccountId, x.Conversation, x.Id }).HasDatabaseName("IX_JabberMessages_Conversation");
            e.HasIndex(x => new { x.IsRead, x.IsAlert }).HasDatabaseName("IX_JabberMessages_Unread");
            e.ToTable("JabberMessages"); });

        mb.Entity<JabberLiveState>(e => {
            e.HasKey(x => new { x.AccountId, x.Part });
            e.ToTable("JabberLiveStates"); });

        mb.Entity<JabberCommand>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("JabberCommands"); });

        mb.Entity<EmotePack>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EmotePacks"); });

        mb.Entity<EmoteImage>(e => {
            e.HasKey(x => x.Hash);
            e.ToTable("EmoteImages"); });

        mb.Entity<EmoteCode>(e => {
            e.HasKey(x => new { x.PackId, x.Code });
            e.Property(x => x.PackId).ValueGeneratedNever();
            e.HasIndex(x => x.ImageHash).HasDatabaseName("IX_EmoteCodes_Image");
            e.ToTable("EmoteCodes"); });

        mb.Entity<JabberReaction>(e => {
            e.HasKey(x => new { x.AccountId, x.Conversation, x.Target, x.Sender });
            e.Property(x => x.AccountId).ValueGeneratedNever();
            e.ToTable("JabberReactions"); });

        mb.Entity<ChatAvatar>(e => {
            e.HasKey(x => x.Hash);
            e.ToTable("ChatAvatars"); });

        mb.Entity<ChatAvatarOwner>(e => {
            e.HasKey(x => new { x.Service, x.ServerId, x.Person });
            e.Property(x => x.ServerId).ValueGeneratedNever();
            e.ToTable("ChatAvatarOwners"); });

        mb.Entity<IrcServer>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("IrcServers"); });

        mb.Entity<IrcChannel>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ServerId, x.Name }).IsUnique().HasDatabaseName("IX_IrcChannels_Name");
            e.ToTable("IrcChannels"); });

        mb.Entity<IrcStoredMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ServerId, x.DedupeKey }).IsUnique().HasDatabaseName("IX_IrcMessages_Dedupe");
            e.HasIndex(x => new { x.ServerId, x.Conversation, x.Id }).HasDatabaseName("IX_IrcMessages_Conversation");
            e.HasIndex(x => new { x.IsRead, x.IsAlert }).HasDatabaseName("IX_IrcMessages_Unread");
            e.ToTable("IrcMessages"); });

        mb.Entity<IrcReaction>(e => {
            e.HasKey(x => new { x.ServerId, x.Conversation, x.Target, x.Sender });
            e.Property(x => x.ServerId).ValueGeneratedNever();
            e.ToTable("IrcReactions"); });

        mb.Entity<IrcLiveState>(e => {
            e.HasKey(x => new { x.ServerId, x.Part });
            e.Property(x => x.ServerId).ValueGeneratedNever();
            e.ToTable("IrcLiveStates"); });

        mb.Entity<IrcCommand>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("IrcCommands"); });

        mb.Entity<JabberEmotePack>(e => {
            e.HasKey(x => new { x.AccountId, x.PackId });
            e.Property(x => x.AccountId).ValueGeneratedNever();
            e.Property(x => x.PackId).ValueGeneratedNever();
            e.ToTable("JabberEmotePacks"); });

        mb.Entity<CharMercenaryDen>(e => {
            e.HasKey(x => new { x.CharacterId, x.DenId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.DenId).ValueGeneratedNever();
            e.ToTable("EsiMercenaryDens"); });

        mb.Entity<CharMercenaryOperation>(e => {
            e.HasKey(x => new { x.CharacterId, x.OperationId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiMercenaryOperations"); });

        mb.Entity<CorpFacility>(e => {
            e.HasKey(x => new { x.CorporationId, x.FacilityId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.FacilityId).ValueGeneratedNever();
            e.ToTable("EsiCorpFacilities"); });

        mb.Entity<CorpMiningExtraction>(e => {
            e.HasKey(x => new { x.CorporationId, x.MoonId, x.StructureId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.MoonId).ValueGeneratedNever();
            e.Property(x => x.StructureId).ValueGeneratedNever();
            e.ToTable("EsiCorpMiningExtractions"); });

        mb.Entity<CorpMiningObserver>(e => {
            e.HasKey(x => new { x.CorporationId, x.ObserverId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ObserverId).ValueGeneratedNever();
            e.ToTable("EsiCorpMiningObservers"); });

        // A new table rather than a new key on the old one: SQLite cannot change a primary key,
        // and the carry-over in App.axaml.cs / PostgresSchema moves the old rows across once.
        // The date third, so replacing an observer's recent days is a range on the key.
        mb.Entity<CorpMiningLedgerEntry>(e => {
            e.HasKey(x => new { x.CorporationId, x.ObserverId, x.LastUpdated, x.CharacterId,
                                x.RecordedCorporationId, x.TypeId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ObserverId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.RecordedCorporationId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("EsiCorpMiningLedgerDays"); });

        mb.Entity<CorpProject>(e => {
            e.HasKey(x => new { x.CorporationId, x.ProjectId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ProjectId).ValueGeneratedNever();
            e.ToTable("EsiCorpProjects"); });

        mb.Entity<CorpProjectContributor>(e => {
            e.HasKey(x => new { x.CorporationId, x.ProjectId, x.CharacterId });
            e.Property(x => x.CorporationId).ValueGeneratedNever();
            e.Property(x => x.ProjectId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiCorpProjectContributors"); });

        mb.Entity<CorpTop10Exclude>(e => {
            e.HasKey(x => new { x.EntityId, x.EntityType });
            e.Property(x => x.EntityId).ValueGeneratedNever();
            e.ToTable("CorpTop10Excludes"); });

        mb.Entity<EveMailHeader>(e => {
            e.HasKey(x => new { x.MailId, x.CharacterId });
            e.Property(x => x.MailId).ValueGeneratedNever();
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("EsiMailHeaders"); });

        mb.Entity<EveMailBody>(e => {
            e.HasKey(x => x.MailId);
            e.Property(x => x.MailId).ValueGeneratedNever();
            e.ToTable("EsiMailBodies"); });

        mb.Entity<EveMailRecipientEntry>(e => {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.ToTable("EsiMailRecipients"); });

        mb.Entity<EveMailLabelEntry>(e => {
            e.HasKey(x => new { x.CharacterId, x.LabelId });
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Property(x => x.LabelId).ValueGeneratedNever();
            e.ToTable("EsiMailLabels"); });

        mb.Entity<NetWorthSnapshot>(e => {
            e.HasKey(x => new { x.OwnerId, x.OwnerType, x.Date });
            e.Property(x => x.OwnerId).ValueGeneratedNever();
            e.ToTable("NetWorthSnapshots"); });

        mb.Entity<TypePriceSnapshot>(e => {
            e.HasKey(x => new { x.TypeId, x.Date });
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("TypePriceSnapshots"); });

        mb.Entity<AcquisitionCost>(e => {
            e.HasKey(x => x.TypeId);
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("AcquisitionCosts"); });

        mb.Entity<TrackedOrder>(e => {
            e.HasKey(x => x.Id);
            e.Ignore(x => x.IsBuy);
            e.Ignore(x => x.AsksMore);
            e.ToTable("TrackedOrders"); });

        mb.Entity<Store>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("Stores"); });

        mb.Entity<SlackWebhook>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("SlackWebhooks"); });

        mb.Entity<DiscordWebhook>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("DiscordWebhooks"); });

        mb.Entity<ScheduledTask>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("ScheduledTasks"); });

        mb.Entity<StoreSender>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("StoreSenders"); });

        // A store's listings, sell and buy. Mirrored by hand in App.axaml.cs (SQLite) and
        // PostgresSchema — EnsureCreated builds it only into a new database.
        mb.Entity<StorePosting>(e => {
            e.HasKey(x => x.Id);
            e.Ignore(x => x.IsBuy);
            e.Ignore(x => x.CapsAtNeed);
            e.HasIndex(x => x.StoreId);
            e.ToTable("StorePostings"); });

        mb.Entity<StoreMail>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("StoreMails"); });

        mb.Entity<StoreWebPush>(e => {
            e.HasKey(x => new { x.StoreId, x.OrderId });
            e.ToTable("StoreWebPushes"); });

        mb.Entity<StoreWebEvent>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.StoreId, x.Seq }).HasDatabaseName("IX_StoreWebEvents_Store_Seq");
            e.ToTable("StoreWebEvents"); });

        mb.Entity<StoreWebAsset>(e => {
            e.HasKey(x => new { x.StoreId, x.Kind });
            e.ToTable("StoreWebAssets"); });

        mb.Entity<OrderLabel>(e => {
            e.HasKey(x => new { x.OrderId, x.Label });
            e.ToTable("OrderLabels"); });

        mb.Entity<SaleLabel>(e => {
            e.HasKey(x => new { x.Kind, x.SaleId, x.Label });
            e.ToTable("SaleLabels"); });

        mb.Entity<AppErrorEntry>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("AppErrorLog"); });

        mb.Entity<StandingBuyOrder>(e => {
            e.HasKey(x => x.Id);
            // One standing order per type per location — a second would just be a
            // duplicate row matching the same live orders.
            e.HasIndex(x => new { x.TypeId, x.LocationId }).IsUnique(); });

        mb.Entity<WorklistMarketAlt>(e => {
            e.HasKey(x => x.Id);
            // One character per location: the desk answers "who works here", and two
            // answers for one station is not a routing rule, it is an ambiguity.
            e.HasIndex(x => x.LocationId).IsUnique(); });

        mb.Entity<WorklistInvRule>(e => {
            e.HasKey(x => x.Id); });

        mb.Entity<WorklistCorpAlt>(e => {
            e.HasKey(x => x.Id);
            // One maintainer per corporation, for the same reason a station has one trader.
            e.HasIndex(x => x.CorporationId).IsUnique(); });

        mb.Entity<WorklistStationLevel>(e => {
            e.HasKey(x => x.Id);
            // One row per group per station; a station may hold several groups.
            e.HasIndex(x => new { x.GroupId, x.LocationId }).IsUnique(); });

        mb.Entity<WorklistCharacterLevel>(e => {
            e.HasKey(x => x.Id);
            // One row per group per character per station.
            // The name App.axaml.cs and PostgresSchema give it, so a fresh install builds it once.
            e.HasIndex(x => new { x.GroupId, x.LocationId, x.CharacterId }).IsUnique()
             .HasDatabaseName("IX_WorklistCharacterLevels_Group_Location_Character"); });

        mb.Entity<WorklistIndyScopeStation>(e => {
            e.HasKey(x => x.Id);
            // One row per station: adding Jita twice is not two scopes.
            e.HasIndex(x => x.LocationId).IsUnique(); });

        mb.Entity<WorklistIndyChar>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CharacterId).IsUnique(); });

        mb.Entity<WorklistItemState>(e => {
            e.HasKey(x => x.Key); });

        mb.Entity<CharacterStatus>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.Ignore(x => x.IsDocked); });

        mb.Entity<GameLogFile>(e => {
            e.HasKey(x => x.Path);
            e.Property(x => x.Path).ValueGeneratedNever(); });

        mb.Entity<GameLogEvent>(e => {
            e.HasKey(x => x.Id);
            // Re-importing a file must not duplicate rows.
            e.HasIndex(x => new { x.SourceFile, x.LineNumber }).IsUnique();
            e.HasIndex(x => x.OccurredAt);
            e.HasIndex(x => new { x.CharacterId, x.Kind }); });

        mb.Entity<ChatLogFile>(e => {
            e.HasKey(x => x.Path);
            e.Property(x => x.Path).ValueGeneratedNever(); });

        mb.Entity<ChatMessage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SourceFile, x.LineNumber }).IsUnique();
            e.HasIndex(x => x.OccurredAt);
            // Also what the import's duplicate check reads: the same conversation logged by a
            // second character, or imported from another PC's folder, is found by channel and
            // time rather than by file, which cannot see across files at all.
            e.HasIndex(x => new { x.ChannelName, x.OccurredAt }); });

        mb.Entity<IntelReport>(e => {
            e.HasKey(x => x.Id);
            // Re-parsing cannot duplicate. Partial: a paste has no chat message behind it and is
            // stored with ChatMessageId 0, any number of times.
            e.HasIndex(x => x.ChatMessageId).IsUnique().HasFilter("\"ChatMessageId\" > 0")
             .HasDatabaseName("IX_IntelReports_ChatMessage");
            e.HasIndex(x => new { x.SystemId, x.ReportedAt })     // the overlays' query
             .HasDatabaseName("IX_IntelReports_System_Time");
            e.HasIndex(x => new { x.Obsolete, x.ReportedAt }).HasDatabaseName("IX_IntelReports_Obsolete_Time");
            e.HasIndex(x => x.ReportedAt).HasDatabaseName("IX_IntelReports_Time");
            // A follow-up's parent: the same reporter in the same channel, just before.
            e.HasIndex(x => new { x.ChannelName, x.ReporterName, x.ReportedAt }).HasDatabaseName("IX_IntelReports_Reporter"); });

        mb.Entity<IntelLastSeen>(e => {
            e.ToTable("IntelLastSeen");
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.HasIndex(x => x.SeenAt).HasDatabaseName("IX_IntelLastSeen_SeenAt");
            e.HasIndex(x => new { x.SystemId, x.SeenAt }).HasDatabaseName("IX_IntelLastSeen_System");
            e.HasIndex(x => x.WrittenAt).HasDatabaseName("IX_IntelLastSeen_WrittenAt");
            e.HasIndex(x => x.Name).HasDatabaseName("IX_IntelLastSeen_Name");
            e.HasIndex(x => x.CorporationId).HasDatabaseName("IX_IntelLastSeen_Corporation");
            e.HasIndex(x => x.AllianceId).HasDatabaseName("IX_IntelLastSeen_Alliance"); });

        mb.Entity<IntelWatchEntry>(e => {
            e.HasKey(x => x.Id);
            // One entry per thing watched: choosing again changes its mode, never adds a second.
            e.HasIndex(x => new { x.Kind, x.EntityId }).IsUnique().HasDatabaseName("IX_IntelWatchEntries_Kind_Entity"); });

        mb.Entity<CharacterRoute>(e => {
            // One row per character: a route sent replaces the one before.
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever();
            e.ToTable("CharacterRoutes"); });

        mb.Entity<EveScoutConnection>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EveScoutConnections"); });

        mb.Entity<LinkedSource>(e => {
            e.HasKey(x => x.Source);
            e.ToTable("LinkedSources"); });

        mb.Entity<LinkedAccount>(e => {
            e.HasKey(x => new { x.Source, x.AccountId });
            e.ToTable("LinkedAccounts"); });

        mb.Entity<LinkedCharacter>(e => {
            e.HasKey(x => new { x.Source, x.CharacterId });
            // An account's characters, which is what every reader asks for.
            e.HasIndex(x => new { x.Source, x.AccountId }).HasDatabaseName("IX_LinkedCharacters_Account");
            e.ToTable("LinkedCharacters"); });

        // ⚠️ Holds each connector's key: hidden from the AI agent (AgentSchema.ConnectorsTable).
        mb.Entity<ConnectorEntry>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("Connectors"); });

        mb.Entity<EveScoutStorm>(e => {
            e.HasKey(x => x.Id);
            e.ToTable("EveScoutStorms"); });

        mb.Entity<ManualJumpBridge>(e => {
            e.HasKey(x => x.Id);
            // One row per pair: From is always the lower system id, so the pair entered the other
            // way round is refused rather than stored twice.
            e.HasIndex(x => new { x.FromSystemId, x.ToSystemId }).IsUnique()
             .HasDatabaseName("IX_ManualJumpBridges_Pair"); });

        mb.Entity<NameLookupMiss>(e => {
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).ValueGeneratedNever(); });

        mb.Entity<CharacterAffiliation>(e => {
            e.HasKey(x => x.CharacterId);
            e.Property(x => x.CharacterId).ValueGeneratedNever(); });

        mb.Entity<IntelReportCharacter>(e => {
            e.HasKey(x => new { x.IntelReportId, x.CharacterId });
            e.HasIndex(x => x.CharacterId); });                   // "where was this pilot last seen"

        mb.Entity<SaleExclusion>(e => {
            e.HasKey(x => new { x.Kind, x.SaleId }); });

        mb.Entity<Alarm>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Enabled); });

        mb.Entity<AlarmAction>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.AlarmId); });

        mb.Entity<AlarmSeenKey>(e => {
            e.HasKey(x => new { x.AlarmId, x.MatchKey });
            // Pruning walks the ledger oldest-first per alarm.
            e.HasIndex(x => new { x.AlarmId, x.FirstSeenAt }).HasDatabaseName("IX_AlarmSeenKeys_Alarm_Seen"); });

        mb.Entity<AlarmEvent>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AlarmId, x.FiredAt }).HasDatabaseName("IX_AlarmEvents_Alarm_Fired"); });

        mb.Entity<AlarmAlert>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Dismissed, x.CreatedAt }).HasDatabaseName("IX_AlarmAlerts_Dismissed_Created"); });

        mb.Entity<AlarmSnooze>(e => {
            e.HasKey(x => new { x.AlarmId, x.ScopeKey }); });

        // ── Agent telemetry ──────────────────────────────────────────────
        //
        // Indexed on the time column because every question asked of these tables is bounded
        // by one — spend this week, the last N turns, what the retention sweep may delete.
        mb.Entity<AgentInteraction>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.StartedAt);
            e.HasIndex(x => new { x.ConversationId, x.StartedAt }).HasDatabaseName("IX_AgentInteractions_Conversation"); });

        mb.Entity<AgentToolCall>(e => {
            e.HasKey(x => x.Id);
            // ⚠️ InteractionId first: this is read as "the calls belonging to that turn", and a
            // time-first index would not serve it. See the KillMailAttackers note — the same
            // column order mistake took an entity tab from 1.7s to over ten minutes.
            e.HasIndex(x => new { x.InteractionId, x.Sequence }).HasDatabaseName("IX_AgentToolCalls_Interaction");
            e.HasIndex(x => x.OccurredAt); });

        mb.Entity<ServiceUsage>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OccurredAt);
            e.HasIndex(x => new { x.Kind, x.OccurredAt }); });

        mb.Entity<ServiceRate>(e => {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Kind, x.Provider, x.Model }).IsUnique().HasDatabaseName("IX_ServiceRates_Key");
            // ⚠️ Explicit precision. A rate is 0.000003 USD per token, and the provider default
            // for decimal would round that to nothing on some engines.
            e.Property(x => x.InputPerUnit)     .HasPrecision(18, 10);
            e.Property(x => x.OutputPerUnit)    .HasPrecision(18, 10);
            e.Property(x => x.CacheReadPerUnit) .HasPrecision(18, 10);
            e.Property(x => x.CacheWritePerUnit).HasPrecision(18, 10); });

        mb.Entity<MarketTypeHistory>(e => {
            e.HasKey(x => new { x.RegionId, x.TypeId, x.Date });
            e.Property(x => x.RegionId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.Property(x => x.Date).ValueGeneratedNever();
            e.ToTable("MarketTypeHistories"); });

        mb.Entity<MarketHistoryFetch>(e => {
            e.HasKey(x => new { x.RegionId, x.TypeId });
            e.Property(x => x.RegionId).ValueGeneratedNever();
            e.Property(x => x.TypeId).ValueGeneratedNever();
            e.ToTable("MarketHistoryFetches"); });

        mb.Entity<PriceHistoryRegion>(e => {
            e.HasKey(x => x.RegionId);
            e.Property(x => x.RegionId).ValueGeneratedNever();
            e.ToTable("PriceHistoryRegions"); });
    }
}
