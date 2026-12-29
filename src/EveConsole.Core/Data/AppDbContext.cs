using EveConsole.Models;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

public partial class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    /// <summary>For the two contexts the migrations hang on (MigrationContexts.cs).</summary>
    protected AppDbContext(DbContextOptions options) : base(options) { }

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
    public DbSet<PiSavedTemplate>            PiTemplates             => Set<PiSavedTemplate>();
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
    public DbSet<SystemSignature>      SystemSignatures      => Set<SystemSignature>();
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
    public DbSet<SavedFilter>           SavedFilters           => Set<SavedFilter>();
    public DbSet<SavedRoute>            SavedRoutes            => Set<SavedRoute>();
    public DbSet<SavedProductionPlan>   SavedProductionPlans   => Set<SavedProductionPlan>();
    public DbSet<SkillPlan>             SkillPlans             => Set<SkillPlan>();
    public DbSet<SkillPlanLevel>        SkillPlanLevels        => Set<SkillPlanLevel>();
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

    // The SDE's names in the client's other languages, for display.
    public DbSet<SdeName>               SdeNames               => Set<SdeName>();

    // And its descriptions, which are too large to load the way the names are — read a row at a
    // time.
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
    // Places a posting lists whatever is found in.
    public DbSet<SalePostingLocation> SalePostingLocations => Set<SalePostingLocation>();

    // ── Stores (EVE mail order desk) ────────────────────────────────────────
    public DbSet<Store>       Stores       => Set<Store>();
    public DbSet<SlackWebhook>  SlackWebhooks  => Set<SlackWebhook>();
    public DbSet<DiscordWebhook> DiscordWebhooks => Set<DiscordWebhook>();
    public DbSet<NtfyTopic>     NtfyTopics     => Set<NtfyTopic>();
    public DbSet<CompanionDevice> CompanionDevices => Set<CompanionDevice>();
    public DbSet<CompanionOffer>  CompanionOffers  => Set<CompanionOffer>();
    public DbSet<ScheduledTask> ScheduledTasks => Set<ScheduledTask>();
    public DbSet<StoreSender> StoreSenders => Set<StoreSender>();
    public DbSet<StorePosting> StorePostings => Set<StorePosting>();
    public DbSet<StoreMail>   StoreMails   => Set<StoreMail>();

    // The web channel's ledger and log.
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
    public DbSet<AgentInteraction> AgentInteractions => Set<AgentInteraction>();
    public DbSet<AgentToolCall>    AgentToolCalls    => Set<AgentToolCall>();
    public DbSet<ServiceUsage>     ServiceUsage      => Set<ServiceUsage>();
    public DbSet<ServiceRate>      ServiceRates      => Set<ServiceRate>();

    // ── App settings ─────────────────────────────────────────────────────────
    public DbSet<AlertSettings>      AlertSettings       => Set<AlertSettings>();
    public DbSet<AppPreference>      AppPreferences      => Set<AppPreference>();

    /// <summary>
    /// How each entity maps to its table, one file per area in Data/Model.
    ///
    /// <para>⚠️ A change here is a schema change, and needs a migration for each engine beside it:
    /// see "Schema changes" in CONTRIBUTING.md. The unit tests fail until both are there.</para>
    /// </summary>
    protected override void OnModelCreating(ModelBuilder mb)
    {
        ConfigureApp(mb);
        ConfigureCharacters(mb);
        ConfigureCorporations(mb);
        ConfigureStructures(mb);
        ConfigurePlanets(mb);
        ConfigureKills(mb);
        ConfigureMarket(mb);
        ConfigureSales(mb);
        ConfigureWorklist(mb);
        ConfigureMap(mb);
        ConfigureIntel(mb);
        ConfigureAlarms(mb);
        ConfigureChat(mb);
        ConfigureAgent(mb);
        ConfigureGameData(mb);
    }
}
