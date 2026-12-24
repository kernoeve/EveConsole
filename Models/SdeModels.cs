namespace EveConsole.Models;

// Metadata row saved at the end of each successful SDE import (always Id = 1).
public class SdeBuildInfo
{
    public int            Id          { get; set; } = 1;
    public int            BuildNumber { get; set; }
    public DateTimeOffset ReleaseDate { get; set; }
    public DateTimeOffset ImportedAt  { get; set; }
}

// -----------------------------------------------------------------------
// SDE entities — all prefixed Sde, no FK constraints between them so
// the import service can insert in any order.
// -----------------------------------------------------------------------

public class SdeCategory
{
    public int    CategoryId { get; set; }
    public int?   IconId     { get; set; }
    public string Name       { get; set; } = "";
    public bool   Published  { get; set; }
}

public class SdeGroup
{
    public int    GroupId    { get; set; }
    public int    CategoryId { get; set; }
    public string Name       { get; set; } = "";
    public bool   Published  { get; set; }
    public bool   Anchorable { get; set; }
    public bool   Anchored   { get; set; }
    public int?   IconId     { get; set; }

    /// <summary>Whether a stack of these can be fitted without unstacking, and whether the
    /// group prices off basePrice rather than the market.</summary>
    public bool   FittableNonSingleton { get; set; }
    public bool   UseBasePrice         { get; set; }
}

public class SdeType
{
    public int     TypeId        { get; set; }
    public int     GroupId       { get; set; }
    public string  Name          { get; set; } = "";
    public string  Description   { get; set; } = "";
    public double  Volume        { get; set; }

    /// <summary>
    /// What it takes up PACKAGED, which for anything with an interior is a different number.
    ///
    /// <para>⚠️ A Vexor is 115,000 m³ assembled and 10,000 packaged, and a ship comes out of a job
    /// packaged — so every haul volume, courier size and cubic-metre total computed from
    /// <see cref="Volume"/> was more than eleven times too large. Zero where the SDE gives none,
    /// which is most items: for those the two are the same and Volume is the answer.</para>
    /// </summary>
    public double  PackagedVolume { get; set; }

    /// <summary>Meta level and tech level, which the type list has always had and nothing read.</summary>
    public int?    MetaLevel     { get; set; }
    public int?    TechLevel     { get; set; }
    public bool    IsRepackable  { get; set; }
    public bool    IsDynamicType { get; set; }
    public double  Radius        { get; set; }
    public int?    VariationParentTypeId { get; set; }
    public int?    SoundId       { get; set; }
    public int?    ShipTreeGroupId { get; set; }
    public double  Mass          { get; set; }
    public double  Capacity      { get; set; }
    public int     PortionSize   { get; set; }
    public double? BasePrice     { get; set; }
    public int?    MarketGroupId { get; set; }
    public int?    IconId        { get; set; }
    public int?    GraphicId     { get; set; }
    public int?    FactionId     { get; set; }
    public int?    RaceId        { get; set; }
    public int?    MetaGroupId   { get; set; }
    public bool    Published     { get; set; }
}

public class SdeMarketGroup
{
    public int     MarketGroupId { get; set; }
    public int?    ParentGroupId { get; set; }
    public string  Name         { get; set; } = "";
    public string  Description  { get; set; } = "";
    public int?    IconId       { get; set; }
    public bool    HasTypes     { get; set; }
}

public class SdeDogmaAttributeCategory
{
    public int    CategoryId { get; set; }
    public string Name       { get; set; } = "";
}

public class SdeDogmaAttribute
{
    public int     AttributeId  { get; set; }
    public string  Description  { get; set; } = "";
    public int?    IconId       { get; set; }
    public int?    MinAttributeId { get; set; }
    public int?    MaxAttributeId { get; set; }
    public string  TooltipTitle       { get; set; } = "";
    public string  TooltipDescription { get; set; } = "";
    public int?    DataType     { get; set; }
    public bool    DisplayWhenZero { get; set; }
    public int?    ChargeRechargeTimeId { get; set; }
    public string  Name         { get; set; } = "";
    public string  DisplayName  { get; set; } = "";
    public int?    CategoryId   { get; set; }
    public double  DefaultValue { get; set; }
    public bool    HighIsGood   { get; set; }
    public bool    Stackable    { get; set; }
    public int?    UnitId       { get; set; }
    public bool    Published    { get; set; }
}

public class SdeDogmaEffect
{
    public int    EffectId     { get; set; }
    public string Name         { get; set; } = "";
    public string DisplayName  { get; set; } = "";
    public string Description  { get; set; } = "";
    public bool   IsOffensive  { get; set; }
    public bool   IsAssistance { get; set; }
    public bool   Published    { get; set; }

    // ── What the fitting engine runs on ────────────────────────────────────────
    // 0 passive, 1 active, 2 target, 3 area, 4 online, 5 overload, 6 dungeon, 7 system.
    public int    EffectCategory           { get; set; }
    public bool   IsWarpSafe               { get; set; }
    public bool   DisallowAutoRepeat       { get; set; }
    // Which of the owning item's attributes hold the cycle time, cap use, optimal, falloff,
    // tracking and the target resistance the effect is reduced by. Null where it has none.
    public int?   DurationAttributeId      { get; set; }
    public int?   DischargeAttributeId     { get; set; }
    public int?   RangeAttributeId         { get; set; }
    public int?   FalloffAttributeId       { get; set; }
    public int?   TrackingSpeedAttributeId { get; set; }
    public int?   ResistanceAttributeId    { get; set; }
    public int?   FittingUsageChanceAttributeId { get; set; }
}

/// <summary>
/// One entry of a dogma effect's <c>modifierInfo</c>: "while this effect is on, change attribute
/// X of whatever <see cref="Domain"/> and <see cref="Func"/> select, by attribute Y of the item
/// carrying the effect, using <see cref="Operation"/>". The fitting engine is these rows run in
/// order; an effect with none needs code of its own.
/// </summary>
/// <summary>
/// A fighter ability as the game describes it (fighterAbilities.yaml): its name, what it does, and
/// where it may be used. Which fighter has it, and with how many charges, is
/// <see cref="SdeFighterTypeAbility"/>. The name and tooltip in other languages are SdeNames and
/// SdeTexts rows.
/// </summary>
public class SdeFighterAbility
{
    public int     AbilityId         { get; set; }
    public string  Name              { get; set; } = "";
    public string  Tooltip           { get; set; } = "";
    /// <summary>untargeted, itemTargeted or pointTargeted.</summary>
    public string  TargetMode        { get; set; } = "";
    public int?    IconId            { get; set; }
    public bool    DisallowInHighSec { get; set; }
    public bool    DisallowInLowSec  { get; set; }
}

/// <summary>
/// A fleet buff as the game defines it (dbuffCollections.yaml): what a command burst, a
/// phenomena generator or a system effect does to the ships it reaches. A burst carries only the
/// buff's id and a value; this says which attributes the value changes, by which operation, and
/// how several values for the same buff combine — the strongest (Maximum or Minimum) applies.
/// Its name in other languages is an SdeNames row.
/// </summary>
public class SdeDbuff
{
    public int    DbuffId       { get; set; }
    public string Name          { get; set; } = "";
    /// <summary>Maximum or Minimum: which of several values for this buff applies.</summary>
    public string AggregateMode { get; set; } = "";
    /// <summary>The dogma operation by name: PostPercent, PostMul, ModAdd, …</summary>
    public string Operation     { get; set; } = "";
    /// <summary>ShowNormal, ShowInverted or Hide — how the game shows the value.</summary>
    public string ShowInUi      { get; set; } = "";
}

/// <summary>
/// One attribute a fleet buff changes (an entry of a dbuffCollections.yaml modifier list): on the
/// ship itself ("item"), on everything fitted ("location"), on what is fitted of a group
/// ("locationGroup"), or on what is fitted that requires a skill ("locationRequiredSkill").
/// </summary>
public class SdeDbuffModifier
{
    public int    DbuffId     { get; set; }
    public int    Ordinal     { get; set; }
    public string Kind        { get; set; } = "";
    public int    AttributeId { get; set; }
    public int?   GroupId     { get; set; }
    public int?   SkillTypeId { get; set; }
}

/// <summary>
/// One ability slot of a fighter type (fighterAbilitiesByType.yaml): the ability, and its cooldown
/// or charges. Slot 0 is the squadron's standing weapon, slot 1 its movement ability, slot 2 its
/// secondary — the order the game gives them, which is also how they are matched to the dogma
/// effects that carry their numbers (see FighterAbilities).
/// </summary>
public class SdeFighterTypeAbility
{
    public int     TypeId          { get; set; }
    public int     Slot            { get; set; }
    public int     AbilityId       { get; set; }
    /// <summary>Seconds before it can be used again, for abilities that have one.</summary>
    public double? CooldownSeconds { get; set; }
    /// <summary>Uses before the squadron must rearm, for abilities that have them.</summary>
    public int?    ChargeCount     { get; set; }
    /// <summary>Seconds in the tube to rearm each charge.</summary>
    public double? RearmSeconds    { get; set; }
}

public class SdeDogmaEffectModifier
{
    public int     EffectId             { get; set; }
    /// <summary>Position within the effect's list, which is the key and nothing more.</summary>
    public int     Ordinal              { get; set; }
    /// <summary>ItemModifier, LocationModifier, LocationGroupModifier,
    /// LocationRequiredSkillModifier, OwnerRequiredSkillModifier or EffectStopper.</summary>
    public string  Func                 { get; set; } = "";
    /// <summary>itemID, shipID, charID, otherID, structureID, target or targetID.</summary>
    public string  Domain               { get; set; } = "";
    /// <summary>-1 pre-assign, 0 pre-multiply, 2 mod-add, 3 mod-sub, 4 post-multiply,
    /// 5 post-divide, 6 post-percent, 7 post-assign, 9 skill-level-based. Null for EffectStopper.</summary>
    public int?    Operation            { get; set; }
    public int?    ModifiedAttributeId  { get; set; }
    public int?    ModifyingAttributeId { get; set; }
    public int?    GroupId              { get; set; }
    public int?    SkillTypeId          { get; set; }
    /// <summary>The effect an EffectStopper switches off.</summary>
    public int?    StoppedEffectId      { get; set; }
}

public class SdeTypeDogmaAttribute
{
    public int    TypeId      { get; set; }
    public int    AttributeId { get; set; }
    public double Value       { get; set; }
}

public class SdeTypeDogmaEffect
{
    public int  TypeId    { get; set; }
    public int  EffectId  { get; set; }
    public bool IsDefault { get; set; }
}

public class SdeBlueprint
{
    public int TypeId             { get; set; }
    public int MaxProductionLimit { get; set; }
}

public class SdeBlueprintMaterial
{
    public int    TypeId         { get; set; }  // blueprint typeID
    public string Activity       { get; set; } = "";
    public int    MaterialTypeId { get; set; }
    public int    Quantity       { get; set; }
}

public class SdeBlueprintProduct
{
    public int    TypeId        { get; set; }  // blueprint typeID
    public string Activity      { get; set; } = "";
    public int    ProductTypeId { get; set; }
    public int    Quantity      { get; set; }
    public double Probability   { get; set; }
}

public class SdeBlueprintSkill
{
    public int    TypeId      { get; set; }  // blueprint typeID
    public string Activity    { get; set; } = "";
    public int    SkillTypeId { get; set; }
    public int    Level       { get; set; }
}

// Map geometry, shared by the three types below: X/Y/Z are galactic positions in metres in
// CCP's left-handed frame — +X east, +Y up, +Z north, with Venal as "space north". The
// conventional top-down projection is (X, -Z), leaving Y as the out-of-plane axis. The
// universe is genuinely three-dimensional, not a flattened disc.

public class SdeRegion
{
    public int    RegionId   { get; set; }
    public string Name       { get; set; } = "";
    public int?   FactionId  { get; set; }
    public bool   IsWormhole { get; set; }
    public string Description { get; set; } = "";
    public int?   NebulaId   { get; set; }
    public int?   WormholeClassId { get; set; }
    public double X          { get; set; }
    public double Y          { get; set; }
    public double Z          { get; set; }
}

public class SdeConstellation
{
    public int    ConstellationId { get; set; }
    public int    RegionId        { get; set; }
    public string Name            { get; set; } = "";
    /// <summary>The faction that holds it, where one does: some hold a constellation of a region that isn't theirs.</summary>
    public int?   FactionId       { get; set; }
    public bool   IsWormhole      { get; set; }
    public int?   WormholeClassId { get; set; }
    public double X               { get; set; }
    public double Y               { get; set; }
    public double Z               { get; set; }
}

public class SdeSolarSystem
{
    public int    SolarSystemId   { get; set; }
    public int    ConstellationId { get; set; }
    public int    RegionId        { get; set; }
    public string Name            { get; set; } = "";
    public double Security        { get; set; }
    public int?   FactionId       { get; set; }
    public bool   IsWormhole      { get; set; }
    public double X               { get; set; }
    public double Y               { get; set; }
    public double Z               { get; set; }

    /// <summary>CCP's published 2D map layout — the arrangement the in-game map draws, not
    /// a projection we compute. Null outside New Eden: wormhole, abyssal and Zarzakh systems
    /// have a 3D position but no place on that map. Null therefore means "not mapped", which
    /// is different from being at the origin.</summary>
    public double? X2D           { get; set; }
    public double? Y2D           { get; set; }

    /// <summary>Single-letter class CCP uses to bucket systems for spawns and effects.</summary>
    public string SecurityClass  { get; set; } = "";

    // Route shape and star, all of which the file has always carried.
    public int?   WormholeClassId { get; set; }
    public bool   Border        { get; set; }
    public bool   Corridor      { get; set; }
    public bool   Fringe        { get; set; }
    public bool   Hub           { get; set; }
    public bool   International { get; set; }
    public bool   Regional      { get; set; }
    public double Luminosity    { get; set; }
    public string VisualEffect  { get; set; } = "";
    public int?   StarId        { get; set; }

    /// <summary>Extent of the system in metres — the scale for an in-system view.</summary>
    public double Radius         { get; set; }
}

public class SdeStargate
{
    public int StargateId            { get; set; }
    public int SolarSystemId         { get; set; }
    public int DestinationStargateId { get; set; }
}

/// <summary>
/// An NPC agent. Agents live inside npcCharacters.yaml as a nested "agent" block on the
/// character, rather than in a file of their own — a character with that block is an agent.
/// </summary>
public class SdeAgent
{
    public int    AgentId       { get; set; }
    public string Name          { get; set; } = "";
    public int    CorporationId { get; set; }
    public long   LocationId    { get; set; }   // station, or a structure for a few
    public int    AgentTypeId   { get; set; }
    public int    DivisionId    { get; set; }
    public int    Level         { get; set; }
    public bool   IsLocator     { get; set; }
}

/// <summary>agentTypes.yaml — BasicAgent, ResearchAgent, StorylineMissionAgent and so on.</summary>
public class SdeAgentType
{
    public int    AgentTypeId { get; set; }
    public string Name        { get; set; } = "";
}

/// <summary>npcCorporationDivisions.yaml — Mining, Distribution, Security, R&amp;D, …</summary>
public class SdeCorpDivision
{
    public int    DivisionId { get; set; }
    public string Name       { get; set; } = "";
}

/// <summary>
/// planetResources.yaml — the Equinox planetary production figures, per planet.
///
/// The reagent is not named in the file; it is decided by the planet's type, and only two types
/// carry one at all: Lava planets yield Magmatic Gas (type 81143), Ice planets yield Superionic
/// Ice (type 81144). Verified across every reagent-bearing planet in the SDE — exactly 2,337 Lava
/// and 1,125 Ice, nothing else.
///
/// ⚠️ Superionic Ice is a sovereignty reagent harvested from an ice planet. It is NOT an ice
/// mining anomaly and must not be used to infer one: 54% of known-space systems hold an ice
/// planet, far more than actually have ice belts.
/// </summary>
public class SdePlanetResource
{
    public long PlanetId         { get; set; }
    public int  Power            { get; set; }
    public int  Workforce        { get; set; }
    public int  ReagentPerCycle  { get; set; }
    public int  ReagentCycleTime { get; set; }   // seconds; 3600 throughout, so per hour
    public long SecuredCapacity  { get; set; }
}

// In-system celestials (planets, moons, stargates) with their positions, used to label the nearest
// point to a player structure. Populated from the universe SDE. Kind: 0 planet, 1 moon, 2 stargate.
public class SdeCelestial
{
    public long   ItemId        { get; set; }   // planet/moon/stargate id (moons exceed int range)
    public int    SolarSystemId { get; set; }
    public int    TypeId        { get; set; }
    public int    Kind          { get; set; }
    public double X             { get; set; }
    public double Y             { get; set; }
    public double Z             { get; set; }
    public string Name          { get; set; } = "";

    // The rest of what the SDE says about a planet, moon, belt or star. Null for a stargate, and for
    // whatever a body does not carry. The blocks are kept whole, as JSON text: attributes holds a
    // planet's heightMap1/2, shaderPreset and population; statistics its density, temperature,
    // orbit, mass and the like.
    public long?   OrbitId         { get; set; }
    public double? Radius          { get; set; }
    public string? Attributes      { get; set; }
    public string? Statistics      { get; set; }
    public string? MoonIds         { get; set; }   // a planet's moons, as a JSON list
    public string? AsteroidBeltIds { get; set; }   // a planet's belts, as a JSON list
    public string? NpcStationIds   { get; set; }   // the NPC stations orbiting it, as a JSON list
}

public class SdeStation
{
    public int    StationId              { get; set; }
    public string Name                   { get; set; } = "";
    public int    SolarSystemId          { get; set; }
    public int    ConstellationId        { get; set; }
    public int    RegionId               { get; set; }
    public int?   CorporationId         { get; set; }
    public int?   StationTypeId         { get; set; }
    public double Security               { get; set; }
    public double ReprocessingEfficiency { get; set; }
    public double ReprocessingTax        { get; set; }

    /// <summary>
    /// Station operation. Services are a property of the operation, not of the station, so
    /// this is the join to what the station actually offers — market, factory, LP store and
    /// the rest. See <see cref="SdeStationOperationService"/>.
    /// </summary>
    public int?   OperationId            { get; set; }
    public int?   CelestialIndex         { get; set; }
    public long?  OrbitId                { get; set; }
    public int?   OrbitIndex             { get; set; }
    public int?   ReprocessingHangarFlag { get; set; }
    public bool   UseOperationName       { get; set; }
    public double X                      { get; set; }
    public double Y                      { get; set; }
    public double Z                      { get; set; }
}

/// <summary>A station service: Market, Factory, Loyalty Point Store, Repair Facilities…</summary>
public class SdeStationService
{
    public int    ServiceId { get; set; }
    public string Name      { get; set; } = "";
}

/// <summary>A station operation type — Plantation, Trading Post, Refinery and so on.</summary>
public class SdeStationOperation
{
    public int    OperationId { get; set; }
    public string Name        { get; set; } = "";
    public int?   ActivityId  { get; set; }
    public string Description { get; set; } = "";

    /// <summary>How much a station of this operation helps industry. ⚠️ These are the real
    /// numbers behind station bonuses and nothing has been reading them.</summary>
    public double ManufacturingFactor { get; set; }
    public double ResearchFactor      { get; set; }
    public double Ratio               { get; set; }

    /// <summary>⚠️ Distribution weights, NOT flags — unlike the identically named fields on a
    /// solar system, which are booleans. The SDE gives 0.0 to 0.7 here.</summary>
    public double Border   { get; set; }
    public double Corridor { get; set; }
    public double Fringe   { get; set; }
    public double Hub      { get; set; }
}

/// <summary>
/// Which services an operation provides. Stations reach their services through this:
/// SdeStations.OperationId → OperationId → ServiceId.
/// </summary>
public class SdeStationOperationService
{
    public int OperationId { get; set; }
    public int ServiceId   { get; set; }
}

/// <summary>Service ids worth referring to by name rather than magic number.</summary>
public static class StationServiceIds
{
    public const int Market            = 7;
    public const int Factory           = 14;
    public const int Laboratory        = 15;
    public const int ReprocessingPlant = 5;
    public const int Refinery          = 6;
    public const int Cloning           = 10;
    public const int RepairFacilities  = 13;
    public const int Fitting           = 17;
    public const int OfficeRental      = 23;
    public const int JumpCloneFacility = 24;
    public const int LoyaltyPointStore = 25;
}

public class SdeFaction
{
    public int    FactionId              { get; set; }
    public string Name                   { get; set; } = "";
    public string Description            { get; set; } = "";
    public int?   CorporationId         { get; set; }
    public int?   MilitiaCorporationId  { get; set; }
    public int?   SolarSystemId         { get; set; }
    public int?   IconId                { get; set; }
    public string ShortDescription      { get; set; } = "";
    public double SizeFactor            { get; set; }
    public bool   UniqueName            { get; set; }
}

public class SdeNpcCorporation
{
    public int    CorporationId { get; set; }
    public string Name         { get; set; } = "";
    public int?   FactionId    { get; set; }

    // ⚠️ npcCorporations.yaml carries thirty-two fields and the import used to read three, so
    // none of the below reached the database and the NPC entity page could not show them.

    /// <summary>⚠️ Where the corporation is BASED, which is not one of the stations it owns. A
    /// militia corporation owns none and still has one: Malakim Zealots are headquartered in an
    /// Archangels station.</summary>
    public int?   StationId    { get; set; }
    public int?   SolarSystemId { get; set; }

    public string Ticker      { get; set; } = "";
    public string Description { get; set; } = "";
    public int?   CeoId       { get; set; }
    public double TaxRate     { get; set; }

    /// <summary>Single letters in the SDE — T, S, M, L, H for size; C, L, N, G, R for extent.</summary>
    public string Size        { get; set; } = "";
    public string Extent      { get; set; } = "";

    public int?   MemberLimit { get; set; }

    /// <summary>What it takes to join: the security status floor and the standing floor. The
    /// pirate militias read -10.0 and 0 respectively.</summary>
    public double MinSecurity         { get; set; }
    public int?   MinimumJoinStanding { get; set; }

    public int?   EnemyId    { get; set; }
    public int?   FriendId   { get; set; }
    public int?   RaceId     { get; set; }
    public int?   IconId     { get; set; }
    public int?   MainActivityId      { get; set; }
    public int?   SecondaryActivityId { get; set; }
    public bool   Deleted    { get; set; }
}


/// <summary>
/// Where a structure or rig's industry bonus comes from: which dogma attribute carries it, for
/// which activity, and which filter decides what it applies to.
///
/// <para>⚠️ This is the data behind rig bonuses, and the app has been reading rig DESCRIPTION TEXT
/// to work the same thing out — "battleships, freighters and industrial command ships" parsed out
/// of prose, in three places. This table plus typeDogma is the answer without the guesswork.</para>
///
/// <para>One row per attribute: a type has an entry per activity (manufacturing, copying,
/// invention, researchTime, researchMaterial, reaction) and per kind of bonus within it (cost,
/// time, material).</para>
/// </summary>
public class SdeIndustryModifierSource
{
    public int    TypeId           { get; set; }

    /// <summary>manufacturing, copying, invention, researchTime, researchMaterial, reaction.</summary>
    public string Activity         { get; set; } = "";

    /// <summary>cost, time or material.</summary>
    public string BonusKind        { get; set; } = "";

    public int    DogmaAttributeId { get; set; }

    /// <summary>Which target filter narrows what the bonus applies to, where one does.</summary>
    public int?   FilterId         { get; set; }
}

public class SdeRace
{
    public int    RaceId      { get; set; }
    public int?   IconId      { get; set; }
    public int?   ShipTypeId  { get; set; }
    public string Name        { get; set; } = "";
    public string Description { get; set; } = "";
}

public class SdeMetaGroup
{
    public int    MetaGroupId { get; set; }
    public string Name        { get; set; } = "";
    public string Description { get; set; } = "";
    public int?   IconId      { get; set; }
    public string IconSuffix  { get; set; } = "";

    /// <summary>The meta group's colour, which the SDE gives as r/g/b floats and this keeps
    /// as the hex a UI can actually use.</summary>
    public string ColorHex    { get; set; } = "";
}

public class SdeCertificate
{
    public int    CertificateId { get; set; }
    public int    GroupId       { get; set; }
    public string Name          { get; set; } = "";
    public string Description   { get; set; } = "";
}

/// <summary>
/// A skill a certificate asks for, at each of its five levels (certificates.yaml's skillTypes):
/// the level of that skill the certificate needs to be held at Basic, Standard, Improved, Advanced
/// and Elite.
/// </summary>
public class SdeCertificateSkill
{
    public int CertificateId { get; set; }
    public int SkillTypeId   { get; set; }
    public int Basic         { get; set; }
    public int Standard      { get; set; }
    public int Improved      { get; set; }
    public int Advanced      { get; set; }
    public int Elite         { get; set; }
}

/// <summary>A ship a certificate is recommended for (certificates.yaml's recommendedFor).</summary>
public class SdeCertificateRecommendation
{
    public int CertificateId { get; set; }
    public int ShipTypeId    { get; set; }
}

/// <summary>
/// What a type compresses into (compressibleTypes.yaml): ore, ice and gas to their compressed
/// forms, one compressed type for each.
/// </summary>
public class SdeCompressibleType
{
    public int TypeId           { get; set; }
    public int CompressedTypeId { get; set; }
}

/// <summary>
/// A wallet journal entry type as the game names it (accountingEntryTypes.yaml). ESI's
/// <c>ref_type</c> is the <see cref="InternalName"/>; <see cref="Name"/> is what the client shows,
/// and <see cref="JournalMessage"/> the sentence a journal line reads, with its placeholders. The
/// English here, the other languages in SdeNames and SdeTexts.
/// </summary>
public class SdeAccountingEntryType
{
    public int    EntryTypeId    { get; set; }
    public string InternalName   { get; set; } = "";
    public string Name           { get; set; } = "";
    public string Description    { get; set; } = "";
    public string JournalMessage { get; set; } = "";
}

// fsd/typeMaterials.yaml — reprocessing outputs
public class SdeTypeMaterial
{
    public int TypeId         { get; set; }
    public int MaterialTypeId { get; set; }
    public int Quantity       { get; set; }
}

// fsd/planetSchematics.yaml — PI production chains
public class SdePlanetSchematic
{
    public int    SchematicId { get; set; }
    public string Name        { get; set; } = "";
    public int    CycleTime   { get; set; }
}

public class SdePlanetSchematicType
{
    public int  SchematicId { get; set; }
    public int  TypeId      { get; set; }
    public bool IsInput     { get; set; }
    public int  Quantity    { get; set; }
}

/// <summary>Which processor types can run a schematic: planetSchematics.yaml's <c>pins</c>.</summary>
public class SdePlanetSchematicPin
{
    public int SchematicId { get; set; }
    public int PinTypeId   { get; set; }
}

/// <summary>
/// A raw (P0) resource a planet type yields.
///
/// <para>⚠️ The SDE has no such table. It is derived from the legacy extractor pins (group 1026):
/// each carries the planet type it may stand on (dogma 1632, planetRestriction) and what it
/// harvests (dogma 709, harvesterType). Keyed on the planet type id, and carrying ESI's own
/// <c>planet_type</c> word ("barren", "gas", …) because that is what a colony reports.</para>
/// </summary>
public class SdePlanetTypeResource
{
    public int    PlanetTypeId   { get; set; }
    public int    ResourceTypeId { get; set; }
    /// <summary>ESI's <c>planet_type</c> for this planet type, lower case.</summary>
    public string PlanetType     { get; set; } = "";
}

// dogmaUnits.yaml
public class SdeDogmaUnit
{
    public int    UnitId      { get; set; }
    public string Name        { get; set; } = "";
    public string DisplayName { get; set; } = "";
}

// icons.yaml
public class SdeIcon
{
    public int    IconId   { get; set; }
    public string IconFile { get; set; } = "";
}

// graphics.yaml
public class SdeGraphic
{
    public int     GraphicId   { get; set; }
    public string? GraphicFile { get; set; }
}

// skins.yaml
public class SdeSkin
{
    public int    SkinId            { get; set; }
    public string InternalName      { get; set; } = "";
    public int?   SkinMaterialId    { get; set; }
    public bool   VisibleTranquility { get; set; }
}

public class SdeSkinType
{
    public int SkinId { get; set; }
    public int TypeId { get; set; }
}

// skinLicenses.yaml
public class SdeSkinLicense
{
    public int LicenseTypeId { get; set; }
    public int SkinId        { get; set; }
    public int Duration      { get; set; }
}

/// <summary>
/// Which SDE entity an <see cref="SdeName"/> row names — and so which table its Id is a key of.
///
/// <para>⚠️ Stored as its number. Never renumber or reuse a value: a database written by one build
/// is read by every other build pointed at it. A new kind takes the next free number. Zero is
/// deliberately not a kind.</para>
/// </summary>
public enum SdeNameKind
{
    Type                   = 1,   // SdeTypes.Name
    Group                  = 2,   // SdeGroups.Name
    Category               = 3,   // SdeCategories.Name
    MarketGroup            = 4,   // SdeMarketGroups.Name
    MetaGroup              = 5,   // SdeMetaGroups.Name
    DogmaAttribute         = 6,   // SdeDogmaAttributes.DisplayName — the display name, not Name
    DogmaUnit              = 7,   // SdeDogmaUnits.DisplayName
    DogmaAttributeCategory = 8,   // SdeDogmaAttributeCategories.Name
    DogmaEffect            = 9,   // SdeDogmaEffects.DisplayName
    Region                 = 10,  // SdeRegions.Name
    Constellation          = 11,  // SdeConstellations.Name
    SolarSystem            = 12,  // SdeSolarSystems.Name
    Faction                = 13,  // SdeFactions.Name
    NpcCorporation         = 14,  // SdeNpcCorporations.Name
    NpcCorporationDivision = 15,  // SdeCorpDivisions.Name
    Agent                  = 16,  // SdeAgents.Name
    Race                   = 17,  // SdeRaces.Name
    Certificate            = 18,  // SdeCertificates.Name
    PlanetSchematic        = 19,  // SdePlanetSchematics.Name
    StationService         = 20,  // SdeStationServices.Name
    StationOperation       = 21,  // SdeStationOperations.Name
    // SdeStations.Name, which is ESI's English. ⚠️ The one kind the SDE does not carry: neither it
    // nor ESI has a station's name in another language, so the import BUILDS those from the
    // station's parts, the way the game client does — see Localization/LocationNames.cs.
    Station                = 22,
    FighterAbility         = 23,  // SdeFighterAbilities.Name
    Dbuff                  = 24,  // SdeDbuffs.Name
    AccountingEntryType    = 25,  // SdeAccountingEntryTypes.Name
}

/// <summary>
/// An SDE name in one of the game client's other languages.
///
/// <para>⚠️ A side table, and the English stays where it was. Every Name and DisplayName column
/// keeps the English, because everything that MATCHES on a name reads those — the agent, parsers,
/// saved alarm configs, search. These rows are for people to read, on a screen or in a post or
/// mail, through <c>EveConsole.Localization.SdeNames</c>, which falls back to the English column;
/// and for text people write back in their game client's language — a pasted list, an alarm's
/// names, a store order — looked up to the English it stands for.</para>
///
/// <para>All seven other languages are stored whatever language anybody's interface is in: several
/// clients can share one PostgreSQL database, each in its own language, so the choice is made when
/// reading. Only a name that differs from the English is stored — a ship called the same in every
/// language costs no rows.</para>
/// </summary>
public class SdeName
{
    public SdeNameKind Kind { get; set; }

    /// <summary>The entity's id in the table <see cref="Kind"/> names.</summary>
    public long        Id   { get; set; }

    /// <summary>The SDE's own language key: de, es, fr, ja, ko, ru or zh. Never en.</summary>
    public string      Lang { get; set; } = "";

    public string      Name { get; set; } = "";
}

/// <summary>
/// Which SDE text an <see cref="SdeText"/> row holds — and so which table its Id is a key of.
///
/// <para>⚠️ Stored as its number, as <see cref="SdeNameKind"/> is: never renumber or reuse a value,
/// and a new kind takes the next free number. Zero is deliberately not a kind.</para>
/// </summary>
public enum SdeTextKind
{
    TypeDescription           = 1,  // SdeTypes.Description — published types only
    MarketGroupDescription    = 2,  // SdeMarketGroups.Description
    FactionDescription        = 3,  // SdeFactions.Description
    NpcCorporationDescription = 4,  // SdeNpcCorporations.Description
    RaceDescription           = 5,  // SdeRaces.Description
    CertificateDescription    = 6,  // SdeCertificates.Description
    MetaGroupDescription      = 7,  // SdeMetaGroups.Description
    FighterAbilityTooltip     = 8,  // SdeFighterAbilities.Tooltip
    AccountingEntryDescription = 9, // SdeAccountingEntryTypes.Description
    AccountingEntryJournalMessage = 10, // SdeAccountingEntryTypes.JournalMessage
}

/// <summary>
/// An SDE description in one of the game client's other languages.
///
/// <para>⚠️ A table of its own rather than more rows in <see cref="SdeName"/>, because of its size:
/// the English type descriptions alone come to 12.5 MB, and the other seven languages to several
/// times that. <c>SdeNames</c> is loaded whole, one language at a time, and these must never be —
/// they are read a row at a time, when a screen shows one, through
/// <c>EveConsole.Localization.SdeTexts</c>.</para>
///
/// <para>The same rules as <see cref="SdeName"/> otherwise: display only, the English stays in the
/// entity's own Description column, every language is stored whatever anybody's interface is in,
/// and only a text that differs from the English costs a row.</para>
/// </summary>
public class SdeText
{
    public SdeTextKind Kind { get; set; }

    /// <summary>The entity's id in the table <see cref="Kind"/> names.</summary>
    public long        Id   { get; set; }

    /// <summary>The SDE's own language key: de, es, fr, ja, ko, ru or zh. Never en.</summary>
    public string      Lang { get; set; } = "";

    public string      Text { get; set; } = "";
}
