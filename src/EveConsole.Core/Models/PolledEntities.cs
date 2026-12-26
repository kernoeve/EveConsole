namespace EveConsole.Models;

// ── Polling tracking ─────────────────────────────────────────────────────────

public class ApiCallRecord
{
    public long   OwnerId      { get; set; }
    public string OwnerType    { get; set; } = "";   // "character" or "corp"
    public string Endpoint     { get; set; } = "";
    public DateTimeOffset LastCalledAt   { get; set; }
    public int    LastStatusCode { get; set; } = 200;

    /// <summary>
    /// The <c>Expires</c> the server sent with the last response, or null when it sent none.
    ///
    /// <para>This is what makes a poll land shortly after fresh data exists rather than at an
    /// arbitrary point in the cache window. Polling on our own interval, the two clocks drift:
    /// a call one minute before a sixty-minute cache lapses returns the old copy and the next
    /// attempt is an hour later, so the worst case is close to twice the cache.</para>
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>
    /// The ETag from the last response, sent back as If-None-Match.
    ///
    /// <para>Survives a restart deliberately: without it the first cycle after each launch is a
    /// full download of everything, which is the case revalidation exists to avoid.</para>
    /// </summary>
    public string? ETag { get; set; }
}

// ── Single-row-per-character ─────────────────────────────────────────────────

public class CharacterWalletBalance
{
    public long    OwnerId   { get; set; }
    public string  OwnerType { get; set; } = "";
    public int     Division  { get; set; }   // 0 = character (single wallet), 1–7 = corp division
    public decimal Balance   { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class StoredCharacterAttributes
{
    public long   CharacterId { get; set; }
    public int    Charisma    { get; set; }
    public int    Intelligence { get; set; }
    public int    Memory      { get; set; }
    public int    Perception  { get; set; }
    public int    Willpower   { get; set; }
    public int    BonusRemaps { get; set; }
    public DateTimeOffset? LastRemapDate             { get; set; }
    public DateTimeOffset? AccruingRemapCooldownDate { get; set; }
    public DateTimeOffset  UpdatedAt { get; set; }
}

public class CharacterCloneState
{
    public long   CharacterId           { get; set; }
    public long?  HomeLocationId        { get; set; }
    public string? HomeLocationType     { get; set; }
    public DateTimeOffset? LastCloneJumpDate     { get; set; }
    public DateTimeOffset? LastStationChangeDate { get; set; }
    public DateTimeOffset  UpdatedAt { get; set; }
}

public class StoredCharacterFatigue
{
    public long   CharacterId                    { get; set; }
    public DateTimeOffset? LastJumpDate          { get; set; }
    public DateTimeOffset? JumpFatigueExpireDate { get; set; }
    public DateTimeOffset? LastUpdateDate        { get; set; }
    public DateTimeOffset  UpdatedAt { get; set; }
}

// ── Skills ───────────────────────────────────────────────────────────────────

public class StoredSkill
{
    public long CharacterId        { get; set; }
    public int  SkillId            { get; set; }
    public int  TrainedSkillLevel  { get; set; }
    public int  ActiveSkillLevel   { get; set; }
    public long SkillpointsInSkill { get; set; }
}

public class StoredSkillQueueEntry
{
    public long   CharacterId    { get; set; }
    public int    QueuePosition  { get; set; }
    public int    SkillId        { get; set; }
    public int    FinishedLevel  { get; set; }
    public int    TrainingStartSp { get; set; }
    public int    LevelStartSp   { get; set; }
    public int    LevelEndSp     { get; set; }
    public DateTimeOffset? StartDate  { get; set; }
    public DateTimeOffset? FinishDate { get; set; }
}

// ── Clones & implants ─────────────────────────────────────────────────────────

public class StoredJumpClone
{
    public int    JumpCloneId  { get; set; }
    public long   CharacterId  { get; set; }
    public long   LocationId   { get; set; }
    public string LocationType { get; set; } = "";
    public string? Name        { get; set; }
}

public class StoredJumpCloneImplant
{
    public int JumpCloneId { get; set; }
    public int TypeId      { get; set; }
}

public class StoredImplant
{
    public long CharacterId { get; set; }
    public int  TypeId      { get; set; }
}

// ── Wallet ───────────────────────────────────────────────────────────────────

public class WalletJournalEntry
{
    public long   EsiId       { get; set; }   // ESI "id" field
    public long   OwnerId     { get; set; }
    public string OwnerType   { get; set; } = "";
    public int?   Division    { get; set; }   // corp wallet division, null for chars
    public DateTimeOffset Date { get; set; }
    public string  RefType    { get; set; } = "";
    public long?   FirstPartyId  { get; set; }
    public long?   SecondPartyId { get; set; }
    public decimal Amount        { get; set; }
    public decimal Balance       { get; set; }
    public string? Description   { get; set; }
    public string? Reason        { get; set; }
    public decimal? Tax          { get; set; }
    public long?   TaxReceiverId { get; set; }
    public long?   ContextId     { get; set; }
    public string? ContextIdType { get; set; }
}

public class WalletTransaction
{
    public long   TransactionId { get; set; }
    public long   OwnerId       { get; set; }
    public string OwnerType     { get; set; } = "";
    public int?   Division      { get; set; }
    public DateTimeOffset Date  { get; set; }
    public long   ClientId      { get; set; }
    public long   LocationId    { get; set; }
    public int    Quantity      { get; set; }
    public int    TypeId        { get; set; }
    public decimal UnitPrice    { get; set; }
    public bool   IsBuy         { get; set; }
    public bool   IsPersonal    { get; set; }
    public long   JournalRefId  { get; set; }
}

// ── Industry ─────────────────────────────────────────────────────────────────

public class IndustryJob
{
    public int    JobId               { get; set; }
    public long   OwnerId             { get; set; }
    public string OwnerType           { get; set; } = "";
    public long   InstallerId         { get; set; }
    public long   FacilityId          { get; set; }
    public long   StationId           { get; set; }
    public int    ActivityId          { get; set; }
    public long   BlueprintId         { get; set; }
    public int    BlueprintTypeId     { get; set; }
    public long   BlueprintLocationId { get; set; }
    public long   OutputLocationId    { get; set; }
    public int    Runs                { get; set; }
    public decimal Cost               { get; set; }
    public int?   LicensedRuns        { get; set; }
    public float? Probability         { get; set; }
    public int?   ProductTypeId       { get; set; }
    public string Status              { get; set; } = "";
    public int    Duration            { get; set; }
    public DateTimeOffset  StartDate  { get; set; }
    public DateTimeOffset  EndDate    { get; set; }
    public DateTimeOffset? PauseDate  { get; set; }
    public DateTimeOffset? CompletedDate        { get; set; }
    public long?  CompletedCharacterId          { get; set; }
    public int?   SuccessfulRuns      { get; set; }
}

// ── Market orders ─────────────────────────────────────────────────────────────

public class MarketOrder
{
    public long   OrderId      { get; set; }
    public long   OwnerId      { get; set; }
    public string OwnerType    { get; set; } = "";
    public int    TypeId       { get; set; }
    public long   LocationId   { get; set; }
    public int    VolumeTotal  { get; set; }
    public int    VolumeRemain { get; set; }
    public int    MinVolume    { get; set; }
    public decimal Price       { get; set; }
    public bool   IsBuyOrder   { get; set; }
    public int    Duration     { get; set; }
    public DateTimeOffset Issued { get; set; }
    public string Range        { get; set; } = "";
    public decimal? Escrow     { get; set; }
    public bool?  IsCorporation { get; set; }
    public int?   RegionId     { get; set; }
    public string? State       { get; set; }
    public bool   IsHistory    { get; set; }
    /// <summary>Which member placed a corporation's order. Null for a character's own, and for one fetched before this was kept.</summary>
    public long?  IssuedByCharacterId { get; set; }
}

// ── Contracts ─────────────────────────────────────────────────────────────────

public class ContractRecord
{
    public int    ContractId          { get; set; }
    public long   OwnerId             { get; set; }
    public string OwnerType           { get; set; } = "";
    public long   IssuerId            { get; set; }
    public int    IssuerCorporationId { get; set; }
    public long?  AssigneeId          { get; set; }
    public long?  AcceptorId          { get; set; }
    public long?  StartLocationId     { get; set; }
    public long?  EndLocationId       { get; set; }
    public string Type                { get; set; } = "";
    public string Status              { get; set; } = "";
    public string? Title              { get; set; }
    public bool   ForCorporation      { get; set; }
    public string Availability        { get; set; } = "";
    public DateTimeOffset  DateIssued    { get; set; }
    public DateTimeOffset? DateExpired   { get; set; }
    public DateTimeOffset? DateAccepted  { get; set; }
    public DateTimeOffset? DateCompleted { get; set; }
    public int    DaysToComplete      { get; set; }
    public decimal Price              { get; set; }
    public decimal Reward             { get; set; }
    public decimal Collateral         { get; set; }
    public decimal Buyout             { get; set; }
    public decimal Volume             { get; set; }

    // Region a public contract was listed in (0 for character/corp contracts).
    public int    RegionId            { get; set; }
    // True once the contract's item list has been fetched (item_exchange/auction/courier
    // contracts have items; we pull them once per contract and never call again).
    public bool   ItemsPulled         { get; set; }
    // The HTTP status ESI answered that fetch with; 0 until a call has been made, or when the
    // items were already held from another owner row. Recorded so a contract without items can
    // say why — a 404 — and so a row an older build marked pulled without ever calling can be
    // told from one ESI actually answered.
    public int    ItemsStatus         { get; set; }

    /// <summary>
    /// The contract was still in its previous status as of this time: this owner's last
    /// successful contracts poll before the one that saw the change, less the five minutes ESI
    /// may serve a copy for. The change came after it. Null until a poll sees a change, for a
    /// row first seen already settled, and when that previous poll failed.
    ///
    /// <para>⚠️ What dates a deletion. ESI gives a deleted contract no date at all, and the goods
    /// it held are back in the hangar from that moment — see ContractLag.</para>
    /// </summary>
    public DateTimeOffset? StatusChangedAfter { get; set; }
}

// One line item on a contract (offered or requested). Shared across owner rows by ContractId.
public class ContractItem
{
    public int    ContractId       { get; set; }
    public long   RecordId         { get; set; }   // unique per item within the contract
    public int    TypeId           { get; set; }
    public long   Quantity         { get; set; }
    public bool   IsIncluded       { get; set; }   // true = offered by issuer, false = requested
    public bool   IsSingleton      { get; set; }
    public int?   RawQuantity      { get; set; }   // negative encodes BPC etc.
    // Public-contract extras (blueprint details); null for personal/corp items.
    public bool?  IsBlueprintCopy    { get; set; }
    public int?   MaterialEfficiency { get; set; }
    public int?   TimeEfficiency     { get; set; }
    public int?   Runs               { get; set; }
}

// Per-(owner, wallet division, kind) marker: true once a full page-through of the ESI wallet
// window has completed without interruption. While false (first run, or after a poll that was cut
// short) the fetch re-pages the entire window to fill any hole a partial poll may have left, rather
// than stopping at the first already-stored page. Division 0 = character single wallet.
public class WalletBackfillState
{
    public long   OwnerId   { get; set; }
    public string OwnerType { get; set; } = "";
    public string Kind      { get; set; } = "";   // "journal" | "transactions"
    public int    Division  { get; set; }
    public bool   Complete  { get; set; }
}

// Derived per-type pricing from single-item-type "sell" contracts (item_exchange offering one
// item type for an ISK price, nothing requested back). Rebuilt periodically from EsiContracts +
// EsiContractItems; the table is fully replaced each run. Prices are per unit (contract price ÷
// number of units of the single type). One row per TypeId.
public class ContractPrice
{
    public int      TypeId      { get; set; }   // key
    public decimal? BestPrice   { get; set; }   // lowest per-unit ask among currently-active sells
    public decimal? Avg30Best   { get; set; }   // 30-day average of the daily-best per-unit price
    public int      ActiveCount { get; set; }   // # currently-active qualifying sell contracts
    public int      SampleDays  { get; set; }   // days in the last 30 that had ≥1 active contract
    // Different contracts up at any time in the averaging period (Settings → Market, 30 days by
    // default; the name predates the setting). Null on rows built before it was counted, which the
    // minimum in ContractPricing lets through until the next rebuild.
    public int?     ContractCount30 { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

// Per-run BPC contract price, keyed by (blueprint TypeId, ME). Unlike ContractPrice (a per-unit
// finished-item price), this divides a BPC contract's ask by the copy's runs so consumers can
// cost a single build run, and separates ME levels (which change material cost — matters for
// titans/supers). BestPerRun / Avg30PerRun mirror ContractPrice's best-vs-30-day-average rule.
public class ContractBpcPrice
{
    public int      TypeId      { get; set; }   // blueprint type id  (key part 1)
    public int      Me          { get; set; }   // material efficiency (key part 2)
    public decimal? BestPerRun  { get; set; }
    public decimal? Avg30PerRun { get; set; }

    /// <summary>
    /// The most recent per-run price seen at any age, and when the contract behind it ended.
    ///
    /// <para>⚠️ A blueprint copy is not a market item: the only price one ever has is what
    /// somebody last asked for it on contract, and a month with nothing listed is ordinary for a
    /// titan BPC rather than evidence it is worthless. Without this the row vanished entirely
    /// once its last contract aged out of the 30-day window, and every cost resting on it became
    /// zero — which is how the Komodo quietly lost 345B per run, most of what the hull costs
    /// to build.</para>
    /// </summary>
    public decimal?        LastPerRun { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }

    public int      ActiveCount { get; set; }
    public int      SampleDays  { get; set; }
    // Different contracts for this copy and ME up at any time in the averaging period, as on
    // ContractPrice. Null on rows built before it was counted.
    public int?     ContractCount30 { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

// Manual, user-supplied price corrections for a single type. Each field is null unless the user
// has explicitly pinned it; a non-null value REPLACES the computed value in its channel:
//   BuildCost     → the item's build cost (cheaper-of still applies vs the market buy price)
//   MarketValue   → the item's market price (buy/build comparison, raw-material valuation)
//   ContractValue → the item's contract price; for a BLUEPRINT type it is the PER-RUN BPC price
// Used to work around contract/market manipulation (e.g. someone milking single-item BPC contracts).
public class PriceOverride
{
    public int      TypeId        { get; set; }   // key
    public string   TypeName      { get; set; } = "";
    public decimal? BuildCost     { get; set; }
    public decimal? MarketValue   { get; set; }
    public decimal? ContractValue { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

// ── Assets & blueprints ───────────────────────────────────────────────────────

public class CharacterAsset
{
    public long   ItemId       { get; set; }
    public long   OwnerId      { get; set; }
    public string OwnerType    { get; set; } = "";
    public int    TypeId       { get; set; }
    public long   LocationId   { get; set; }
    public string LocationType { get; set; } = "";
    public string LocationFlag { get; set; } = "";
    public int    Quantity     { get; set; }
    public bool   IsSingleton  { get; set; }
    public bool?  IsBlueprintCopy { get; set; }
    // Denormalised root location — the terminal station/structure/system reached by
    // walking the LocationId parent chain. Computed at insert time in C# so every
    // downstream query (asset browser, aggregations, etc.) can skip the chain walk.
    public long   RootLocationId   { get; set; }
    public string RootLocationType { get; set; } = "";
    // Where that root IS — resolved by AssetLocations when the rows are written, so nothing
    // downstream (the agent included) has to know that a station's system is in SdeStations
    // and a structure's in Structures. Null when the place cannot be resolved: a structure
    // never seen, or a hangar in another player's ship — not "in space", which has a system.
    public int?   SolarSystemId    { get; set; }
    public int?   RegionId         { get; set; }

    /// <summary>
    /// Null for a row exactly as the owner's asset poll gave it. <c>"added"</c> or
    /// <c>"changed"</c> for one written since, by something done in the game that the poll has
    /// not caught up with — a job started or delivered, a contract, a haul ticked off. See
    /// AssetActivity. The next asset poll replaces every row, these with them.
    ///
    /// <para>⚠️ Some of an added row is a default, not the truth: where in the station it is (a
    /// corporation's first hangar division, a character's hangar) and its item id, which is a
    /// made-up negative number until the poll gives the real one.</para>
    /// </summary>
    public string? Pending      { get; set; }

    /// <summary>What wrote it, when <see cref="Pending"/> is set: "job 123", "contract 456",
    /// "haul" — several, comma-separated, when more than one touched the same row.</summary>
    public string? PendingFrom  { get; set; }
}

/// <summary>
/// When an owner's asset (or blueprint) list was current: ESI's own time for the copy it
/// answered with (its Last-Modified header), which can be most of an hour before the poll that
/// fetched it. What has happened in the game since then is written on top — see AssetActivity.
/// </summary>
public class AssetSnapshot
{
    public long   OwnerId   { get; set; }
    public string OwnerType { get; set; } = "";
    /// <summary>"assets" or "blueprints".</summary>
    public string Kind      { get; set; } = "";
    /// <summary>When ESI made the copy; the poll time when it did not say.</summary>
    public DateTimeOffset AsOf     { get; set; }
    public DateTimeOffset PolledAt { get; set; }
    /// <summary>What activity was last written on top of the rows, so it is written again only
    /// when that changes. Empty when none has been.</summary>
    public string AppliedKey { get; set; } = "";
}

/// <summary>
/// When an order was first and last seen by an orders poll, as of the time ESI's copy was made.
///
/// <para>⚠️ For telling a new sell order from one whose price was changed: ESI gives a changed
/// order a new issue date, so "issued since the asset copy" alone would take its items out of the
/// hangar a second time. Only an order first seen after the asset copy is new. See AssetActivity.</para>
/// </summary>
public class MarketOrderSighting
{
    public long OrderId { get; set; }
    /// <summary>The first orders copy that listed it; long ago for one already open when the
    /// app first polled that owner's orders, which is not known to be new.</summary>
    public DateTimeOffset FirstSeenAt { get; set; }
    /// <summary>The last orders copy that listed it open.</summary>
    public DateTimeOffset LastSeenAt  { get; set; }
}

public class CharacterBlueprint
{
    public long   ItemId             { get; set; }
    public long   OwnerId            { get; set; }
    public string OwnerType          { get; set; } = "";
    public int    TypeId             { get; set; }
    public long   LocationId         { get; set; }
    public string LocationFlag       { get; set; } = "";
    public int    Quantity           { get; set; }
    public int    TimeEfficiency     { get; set; }
    public int    MaterialEfficiency { get; set; }
    public int    Runs               { get; set; }
}

// ── Misc character data ───────────────────────────────────────────────────────

public class CharacterMiningEntry
{
    public long   CharacterId   { get; set; }
    public string Date          { get; set; } = "";
    public int    SolarSystemId { get; set; }
    public int    TypeId        { get; set; }
    public long   Quantity      { get; set; }
}

public class CharacterNotification
{
    public long   NotificationId { get; set; }
    public long   CharacterId    { get; set; }
    public string Type           { get; set; } = "";
    public long   SenderId       { get; set; }
    public string SenderType     { get; set; } = "";
    public DateTimeOffset Timestamp { get; set; }
    public bool   IsRead         { get; set; }
    public string? Text          { get; set; }
}

public class DismissedAlert
{
    public long CharacterId    { get; set; }
    public long NotificationId { get; set; }
}

public class ContactEntry
{
    public long   OwnerId     { get; set; }
    public string OwnerType   { get; set; } = "";
    public long   ContactId   { get; set; }
    public string ContactType { get; set; } = "";
    public float  Standing    { get; set; }
    public bool   IsWatched   { get; set; }
    public bool   IsBlocked   { get; set; }
}

public class KillMailRef
{
    public long   OwnerId      { get; set; }
    public string OwnerType    { get; set; } = "";
    public int    KillMailId   { get; set; }
    public string KillMailHash { get; set; } = "";
}

public class KillMailDetail
{
    public int            KillMailId        { get; set; }
    public string         KillMailHash      { get; set; } = "";
    public DateTimeOffset KillMailTime      { get; set; }
    public int            SolarSystemId     { get; set; }
    public int?           MoonId            { get; set; }
    public int?           WarId             { get; set; }
    public long           VictimCharId      { get; set; } // 0 when NPC
    public long           VictimCorpId      { get; set; }
    public long?          VictimAllianceId  { get; set; }
    public int?           VictimFactionId   { get; set; }
    public int            VictimShipTypeId  { get; set; }
    public int            VictimDamageTaken { get; set; }
    public double?        VictimPosX        { get; set; }
    public double?        VictimPosY        { get; set; }
    public double?        VictimPosZ        { get; set; }
}

public class KillMailAttacker
{
    public long  Id             { get; set; }
    public int   KillMailId     { get; set; }
    public long? CharacterId    { get; set; }
    public long? CorporationId  { get; set; }
    public long? AllianceId     { get; set; }
    public int?  FactionId      { get; set; }
    public int   DamageDone     { get; set; }
    public bool  FinalBlow      { get; set; }
    public float SecurityStatus { get; set; }
    public int?  ShipTypeId     { get; set; }
    public int?  WeaponTypeId   { get; set; }
}

public class KillMailItem
{
    public long  Id                { get; set; }
    public int   KillMailId        { get; set; }
    public int   Flag              { get; set; }
    public int   ItemTypeId        { get; set; }
    public long? QuantityDestroyed { get; set; }
    public long? QuantityDropped   { get; set; }
    public int   Singleton         { get; set; }
}

/// <summary>
/// Per-killmail zKillboard state: whether zKillboard is known to already have the kill,
/// and the outcome of any submission we made for it.
///
/// A side table rather than columns on KillMailDetails, because killmails themselves are
/// immutable once stored (nothing in this app ever updates or deletes one) — this is our
/// own bookkeeping about a kill, not part of the kill.
///
/// There is no separate "zKillboard kill id" to store: zKillboard keys kills by the same
/// ESI killmail_id that is already this row's primary key.
/// </summary>
public class ZkbKillFlag
{
    public int KillMailId { get; set; }

    /// <summary>When we first observed this kill coming from a zKillboard source (live
    /// poll, firehose, or daily-dump backfill), or confirmed it via a submission. Null
    /// means we have no evidence zKillboard has it.</summary>
    public DateTimeOffset? SeenOnZkbAt { get; set; }

    /// <summary>When we last submitted this kill to zKillboard's add endpoint. Set on
    /// both success and failure so a failing kill isn't retried in a tight loop.</summary>
    public DateTimeOffset? PostedAt { get; set; }

    /// <summary>Outcome of that submission: "new" (zKillboard accepted it as one it did
    /// not have), "duplicate" (it already had it), or an error description.</summary>
    public string PostResult { get; set; } = "";
}

public class PlanetaryColony
{
    public long   CharacterId   { get; set; }
    public int    PlanetId      { get; set; }
    public string PlanetType    { get; set; } = "";
    public int    SolarSystemId { get; set; }
    public DateTimeOffset LastUpdate { get; set; }
    public int    NumPins       { get; set; }
    public int    UpgradeLevel  { get; set; }
}

public class AgentResearch
{
    public long  CharacterId    { get; set; }
    public int   AgentId        { get; set; }
    public int   SkillTypeId    { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public float PointsPerDay   { get; set; }
    public float RemainderPoints { get; set; }
}

public class LoyaltyPoint
{
    public long CharacterId   { get; set; }
    public int  CorporationId { get; set; }
    public int  Points        { get; set; }
}

/// <summary>
/// One LP store offer. Public data from /loyalty/stores/{corp}/offers/ — the only source
/// there is: CCP does not ship loyalty store offers in the SDE.
///
/// Keyed on (CorporationId, OfferId), not OfferId alone. Offer ids are reused across
/// corporations: id 3414 is the same 5,250 LP offer in Perkone's, Lai Dai's and Federal
/// Navy Academy's stores, and all 132 of Perkone's ids also appear in Lai Dai's.
/// </summary>
public class LpStoreOffer
{
    public int      OfferId       { get; set; }
    public int      CorporationId { get; set; }
    public int      TypeId        { get; set; }
    public int      Quantity      { get; set; }
    public int      LpCost        { get; set; }
    public long     IskCost       { get; set; }
    /// <summary>Analysis Kredits. Zero for all but a handful of offers.</summary>
    public int      AkCost        { get; set; }
    public DateTime UpdatedAt     { get; set; }
}

/// <summary>
/// An item the offer consumes in addition to LP and ISK. Most offers have none; the ones
/// that do are usually the interesting ones, since the required item's market value is
/// what decides whether the trade is worth making.
/// </summary>
public class LpStoreOfferItem
{
    /// <summary>Part of the key — see <see cref="LpStoreOffer"/> on why OfferId alone
    /// is not unique.</summary>
    public int CorporationId { get; set; }
    public int OfferId       { get; set; }
    public int TypeId        { get; set; }
    public int Quantity      { get; set; }
}

/// <summary>
/// Per-corporation sweep state. Most NPC corporations have no LP store and answer 404;
/// recording that means the next sweep skips them instead of firing a hundred 404s into
/// ESI's global error limit every time.
/// </summary>
/// <summary>
/// What a loyalty point is worth at one corporation right now — the mean ISK/LP across
/// every offer in its store that could be valued.
///
/// Double throughout, deliberately. A single LP is worth on the order of 1,000 ISK, but
/// plenty of offers land in the tens or hundredths, and decimal rounding at those
/// magnitudes loses the distinction between a poor offer and a worthless one.
/// </summary>
public class LpCorpValue
{
    public int      CorporationId { get; set; }
    /// <summary>Mean across the store. Kept, but see the median — a few tag-heavy offers
    /// or one billion-ISK vanity ask can put the mean where no real offer sits.</summary>
    public double   IskPerLp      { get; set; }
    /// <summary>Middle offer. The robust figure, and what the tool leads with.</summary>
    public double   MedianIskPerLp { get; set; }
    /// <summary>Offers that could be valued — both the output and every required item had
    /// a price.</summary>
    public int      ValuedOffers  { get; set; }
    /// <summary>Offers in the store, valued or not. The gap between the two says how much
    /// of the catalogue the average actually rests on.</summary>
    public int      TotalOffers   { get; set; }
    public double   BestIskPerLp  { get; set; }
    public int      BestTypeId    { get; set; }
    public DateTimeOffset ComputedAt { get; set; }
}

/// <summary>
/// Daily snapshot of <see cref="LpCorpValue"/>. LP value drifts with the market, so the
/// trend is the useful part — the same reason build costs and type prices are snapshotted.
/// </summary>
public class LpCorpValueSnapshot
{
    public int      CorporationId { get; set; }
    public string   Date          { get; set; } = "";   // "yyyy-MM-dd" UTC
    public double   IskPerLp      { get; set; }
    public double   MedianIskPerLp { get; set; }
    public int      ValuedOffers  { get; set; }
    public DateTimeOffset ComputedAt { get; set; }
}

public class LpStoreCorp
{
    public int       CorporationId { get; set; }
    public bool      HasStore      { get; set; }
    public int       OfferCount    { get; set; }
    public DateTime? LastCheckedAt { get; set; }
}

public class CharacterMedal
{
    public int    Id            { get; set; }  // auto-increment
    public long   CharacterId   { get; set; }
    public int    MedalId       { get; set; }
    public int    CorporationId { get; set; }
    public long   IssuerId      { get; set; }
    public DateTimeOffset Date  { get; set; }
    public string Reason        { get; set; } = "";
    public string Status        { get; set; } = "";
}

public class StandingEntry
{
    public long   OwnerId   { get; set; }
    public string OwnerType { get; set; } = "";
    public long   FromId    { get; set; }
    public string FromType  { get; set; } = "";
    public float  Standing  { get; set; }
}

/// <summary>
/// The public ESI profile of an NPC corporation.
///
/// <para>⚠️ Kept because the SDE import throws these away. NpcCorpYaml reads name and factionID
/// and nothing else, so the headquarters, ticker, description and tax rate never reach the
/// database — which is why the NPC entity page could not show them. ESI serves the same facts on
/// a public route, one call per corporation, so they are fetched when a page is opened and kept.</para>
///
/// <para>NPC corporations do not change, so a stored row is used indefinitely.</para>
/// </summary>
public class NpcCorpProfile
{
    public long   CorporationId { get; set; }
    public string Ticker        { get; set; } = "";
    public string Description   { get; set; } = "";
    public string Url           { get; set; } = "";
    public long   CeoId         { get; set; }

    /// <summary>⚠️ NOT one of the corporation's own stations. A militia corporation owns none and
    /// is still headquartered somewhere: Malakim Zealots run out of an Archangels station.</summary>
    public long   HomeStationId { get; set; }

    public int    MemberCount   { get; set; }
    public double TaxRate       { get; set; }
    public DateTimeOffset FetchedUtc { get; set; }
}

public class CharacterTitle
{
    public long   CharacterId { get; set; }
    public int    TitleId     { get; set; }
    public string Name        { get; set; } = "";
}

public class CharacterRole
{
    public long   CharacterId { get; set; }
    public string Role        { get; set; } = "";
    public string RoleType    { get; set; } = "";
}

public class StoredFitting
{
    public int    FittingId   { get; set; }
    public long   CharacterId { get; set; }
    public string Name        { get; set; } = "";
    public string Description { get; set; } = "";
    public int    ShipTypeId  { get; set; }
}

public class FittingItem
{
    public int    Id        { get; set; }  // auto-increment
    public int    FittingId { get; set; }
    public int    TypeId    { get; set; }
    public string Flag      { get; set; } = "";
    public int    Quantity  { get; set; }
}

// ── Corp divisions (wallet/hangar names) ──────────────────────────────────────

public class CorpDivision
{
    public long   CorporationId { get; set; }
    public int    Division      { get; set; }    // 1–7
    public string DivisionType  { get; set; } = ""; // "wallet" or "hangar"
    public string Name          { get; set; } = "";
}

// ── Corp membership & roles ───────────────────────────────────────────────────

public class CorpMember
{
    public long CorporationId { get; set; }
    public long CharacterId   { get; set; }
}

/// <summary>
/// Corp member tracking (/corporations/{id}/membertracking/). Current values only — ESI
/// reports the LAST logon/logoff, not a history, so a row is overwritten on every poll and
/// cannot answer "was this character active in March". CorpMemberSession exists for that.
/// </summary>
public class CorpMemberTracking
{
    public long            CorporationId { get; set; }
    public long            CharacterId   { get; set; }
    public DateTimeOffset? StartDate     { get; set; }   // joined the corp
    public DateTimeOffset? LogonDate     { get; set; }
    public DateTimeOffset? LogoffDate    { get; set; }
    public long?           LocationId    { get; set; }
    public int?            ShipTypeId    { get; set; }
    public long?           BaseId        { get; set; }
    public DateTimeOffset  UpdatedAt     { get; set; }
}

/// <summary>
/// One observed login, derived by watching CorpMemberTracking.LogonDate change between
/// polls. ESI only ever exposes the latest logon, so this is the only way to accumulate the
/// dated history that per-month activity reporting needs.
///
/// Forward-only by nature: it can say nothing about months that elapsed before tracking
/// started, and a login is missed entirely if the member logs in and out again between two
/// polls of the same corp.
/// </summary>
public class CorpMemberSession
{
    public long            Id            { get; set; }
    public long            CorporationId { get; set; }
    public long            CharacterId   { get; set; }
    /// <summary>The logon timestamp ESI reported — the login itself, not when we saw it.</summary>
    public DateTimeOffset  LogonDate     { get; set; }
    public DateTimeOffset? LogoffDate    { get; set; }
    public long?           LocationId    { get; set; }
    public int?            ShipTypeId    { get; set; }
    public DateTimeOffset  RecordedAt    { get; set; }
}

public class CorpMemberRole
{
    public long   CorporationId { get; set; }
    public long   CharacterId   { get; set; }
    public string Role          { get; set; } = "";
    public string RoleType      { get; set; } = "";
}

public class CorpTitle
{
    public long   CorporationId { get; set; }
    public int    TitleId       { get; set; }
    public string Name          { get; set; } = "";
}

public class CorpMedal
{
    public long   CorporationId { get; set; }
    public int    MedalId       { get; set; }
    public string Title         { get; set; } = "";
    public string Description   { get; set; } = "";
    public long   CreatorId     { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// ── Corp infrastructure ───────────────────────────────────────────────────────

public class CorpStructure
{
    public long   CorporationId      { get; set; }
    public long   StructureId        { get; set; }
    public string Name               { get; set; } = "";
    public int    TypeId             { get; set; }
    public int    SystemId           { get; set; }
    public int?   ProfileId          { get; set; }
    public string State              { get; set; } = "";
    public DateTimeOffset? StateTimerStart    { get; set; }
    public DateTimeOffset? StateTimerEnd      { get; set; }
    public DateTimeOffset? UnanchorsAt        { get; set; }
    public DateTimeOffset? FuelExpires        { get; set; }
    public DateTimeOffset? NextReinforceApply { get; set; }
    public int?   NextReinforceHour  { get; set; }
    public int?   ReinforceHour      { get; set; }
}

// Resolution status of a tracked player structure.
public enum StructureStatus
{
    Pending  = 0,   // seen as a location ID, not yet queried
    Resolved = 1,   // /universe/structures returned data
    NoAccess = 2,   // 403 — no docking rights; we can't read its details
    NotFound = 3,   // 404 — structure gone/unanchored
}

// The formal table of player-owned structures anchored in space. Seeded from any location ID we
// receive (assets, contracts, industry, market, wallet, notifications) and enriched via
// /universe/structures/{id}/ when a character has docking access. NPC stations live in the SDE
// (SdeStations) — this table is player structures only.
public class StructureName
{
    public long          StructureId   { get; set; }
    public string        Name          { get; set; } = "";
    public int           SolarSystemId { get; set; }
    public long          OwnerId       { get; set; }   // owning corporation id (0 if unknown)
    public long          AllianceId    { get; set; }   // owning corp's alliance (0 if none/unknown)
    public int           TypeId        { get; set; }   // structure type id (Keepstar = 35834)
    public double        X             { get; set; }   // position within the solar system
    public double        Y             { get; set; }
    public double        Z             { get; set; }
    public long          NearestCelestialId { get; set; }  // Phase 2 — nearest planet/moon/gate
    public string        NearestCelestial   { get; set; } = "";
    public int           Status        { get; set; }   // StructureStatus
    public DateTimeOffset PulledAt     { get; set; }
}

// Structures whose name could not be resolved (no docking rights = 403, or gone = 404).
// Used to stop re-polling them every cycle; retried only after a backoff period.
public class StructureNameFailure
{
    public long           StructureId { get; set; }
    public DateTimeOffset FailedAt    { get; set; }
    public int            StatusCode  { get; set; }
}

public class CorpStarbase
{
    public long   CorporationId   { get; set; }
    public long   StarbaseId      { get; set; }
    public int    TypeId          { get; set; }
    public int    SystemId        { get; set; }
    public long   MoonId          { get; set; }
    public string State           { get; set; } = "";
    public DateTimeOffset? UnanchorAt      { get; set; }
    public DateTimeOffset? ReinforcedUntil { get; set; }
    public DateTimeOffset? OnlinedSince    { get; set; }
}

/// <summary>
/// A corporation's skyhook, from /corporations/{id}/structures/skyhooks and its detail (both want
/// a Station_Manager). A skyhook whose detail was refused keeps the last one read.
/// </summary>
public class CorpSkyhook
{
    public long   CorporationId { get; set; }
    public long   SkyhookId     { get; set; }
    public int    PlanetId      { get; set; }
    /// <summary>ShieldVulnerable, ArmorReinforced, ArmorVulnerable, HullReinforced, HullVulnerable;
    /// empty until the detail has been read.</summary>
    public string State         { get; set; } = "";
    public bool   IsActive      { get; set; }
    /// <summary>Lowered by a mercenary den attached to the skyhook.</summary>
    public long?  EffectiveWorkforce { get; set; }
    public DateTimeOffset? ReinforcedUntil { get; set; }
    public DateTimeOffset? TheftStart      { get; set; }
    public DateTimeOffset? TheftEnd        { get; set; }
    public DateTimeOffset? PulledAt        { get; set; }
}

/// <summary>A reagent a skyhook holds, secured and unsecured, as of its last cycle.</summary>
public class CorpSkyhookReagent
{
    public long CorporationId  { get; set; }
    public long SkyhookId      { get; set; }
    public int  TypeId         { get; set; }
    public long SecuredStock   { get; set; }
    public long UnsecuredStock { get; set; }
    public DateTimeOffset LastCycle { get; set; }
}

/// <summary>
/// A character's mercenary den, from /characters/{id}/structures/mercenary-dens and its detail.
/// Infomorphs, development and anarchy are as of <see cref="PulledAt"/>; the infomorphs at the
/// reading before (<see cref="PrevInfomorphs"/>) give how fast they build.
/// </summary>
public class CharMercenaryDen
{
    public long   CharacterId        { get; set; }
    public long   DenId              { get; set; }
    public int    TypeId             { get; set; }
    public int    PlanetId           { get; set; }
    public long   SkyhookId          { get; set; }
    public long   SkyhookCorporationId { get; set; }
    /// <summary>Running, Paused (e.g. reinforced) or Disabled (e.g. the owner lacks the skills).</summary>
    public string State              { get; set; } = "";
    public long   Infomorphs         { get; set; }
    public long   DevelopmentAmount  { get; set; }
    /// <summary>0–4, from ESI's "Level0"–"Level4"; -1 when ESI sent none.</summary>
    public int    DevelopmentLevel   { get; set; }
    public long   AnarchyAmount      { get; set; }
    public int    AnarchyLevel       { get; set; }
    public DateTimeOffset? ReinforcedUntil { get; set; }
    /// <summary>Null until the detail has been read once.</summary>
    public DateTimeOffset? PulledAt  { get; set; }
    public long?  PrevInfomorphs     { get; set; }
    public DateTimeOffset? PrevPulledAt { get; set; }
}

/// <summary>A mercenary tactical operation open to a character, from one of their dens.</summary>
public class CharMercenaryOperation
{
    public long   CharacterId   { get; set; }
    /// <summary>ESI's UUID.</summary>
    public string OperationId   { get; set; } = "";
    public long   DenId         { get; set; }
    public int    DungeonTypeId { get; set; }
    /// <summary>Available, Started, Completed, Expired or Removed.</summary>
    public string State         { get; set; } = "";
    public DateTimeOffset Expires { get; set; }
    /// <summary>When it was first seen: what the "new operation" alert goes by.</summary>
    public DateTimeOffset SeenAt  { get; set; }
}

/// <summary>A service an Upwell structure offers, as the structure list names it, and its state
/// (online / offline / cleanup). Replaced with the structure list on every poll.</summary>
public class CorpStructureService
{
    public long   CorporationId { get; set; }
    public long   StructureId   { get; set; }
    public string Name          { get; set; } = "";
    public string State         { get; set; } = "";
}

/// <summary>A tower's settings: who may use it, who may run it, and when its guns fire. The
/// fuel in its bay goes to <see cref="CorpFuelBay"/> with everyone else's.</summary>
public class CorpStarbaseDetail
{
    public long    CorporationId            { get; set; }
    public long    StarbaseId               { get; set; }
    public bool    AllowAllianceMembers     { get; set; }
    public bool    AllowCorporationMembers  { get; set; }
    public string  Anchor                   { get; set; } = "";
    public string  Unanchor                 { get; set; } = "";
    public string  Online                   { get; set; } = "";
    public string  Offline                  { get; set; } = "";
    public string  FuelBayTake              { get; set; } = "";
    public string  FuelBayView              { get; set; } = "";
    public bool    AttackIfAtWar            { get; set; }
    public bool    AttackIfSecurityDropping { get; set; }
    public double? AttackSecurityThreshold  { get; set; }
    public double? AttackStandingThreshold  { get; set; }
    public bool    UseAllianceStandings     { get; set; }
    public DateTimeOffset PulledAt          { get; set; }
}

/// <summary>
/// One fuel in one structure's or tower's fuel bay, and how fast it has been going.
///
/// <para>Quantity is the latest reading: for a structure from the corp's assets (flag
/// StructureFuel), for a tower from its starbase detail. The baseline is the reading the current
/// run started from — set when the row is first seen and again whenever the quantity goes UP,
/// which is a refuel — so (BaselineQuantity − Quantity) over (SeenAt − BaselineAt) is the
/// average burn since the bay was last topped up. Measured rather than worked out, it covers what
/// the game data does not say: Metenox's magmatic gas, a jump bridge's liquid ozone, a tower's
/// charters and any fuel bonus.</para>
/// </summary>
public class CorpFuelBay
{
    public long   CorporationId    { get; set; }
    public long   LocationId       { get; set; }   // structure id or starbase id
    public int    TypeId           { get; set; }
    public long   Quantity         { get; set; }
    public DateTimeOffset SeenAt   { get; set; }
    public long   BaselineQuantity { get; set; }
    public DateTimeOffset BaselineAt { get; set; }
}

/// <summary>
/// The fit a corporation's structures of one type should carry, set on Corp Structures → Config.
///
/// <para>The fit is a saved one — EVE Console's (FitSource "app", FitId a SavedFit) or a
/// character's in the game ("game", FitId the fitting, FitOwnerId the character). It is read
/// afresh each time, so editing it changes what is checked. ⚠️ The game cannot change a fitting
/// in place: saving it again deletes it and makes a new one with a new id, so a fitting gone by
/// its id is looked for again by its owner, name and hull. Items is the fit as last read, as JSON
/// in the game's fitting item form (type_id, flag, quantity) — what is checked when the fit itself
/// can no longer be found.</para>
/// </summary>
public class CorpStructureFit
{
    public long   CorporationId   { get; set; }
    public int    StructureTypeId { get; set; }
    public string FitSource       { get; set; } = "";   // "app" or "game"
    public long   FitId           { get; set; }
    public long   FitOwnerId      { get; set; }         // the character, for a game fitting; 0 for the app's
    public string FitName         { get; set; } = "";
    public string Items           { get; set; } = "";
    public DateTimeOffset ItemsAt { get; set; }
}

public class CorpFacility
{
    public long   CorporationId { get; set; }
    public long   FacilityId   { get; set; }
    public int    TypeId       { get; set; }
    public int    SystemId     { get; set; }
    public int?   RegionId     { get; set; }
    public float? TaxRate      { get; set; }
}

// ── Corp mining ───────────────────────────────────────────────────────────────

public class CorpMiningExtraction
{
    public long   CorporationId       { get; set; }
    public long   MoonId              { get; set; }
    public long   StructureId         { get; set; }
    public DateTimeOffset ExtractionStartTime { get; set; }
    public DateTimeOffset ChunkArrivalTime    { get; set; }
    public DateTimeOffset NaturalDecayTime    { get; set; }
}

public class CorpMiningObserver
{
    public long   CorporationId { get; set; }
    public long   ObserverId    { get; set; }
    public string ObserverType  { get; set; } = "";
    public DateTimeOffset LastUpdated { get; set; }
}

/// <summary>
/// One day of moon mining seen by a corp refinery: a character, the corporation they were in
/// then (anyone with access can mine there), an ore, and that day's total.
///
/// <para>⚠️ A DAY per row, and every day kept. ESI answers with one row per character, ore and
/// date, going back about 90 days. The first table was keyed without the date and kept only each
/// miner's newest day per ore, so every earlier day was dropped and monthly mining read low. A
/// poll now replaces the days ESI sent and keeps the ones that have aged out of it.</para>
/// </summary>
public class CorpMiningLedgerEntry
{
    public long   CorporationId         { get; set; }
    public long   ObserverId            { get; set; }
    public long   CharacterId           { get; set; }
    public int    TypeId                { get; set; }
    public long   Quantity              { get; set; }
    public long   RecordedCorporationId { get; set; }

    /// <summary>The mining DATE, at 00:00 UTC. ESI sends a bare date, which the JSON reader
    /// makes midnight in the polling machine's zone; it is stored the same from every machine,
    /// either side of a clock change, because it is part of the key.</summary>
    public DateTimeOffset LastUpdated   { get; set; }
}

// ── Corp projects ────────────────────────────────────────────────────────────

public class CorpProject
{
    public long   CorporationId   { get; set; }
    public string ProjectId       { get; set; } = "";  // UUID string from ESI
    public string Name            { get; set; } = "";
    public string State           { get; set; } = "";
    public DateTimeOffset LastModified   { get; set; }
    public long   ProgressCurrent { get; set; }
    public long   ProgressDesired { get; set; }
    public double RewardInitial   { get; set; }
    public double RewardRemaining { get; set; }
    public string Description     { get; set; } = "";
    public string Career          { get; set; } = "";
    public DateTimeOffset? Created { get; set; }
    public double RewardPerContrib { get; set; }
    public long?  CreatorId       { get; set; }
    public string CreatorName     { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    // True once a terminal-state project has had both detail + all contributors successfully fetched.
    // Static projects are never re-fetched for detail/contributors — only list-level fields update.
    public bool    IsStatic          { get; set; }
    // True when the project appears in the list but its detail endpoint returns 404 (detail not
    // available to us). We keep updating cheap list fields but stop retrying the detail call.
    public bool    DetailUnavailable { get; set; }
    // True for a finished project made static WITHOUT its contributors, because this
    // corporation's token could not read them. Fetched once more when it can; see
    // EsiPollingService.FetchCorpProjectsAsync.
    public bool    ContributorsPending { get; set; }
    public string? ConfigType        { get; set; }  // e.g. "deliver_item"
    public string? ConfigurationJson { get; set; }
}

public class CorpProjectContributor
{
    public long   CorporationId { get; set; }
    public string ProjectId     { get; set; } = "";  // UUID string
    public long   CharacterId   { get; set; }
    public string Name          { get; set; } = "";
    public long   Contributed   { get; set; }
}

// ── Standing projects (operator-defined repeating projects) ──────────────────

public class CorpStandingProject
{
    public long   Id              { get; set; }
    public long   CorporationId   { get; set; }
    public string ProjectType     { get; set; } = "destroy_npc";  // "deliver_item" | "destroy_npc"
    // deliver_item fields
    public int?   ItemTypeId      { get; set; }
    public string ItemTypeName    { get; set; } = "";
    public long?  StationId       { get; set; }
    public string StationName     { get; set; } = "";
    // destroy_npc fields
    // "system" | "region_adm" | "constellation_adm" | "alliance_sov"
    public string ScopeType       { get; set; } = "system";
    public int?   SolarSystemId   { get; set; }
    public string SolarSystemName { get; set; } = "";
    // Region, constellation or alliance ID, depending on ScopeType. Alliance ids are well inside
    // int range, and one column beats three places to look for what a project is scoped to.
    public int?   ScopeEntityId   { get; set; }
    public string ScopeEntityName { get; set; } = "";
    public double? MinAdm         { get; set; }   // minimum ADM threshold for ADM scopes
    public DateTimeOffset CreatedAt { get; set; }
}

// ── Corp Top 10 exclude list ──────────────────────────────────────────────────

public class CorpTop10Exclude
{
    public long   EntityId   { get; set; }
    public string EntityType { get; set; } = "";  // "character" or "corporation"
    public string EntityName { get; set; } = "";
}

// ── Net worth history ─────────────────────────────────────────────────────────

public class NetWorthSnapshot
{
    public long   OwnerId            { get; set; }
    public string OwnerType          { get; set; } = "";  // "character" or "corporation"
    public string Date               { get; set; } = "";  // "yyyy-MM-dd" UTC
    public double AssetValue         { get; set; }
    public double IndustryJobValue   { get; set; }
    public double WalletBalance      { get; set; }
    public double SellOrderValue     { get; set; }
    public double BuyOrderEscrow     { get; set; }
    public double ContractCollateral { get; set; }
    public double ContractValue      { get; set; }
    public double Total              { get; set; }
    public DateTimeOffset ComputedAt { get; set; }
}

// ── Per-type price history ──────────────────────────────────────────────────────

// One row per TypeId per UTC day. Like NetWorthSnapshot, the current day's row is
// recomputed and overwritten as prices refresh; once the day rolls over the prior
// day's values are frozen, giving a point-in-time view of each price. Values are
// nullable — null means "no price of that kind on that day", distinct from 0.
public class TypePriceSnapshot
{
    public int    TypeId        { get; set; }
    public string Date          { get; set; } = "";  // "yyyy-MM-dd" UTC
    public double? MarketValue   { get; set; }        // from the asset-value market config + price type
    public double? BuildCost     { get; set; }        // BuildCosts.TotalCost
    public double? ContractPrice { get; set; }        // ContractPricing.EffectivePrice
    public double? ReprocessValue { get; set; }       // ReprocessingValues.Value (the ReprocessingItemValues set): a unit's materials, reprocessed, at the day's prices
    public double? AcquisitionCost { get; set; }      // AcquisitionCosts.UnitCost: what our own purchases paid per unit over the period
    public DateTimeOffset ComputedAt { get; set; }
}

/// <summary>
/// What we paid for an item: every unit our characters and corporations bought in the period
/// (Settings → Market, 30 days by default), from market buys and single-type contracts, as total
/// ISK over total units. Only for items we bought; rebuilt whole by <c>AcquisitionCosts</c>.
/// </summary>
public class AcquisitionCost
{
    public int    TypeId     { get; set; }   // key
    public double UnitCost   { get; set; }   // TotalCost / Units
    public long   Units      { get; set; }
    public double TotalCost  { get; set; }
    public int    Purchases  { get; set; }   // market transactions + contracts behind it
    public int    Days       { get; set; }   // the period it was taken over
    public DateTimeOffset UpdatedAt { get; set; }
}

// ── Order Tracker (user-entered outgoing orders) ────────────────────────────────

// A user-tracked order: an item the user has agreed to supply to someone. Entirely user-entered
// (not from ESI). Status moves pending → completed/canceled.
public class TrackedOrder
{
    public int    Id            { get; set; }   // autoincrement
    public int    TypeId        { get; set; }
    public int    Units         { get; set; } = 1;
    public string Buyer         { get; set; } = "";   // who the item is sent to — the picked name

    /// <summary>
    /// The picked buyer's id, and whether it names a character or a corporation.
    ///
    /// <para>⚠️ Zero on any order created while the buyer was still free text. Those keep the
    /// typed name and simply do not link; re-picking the buyer on the row fills them in. Nothing
    /// back-fills automatically — a name alone does not identify a pilot, and guessing would
    /// attach the wrong id to somebody's order history.</para>
    /// </summary>
    public long   BuyerId       { get; set; }
    public string BuyerType     { get; set; } = "";   // "character" | "corporation" | ""

    public string? EstimatedDate { get; set; }        // "yyyy-MM-dd", user's estimate
    public double PurchasePrice { get; set; }         // total agreed price for the order
    public string Status        { get; set; } = "pending";   // pending | completed | canceled

    /// <summary>
    /// Where the units are expected to come from, worked out by OrderFulfilmentService:
    /// "" (nothing found), "stock", "job", or "contract" once one has delivered it.
    /// </summary>
    public string FulfilmentSource { get; set; } = "";

    /// <summary>
    /// The soonest of <see cref="LinkedJobIds"/>, or null when nothing is building this.
    ///
    /// <para>⚠️ The head of that list, not a fact of its own. Kept because a contracted order
    /// clears an in-flight job by id and older rows carry only this one.</para>
    /// </summary>
    public int?   LinkedJobId      { get; set; }

    /// <summary>
    /// Every industry job claimed for this order, soonest first, comma separated.
    ///
    /// <para>⚠️ An order for fifty needs as many jobs as it takes. One link per order promised
    /// the whole order against one job's output and left the rest of the shortfall invisible —
    /// a run of five against an order for fifty read exactly like a run of fifty.</para>
    /// </summary>
    public string LinkedJobIds     { get; set; } = "";

    /// <summary>
    /// Units of this order sitting on the shelf right now, reserved against earlier orders.
    ///
    /// <para>Recorded rather than recomputed for display, because the reservation only makes
    /// sense in rank order: a priority order takes from the shelf before an older ordinary one,
    /// and only the pass that walks them knows what each was actually left.</para>
    /// </summary>
    public int    StockOnHand      { get; set; }

    /// <summary>What the jobs in <see cref="LinkedJobIds"/> will produce, runs times output.</summary>
    public int    UnitsInBuild     { get; set; }

    /// <summary>
    /// The one contract to name for this order, out of <see cref="LinkedContracts"/>: the oldest
    /// still waiting for the buyer to accept it, or else the latest. Null when there are none.
    ///
    /// <para>⚠️ Kept because the mail, the web site, alarms and labels all read it — and on
    /// an order with one contract, which is most of them, it is exactly what it always was.</para>
    /// </summary>
    public int?   LinkedContractId { get; set; }

    /// <summary>
    /// Every contract carrying this order, oldest first, with the units each carries:
    /// "236432592:1,236455120:1". Matched by OrderFulfilmentService — issued by one of our
    /// characters or personal corporations, to this order's buyer, after the order was placed —
    /// or attached by hand, as a bare id until the pass has counted its units. Read and written
    /// through <see cref="OrderContractLinks"/>.
    ///
    /// <para>⚠️ Several, and with units. An order for several often goes out over several
    /// contracts, and one contract can carry two orders for the same buyer; a single link per
    /// order either completed an order for two on a contract carrying one, or never linked the
    /// one-hull contract at all.</para>
    /// </summary>
    public string LinkedContracts  { get; set; } = "";

    /// <summary>Units on contracts the buyer has accepted. The order completes when these are
    /// all of <see cref="Units"/>.</summary>
    public int    UnitsDelivered   { get; set; }

    /// <summary>Units on contracts made out and not yet accepted. Nothing on the shelf or in
    /// build is held for these.</summary>
    public int    UnitsContracted  { get; set; }

    /// <summary>
    /// When the order was settled — completed or cancelled. Set from the contract's acceptance
    /// date when a contract closed it, and to today when the user sets the status by hand.
    /// </summary>
    public string? CompletedOn { get; set; }

    /// <summary>Hand-marked to jump the queue, ahead of every order ranked by date.</summary>
    public bool   IsPriority    { get; set; }

    /// <summary>
    /// The store this order came from, or zero for one entered by hand.
    ///
    /// <para>Also what marks an order as having arrived by mail, which decides whether the buyer
    /// is told about changes to it. An order typed in after a conversation in chat has no thread
    /// to reply to, and mailing its owner out of the blue about a date they already know would be
    /// noise.</para>
    /// </summary>
    public int    StoreId       { get; set; }

    /// <summary>
    /// What ties the rows of one order together, and what the buyer quotes back.
    ///
    /// <para>⚠️ An order is one row per item type, but a buyer orders several things at once and
    /// then asks about "my order" as one thing. This is that thing. Empty on orders entered by
    /// hand, which are already single items in practice.</para>
    ///
    /// <para>Held on the rows rather than in a header table so the Order Tracker keeps working
    /// exactly as it does — every row is still an order of one item, with its own status and its
    /// own fulfilment. Cancelling "the order" cancels its rows; a partly-delivered order is
    /// simply rows in different states, which is the truth of it.</para>
    /// </summary>
    public string OrderRef      { get; set; } = "";

    /// <summary>
    /// The web site's own id for an order placed there, or empty.
    ///
    /// <para>What ties a row back to the site's record, and what says the order arrived by web
    /// rather than by mail: a store order with no web id was mailed in.</para>
    /// </summary>
    public string WebOrderId    { get; set; } = "";

    /// <summary>
    /// Whether the buyer wants EVE mail as the order moves. Asked on the web site when it takes
    /// an order; an order that came by mail, or was entered by hand, is mailed as it always was.
    /// </summary>
    public bool   MailUpdates   { get; set; } = true;


    /// <summary>
    /// What the buyer was last told about this line: its status and estimated date, joined.
    ///
    /// <para>⚠️ How a mailed order knows it owes an update, without the fulfilment pass having to
    /// know anything about mail. OrderFulfilmentService writes the estimate; the store's own pass
    /// notices that what is on the row differs from what was sent and sends the difference. No
    /// call between them, and it survives a restart mid-change — the comparison is against
    /// persisted state, not an event nobody caught.</para>
    ///
    /// <para>Set when the order is created, so the confirmation mail counts as having told them.</para>
    /// </summary>
    public string NotifiedState  { get; set; } = "";

    /// <summary>
    /// Who the contract should be made out to, when that is not the buyer.
    ///
    /// <para>Optional, and empty on most orders — a contract goes to whoever ordered unless told
    /// otherwise. A buyer ordering on behalf of their corporation, or for an alt that will
    /// actually fly the thing, needs somewhere to say so, and saying it in the order is better
    /// than saying it in a separate conversation nobody can find later.</para>
    ///
    /// <para>⚠️ Set from a dragged link rather than typed text. A character and a corporation can
    /// share a name, and "make the contract out to my hauler" is not something to guess at.</para>
    /// </summary>
    public long   ContractToId   { get; set; }
    public string ContractToName { get; set; } = "";
    public string ContractToType { get; set; } = "";   // "character" | "corporation" | ""

    /// <summary>
    /// "sell" — we sell to <see cref="Buyer"/>, the order this table always held — or "buy": the
    /// other party sells to us, off a store's Buy listing.
    ///
    /// <para>⚠️ On a buy order <see cref="Buyer"/> is the SELLER, and the goods come in. Nothing
    /// is taken from the shelf or a job for it, it is no demand for anything, and its contracts
    /// are theirs to us — see OrderFulfilmentService. Read through <see cref="IsBuy"/>.</para>
    /// </summary>
    public string Side           { get; set; } = StorePosting.Sell;

    /// <summary>The store listing (<see cref="SalePosting"/>) the order was placed against, or
    /// zero: entered by hand, or placed before a store had more than one.</summary>
    public int    PostingId      { get; set; }

    /// <summary>
    /// A buy order's contracts' asking price added up, once they carry the whole order and
    /// nothing else; zero until then, and on sell orders.
    ///
    /// <para>Kept beside <see cref="PurchasePrice"/>, the price quoted, rather than written over
    /// it as a sell order's is: a contract asking more than was agreed is linked all the same, and
    /// the difference is what the owner needs to see before accepting it.</para>
    /// </summary>
    public double ContractedPrice { get; set; }

    public bool IsBuy => Side == StorePosting.Buy;

    /// <summary>
    /// A buy order's contracts ask more than was quoted for the units they carry, by more than
    /// rounding. Pro rata, so the first of two contracts at the agreed rate is not flagged.
    /// </summary>
    public bool AsksMore => IsBuy && UnitsDelivered + UnitsContracted > 0
        && ContractedPrice > PurchasePrice * Math.Min(Units, UnitsDelivered + UnitsContracted) / Math.Max(1, Units) + 0.5;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// One tag on one order.
///
/// <para><b>Free text, and no table of its own.</b> A label is whatever somebody typed — "Capital
/// Program" — and the list offered in the pickers is simply the distinct values in
/// use. That means a label nothing carries any more stops being offered, which is the right
/// behaviour: a list of tags nobody uses is a list nobody reads.</para>
///
/// <para>⚠️ A row per label rather than a delimited string on the order. Orders are filtered and
/// counted by label, and a LIKE against a comma-separated column matches "Capital" inside
/// "First Capital Program" — which is the kind of wrong answer nobody checks.</para>
/// </summary>
public class OrderLabel
{
    public int    OrderId { get; set; }
    public string Label   { get; set; } = "";
}

/// <summary>
/// The same labels, on a sale.
///
/// <para>Keyed like <c>SaleExclusions</c>: a sale has no row of its own to hang an id on — it is
/// a wallet transaction or a contract, and only the pair identifies it.</para>
///
/// <para>⚠️ Kept in step with <see cref="OrderLabel"/> wherever an order and a sale are the same
/// contract. Two tables rather than one because the two sides exist independently and either can
/// be labelled first — an order is tagged the day it is placed, and the contract that fulfils it
/// may not exist for a week. See OrderLabelService.</para>
/// </summary>
public class SaleLabel
{
    /// <summary>"Market" or "Contract" — matches SaleRowVm.Kind.</summary>
    public string Kind   { get; set; } = "";
    public long   SaleId { get; set; }
    public string Label  { get; set; } = "";
}

// ── Error logging ─────────────────────────────────────────────────────────────

public class AppErrorEntry
{
    public int    Id           { get; set; }
    public DateTimeOffset OccurredAt  { get; set; }
    public string Source      { get; set; } = "";
    public string Context     { get; set; } = "";
    public string Message     { get; set; } = "";
    public string? InnerMessage { get; set; }

    /// <summary>
    /// Which machine reported it, and whether that process had a window.
    ///
    /// <para>⚠️ Recorded because this log is SHARED now. With several clients on one PostgreSQL
    /// database every one of them writes here, so "the Overview panel is failing" no longer says
    /// whose Overview — and the same fault on the headless worker means something quite different
    /// from the same fault in somebody's window. Two columns answer both questions.</para>
    ///
    /// <para>Defaulted rather than nullable so a client on an older build, whose EF does not know
    /// these columns exist, can still insert a row.</para>
    /// </summary>
    public string HostName { get; set; } = "";

    public bool Headless { get; set; }

    /// <summary>
    /// How serious it is (<see cref="LogSeverity"/>). Error unless the writer says otherwise, so
    /// every row written before the column existed, and every client still on an older build,
    /// reads as the error it was logged as.
    /// </summary>
    public int Severity { get; set; }
}

/// <summary>What a row in the error log is: a fault, something worth a look, or a record of what
/// happened that is kept because the log is what stays (an SDE import's counts, say).</summary>
public enum LogSeverity { Error = 0, Warning = 1, Note = 2 }

// ── Client activity monitoring ────────────────────────────────────────────────

/// <summary>
/// Current live session state for a character, refreshed by the char.online /
/// char.location / char.ship polling endpoints.
///
/// Kept in its own table rather than as columns on Character so that fast-changing
/// session state never collides with the identity/skill upserts that write the
/// Character row.
/// </summary>
public class CharacterStatus
{
    public long CharacterId { get; set; }

    public bool            Online      { get; set; }
    public DateTimeOffset? LastLogin   { get; set; }
    public DateTimeOffset? LastLogout  { get; set; }
    public int?            LoginCount  { get; set; }

    // Location. StationId and StructureId are both null when in space.
    //
    // RETAINED AFTER LOGOUT — deliberately. These hold last-known position, which is
    // what cross-alt planning needs ("which of my characters is nearest system X"),
    // and that has to work for logged-off alts. Use Online to tell whether the
    // character is there right now, and LocationCheckedAt for how fresh it is.
    public int?  SolarSystemId { get; set; }
    public long? StationId     { get; set; }
    public long? StructureId   { get; set; }

    public int?    ShipTypeId { get; set; }
    public long?   ShipItemId { get; set; }
    public string? ShipName   { get; set; }

    public DateTimeOffset? OnlineCheckedAt   { get; set; }
    public DateTimeOffset? LocationCheckedAt { get; set; }
    public DateTimeOffset? ShipCheckedAt     { get; set; }

    // The last undock the location poll saw: a docked→space transition, stamped when it was
    // observed, with where it was from. Current state alone cannot say "they just undocked" —
    // in space is in space whether it began a second or a day ago — and this is what the
    // Ship Undocks alarm keys on. One per character: a dock and undock inside one poll
    // interval is one undock as far as anything reading this can tell.
    public DateTimeOffset? UndockedAt       { get; set; }
    /// <summary>The station or structure left. Stations are small ids, structures are 64-bit.</summary>
    public long?           UndockedFromId   { get; set; }
    /// <summary>Its system — taken from the docked location itself, so it needs no structure lookup.</summary>
    public int?            UndockedSystemId { get; set; }

    // ⚠️ The ship as it was AT the undock, copied from the ship poll's last word at that moment.
    // The alarm used to judge an undock by the ship on this row when it looked — the current
    // one — and it looks at every undock of the last ten minutes on every pass, so a swap of
    // ship re-judged the old undock under the new hull: a freighter's undock became "undocked
    // in a pod" three minutes later when the pilot left the freighter, and a pod's undock became
    // "undocked with no jump fuel" once they boarded a jump freighter. Null on rows stamped
    // before these columns existed, when the current ship is the only answer there is.
    public int?            UndockedShipTypeId { get; set; }
    public long?           UndockedShipItemId { get; set; }
    public string?         UndockedShipName   { get; set; }

    // The last change of system the location poll saw, and where from: a gate, a jump drive,
    // a bridge — the poll cannot tell which, but the stargate map can (a jump drive lands you
    // somewhere no gate leads from where you were). What the wake-up alarm's arrival mode keys
    // on: landed, and not docked yet.
    public DateTimeOffset? SystemChangedAt  { get; set; }
    public int?            PreviousSystemId { get; set; }

    /// <summary>True when the character is docked (station or structure).</summary>
    public bool IsDocked => StationId is not null || StructureId is not null;
}

/// <summary>
/// Per-file parse position for the game log importer, so a restart resumes exactly
/// where it stopped instead of re-reading or skipping.
/// </summary>
public class GameLogFile
{
    public string Path { get; set; } = "";

    public long?   CharacterId   { get; set; }
    public string? CharacterName { get; set; }

    /// <summary>Byte offset already consumed.</summary>
    public long LastOffset { get; set; }
    /// <summary>Lines already consumed; combined with Path this makes rows unique.</summary>
    public long LastLineNumber { get; set; }
    /// <summary>File length at last read — a smaller length means truncation or replacement.</summary>
    public long LastFileLength { get; set; }

    public DateTimeOffset FirstSeenAt  { get; set; }
    public DateTimeOffset LastParsedAt { get; set; }
}

/// <summary>
/// One parsed game log line worth keeping.
///
/// ⚠ OccurredAt is an ISO-8601 STRING, not DateTimeOffset. EF Core's SQLite provider
/// cannot translate DateTimeOffset comparisons inside a LINQ Where — it throws at
/// runtime and the failure is easy to swallow in a background loop. Tools will
/// certainly want to filter by date, so this follows the same string-date pattern as
/// MarketTypeHistory.Date. Format "yyyy-MM-ddTHH:mm:ssZ" sorts lexicographically.
/// </summary>
public class GameLogEvent
{
    public int    Id         { get; set; }
    public string OccurredAt { get; set; } = "";
    public string Kind       { get; set; } = "";

    public long?   CharacterId   { get; set; }
    public string? CharacterName { get; set; }

    /// <summary>Provenance. With LineNumber this identifies the source line exactly.</summary>
    public string SourceFile { get; set; } = "";
    public long   LineNumber { get; set; }

    /// <summary>Damage, GJ neutralised, repair amount, units mined, ISK bounty —
    /// whatever the line quantified. Long because bounty payouts are ISK.</summary>
    public long? Amount { get; set; }

    /// <summary>Second quantity where a line carries one — currently only mining,
    /// where it holds the lost residue.</summary>
    public long? SecondaryAmount { get; set; }

    public string? SourceName     { get; set; }
    public string? SourceShip     { get; set; }
    public string? SourceCorp     { get; set; }
    public string? SourceAlliance { get; set; }

    public string? TargetName     { get; set; }
    public string? TargetShip     { get; set; }
    public string? TargetCorp     { get; set; }
    public string? TargetAlliance { get; set; }

    public string? Weapon  { get; set; }
    public string? Quality { get; set; }

    public string? FromSystem   { get; set; }
    public string? ToSystem     { get; set; }
    public string? LocationName { get; set; }

    /// <summary>Markup-stripped original line, for diagnosing parse gaps.</summary>
    public string? RawText { get; set; }
}

// ── Chat log import ───────────────────────────────────────────────────────────

/// <summary>
/// Per-file parse position for the chat log importer. Separate from GameLogFiles
/// because chat files also carry channel identity, and the two importers are
/// independently enabled.
/// </summary>
public class ChatLogFile
{
    public string Path { get; set; } = "";

    /// <summary>Channel name taken from the filename, available before the file is
    /// opened — this is what the allowlist is matched against.</summary>
    public string ChannelName { get; set; } = "";
    /// <summary>Channel ID from the file header, e.g. "local" or "player_&lt;guid&gt;".</summary>
    public string? ChannelId { get; set; }

    public long?   ListenerCharacterId { get; set; }
    public string? ListenerName        { get; set; }

    public long LastOffset     { get; set; }
    public long LastLineNumber { get; set; }
    public long LastFileLength { get; set; }

    public DateTimeOffset FirstSeenAt  { get; set; }
    public DateTimeOffset LastParsedAt { get; set; }
}

/// <summary>
/// One chat message.
///
/// ⚠ PRIVACY. Unlike game logs, this stores other people's words — including private
/// conversations, which appear as channels named "Private Chat (2)", "Private Chat (3)"
/// and so on. Those are generic SLOT names, reused for different people over time, so
/// one such channel can cover DMs with many different players.
/// Import is therefore off by default AND gated on an explicit per-channel allowlist,
/// so nothing is stored until the user names the channels they want kept.
///
/// OccurredAt is an ISO-8601 string for the same reason as GameLogEvent: EF Core's
/// SQLite provider cannot translate DateTimeOffset comparisons in a LINQ Where.
/// </summary>
public class ChatMessage
{
    public int    Id         { get; set; }
    public string OccurredAt { get; set; } = "";

    public string  ChannelName { get; set; } = "";
    public string? ChannelId   { get; set; }

    /// <summary>Which of the user's characters logged this — whose client wrote the file.</summary>
    public long?   ListenerCharacterId { get; set; }
    public string? ListenerName        { get; set; }

    public string  SenderName { get; set; } = "";
    public string  Message    { get; set; } = "";

    /// <summary>True for "EVE System" lines — MOTD, "Channel changed to Local : X",
    /// chat server connect/disconnect. These carry no player speech.</summary>
    public bool IsSystemMessage { get; set; }

    /// <summary>For system "Channel changed to Local : &lt;system&gt;" lines, the solar
    /// system name. Gives per-character presence independent of the game logs.</summary>
    public string? SystemName { get; set; }

    public string SourceFile { get; set; } = "";
    public long   LineNumber { get; set; }
}

/// <summary>
/// One parsed sighting from an intel channel: who was seen where, and when.
///
/// ReportedAt is an ISO-8601 string for the same reason as ChatMessage.OccurredAt — EF Core's
/// SQLite provider cannot translate DateTimeOffset comparisons in a LINQ Where.
/// </summary>
public class IntelReport
{
    public int    Id         { get; set; }
    public string ReportedAt { get; set; } = "";

    public string ChannelName  { get; set; } = "";
    public string ReporterName { get; set; } = "";

    public int    SystemId   { get; set; }
    public string SystemName { get; set; } = "";

    /// <summary>Named pilots plus any "+N" the reporter added. A line naming one pilot and
    /// saying "+2" reports three.</summary>
    public int PlayerCount { get; set; }

    /// <summary>Whatever text was left after the system, the names and the count — ship types,
    /// "nv", gate names. Kept because it is often the useful part for a human reader.</summary>
    public string? Note { get; set; }

    /// <summary>
    /// Superseded by a later sighting of the same pilots elsewhere, or by a "clear" call on
    /// this system. Set rather than deleted so the paths overlays can still trace where a
    /// gang has been.
    /// </summary>
    public bool            Obsolete      { get; set; }
    public DateTimeOffset? ObsoleteSetOn { get; set; }

    /// <summary>The line exactly as posted. Kept so the tab can show what was actually said
    /// alongside what we made of it — the parse is a best effort, and seeing the original is how
    /// a wrong one gets noticed.</summary>
    public string Message { get; set; } = "";

    /// <summary>The reporter said "no visual" — they know someone is there but cannot see
    /// them, usually cloaked or off grid. Its own field rather than noise in the note.</summary>
    public bool NoVisual { get; set; }

    /// <summary>The reporter resolved to a character, where the name is known — so their
    /// portrait and corp can be shown beside what they called.</summary>
    public long? ReporterCharacterId { get; set; }

    /// <summary>The message this came from — provenance, and what makes re-parsing idempotent.</summary>
    public int ChatMessageId { get; set; }

    /// <summary>What else the reporter said about the system — spike, gate camp, bubbles,
    /// wormhole, ESS, cyno, skyhook, combat probes — as <see cref="Monitoring.IntelRules.IntelFlags"/> bits.</summary>
    public int Flags { get; set; }

    /// <summary>The system whose gate they are on, when the reporter said so: "QZ-X77 gate".</summary>
    public string? Gate { get; set; }

    /// <summary>Hulls and classes named with no pilot to fly them, as written for a reader:
    /// "3× Loki, Interdictor". Already counted in <see cref="PlayerCount"/>.</summary>
    public string? Ships { get; set; }

    /// <summary>
    /// What the row says: <see cref="IntelReportKind.Sighting"/> (someone is there) or
    /// <see cref="IntelReportKind.Clear"/> (the system was called clear at this time).
    ///
    /// <para>⚠️ Anything that counts or places hostiles reads <c>Kind = 0</c> only. A clear names no
    /// pilots and carries no count, but it is a row in the same table, and a reader that forgets
    /// the filter shows a clear call as a sighting of nobody.</para>
    ///
    /// <para>⚠️ <see cref="IntelReportKind.Copy"/> is a line that only repeated a report already held, from another
    /// channel (a relay): stored so the line is known for what it is, never chatter, and linked to that report by
    /// <see cref="ParentReportId"/>. It names no pilots, counts nothing and says nothing of its own: it adds no
    /// information anywhere, only that the report was heard in one more place.</para>
    /// </summary>
    public int Kind { get; set; }

    /// <summary>Where it came from: <see cref="IntelReportSource.Chat"/> (a channel line), or a
    /// pasted Local or d-scan. A paste has no chat message behind it, so its
    /// <see cref="ChatMessageId"/> is 0.</summary>
    public int Source { get; set; }

    /// <summary>A follow-up's thread: always the FIRST report of the thread, never a follow-up,
    /// so nesting is one level whatever the length of the chain. Null on a report that started one.
    /// On a <see cref="IntelReportKind.Copy"/>: the very report it repeats (which may itself be a follow-up).</summary>
    public int? ParentReportId { get; set; }

    /// <summary>The system they came from, when the line said so ("A -> B", "from A").</summary>
    public int? FromSystemId { get; set; }

    /// <summary>The system they were said to be heading for. Only intended: they are still in
    /// <see cref="SystemId"/>.</summary>
    public int? HeadingSystemId { get; set; }
}

/// <summary>Values of <see cref="IntelReport.Kind"/>.</summary>
public static class IntelReportKind
{
    public const int Sighting = 0;
    public const int Clear    = 1;

    /// <summary>A relayed copy of the report its <see cref="IntelReport.ParentReportId"/> names: no information of its own.</summary>
    public const int Copy     = 2;
}

/// <summary>Values of <see cref="IntelReport.Source"/>.</summary>
public static class IntelReportSource
{
    public const int Chat       = 0;
    public const int LocalPaste = 1;
    public const int DscanPaste = 2;
}

/// <summary>Values of <see cref="IntelLastSeen.Source"/>, and the rank each has in a tie.</summary>
public static class IntelLastSeenSource
{
    public const int Report       = 0;
    public const int LocalPaste   = 1;
    public const int KillAttacker = 2;
    public const int KillVictim   = 3;

    /// <summary>
    /// Which of two sightings in the same second wins: a kill, then a pasted Local, then a chat
    /// report. A kill is a fact the server recorded; a Local paste is what the pilot's own client
    /// listed; a chat report is someone's reading of either, typed a little after the fact.
    /// </summary>
    public static int RankOf(int source) => source switch
    {
        KillAttacker or KillVictim => 2,
        LocalPaste                 => 1,
        _                          => 0,
    };
}

/// <summary>Values of <see cref="IntelLastSeen.AffiliationSource"/>.</summary>
public static class IntelAffiliationSource
{
    public const int Pulled = 0;
    public const int Kill   = 1;
}

/// <summary>
/// Where each pilot was last seen, one row per character, from every source at once: intel
/// reports, pasted Local, and killmails (as attacker or victim).
///
/// <para>Kept rather than worked out on read because working it out means reading every report
/// and every killmail a pilot was ever on, and the views that need it (the Pilots list, the
/// panels, the alarms) need it for thousands of pilots at a time.</para>
///
/// <para>⚠️ Newer wins, and only newer. Reports are parsed late and kills arrive late, so a write
/// that is OLDER than what the row holds changes nothing (except the affiliation, below). Ties in
/// the same second go to the better source, by <see cref="SourceRank"/>: a kill, then a pasted
/// Local, then a chat report.</para>
///
/// <para>⚠️ Every time column is ISO text, "yyyy-MM-ddTHH:mm:ssZ", like IntelReports.ReportedAt,
/// so a comparison is the same text comparison on SQLite and PostgreSQL.</para>
/// </summary>
public class IntelLastSeen
{
    public long    CharacterId { get; set; }

    /// <summary>The pilot's name as last written, so a list can show and search it without a lookup.</summary>
    public string? Name        { get; set; }

    public string  SeenAt      { get; set; } = "";

    /// <summary>Breaks a tie in the same second: 0 report, 1 pasted Local, 2 killmail.</summary>
    public int     SourceRank  { get; set; }

    /// <summary>0 report, 1 pasted Local, 2 kill attacker, 3 kill victim.</summary>
    public int     Source      { get; set; }

    public int     SystemId    { get; set; }
    public int?    ReportId    { get; set; }
    public int?    KillMailId  { get; set; }
    public int?    ShipTypeId  { get; set; }
    public string? ShipName    { get; set; }

    /// <summary>The sighting was "no visual". A flag on it, never a lifetime of its own.</summary>
    public bool    NoVisual    { get; set; }

    public long?   CorporationId { get; set; }
    public long?   AllianceId    { get; set; }

    /// <summary>When the affiliation above was true: the kill's time, or when it was pulled.</summary>
    public string? AffiliationAt { get; set; }

    /// <summary>0 pulled from ESI, 1 from a killmail. A kill's affiliation is never replaced by a
    /// pulled one: a pulled one only fills a row that has none from a kill.</summary>
    public int     AffiliationSource { get; set; }

    /// <summary>The system before this one, and when they were seen there: what tells a pilot
    /// moving closer from one sitting still.</summary>
    public int?    PrevSystemId { get; set; }
    public string? PrevSeenAt   { get; set; }

    /// <summary>When this stay in <see cref="SystemId"/> began: reset when the system changes, or
    /// when the pilot was gone longer than a sighting lasts and has come back.</summary>
    public string? InSystemSince { get; set; }

    /// <summary>When the row was last written, whatever time it describes. What lets a reader take
    /// only the rows changed since it last looked, including a late kill with an old time.</summary>
    public string  WrittenAt   { get; set; } = "";
}

/// <summary>
/// One entry of the intel watch list, shared by every PC on the database: a pilot, a corporation,
/// an alliance, a hull or a ship group that is always alerted for, or never.
///
/// <para>Views show a pilot it matches in bold (Always) or dimmed (Ignore). The intel alarms read it
/// too: an Ignore entry never wakes anyone, an Always entry always does, from farther away.</para>
///
/// <para>A pilot is matched by id; a corporation and an alliance through the pilot's affiliation; a
/// hull by the type flown, or said in a report; a group by the hull's group. When several entries
/// match one pilot, the most particular decides: the pilot's own, then the corporation's, the
/// alliance's, the hull's, the group's.</para>
/// </summary>
public class IntelWatchEntry
{
    public int     Id       { get; set; }

    /// <summary>What <see cref="EntityId"/> is: see <see cref="IntelWatchKind"/>.</summary>
    public string  Kind     { get; set; } = IntelWatchKind.Pilot;

    /// <summary>A character, corporation or alliance id; a hull's type id; a ship group's id.</summary>
    public long    EntityId { get; set; }

    /// <summary>The name as it was chosen (a hull's or group's in English), for showing the list
    /// without a lookup.</summary>
    public string  Name     { get; set; } = "";

    /// <summary>0 always alert, 1 ignore: see <see cref="IntelWatchMode"/>.</summary>
    public int     Mode     { get; set; }

    public string? Note     { get; set; }

    /// <summary>The PC it was added on.</summary>
    public string  AddedBy  { get; set; } = "";

    /// <summary>ISO text, "yyyy-MM-ddTHH:mm:ssZ", like every intel time column.</summary>
    public string  AddedAt  { get; set; } = "";
}

/// <summary>Values of <see cref="IntelWatchEntry.Kind"/>.</summary>
public static class IntelWatchKind
{
    public const string Pilot       = "pilot";
    public const string Corporation = "corp";
    public const string Alliance    = "alliance";
    public const string Hull        = "hull";
    public const string Group       = "group";

    public static readonly IReadOnlyList<string> All = [Pilot, Corporation, Alliance, Hull, Group];
}

/// <summary>Values of <see cref="IntelWatchEntry.Mode"/>.</summary>
public static class IntelWatchMode
{
    public const int Always = 0;
    public const int Ignore = 1;
}

/// <summary>
/// The last route the Route Planner sent to the game for one character, shared by every PC on the
/// database: what the intel alarms watch ahead of that character.
///
/// <para>One row per character: sending another route replaces it. Only the part still ahead is
/// watched (<see cref="AtIndex"/>); the route is cleared when the character reaches its destination,
/// and ignored six hours after it was sent. A route set only in the game is not known: the game does
/// not tell anyone what its autopilot is set to.</para>
/// </summary>
public class CharacterRoute
{
    public long    CharacterId         { get; set; }

    /// <summary>The last step: where the route ends.</summary>
    public int     DestinationSystemId { get; set; }

    /// <summary>Every step's system id, start first, as a comma list.</summary>
    public string  SystemIds           { get; set; } = "";

    /// <summary>The step the character was last seen at; the steps after it are ahead. -1 until they are first
    /// seen on the route: every step, the first included, is then ahead.</summary>
    public int     AtIndex             { get; set; }

    /// <summary>When it was sent, ISO text "yyyy-MM-ddTHH:mm:ssZ" like every intel time column.</summary>
    public string  SetAt               { get; set; } = "";

    /// <summary>When the character arrived (ISO text); null while the route is being flown.</summary>
    public string? ClearedAt           { get; set; }
}

/// <summary>A pilot named on an intel report. Separate table because one line often drags in
/// several, and because superseding works pilot by pilot.</summary>
/// <summary>
/// Who a character flies for, cached from ESI. Fetched when a character is first reported in
/// intel and again when they are reported more than a week after the last fetch — so a pilot
/// still active is shown under their current ticker, while one not seen lately keeps whatever
/// they flew for then. PulledAt is the last fetch.
/// </summary>
public class CharacterAffiliation
{
    public long CharacterId   { get; set; }
    public long CorporationId { get; set; }
    public long AllianceId    { get; set; }
    public DateTimeOffset PulledAt { get; set; }
}

/// <summary>
/// A name asked about and found NOT to be a character. Positives already persist in
/// UniverseNames; without recording the negatives too, every re-parse asks ESI again about the
/// same thousands of ship types, gate names and stray words, which is most of what a re-parse
/// spends its time on.
/// </summary>
public class NameLookupMiss
{
    public string Name      { get; set; } = "";
    public DateTimeOffset CheckedAt { get; set; }
}

public class IntelReportCharacter
{
    public int    IntelReportId { get; set; }
    public long   CharacterId   { get; set; }
    public string CharacterName { get; set; } = "";

    /// <summary>Hull the pilot was called in, where the reporter gave one — "Tester (Loki)",
    /// "Sampler  Sabre". Null when only the pilot was named.</summary>
    public int?    ShipTypeId { get; set; }
    public string? ShipName   { get; set; }
}

// ── Standing buy orders ───────────────────────────────────────────────────────

/// <summary>
/// A buy order the user intends to keep standing at a particular station or
/// structure. Purely a declaration of intent — the live counterpart lives in
/// EsiMarketOrders and is matched at display time on (TypeId, LocationId).
///
/// Modelled on CorpStandingProject, which does the same thing for corp projects:
/// define what should exist, then report whether it actually does.
/// </summary>
public class StandingBuyOrder
{
    public long Id { get; set; }

    public int    TypeId   { get; set; }
    public string TypeName { get; set; } = "";

    /// <summary>NPC station, player structure or corp structure — all three are
    /// searchable through CorpActivityService.SearchSdeStationsAsync.</summary>
    public long   LocationId   { get; set; }
    public string LocationName { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}
