using System.Text.Json;
using System.Text.Json.Serialization;

namespace EveConsole.Models;

// ── Wallet ───────────────────────────────────────────────────────────────────

public record EsiWalletJournalEntry(
    [property: JsonPropertyName("id")]              long    Id,
    [property: JsonPropertyName("date")]            DateTimeOffset Date,
    [property: JsonPropertyName("ref_type")]        string  RefType,
    [property: JsonPropertyName("first_party_id")]  long?   FirstPartyId,
    [property: JsonPropertyName("second_party_id")] long?   SecondPartyId,
    [property: JsonPropertyName("amount")]          double? Amount,
    [property: JsonPropertyName("balance")]         double? Balance,
    [property: JsonPropertyName("description")]     string? Description,
    [property: JsonPropertyName("reason")]          string? Reason,
    [property: JsonPropertyName("tax")]             double? Tax,
    [property: JsonPropertyName("tax_receiver_id")] long?   TaxReceiverId,
    [property: JsonPropertyName("context_id")]      long?   ContextId,
    [property: JsonPropertyName("context_id_type")] string? ContextIdType
);

public record EsiWalletTransaction(
    [property: JsonPropertyName("transaction_id")] long   TransactionId,
    [property: JsonPropertyName("date")]           DateTimeOffset Date,
    [property: JsonPropertyName("client_id")]      long   ClientId,
    [property: JsonPropertyName("location_id")]    long   LocationId,
    [property: JsonPropertyName("quantity")]       int    Quantity,
    [property: JsonPropertyName("type_id")]        int    TypeId,
    [property: JsonPropertyName("unit_price")]     double UnitPrice,
    [property: JsonPropertyName("is_buy")]         bool   IsBuy,
    [property: JsonPropertyName("is_personal")]    bool   IsPersonal,
    [property: JsonPropertyName("journal_ref_id")] long   JournalRefId
);

// ── Industry ─────────────────────────────────────────────────────────────────

public record EsiIndustryJob(
    [property: JsonPropertyName("job_id")]               int    JobId,
    [property: JsonPropertyName("installer_id")]         long   InstallerId,
    [property: JsonPropertyName("facility_id")]          long   FacilityId,
    [property: JsonPropertyName("station_id")]           long   StationId,
    [property: JsonPropertyName("activity_id")]          int    ActivityId,
    [property: JsonPropertyName("blueprint_id")]         long   BlueprintId,
    [property: JsonPropertyName("blueprint_type_id")]    int    BlueprintTypeId,
    [property: JsonPropertyName("blueprint_location_id")]long   BlueprintLocationId,
    [property: JsonPropertyName("output_location_id")]   long   OutputLocationId,
    [property: JsonPropertyName("runs")]                 int    Runs,
    [property: JsonPropertyName("cost")]                 double Cost,
    [property: JsonPropertyName("licensed_runs")]        int?   LicensedRuns,
    [property: JsonPropertyName("probability")]          float? Probability,
    [property: JsonPropertyName("product_type_id")]      int?   ProductTypeId,
    [property: JsonPropertyName("status")]               string Status,
    [property: JsonPropertyName("duration")]             int    Duration,
    [property: JsonPropertyName("start_date")]           DateTimeOffset StartDate,
    [property: JsonPropertyName("end_date")]             DateTimeOffset EndDate,
    [property: JsonPropertyName("pause_date")]           DateTimeOffset? PauseDate,
    [property: JsonPropertyName("completed_date")]       DateTimeOffset? CompletedDate,
    [property: JsonPropertyName("completed_character_id")]long? CompletedCharacterId,
    [property: JsonPropertyName("successful_runs")]      int?   SuccessfulRuns
);

// ── Active ship + location ──────────────────────────────────────────────────────
// ESI omits a character's active ship from the assets endpoint, so we pull these two
// and synthesize an asset for the hull (see EsiPollingService.FetchAssetsAsync).

public record EsiCharacterShip(
    [property: JsonPropertyName("ship_item_id")] long   ShipItemId,
    [property: JsonPropertyName("ship_name")]    string ShipName,
    [property: JsonPropertyName("ship_type_id")] int    ShipTypeId);

public record EsiCharacterLocation(
    [property: JsonPropertyName("solar_system_id")] int   SolarSystemId,
    [property: JsonPropertyName("station_id")]      int?  StationId,
    [property: JsonPropertyName("structure_id")]    long? StructureId);

// ── Market orders ─────────────────────────────────────────────────────────────

public record EsiMarketOrder(
    [property: JsonPropertyName("order_id")]      long    OrderId,
    [property: JsonPropertyName("type_id")]       int     TypeId,
    [property: JsonPropertyName("location_id")]   long    LocationId,
    [property: JsonPropertyName("volume_total")]  int     VolumeTotal,
    [property: JsonPropertyName("volume_remain")] int     VolumeRemain,
    [property: JsonPropertyName("min_volume")]    int     MinVolume,
    [property: JsonPropertyName("price")]         double  Price,
    [property: JsonPropertyName("is_buy_order")]  bool    IsBuyOrder,
    [property: JsonPropertyName("duration")]      int     Duration,
    [property: JsonPropertyName("issued")]        DateTimeOffset Issued,
    [property: JsonPropertyName("range")]         string  Range,
    [property: JsonPropertyName("escrow")]        double? Escrow,
    [property: JsonPropertyName("is_corporation")]bool?   IsCorporation,
    [property: JsonPropertyName("region_id")]     int?    RegionId,
    [property: JsonPropertyName("state")]         string? State,
    [property: JsonPropertyName("issued_by")]     long?   IssuedBy = null
);

// ── Contracts ─────────────────────────────────────────────────────────────────

public record EsiContractData(
    [property: JsonPropertyName("contract_id")]         int    ContractId,
    [property: JsonPropertyName("issuer_id")]           long   IssuerId,
    [property: JsonPropertyName("issuer_corporation_id")]int   IssuerCorporationId,
    [property: JsonPropertyName("assignee_id")]         long?  AssigneeId,
    [property: JsonPropertyName("acceptor_id")]         long?  AcceptorId,
    [property: JsonPropertyName("start_location_id")]   long?  StartLocationId,
    [property: JsonPropertyName("end_location_id")]     long?  EndLocationId,
    [property: JsonPropertyName("type")]                string Type,
    [property: JsonPropertyName("status")]              string Status,
    [property: JsonPropertyName("title")]               string? Title,
    [property: JsonPropertyName("for_corporation")]     bool   ForCorporation,
    [property: JsonPropertyName("availability")]        string Availability,
    [property: JsonPropertyName("date_issued")]         DateTimeOffset DateIssued,
    [property: JsonPropertyName("date_expired")]        DateTimeOffset? DateExpired,
    [property: JsonPropertyName("date_accepted")]       DateTimeOffset? DateAccepted,
    [property: JsonPropertyName("date_completed")]      DateTimeOffset? DateCompleted,
    [property: JsonPropertyName("days_to_complete")]    int    DaysToComplete,
    [property: JsonPropertyName("price")]               double Price,
    [property: JsonPropertyName("reward")]              double Reward,
    [property: JsonPropertyName("collateral")]          double Collateral,
    [property: JsonPropertyName("buyout")]              double Buyout,
    [property: JsonPropertyName("volume")]              double Volume
);

// Personal / corp contract item (/characters|corporations/{id}/contracts/{cid}/items/)
public record EsiContractItem(
    [property: JsonPropertyName("record_id")]   long  RecordId,
    [property: JsonPropertyName("type_id")]     int   TypeId,
    [property: JsonPropertyName("quantity")]    long  Quantity,
    [property: JsonPropertyName("is_included")] bool  IsIncluded,
    [property: JsonPropertyName("is_singleton")]bool  IsSingleton,
    [property: JsonPropertyName("raw_quantity")]int?  RawQuantity
);

// Public contract list entry (/contracts/public/{region_id}/)
public record EsiPublicContract(
    [property: JsonPropertyName("contract_id")]          int    ContractId,
    [property: JsonPropertyName("type")]                 string Type,
    [property: JsonPropertyName("issuer_id")]            long   IssuerId,
    [property: JsonPropertyName("issuer_corporation_id")]int   IssuerCorporationId,
    [property: JsonPropertyName("start_location_id")]    long?  StartLocationId,
    [property: JsonPropertyName("end_location_id")]      long?  EndLocationId,
    [property: JsonPropertyName("title")]                string? Title,
    [property: JsonPropertyName("date_issued")]          DateTimeOffset DateIssued,
    [property: JsonPropertyName("date_expired")]         DateTimeOffset? DateExpired,
    [property: JsonPropertyName("days_to_complete")]     int    DaysToComplete,
    [property: JsonPropertyName("price")]                double Price,
    [property: JsonPropertyName("reward")]               double Reward,
    [property: JsonPropertyName("collateral")]           double Collateral,
    [property: JsonPropertyName("buyout")]               double Buyout,
    [property: JsonPropertyName("volume")]               double Volume
);

// Public contract item (/contracts/public/items/{contract_id}/)
public record EsiPublicContractItem(
    [property: JsonPropertyName("record_id")]           long RecordId,
    [property: JsonPropertyName("type_id")]             int  TypeId,
    [property: JsonPropertyName("quantity")]            long Quantity,
    [property: JsonPropertyName("is_included")]         bool IsIncluded,
    [property: JsonPropertyName("is_blueprint_copy")]   bool? IsBlueprintCopy,
    [property: JsonPropertyName("material_efficiency")] int? MaterialEfficiency,
    [property: JsonPropertyName("time_efficiency")]     int? TimeEfficiency,
    [property: JsonPropertyName("runs")]                int? Runs
);

// ── Assets & blueprints ───────────────────────────────────────────────────────

public record EsiAsset(
    [property: JsonPropertyName("item_id")]          long   ItemId,
    [property: JsonPropertyName("type_id")]          int    TypeId,
    [property: JsonPropertyName("location_id")]      long   LocationId,
    [property: JsonPropertyName("location_type")]    string LocationType,
    [property: JsonPropertyName("location_flag")]    string LocationFlag,
    [property: JsonPropertyName("quantity")]         int    Quantity,
    [property: JsonPropertyName("is_singleton")]     bool   IsSingleton,
    [property: JsonPropertyName("is_blueprint_copy")]bool?  IsBlueprintCopy
);

public record EsiBlueprintData(
    [property: JsonPropertyName("item_id")]             long   ItemId,
    [property: JsonPropertyName("type_id")]             int    TypeId,
    [property: JsonPropertyName("location_id")]         long   LocationId,
    [property: JsonPropertyName("location_flag")]       string LocationFlag,
    [property: JsonPropertyName("quantity")]            int    Quantity,
    [property: JsonPropertyName("time_efficiency")]     int    TimeEfficiency,
    [property: JsonPropertyName("material_efficiency")] int    MaterialEfficiency,
    [property: JsonPropertyName("runs")]                int    Runs
);

// ── Attributes ────────────────────────────────────────────────────────────────

public record EsiCharacterAttributesData(
    [property: JsonPropertyName("charisma")]     int   Charisma,
    [property: JsonPropertyName("intelligence")] int   Intelligence,
    [property: JsonPropertyName("memory")]       int   Memory,
    [property: JsonPropertyName("perception")]   int   Perception,
    [property: JsonPropertyName("willpower")]    int   Willpower,
    [property: JsonPropertyName("bonus_remaps")] int   BonusRemaps,
    [property: JsonPropertyName("last_remap_date")]             DateTimeOffset? LastRemapDate,
    [property: JsonPropertyName("accruing_remap_cooldown_date")]DateTimeOffset? AccruingRemapCooldownDate
);

// ── Clones ────────────────────────────────────────────────────────────────────

public record EsiClonesData(
    [property: JsonPropertyName("home_location")]            EsiHomeLocation?       HomeLocation,
    [property: JsonPropertyName("jump_clones")]              List<EsiJumpCloneData> JumpClones,
    [property: JsonPropertyName("last_clone_jump_date")]     DateTimeOffset?        LastCloneJumpDate,
    [property: JsonPropertyName("last_station_change_date")] DateTimeOffset?        LastStationChangeDate
);

public record EsiHomeLocation(
    [property: JsonPropertyName("location_id")]   long   LocationId,
    [property: JsonPropertyName("location_type")] string LocationType
);

public record EsiJumpCloneData(
    [property: JsonPropertyName("jump_clone_id")] int       JumpCloneId,
    [property: JsonPropertyName("location_id")]   long      LocationId,
    [property: JsonPropertyName("location_type")] string    LocationType,
    [property: JsonPropertyName("name")]          string?   Name,
    [property: JsonPropertyName("implants")]      List<int> Implants
);

// ── Fatigue ───────────────────────────────────────────────────────────────────

public record EsiFatigueData(
    [property: JsonPropertyName("last_jump_date")]           DateTimeOffset? LastJumpDate,
    [property: JsonPropertyName("jump_fatigue_expire_date")] DateTimeOffset? JumpFatigueExpireDate,
    [property: JsonPropertyName("last_update_date")]         DateTimeOffset? LastUpdateDate
);

// ── Mining ────────────────────────────────────────────────────────────────────

public record EsiMiningData(
    [property: JsonPropertyName("date")]            string Date,   // "YYYY-MM-DD"
    [property: JsonPropertyName("solar_system_id")] int    SolarSystemId,
    [property: JsonPropertyName("type_id")]         int    TypeId,
    [property: JsonPropertyName("quantity")]        long   Quantity
);

// ── Notifications ─────────────────────────────────────────────────────────────

public record EsiNotificationData(
    [property: JsonPropertyName("notification_id")] long          NotificationId,
    [property: JsonPropertyName("type")]            string        Type,
    [property: JsonPropertyName("sender_id")]       long          SenderId,
    [property: JsonPropertyName("sender_type")]     string        SenderType,
    [property: JsonPropertyName("timestamp")]       DateTimeOffset Timestamp,
    [property: JsonPropertyName("is_read")]         bool?         IsRead,
    [property: JsonPropertyName("text")]            string?       Text
);

// ── Contacts ─────────────────────────────────────────────────────────────────

public record EsiContactData(
    [property: JsonPropertyName("contact_id")]   long      ContactId,
    [property: JsonPropertyName("contact_type")] string    ContactType,
    [property: JsonPropertyName("standing")]     float     Standing,
    [property: JsonPropertyName("is_watched")]   bool?     IsWatched,
    [property: JsonPropertyName("is_blocked")]   bool?     IsBlocked,
    [property: JsonPropertyName("label_ids")]    List<long>? LabelIds
);

// ── Kill mails ────────────────────────────────────────────────────────────────

public record EsiKillMailRef(
    [property: JsonPropertyName("killmail_id")]   int    KillMailId,
    [property: JsonPropertyName("killmail_hash")] string KillMailHash
);

public record EsiKillMailFull(
    [property: JsonPropertyName("killmail_id")]     int                    KillMailId,
    [property: JsonPropertyName("killmail_time")]   DateTimeOffset         KillMailTime,
    [property: JsonPropertyName("solar_system_id")] int                    SolarSystemId,
    [property: JsonPropertyName("moon_id")]         int?                   MoonId,
    [property: JsonPropertyName("war_id")]          int?                   WarId,
    [property: JsonPropertyName("victim")]          EsiKillVictim?         Victim,
    [property: JsonPropertyName("attackers")]       List<EsiKillAttacker>? Attackers
);

public record EsiKillVictim(
    [property: JsonPropertyName("character_id")]   long?             CharacterId,
    [property: JsonPropertyName("corporation_id")] long?             CorporationId,
    [property: JsonPropertyName("alliance_id")]    long?             AllianceId,
    [property: JsonPropertyName("faction_id")]     int?              FactionId,
    [property: JsonPropertyName("ship_type_id")]   int               ShipTypeId,
    [property: JsonPropertyName("damage_taken")]   int               DamageTaken,
    [property: JsonPropertyName("items")]          List<EsiKillItem>? Items,
    [property: JsonPropertyName("position")]       EsiKillPosition?   Position
);

public record EsiKillAttacker(
    [property: JsonPropertyName("character_id")]    long?  CharacterId,
    [property: JsonPropertyName("corporation_id")]  long?  CorporationId,
    [property: JsonPropertyName("alliance_id")]     long?  AllianceId,
    [property: JsonPropertyName("faction_id")]      int?   FactionId,
    [property: JsonPropertyName("damage_done")]     int    DamageDone,
    [property: JsonPropertyName("final_blow")]      bool   FinalBlow,
    [property: JsonPropertyName("security_status")] float  SecurityStatus,
    [property: JsonPropertyName("ship_type_id")]    int?   ShipTypeId,
    [property: JsonPropertyName("weapon_type_id")]  int?   WeaponTypeId
);

public record EsiKillItem(
    [property: JsonPropertyName("flag")]               int   Flag,
    [property: JsonPropertyName("item_type_id")]       int   ItemTypeId,
    [property: JsonPropertyName("quantity_destroyed")] long? QuantityDestroyed,
    [property: JsonPropertyName("quantity_dropped")]   long? QuantityDropped,
    [property: JsonPropertyName("singleton")]          int   Singleton
);

public record EsiKillPosition(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z
);

// ── Planetary colonies ────────────────────────────────────────────────────────

public record EsiPlanetaryColony(
    [property: JsonPropertyName("planet_id")]      int           PlanetId,
    [property: JsonPropertyName("planet_type")]    string        PlanetType,
    [property: JsonPropertyName("solar_system_id")]int           SolarSystemId,
    [property: JsonPropertyName("owner_id")]       long          OwnerId,
    [property: JsonPropertyName("last_update")]    DateTimeOffset LastUpdate,
    [property: JsonPropertyName("num_pins")]       int           NumPins,
    [property: JsonPropertyName("upgrade_level")]  int           UpgradeLevel
);

// GET /characters/{id}/planets/{planet_id}: one colony's layout. ⚠️ A snapshot as of the colony's
// last_update, which only moves when the colony is viewed in the client.
public record EsiPlanetLayout(
    [property: JsonPropertyName("links")]  List<EsiPlanetLink>?  Links,
    [property: JsonPropertyName("pins")]   List<EsiPlanetPin>?   Pins,
    [property: JsonPropertyName("routes")] List<EsiPlanetRoute>? Routes
);

public record EsiPlanetLink(
    [property: JsonPropertyName("source_pin_id")]      long SourcePinId,
    [property: JsonPropertyName("destination_pin_id")] long DestinationPinId,
    [property: JsonPropertyName("link_level")]         int  LinkLevel
);

public record EsiPlanetPin(
    [property: JsonPropertyName("pin_id")]            long                     PinId,
    [property: JsonPropertyName("type_id")]           int                      TypeId,
    [property: JsonPropertyName("latitude")]          double                   Latitude,
    [property: JsonPropertyName("longitude")]         double                   Longitude,
    [property: JsonPropertyName("schematic_id")]      int?                     SchematicId,
    [property: JsonPropertyName("install_time")]      DateTimeOffset?          InstallTime,
    [property: JsonPropertyName("expiry_time")]       DateTimeOffset?          ExpiryTime,
    [property: JsonPropertyName("last_cycle_start")]  DateTimeOffset?          LastCycleStart,
    [property: JsonPropertyName("contents")]          List<EsiPlanetContent>?  Contents,
    [property: JsonPropertyName("extractor_details")] EsiExtractorDetails?     ExtractorDetails,
    [property: JsonPropertyName("factory_details")]   EsiFactoryDetails?       FactoryDetails
);

public record EsiPlanetContent(
    [property: JsonPropertyName("type_id")] int  TypeId,
    [property: JsonPropertyName("amount")]  long Amount
);

// ⚠️ cycle_time is in SECONDS, as ESI documents it. qty_per_cycle can be missing.
public record EsiExtractorDetails(
    [property: JsonPropertyName("cycle_time")]      int?                    CycleTime,
    [property: JsonPropertyName("head_radius")]     double?                 HeadRadius,
    [property: JsonPropertyName("heads")]           List<EsiExtractorHead>? Heads,
    [property: JsonPropertyName("product_type_id")] int?                    ProductTypeId,
    [property: JsonPropertyName("qty_per_cycle")]   int?                    QtyPerCycle
);

public record EsiExtractorHead(
    [property: JsonPropertyName("head_id")]   int    HeadId,
    [property: JsonPropertyName("latitude")]  double Latitude,
    [property: JsonPropertyName("longitude")] double Longitude
);

public record EsiFactoryDetails(
    [property: JsonPropertyName("schematic_id")] int SchematicId
);

public record EsiPlanetRoute(
    [property: JsonPropertyName("route_id")]           long        RouteId,
    [property: JsonPropertyName("source_pin_id")]      long        SourcePinId,
    [property: JsonPropertyName("destination_pin_id")] long        DestinationPinId,
    [property: JsonPropertyName("content_type_id")]    int         ContentTypeId,
    [property: JsonPropertyName("quantity")]           double      Quantity,
    [property: JsonPropertyName("waypoints")]          List<long>? Waypoints
);

// ── Agents research ───────────────────────────────────────────────────────────

public record EsiAgentResearch(
    [property: JsonPropertyName("agent_id")]         int           AgentId,
    [property: JsonPropertyName("skill_type_id")]    int           SkillTypeId,
    [property: JsonPropertyName("started_at")]       DateTimeOffset StartedAt,
    [property: JsonPropertyName("points_per_day")]   float         PointsPerDay,
    [property: JsonPropertyName("remainder_points")] float         RemainderPoints
);

// ── Loyalty points ────────────────────────────────────────────────────────────

// ── Public entity info, for the entity viewer ─────────────────────────────────

public record EsiPublicCharacter(
    [property: JsonPropertyName("name")]            string  Name,
    [property: JsonPropertyName("description")]     string? Description,
    [property: JsonPropertyName("corporation_id")]  int     CorporationId,
    [property: JsonPropertyName("alliance_id")]     int?    AllianceId,
    [property: JsonPropertyName("birthday")]        DateTimeOffset? Birthday,
    [property: JsonPropertyName("security_status")] double? SecurityStatus,
    [property: JsonPropertyName("race_id")]         int?    RaceId,
    [property: JsonPropertyName("bloodline_id")]    int?    BloodlineId,
    [property: JsonPropertyName("title")]           string? Title,
    [property: JsonPropertyName("gender")]          string? Gender,
    [property: JsonPropertyName("faction_id")]      int?    FactionId,
    /// <summary>Only returned when X-Compatibility-Date pins a new enough schema.</summary>
    [property: JsonPropertyName("achievement_score")] int?  AchievementScore
);

public record EsiPublicCorporation(
    [property: JsonPropertyName("name")]            string  Name,
    [property: JsonPropertyName("ticker")]          string? Ticker,
    [property: JsonPropertyName("description")]     string? Description,
    [property: JsonPropertyName("member_count")]    int     MemberCount,
    [property: JsonPropertyName("ceo_id")]          int     CeoId,
    [property: JsonPropertyName("creator_id")]      int?    CreatorId,
    [property: JsonPropertyName("alliance_id")]     int?    AllianceId,
    [property: JsonPropertyName("faction_id")]      int?    FactionId,
    [property: JsonPropertyName("date_founded")]    DateTimeOffset? DateFounded,
    [property: JsonPropertyName("home_station_id")] int?    HomeStationId,
    [property: JsonPropertyName("tax_rate")]        double? TaxRate,
    [property: JsonPropertyName("url")]             string? Url,
    [property: JsonPropertyName("shares")]          long?   Shares,
    [property: JsonPropertyName("war_eligible")]    bool?   WarEligible
);

public record EsiPublicAlliance(
    [property: JsonPropertyName("name")]                    string  Name,
    [property: JsonPropertyName("ticker")]                  string? Ticker,
    [property: JsonPropertyName("creator_id")]              int     CreatorId,
    [property: JsonPropertyName("creator_corporation_id")]  int     CreatorCorporationId,
    [property: JsonPropertyName("executor_corporation_id")] int?    ExecutorCorporationId,
    [property: JsonPropertyName("date_founded")]            DateTimeOffset? DateFounded,
    [property: JsonPropertyName("faction_id")]              int?    FactionId
);

public record EsiBloodline(
    [property: JsonPropertyName("bloodline_id")] int    BloodlineId,
    [property: JsonPropertyName("name")]         string Name
);

public record EsiCorpHistory(
    [property: JsonPropertyName("corporation_id")] int CorporationId,
    [property: JsonPropertyName("record_id")]      int RecordId,
    [property: JsonPropertyName("start_date")]     DateTimeOffset StartDate,
    [property: JsonPropertyName("is_deleted")]     bool? IsDeleted
);

public record EsiAllianceHistory(
    [property: JsonPropertyName("alliance_id")] int? AllianceId,
    [property: JsonPropertyName("record_id")]   int  RecordId,
    [property: JsonPropertyName("start_date")]  DateTimeOffset StartDate,
    [property: JsonPropertyName("is_deleted")]  bool? IsDeleted
);

// LP store offer (/loyalty/stores/{corporation_id}/offers/) — public, no token.
public record EsiLpStoreOffer(
    [property: JsonPropertyName("offer_id")]       int    OfferId,
    [property: JsonPropertyName("type_id")]        int    TypeId,
    [property: JsonPropertyName("quantity")]       int    Quantity,
    [property: JsonPropertyName("lp_cost")]        int    LpCost,
    [property: JsonPropertyName("isk_cost")]       long   IskCost,
    [property: JsonPropertyName("ak_cost")]        int?   AkCost,
    [property: JsonPropertyName("required_items")] List<EsiLpRequiredItem>? RequiredItems
);

public record EsiLpRequiredItem(
    [property: JsonPropertyName("type_id")]  int TypeId,
    [property: JsonPropertyName("quantity")] int Quantity
);

public record EsiLoyaltyPoint(
    [property: JsonPropertyName("corporation_id")]  int CorporationId,
    [property: JsonPropertyName("loyalty_points")]  int LoyaltyPoints
);

// ── Medals ────────────────────────────────────────────────────────────────────

public record EsiMedalData(
    [property: JsonPropertyName("medal_id")]       int           MedalId,
    [property: JsonPropertyName("corporation_id")] int           CorporationId,
    [property: JsonPropertyName("issuer_id")]      long          IssuerId,
    [property: JsonPropertyName("date")]           DateTimeOffset Date,
    [property: JsonPropertyName("reason")]         string        Reason,
    [property: JsonPropertyName("status")]         string        Status
);

// ── Standings ─────────────────────────────────────────────────────────────────

public record EsiStandingData(
    [property: JsonPropertyName("from_id")]   long   FromId,
    [property: JsonPropertyName("from_type")] string FromType,
    [property: JsonPropertyName("standing")]  float  Standing
);

// ── Titles ────────────────────────────────────────────────────────────────────

public record EsiTitleData(
    [property: JsonPropertyName("title_id")] int    TitleId,
    [property: JsonPropertyName("name")]     string Name
);

// ── Roles ─────────────────────────────────────────────────────────────────────

public record EsiRolesData(
    [property: JsonPropertyName("roles")]          List<string>? Roles,
    [property: JsonPropertyName("roles_at_hq")]    List<string>? RolesAtHq,
    [property: JsonPropertyName("roles_at_base")]  List<string>? RolesAtBase,
    [property: JsonPropertyName("roles_at_other")] List<string>? RolesAtOther
);

// ── Fittings ─────────────────────────────────────────────────────────────────

public record EsiFittingData(
    [property: JsonPropertyName("fitting_id")]  int                  FittingId,
    [property: JsonPropertyName("name")]        string               Name,
    [property: JsonPropertyName("description")] string               Description,
    [property: JsonPropertyName("ship_type_id")]int                  ShipTypeId,
    [property: JsonPropertyName("items")]       List<EsiFittingItem> Items
);

/// <summary>POST characters/{id}/assets/names/ (and the corporation's): the name given to an item —
/// a ship's, a container's. An item never named comes back as "None".</summary>
public record EsiAssetName(
    [property: JsonPropertyName("item_id")] long   ItemId,
    [property: JsonPropertyName("name")]    string Name
);

public record EsiFittingItem(
    [property: JsonPropertyName("type_id")]  int    TypeId,
    [property: JsonPropertyName("flag")]     string Flag,
    [property: JsonPropertyName("quantity")] int    Quantity
);

// ── Corp wallet ───────────────────────────────────────────────────────────────

public record EsiCorpWalletBalance(
    [property: JsonPropertyName("division")] int    Division,
    [property: JsonPropertyName("balance")]  double Balance
);

public record EsiCorpDivisionEntry(
    [property: JsonPropertyName("division")] int     Division,
    [property: JsonPropertyName("name")]     string? Name
);

public record EsiCorpDivisionsResponse(
    [property: JsonPropertyName("hangar")] List<EsiCorpDivisionEntry>? Hangar,
    [property: JsonPropertyName("wallet")] List<EsiCorpDivisionEntry>? Wallet
);

// ── Corp personnel ────────────────────────────────────────────────────────────

public record EsiCorpRoleEntry(
    [property: JsonPropertyName("character_id")]   long          CharacterId,
    [property: JsonPropertyName("roles")]          List<string>? Roles,
    [property: JsonPropertyName("roles_at_hq")]    List<string>? RolesAtHq,
    [property: JsonPropertyName("roles_at_base")]  List<string>? RolesAtBase,
    [property: JsonPropertyName("roles_at_other")] List<string>? RolesAtOther
);

// /corporations/{id}/membertracking/ — current values only; logon_date is the LAST logon,
// not a history. See CorpMemberSession for how a dated history is accumulated from it.
public record EsiMemberTrackingEntry(
    [property: JsonPropertyName("character_id")] long            CharacterId,
    [property: JsonPropertyName("start_date")]   DateTimeOffset? StartDate,
    [property: JsonPropertyName("logon_date")]   DateTimeOffset? LogonDate,
    [property: JsonPropertyName("logoff_date")]  DateTimeOffset? LogoffDate,
    [property: JsonPropertyName("location_id")]  long?           LocationId,
    [property: JsonPropertyName("ship_type_id")] int?            ShipTypeId,
    [property: JsonPropertyName("base_id")]      long?           BaseId
);

public record EsiCorpTitleEntry(
    [property: JsonPropertyName("title_id")] int    TitleId,
    [property: JsonPropertyName("name")]     string Name
);

public record EsiCorpMedalEntry(
    [property: JsonPropertyName("medal_id")]    int            MedalId,
    [property: JsonPropertyName("title")]       string         Title,
    [property: JsonPropertyName("description")] string         Description,
    [property: JsonPropertyName("creator_id")]  long           CreatorId,
    [property: JsonPropertyName("created")]     DateTimeOffset CreatedAt
);

// ── Corp infrastructure ───────────────────────────────────────────────────────

public record EsiCorpStructureEntry(
    [property: JsonPropertyName("structure_id")]         long            StructureId,
    [property: JsonPropertyName("type_id")]              int             TypeId,
    [property: JsonPropertyName("system_id")]            int             SystemId,
    [property: JsonPropertyName("profile_id")]           int?            ProfileId,
    [property: JsonPropertyName("state")]                string          State,
    [property: JsonPropertyName("state_timer_start")]    DateTimeOffset? StateTimerStart,
    [property: JsonPropertyName("state_timer_end")]      DateTimeOffset? StateTimerEnd,
    [property: JsonPropertyName("unanchors_at")]         DateTimeOffset? UnanchorsAt,
    [property: JsonPropertyName("fuel_expires")]         DateTimeOffset? FuelExpires,
    [property: JsonPropertyName("next_reinforce_apply")] DateTimeOffset? NextReinforceApply,
    [property: JsonPropertyName("next_reinforce_hour")]  int?            NextReinforceHour,
    [property: JsonPropertyName("reinforce_hour")]       int?            ReinforceHour,
    [property: JsonPropertyName("name")]                 string?         Name = null,
    [property: JsonPropertyName("services")]             List<EsiCorpStructureServiceEntry>? Services = null
);

/// <summary>One service a structure offers, by the name the game gives it ("Manufacturing
/// (Standard)", "Moon Drilling"), and whether it is online, offline or being cleaned up.</summary>
public record EsiCorpStructureServiceEntry(
    [property: JsonPropertyName("name")]  string Name,
    [property: JsonPropertyName("state")] string State
);

public record EsiCorpStarbaseEntry(
    [property: JsonPropertyName("starbase_id")]      long            StarbaseId,
    [property: JsonPropertyName("type_id")]          int             TypeId,
    [property: JsonPropertyName("system_id")]        int             SystemId,
    [property: JsonPropertyName("moon_id")]          long            MoonId,
    [property: JsonPropertyName("state")]            string          State,
    [property: JsonPropertyName("unanchor_at")]      DateTimeOffset? UnanchorAt,
    [property: JsonPropertyName("reinforced_until")] DateTimeOffset? ReinforcedUntil,
    [property: JsonPropertyName("onlined_since")]    DateTimeOffset? OnlinedSince
);

/// <summary>A tower's settings and the fuel in its bay — /corporations/{id}/starbases/{id}/,
/// which wants a Director. A tower that has never been fuelled sends no fuel list.</summary>
public record EsiCorpStarbaseDetail(
    [property: JsonPropertyName("allow_alliance_members")]                   bool    AllowAllianceMembers,
    [property: JsonPropertyName("allow_corporation_members")]                bool    AllowCorporationMembers,
    [property: JsonPropertyName("anchor")]                                   string  Anchor,
    [property: JsonPropertyName("unanchor")]                                 string  Unanchor,
    [property: JsonPropertyName("online")]                                   string  Online,
    [property: JsonPropertyName("offline")]                                  string  Offline,
    [property: JsonPropertyName("fuel_bay_take")]                            string  FuelBayTake,
    [property: JsonPropertyName("fuel_bay_view")]                            string  FuelBayView,
    [property: JsonPropertyName("attack_if_at_war")]                         bool    AttackIfAtWar,
    [property: JsonPropertyName("attack_if_other_security_status_dropping")] bool    AttackIfSecurityDropping,
    [property: JsonPropertyName("attack_security_status_threshold")]         double? AttackSecurityThreshold,
    [property: JsonPropertyName("attack_standing_threshold")]                double? AttackStandingThreshold,
    [property: JsonPropertyName("use_alliance_standings")]                   bool    UseAllianceStandings,
    [property: JsonPropertyName("fuels")]                                    List<EsiStarbaseFuel>? Fuels = null
);

public record EsiStarbaseFuel(
    [property: JsonPropertyName("type_id")]  int TypeId,
    [property: JsonPropertyName("quantity")] int Quantity
);

// ── Skyhooks and mercenary dens (new-style routes, no version prefix) ────────

/// <summary>/corporations/{id}/structures/skyhooks — the corporation's skyhooks (Station_Manager).</summary>
public record EsiSkyhookListing(
    [property: JsonPropertyName("skyhooks")] List<EsiSkyhookListed> Skyhooks
);

public record EsiSkyhookListed(
    [property: JsonPropertyName("id")]        long Id,
    [property: JsonPropertyName("planet_id")] int  PlanetId
);

/// <summary>/corporations/{id}/structures/skyhooks/{id} — one skyhook's state, stock and windows.
/// effective_workforce is lowered by a mercenary den attached to it.</summary>
public record EsiSkyhookDetail(
    [property: JsonPropertyName("id")]                  long    Id,
    [property: JsonPropertyName("planet_id")]           int     PlanetId,
    [property: JsonPropertyName("state")]               string  State,
    [property: JsonPropertyName("is_active")]           bool    IsActive,
    [property: JsonPropertyName("effective_workforce")] long?   EffectiveWorkforce = null,
    [property: JsonPropertyName("reagents")]            List<EsiSkyhookReagent>? Reagents = null,
    [property: JsonPropertyName("reinforcement_timer")] EsiTimerEnd? ReinforcementTimer = null,
    [property: JsonPropertyName("theft_vulnerability")] EsiTimeWindow? TheftVulnerability = null
);

public record EsiSkyhookReagent(
    [property: JsonPropertyName("type_id")]         int            TypeId,
    [property: JsonPropertyName("secured_stock")]   long           SecuredStock,
    [property: JsonPropertyName("unsecured_stock")] long           UnsecuredStock,
    [property: JsonPropertyName("last_cycle")]      DateTimeOffset LastCycle
);

public record EsiTimerEnd(
    [property: JsonPropertyName("end")] DateTimeOffset End
);

public record EsiTimeWindow(
    [property: JsonPropertyName("start")] DateTimeOffset Start,
    [property: JsonPropertyName("end")]   DateTimeOffset End
);

/// <summary>/characters/{id}/structures/mercenary-dens — the character's dens.</summary>
public record EsiMercenaryDenListing(
    [property: JsonPropertyName("mercenary_dens")] List<EsiMercenaryDenListed> MercenaryDens
);

public record EsiMercenaryDenListed(
    [property: JsonPropertyName("id")]        long Id,
    [property: JsonPropertyName("planet_id")] int  PlanetId
);

/// <summary>/characters/{id}/structures/mercenary-dens/{id} — one den: its skyhook, state,
/// infomorphs, development and anarchy, and its reinforcement timer while reinforced.</summary>
public record EsiMercenaryDenDetail(
    [property: JsonPropertyName("id")]                  long   Id,
    [property: JsonPropertyName("type_id")]             int    TypeId,
    [property: JsonPropertyName("state")]               string State,
    [property: JsonPropertyName("skyhook")]             EsiMercenaryDenSkyhook Skyhook,
    [property: JsonPropertyName("infomorphs")]          EsiAmount Infomorphs,
    [property: JsonPropertyName("evolution")]           EsiMercenaryDenEvolution Evolution,
    [property: JsonPropertyName("reinforcement_timer")] EsiTimerEnd? ReinforcementTimer = null
);

public record EsiMercenaryDenSkyhook(
    [property: JsonPropertyName("id")]             long Id,
    [property: JsonPropertyName("planet_id")]      int  PlanetId,
    [property: JsonPropertyName("corporation_id")] long CorporationId
);

public record EsiAmount(
    [property: JsonPropertyName("amount")] long Amount
);

public record EsiMercenaryDenEvolution(
    [property: JsonPropertyName("development")] EsiEvolutionLevel Development,
    [property: JsonPropertyName("anarchy")]     EsiEvolutionLevel Anarchy
);

/// <summary>A den's development or anarchy: amount 0–100, level "Level0" to "Level4".</summary>
public record EsiEvolutionLevel(
    [property: JsonPropertyName("amount")] long   Amount,
    [property: JsonPropertyName("level")]  string Level
);

/// <summary>/characters/{id}/mercenary-tactical-operations — the operations open to the character.</summary>
public record EsiMtoListing(
    [property: JsonPropertyName("operations")] List<EsiMtoListed> Operations
);

public record EsiMtoListed(
    [property: JsonPropertyName("id")]               string Id,
    [property: JsonPropertyName("mercenary_den_id")] long   MercenaryDenId
);

public record EsiMtoDetail(
    [property: JsonPropertyName("id")]               string         Id,
    [property: JsonPropertyName("mercenary_den_id")] long           MercenaryDenId,
    [property: JsonPropertyName("dungeon_type_id")]  int            DungeonTypeId,
    [property: JsonPropertyName("state")]            string         State,
    [property: JsonPropertyName("expires")]          DateTimeOffset Expires
);

public record EsiCorpFacilityEntry(
    [property: JsonPropertyName("facility_id")] long   FacilityId,
    [property: JsonPropertyName("type_id")]     int    TypeId,
    [property: JsonPropertyName("system_id")]   int    SystemId,
    [property: JsonPropertyName("region_id")]   int?   RegionId,
    [property: JsonPropertyName("tax_rate")]    float? TaxRate
);

// ── Corp mining ───────────────────────────────────────────────────────────────

public record EsiCorpMiningExtractionEntry(
    [property: JsonPropertyName("moon_id")]               long           MoonId,
    [property: JsonPropertyName("structure_id")]          long           StructureId,
    [property: JsonPropertyName("extraction_start_time")] DateTimeOffset ExtractionStartTime,
    [property: JsonPropertyName("chunk_arrival_time")]    DateTimeOffset ChunkArrivalTime,
    [property: JsonPropertyName("natural_decay_time")]    DateTimeOffset NaturalDecayTime
);

public record EsiCorpMiningObserverEntry(
    [property: JsonPropertyName("observer_id")]   long           ObserverId,
    [property: JsonPropertyName("observer_type")] string         ObserverType,
    [property: JsonPropertyName("last_updated")]  DateTimeOffset LastUpdated
);

public record EsiCorpMiningLedgerEntry(
    [property: JsonPropertyName("character_id")]            long           CharacterId,
    [property: JsonPropertyName("type_id")]                 int            TypeId,
    [property: JsonPropertyName("quantity")]                long           Quantity,
    [property: JsonPropertyName("recorded_corporation_id")] long           RecordedCorporationId,
    [property: JsonPropertyName("last_updated")]            DateTimeOffset LastUpdated
);

// ── Corp projects ─────────────────────────────────────────────────────────────

public record EsiProjectCursor(
    [property: JsonPropertyName("before")] string? Before,
    [property: JsonPropertyName("after")]  string? After
);

public record EsiProjectProgress(
    [property: JsonPropertyName("current")] long Current,
    [property: JsonPropertyName("desired")] long Desired
);

public record EsiProjectReward(
    [property: JsonPropertyName("initial")]   double Initial,
    [property: JsonPropertyName("remaining")] double Remaining
);

public record EsiCorpProjectEntry(
    [property: JsonPropertyName("id")]            string              Id,
    [property: JsonPropertyName("name")]          string              Name,
    [property: JsonPropertyName("state")]         string              State,
    [property: JsonPropertyName("last_modified")] DateTimeOffset      LastModified,
    [property: JsonPropertyName("progress")]      EsiProjectProgress? Progress,
    [property: JsonPropertyName("reward")]        EsiProjectReward?   Reward
);

public record EsiCorpProjectsPage(
    [property: JsonPropertyName("cursor")]   EsiProjectCursor?          Cursor,
    [property: JsonPropertyName("projects")] List<EsiCorpProjectEntry>? Projects
);

public record EsiProjectDetails(
    [property: JsonPropertyName("description")] string?        Description,
    [property: JsonPropertyName("career")]      string?        Career,
    [property: JsonPropertyName("created")]     DateTimeOffset Created
);

public record EsiProjectContribution(
    [property: JsonPropertyName("reward_per_contribution")] double RewardPerContribution
);

public record EsiProjectCreator(
    [property: JsonPropertyName("id")]   long   Id,
    [property: JsonPropertyName("name")] string Name
);

public record EsiCorpProjectDetail(
    [property: JsonPropertyName("id")]            string                  Id,
    [property: JsonPropertyName("name")]          string                  Name,
    [property: JsonPropertyName("state")]         string                  State,
    [property: JsonPropertyName("last_modified")] DateTimeOffset          LastModified,
    [property: JsonPropertyName("progress")]      EsiProjectProgress?     Progress,
    [property: JsonPropertyName("reward")]        EsiProjectReward?       Reward,
    [property: JsonPropertyName("details")]       EsiProjectDetails?      Details,
    [property: JsonPropertyName("contribution")]  EsiProjectContribution? Contribution,
    [property: JsonPropertyName("creator")]       EsiProjectCreator?      Creator,
    [property: JsonPropertyName("configuration")] JsonElement?            Configuration
);

public record EsiProjectContributorEntry(
    [property: JsonPropertyName("id")]          long   Id,
    [property: JsonPropertyName("name")]        string Name,
    [property: JsonPropertyName("contributed")] long   Contributed
);

public record EsiCorpProjectContributorsPage(
    [property: JsonPropertyName("cursor")]       EsiProjectCursor?                 Cursor,
    [property: JsonPropertyName("contributors")] List<EsiProjectContributorEntry>? Contributors
);

// ── Market / location lookup ──────────────────────────────────────────────────

public record EsiStationDetail(
    [property: JsonPropertyName("station_id")]   long   StationId,
    [property: JsonPropertyName("name")]         string Name,
    [property: JsonPropertyName("system_id")]    int    SystemId
);

public record EsiStructurePosition(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("z")] double Z
);

public record EsiStructureDetail(
    [property: JsonPropertyName("name")]            string Name,
    [property: JsonPropertyName("solar_system_id")] int    SolarSystemId,
    [property: JsonPropertyName("owner_id")]        long   OwnerId,
    [property: JsonPropertyName("type_id")]         int?   TypeId,
    [property: JsonPropertyName("position")]        EsiStructurePosition? Position
);

/// <summary>A character's search: the ids of each kind asked for, a kind left out when it found none.</summary>
public record EsiSearchIds(
    [property: JsonPropertyName("character")]   IReadOnlyList<long>? Character,
    [property: JsonPropertyName("corporation")] IReadOnlyList<long>? Corporation,
    [property: JsonPropertyName("alliance")]    IReadOnlyList<long>? Alliance,
    [property: JsonPropertyName("structure")]   IReadOnlyList<long>? Structure
);

public record EsiLocationSearch(
    [property: JsonPropertyName("station")]   IReadOnlyList<long>? Station,
    [property: JsonPropertyName("structure")] IReadOnlyList<long>? Structure
);

// ── Market history ────────────────────────────────────────────────────────────

public record EsiMarketHistoryEntry(
    [property: JsonPropertyName("date")]        string Date,
    [property: JsonPropertyName("average")]     double Average,
    [property: JsonPropertyName("highest")]     double Highest,
    [property: JsonPropertyName("lowest")]      double Lowest,
    [property: JsonPropertyName("volume")]      long   Volume,
    [property: JsonPropertyName("order_count")] int    OrderCount
);

// ── Eve Mail ──────────────────────────────────────────────────────────────────

public record EsiMailRecipientItem(
    [property: JsonPropertyName("recipient_id")]   long   RecipientId,
    [property: JsonPropertyName("recipient_type")] string RecipientType
);

public record EsiMailListEntry(
    [property: JsonPropertyName("mail_id")]    int                         MailId,
    [property: JsonPropertyName("from")]       long                        From,
    [property: JsonPropertyName("is_read")]    bool?                       IsRead,
    [property: JsonPropertyName("labels")]     List<int>?                  Labels,
    [property: JsonPropertyName("recipients")] List<EsiMailRecipientItem>? Recipients,
    [property: JsonPropertyName("subject")]    string?                     Subject,
    [property: JsonPropertyName("timestamp")]  DateTimeOffset              Timestamp
);

public record EsiMailDetail(
    [property: JsonPropertyName("body")]       string?                     Body,
    [property: JsonPropertyName("from")]       long                        From,
    [property: JsonPropertyName("is_read")]    bool?                       IsRead,
    [property: JsonPropertyName("labels")]     List<int>?                  Labels,
    [property: JsonPropertyName("recipients")] List<EsiMailRecipientItem>? Recipients,
    [property: JsonPropertyName("subject")]    string?                     Subject,
    [property: JsonPropertyName("timestamp")]  DateTimeOffset              Timestamp
);

public record EsiMailLabelInfo(
    [property: JsonPropertyName("label_id")]     int     LabelId,
    [property: JsonPropertyName("name")]         string? Name,
    [property: JsonPropertyName("color")]        string? Color,
    [property: JsonPropertyName("unread_count")] int?    UnreadCount
);

public record EsiMailLabelsWrapper(
    [property: JsonPropertyName("labels")]             List<EsiMailLabelInfo>? Labels,
    [property: JsonPropertyName("total_unread_count")] int?                   TotalUnreadCount
);

// ── Session (used by the activity monitoring subsystem) ──────────────────────
// EsiCharacterLocation and EsiCharacterShip already exist above — they were
// defined but never actually polled until the monitoring subsystem arrived.

public record EsiCharacterOnline(
    [property: JsonPropertyName("online")]      bool            Online,
    [property: JsonPropertyName("last_login")]  DateTimeOffset? LastLogin,
    [property: JsonPropertyName("last_logout")] DateTimeOffset? LastLogout,
    [property: JsonPropertyName("logins")]      int?            Logins
);
