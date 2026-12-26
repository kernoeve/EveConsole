using System.Text;
using EveConsole.Data;
using System.Text.Json;

namespace EveConsole.Agent.Tools.Data;

/// <summary>
/// Generic read-only SQL tool. Gives the agent direct SELECT access to every table.
/// Only SELECT statements are permitted; any other keyword is rejected.
/// </summary>
public sealed class QueryDatabaseTool : IAgentTool
{

    public string Name        => "query_database";
    public string Description =>
        $$"""
        Execute a read-only SQL SELECT query against the EVE Console database, which is
        {{AgentSqlDialect.Name}}. Write SQL for that engine.
        Returns up to 200 rows as a JSON array. Use this to answer any question about
        character data, skills, assets, industry jobs, market orders, wallet history, etc.

        ⚠️ WHAT FOLLOWS IS NOT THE SCHEMA. It is notes on about a quarter of the tables — the ones
        worth explaining, because their column names do not say what the values mean. The database
        has far more tables than are listed here, and the full list is in the table index in your
        instructions. If what you need is not below, that does NOT mean the data does not exist:
        find the table in the index and call describe_tables for its columns. Several real
        questions have been answered badly because the answer lived in a table this block never
        mentioned.

        NOTES ON KEY TABLES (partial — describe_tables is authoritative for columns):

        Characters: Id(long PK), Name, CorporationId, TotalSp, UnallocatedSp, SecurityStatus
        Corporations: Id(long PK), Name, Ticker, AuthCharacterId

        EsiWalletBalances: OwnerId, OwnerType('character'|'corporation'), Division(0=main), Balance
        EsiSkills: CharacterId, SkillId, TrainedSkillLevel, ActiveSkillLevel, SkillpointsInSkill
        SkillPlanLevels (SkillPlans by PlanId): PlanId, Position, SkillId, Level
        EsiSkillQueue: CharacterId, QueuePosition, SkillId, FinishedLevel, TrainingStartSp, LevelEndSp, StartDate, FinishDate
            (a queue entry whose FinishDate has passed is trained: ESI keeps it in the queue, and keeps
            the old level in EsiSkills, until the character next logs in)
        EsiImplants: CharacterId, TypeId
        EsiJumpClones: JumpCloneId, CharacterId, LocationId, LocationType
        EsiJumpCloneImplants: JumpCloneId, TypeId
        EsiCloneStates: CharacterId, LastCloneJumpDate, LastStationChangeDate

        EsiIndustryJobs: OwnerId, OwnerType, JobId, BlueprintTypeId, ProductTypeId,
            ActivityId(1=Manufacturing 3=TE 4=ME 5=Copying 8=Invention 9=Reactions),
            Status('active'|'ready'|'delivered'|'cancelled'|'paused'),
            Runs, LicensedRuns, SuccessfulRuns, Cost, StationId, InstallerId, StartDate, EndDate

        EsiAssets: OwnerId, OwnerType, ItemId, TypeId, LocationId, LocationFlag, Quantity, IsSingleton
        EsiBlueprints: OwnerId, OwnerType, ItemId, TypeId, Runs(-1=BPO), MaterialEfficiency, TimeEfficiency

        EsiMarketOrders: OwnerId, OwnerType, OrderId, TypeId, LocationId, IsBuyOrder,
            VolumeTotal, VolumeRemain, Price, IsHistory(0=active 1=history), Issued, Escrow
        EsiWalletJournal: OwnerId, OwnerType, EsiId, Date, RefType, Description, Amount, Balance
        EsiWalletTransactions: OwnerId, OwnerType, TransactionId, Date, TypeId, Quantity, UnitPrice, IsBuy, ClientId, LocationId

        EsiContracts: OwnerId, OwnerType, ContractId, Type, Status, DateExpired, DateCompleted, Price, Reward, Collateral, Title, StartLocationId, EndLocationId
        EsiLoyaltyPoints: CharacterId, CorporationId, Points
        EsiStandings: OwnerId, OwnerType, FromId, FromType, Standing
        EsiMining: CharacterId, Date, SolarSystemId, TypeId, Quantity
        EsiKillMailRefs: OwnerId, OwnerType, KillMailId, KillMailHash
        EsiNotifications: CharacterId, NotificationId, Type, SenderId, SenderType, Timestamp, IsRead, Text
        EsiContacts: OwnerId, OwnerType, ContactId, ContactType, Standing, IsWatched, IsBlocked
        EsiFittings: CharacterId, FittingId, Name, Description, ShipTypeId
        EsiFittingItems: Id, FittingId, TypeId, Quantity, Flag

        EsiCorpMembers: CorporationId, CharacterId (note: character name not stored here — join via Characters)
        EsiCorpDivisions: CorporationId, Division, DivisionType('wallet'|'hangar'), Name

        SdeTypes: TypeId, Name, GroupId, Published, Description, Mass, Volume
        SdeGroups: GroupId, Name, CategoryId, Published
        SdeCategories: CategoryId, Name, Published
        SdeSolarSystems: SolarSystemId, Name, ConstellationId, RegionId, Security, StarId
        SdeRegions: RegionId, Name, FactionId
        SdeConstellations: ConstellationId, Name, RegionId
        SdeStations: StationId, Name, SolarSystemId, CorporationId, StationTypeId
        SdeBlueprints: TypeId, MaxProductionLimit
        SdeBlueprintMaterials: TypeId, Activity, MaterialTypeId, Quantity
        SdeBlueprintProducts: TypeId, Activity, ProductTypeId, Quantity, Probability
        SdeBlueprintSkills: TypeId, Activity, SkillTypeId, Level

        PRICES — see "Valuing things" in your instructions before writing any of these.
        MarketItemPrices: the stored daily price per item PER CONFIG. Always filter ConfigId, or
            every SUM is multiplied by the number of configured sources. Call describe_tables for
            its columns — an earlier version of these notes named two that do not exist and cost
            two failed queries before describe_tables gave the real ones.
        MarketPricingConfigs: the configured price sources.
        MarketRawOrders: the raw order book. Do NOT price from this; MarketItemPrices is the app's
            own answer and is far cheaper to read.
        ContractPrices: fallback price where an item has no market price at all.

        LIVE CHARACTER STATE (polled from ESI while a character is online)
        CharacterStatuses: CharacterId(PK), Online(0/1), LastLogin, LastLogout, LoginCount,
            SolarSystemId, StationId, StructureId, ShipTypeId, ShipItemId,
            ShipName(the player's name for the ship, NOT the hull),
            OnlineCheckedAt, LocationCheckedAt, ShipCheckedAt,
            UndockedAt, UndockedFromId(station or structure id), UndockedSystemId,
            SystemChangedAt, PreviousSystemId
            - Current state only, one row per character — there is no history here. The
              Undocked* columns are the LAST undock the location poll saw, and SystemChangedAt /
              PreviousSystemId the LAST change of system, nothing earlier.
            - Hull name: JOIN SdeTypes ON SdeTypes.TypeId = CharacterStatuses.ShipTypeId
            - In space (undocked) = StationId IS NULL AND StructureId IS NULL.
            - ShipItemId changes when the character boards a different ship.

        GAME LOGS (read from the EVE client's own log files on this PC)
        GameLogEvents: Id, OccurredAt(ISO 8601 UTC text, e.g. '2026-08-04T17:39:40Z'), Kind,
            CharacterId, CharacterName, SourceFile, LineNumber, Amount, SecondaryAmount,
            SourceName, SourceShip, SourceCorp, SourceAlliance,
            TargetName, TargetShip, TargetCorp, TargetAlliance,
            Weapon, Quality, FromSystem, ToSystem, LocationName, RawText
            - The message text column is RawText. There is NO "Message" column: querying one
              silently returns the string 'Message' for every row instead of failing.
            - Kind values in use: combat.damage_dealt, combat.damage_taken, combat.ewar,
              combat.miss_dealt, combat.miss_taken, combat.capsule_destroyed, combat.bounty,
              combat.remote_assist, movement.jumped, movement.undocked, unmatched.
            - movement.jumped fills FromSystem and ToSystem.
            - movement.undocked fills LocationName (the station) and ToSystem, but NOT
              SourceShip — the client does not name the ship on that line. For the ship, join
              CharacterStatuses on CharacterId.
            - "unmatched" is any line the parser did not classify; its text is still in RawText.
            - Only covers characters whose logs are on this PC, and only since log import was
              switched on.

        CHAT LOGS (read from the EVE client's own chat log files on this PC)
        ChatMessages: Id, OccurredAt(ISO 8601 UTC text), ChannelName, ChannelId,
            ListenerCharacterId, ListenerName, SenderName, Message, IsSystemMessage,
            SystemName, SourceFile, LineNumber
            - One row per message per listening character, deduplicated.

        INTEL (parsed from the chat channels marked as intel in Settings → Chat Logs)
        IntelReports: Id, ReportedAt, ChannelName, ReporterName, ReporterCharacterId,
            SystemId, SystemName, PlayerCount, Note, NoVisual, Obsolete, ObsoleteSetOn,
            ChatMessageId, Message(the original posted line), Flags(bits: 1 spike, 2 gate camp,
            4 bubbles, 8 wormhole, 16 ESS, 32 cyno, 64 skyhook, 128 combat probes, 256 hotdrop),
            Gate(system whose gate they are on), Ships(hulls with no pilot named, e.g. "3× Loki")
        IntelReportCharacters: IntelReportId, CharacterId, CharacterName, ShipTypeId, ShipName
            - Obsolete=1 means a later report supersedes this one.
            - IntelReports also has Kind(0 sighting, 1 the system called clear, 2 a relayed copy of the
              report ParentReportId names, heard in another channel: no information of its own; count
              only Kind=0), Source(0 chat, 1 pasted Local, 2 pasted d-scan; pastes have ChatMessageId 0),
              ParentReportId(a follow-up's first report; a copy's original), FromSystemId, HeadingSystemId.
        IntelLastSeen: CharacterId, Name, SeenAt(ISO text), SystemId, Source(0 report, 1 pasted
            Local, 2 kill attacker, 3 kill victim), ReportId, KillMailId, ShipTypeId, ShipName,
            NoVisual, CorporationId, AllianceId, PrevSystemId, PrevSeenAt, InSystemSince
            - One row per pilot: where they were last seen, from any source.
        IntelWatchEntries: Id, Kind('pilot','corp','alliance','hull','group'), EntityId, Name, Mode(0 always
            alert, 1 ignore), Note, AddedBy(PC), AddedAt(ISO text)
            - The shared intel watch list, one row per thing.
        CharacterRoutes: CharacterId (PK), DestinationSystemId, SystemIds(comma list, start first), AtIndex(step last
            seen at), SetAt(ISO text), ClearedAt(ISO text, null while flown)
            - The last route the Route Planner sent to the game per character; intel alarms watch the steps after
              AtIndex. Ignored after 6 hours.

        ALARMS (see the manage_alarms tool rather than writing to these directly)
        Alarms: Id, Name, Enabled, ConditionType, ConditionJson, Repeat, PollSeconds,
            CooldownSeconds, Primed, CreatedBy, CreatedAt, LastCheckedAt, LastFiredAt,
            FireCount, LastError
        AlarmEvents: Id, AlarmId, FiredAt, Summary, DetailJson, MatchCount
        AlarmAlerts: Id, AlarmId, AlarmEventId, CreatedAt, Title, Body, Dismissed, DismissedAt

        KEY JOIN PATTERNS:
        - Skill/item name from TypeId: JOIN SdeTypes ON SdeTypes.TypeId = <table>.SkillId|TypeId → Name
        - Character's main wallet: WHERE OwnerType='character' AND Division=0
        - Active market orders: WHERE {{AgentSqlDialect.IsFalse("\"IsHistory\"")}}
        - Solar system name from LocationId (approximate for known stations): JOIN SdeStations ON SdeStations.StationId = LocationId, then JOIN SdeSolarSystems ON SdeSolarSystems.SolarSystemId = SdeStations.SolarSystemId

        Always use LIMIT to cap large result sets.

        {{AgentSqlDialect.Syntax}}

        {{AgentSqlDialect.Dates}}
        """;

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            sql = new
            {
                type = "string",
                description = "The SELECT query to execute. Only SELECT is allowed. One statement, in the engine's own SQL.",
            },
        },
        required = new[] { "sql" },
    };

    private const int MaxRows  = 200;
    private const int MaxChars = 200_000;

    private readonly AgentSchema? _schema;
    private readonly TimeSpan?    _timeout;

    public QueryDatabaseTool(AgentSchema? schema = null, TimeSpan? timeout = null)
    {
        _schema  = schema;
        _timeout = timeout;
    }

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        if (!input.TryGetProperty("sql", out var sqlProp))
            return """{"error":"Missing required parameter 'sql'."}""";

        var sql = sqlProp.GetString()?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(sql))
            return """{"error":"SQL query is empty."}""";

        try
        {
            return Json(await ReadOnlyQuery.RunAsync(sql, _schema, MaxRows, _timeout, ct: ct));
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message });
        }
    }

    /// <summary>
    /// An array of one object per row. A name two columns share gets a number, rather than the second value taking the
    /// first one's place. ⚠️ Cut by size as well as by rows: two hundred mail bodies are a book.
    /// </summary>
    private static string Json(QueryRows result)
    {
        var names = new string[result.Columns.Length];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = result.Columns[i];
            for (var n = 2; Array.IndexOf(names, names[i]) < i; n++) names[i] = $"{result.Columns[i]}_{n}";
        }

        var sb = new StringBuilder("[");
        var written = 0;
        foreach (var row in result.Rows)
        {
            if (sb.Length > MaxChars) break;
            if (written++ > 0) sb.Append(',');
            sb.Append('{');
            for (var c = 0; c < row.Length; c++)
            {
                if (c > 0) sb.Append(',');
                sb.Append(JsonSerializer.Serialize(names[c])).Append(':')
                  .Append(row[c] is { } value ? JsonSerializer.Serialize(value) : "null");
            }
            sb.Append('}');
        }
        sb.Append(']');

        return result.Truncated || written < result.Rows.Count
            ? $"{{\"rows\":{sb},\"truncated\":true,\"note\":\"Result set was capped at {written} rows. Add LIMIT or more specific WHERE clauses.\"}}"
            : sb.ToString();
    }
}
