using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EveConsole.Data.Migrations.Sqlite
{
    /// <summary>
    /// The whole schema as 0.9.21 has it: what a new database is built from, and what one from before the
    /// migrations is taken to and then recorded as having (DatabaseUpgrade). ⚠️ Never edited again. A
    /// change to the schema is a new migration in both sets; see CONTRIBUTING.md. There is no Down:
    /// undoing this would be dropping every table.
    /// </summary>
    public partial class Baseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AcquisitionCosts",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitCost = table.Column<double>(type: "REAL", nullable: false),
                    Units = table.Column<long>(type: "INTEGER", nullable: false),
                    TotalCost = table.Column<double>(type: "REAL", nullable: false),
                    Purchases = table.Column<int>(type: "INTEGER", nullable: false),
                    Days = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcquisitionCosts", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "AgentInteractions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ConversationId = table.Column<string>(type: "TEXT", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    DurationMs = table.Column<int>(type: "INTEGER", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", nullable: false),
                    Model = table.Column<string>(type: "TEXT", nullable: false),
                    RoundTrips = table.Column<int>(type: "INTEGER", nullable: false),
                    ToolCallCount = table.Column<int>(type: "INTEGER", nullable: false),
                    QueryCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ToolsUsed = table.Column<string>(type: "TEXT", nullable: false),
                    StopReason = table.Column<string>(type: "TEXT", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: false),
                    UserChars = table.Column<int>(type: "INTEGER", nullable: false),
                    ResponseChars = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentInteractions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AgentToolCalls",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InteractionId = table.Column<long>(type: "INTEGER", nullable: false),
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ToolName = table.Column<string>(type: "TEXT", nullable: false),
                    DurationMs = table.Column<int>(type: "INTEGER", nullable: false),
                    InputJson = table.Column<string>(type: "TEXT", nullable: false),
                    ResultChars = table.Column<int>(type: "INTEGER", nullable: false),
                    RowCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentToolCalls", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmActions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AlarmId = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    ConfigJson = table.Column<string>(type: "TEXT", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmActions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmAlerts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AlarmId = table.Column<long>(type: "INTEGER", nullable: false),
                    AlarmEventId = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: true),
                    Dismissed = table.Column<bool>(type: "INTEGER", nullable: false),
                    DismissedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmAlerts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AlarmId = table.Column<long>(type: "INTEGER", nullable: false),
                    FiredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", nullable: false),
                    DetailJson = table.Column<string>(type: "TEXT", nullable: true),
                    MatchCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Alarms",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ConditionType = table.Column<string>(type: "TEXT", nullable: false),
                    ConditionJson = table.Column<string>(type: "TEXT", nullable: false),
                    Repeat = table.Column<int>(type: "INTEGER", nullable: false),
                    PollSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    CooldownSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    ActiveFrom = table.Column<string>(type: "TEXT", nullable: true),
                    ActiveThru = table.Column<string>(type: "TEXT", nullable: true),
                    Primed = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastFiredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    FireCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Alarms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmSeenKeys",
                columns: table => new
                {
                    AlarmId = table.Column<long>(type: "INTEGER", nullable: false),
                    MatchKey = table.Column<string>(type: "TEXT", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmSeenKeys", x => new { x.AlarmId, x.MatchKey });
                });

            migrationBuilder.CreateTable(
                name: "AlarmSnoozes",
                columns: table => new
                {
                    AlarmId = table.Column<long>(type: "INTEGER", nullable: false),
                    ScopeKey = table.Column<string>(type: "TEXT", nullable: false),
                    Episode = table.Column<string>(type: "TEXT", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmSnoozes", x => new { x.AlarmId, x.ScopeKey });
                });

            migrationBuilder.CreateTable(
                name: "AlertSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    SkillQueueEmpty = table.Column<bool>(type: "INTEGER", nullable: false),
                    SkillQueuePaused = table.Column<bool>(type: "INTEGER", nullable: false),
                    SkillQueueEmptyInDays = table.Column<bool>(type: "INTEGER", nullable: false),
                    SkillQueueEmptyDays = table.Column<int>(type: "INTEGER", nullable: false),
                    AssetSafety = table.Column<bool>(type: "INTEGER", nullable: false),
                    InactiveStandingProjects = table.Column<bool>(type: "INTEGER", nullable: false),
                    StandingBuyOrdersAttention = table.Column<bool>(type: "INTEGER", nullable: false),
                    UnriggedIndustryJobs = table.Column<bool>(type: "INTEGER", nullable: false),
                    IndustryJobsReady = table.Column<bool>(type: "INTEGER", nullable: false),
                    OutstandingContracts = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExpiringContracts = table.Column<bool>(type: "INTEGER", nullable: false),
                    PiExtractors = table.Column<bool>(type: "INTEGER", nullable: false),
                    PiStorage = table.Column<bool>(type: "INTEGER", nullable: false),
                    PiInputs = table.Column<bool>(type: "INTEGER", nullable: false),
                    PiFreeSlots = table.Column<bool>(type: "INTEGER", nullable: false),
                    PiStaleData = table.Column<bool>(type: "INTEGER", nullable: false),
                    UnreadMail = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureFuel = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureFuelDays = table.Column<int>(type: "INTEGER", nullable: false),
                    StructureAttacked = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureFitMissing = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureFitWrong = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureAmmoLow = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureAmmoPct = table.Column<int>(type: "INTEGER", nullable: false),
                    StructureFightersLow = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureFightersPct = table.Column<int>(type: "INTEGER", nullable: false),
                    DenAnarchy = table.Column<bool>(type: "INTEGER", nullable: false),
                    DenAnarchyLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    DenAttacked = table.Column<bool>(type: "INTEGER", nullable: false),
                    DenNewMto = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlertSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ApiTimerSettings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    IntervalSeconds = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiTimerSettings", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "AppErrorLog",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    Context = table.Column<string>(type: "TEXT", nullable: false),
                    Message = table.Column<string>(type: "TEXT", nullable: false),
                    InnerMessage = table.Column<string>(type: "TEXT", nullable: true),
                    HostName = table.Column<string>(type: "TEXT", nullable: false),
                    Headless = table.Column<bool>(type: "INTEGER", nullable: false),
                    Severity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppErrorLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppPreferences",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Value = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppPreferences", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "AssetSnapshots",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    AsOf = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    PolledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    AppliedKey = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetSnapshots", x => new { x.OwnerId, x.OwnerType, x.Kind });
                });

            migrationBuilder.CreateTable(
                name: "BackgroundWorkerStatus",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<string>(type: "TEXT", nullable: false),
                    HostName = table.Column<string>(type: "TEXT", nullable: false),
                    ProcessId = table.Column<int>(type: "INTEGER", nullable: false),
                    Headless = table.Column<bool>(type: "INTEGER", nullable: false),
                    LeaseTakenUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    HeartbeatUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BackgroundWorkerStatus", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BuildCosts",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeName = table.Column<string>(type: "TEXT", nullable: false),
                    TotalCost = table.Column<decimal>(type: "TEXT", nullable: false),
                    MaterialCost = table.Column<decimal>(type: "TEXT", nullable: false),
                    JobCost = table.Column<decimal>(type: "TEXT", nullable: false),
                    BuildSeconds = table.Column<double>(type: "REAL", nullable: false),
                    Bought = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BuildCosts", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "CharacterAffiliations",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterAffiliations", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "CharacterRoutes",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    DestinationSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    SystemIds = table.Column<string>(type: "TEXT", nullable: false),
                    AtIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    SetAt = table.Column<string>(type: "TEXT", nullable: false),
                    ClearedAt = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterRoutes", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "Characters",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    AllianceId = table.Column<int>(type: "INTEGER", nullable: true),
                    SecurityStatus = table.Column<float>(type: "REAL", nullable: false),
                    TotalSp = table.Column<long>(type: "INTEGER", nullable: false),
                    UnallocatedSp = table.Column<int>(type: "INTEGER", nullable: false),
                    RefreshToken = table.Column<string>(type: "TEXT", nullable: false),
                    GrantedScopes = table.Column<string>(type: "TEXT", nullable: false),
                    AccessTokenExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastUpdated = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    TokenError = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Characters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CharacterStatuses",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Online = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastLogin = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastLogout = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LoginCount = table.Column<int>(type: "INTEGER", nullable: true),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    StationId = table.Column<long>(type: "INTEGER", nullable: true),
                    StructureId = table.Column<long>(type: "INTEGER", nullable: true),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShipItemId = table.Column<long>(type: "INTEGER", nullable: true),
                    ShipName = table.Column<string>(type: "TEXT", nullable: true),
                    OnlineCheckedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LocationCheckedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ShipCheckedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    UndockedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    UndockedFromId = table.Column<long>(type: "INTEGER", nullable: true),
                    UndockedSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    UndockedShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    UndockedShipItemId = table.Column<long>(type: "INTEGER", nullable: true),
                    UndockedShipName = table.Column<string>(type: "TEXT", nullable: true),
                    SystemChangedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    PreviousSystemId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterStatuses", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "ChatAvatarOwners",
                columns: table => new
                {
                    Service = table.Column<string>(type: "TEXT", nullable: false),
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Person = table.Column<string>(type: "TEXT", nullable: false),
                    Hash = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatAvatarOwners", x => new { x.Service, x.ServerId, x.Person });
                });

            migrationBuilder.CreateTable(
                name: "ChatAvatars",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "TEXT", nullable: false),
                    Bytes = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Width = table.Column<int>(type: "INTEGER", nullable: false),
                    Height = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatAvatars", x => x.Hash);
                });

            migrationBuilder.CreateTable(
                name: "ChatLogFiles",
                columns: table => new
                {
                    Path = table.Column<string>(type: "TEXT", nullable: false),
                    ChannelName = table.Column<string>(type: "TEXT", nullable: false),
                    ChannelId = table.Column<string>(type: "TEXT", nullable: true),
                    ListenerCharacterId = table.Column<long>(type: "INTEGER", nullable: true),
                    ListenerName = table.Column<string>(type: "TEXT", nullable: true),
                    LastOffset = table.Column<long>(type: "INTEGER", nullable: false),
                    LastLineNumber = table.Column<long>(type: "INTEGER", nullable: false),
                    LastFileLength = table.Column<long>(type: "INTEGER", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LastParsedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatLogFiles", x => x.Path);
                });

            migrationBuilder.CreateTable(
                name: "ChatMessages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OccurredAt = table.Column<string>(type: "TEXT", nullable: false),
                    ChannelName = table.Column<string>(type: "TEXT", nullable: false),
                    ChannelId = table.Column<string>(type: "TEXT", nullable: true),
                    ListenerCharacterId = table.Column<long>(type: "INTEGER", nullable: true),
                    ListenerName = table.Column<string>(type: "TEXT", nullable: true),
                    SenderName = table.Column<string>(type: "TEXT", nullable: false),
                    Message = table.Column<string>(type: "TEXT", nullable: false),
                    IsSystemMessage = table.Column<bool>(type: "INTEGER", nullable: false),
                    SystemName = table.Column<string>(type: "TEXT", nullable: true),
                    SourceFile = table.Column<string>(type: "TEXT", nullable: false),
                    LineNumber = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutCharacters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MonitorId = table.Column<int>(type: "INTEGER", nullable: false),
                    AreaId = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutCharacters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutDevices",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    PlacementOn = table.Column<bool>(type: "INTEGER", nullable: false),
                    Applied = table.Column<string>(type: "TEXT", nullable: false),
                    SeenCharacters = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutDevices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutMonitors",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<string>(type: "TEXT", nullable: false),
                    ProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    HardwareKey = table.Column<string>(type: "TEXT", nullable: false),
                    LayoutId = table.Column<int>(type: "INTEGER", nullable: true),
                    FullMonitor = table.Column<bool>(type: "INTEGER", nullable: false),
                    PanelStart = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutMonitors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutProfiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DeviceId = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayouts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Definition = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayouts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Connectors",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Url = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false),
                    Capabilities = table.Column<string>(type: "TEXT", nullable: false),
                    Offers = table.Column<string>(type: "TEXT", nullable: false),
                    Corporations = table.Column<string>(type: "TEXT", nullable: false),
                    Alliances = table.Column<string>(type: "TEXT", nullable: false),
                    Functions = table.Column<string>(type: "TEXT", nullable: false),
                    FunctionsChosen = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Connectors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ContractBpcPrices",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Me = table.Column<int>(type: "INTEGER", nullable: false),
                    BestPerRun = table.Column<decimal>(type: "TEXT", nullable: true),
                    Avg30PerRun = table.Column<decimal>(type: "TEXT", nullable: true),
                    LastPerRun = table.Column<decimal>(type: "TEXT", nullable: true),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ActiveCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SampleDays = table.Column<int>(type: "INTEGER", nullable: false),
                    ContractCount30 = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractBpcPrices", x => new { x.TypeId, x.Me });
                });

            migrationBuilder.CreateTable(
                name: "ContractPrices",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    BestPrice = table.Column<decimal>(type: "TEXT", nullable: true),
                    Avg30Best = table.Column<decimal>(type: "TEXT", nullable: true),
                    ActiveCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SampleDays = table.Column<int>(type: "INTEGER", nullable: false),
                    ContractCount30 = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractPrices", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "Corporations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Ticker = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    AuthCharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    RefreshToken = table.Column<string>(type: "TEXT", nullable: false),
                    GrantedScopes = table.Column<string>(type: "TEXT", nullable: false),
                    AccessTokenExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastUpdated = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    IsPersonal = table.Column<bool>(type: "INTEGER", nullable: false),
                    StructureAlerts = table.Column<bool>(type: "INTEGER", nullable: false),
                    TokenError = table.Column<string>(type: "TEXT", nullable: false),
                    DeniedEndpoints = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Corporations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CorpStandingProjects",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    ProjectType = table.Column<string>(type: "TEXT", nullable: false),
                    ItemTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    ItemTypeName = table.Column<string>(type: "TEXT", nullable: false),
                    StationId = table.Column<long>(type: "INTEGER", nullable: true),
                    StationName = table.Column<string>(type: "TEXT", nullable: false),
                    ScopeType = table.Column<string>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    SolarSystemName = table.Column<string>(type: "TEXT", nullable: false),
                    ScopeEntityId = table.Column<int>(type: "INTEGER", nullable: true),
                    ScopeEntityName = table.Column<string>(type: "TEXT", nullable: false),
                    MinAdm = table.Column<double>(type: "REAL", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorpStandingProjects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CorpStructureFits",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    StructureTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    FitSource = table.Column<string>(type: "TEXT", nullable: false),
                    FitId = table.Column<long>(type: "INTEGER", nullable: false),
                    FitOwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    FitName = table.Column<string>(type: "TEXT", nullable: false),
                    Items = table.Column<string>(type: "TEXT", nullable: false),
                    ItemsAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorpStructureFits", x => new { x.CorporationId, x.StructureTypeId });
                });

            migrationBuilder.CreateTable(
                name: "CorpTop10Excludes",
                columns: table => new
                {
                    EntityId = table.Column<long>(type: "INTEGER", nullable: false),
                    EntityType = table.Column<string>(type: "TEXT", nullable: false),
                    EntityName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorpTop10Excludes", x => new { x.EntityId, x.EntityType });
                });

            migrationBuilder.CreateTable(
                name: "CourierCargo",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ContractId = table.Column<int>(type: "INTEGER", nullable: false),
                    FromId = table.Column<long>(type: "INTEGER", nullable: false),
                    ToId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    AddedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourierCargo", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DiscordWebhooks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscordWebhooks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DismissedAlerts",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    NotificationId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DismissedAlerts", x => new { x.CharacterId, x.NotificationId });
                });

            migrationBuilder.CreateTable(
                name: "EmoteCodes",
                columns: table => new
                {
                    PackId = table.Column<int>(type: "INTEGER", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    ImageHash = table.Column<string>(type: "TEXT", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmoteCodes", x => new { x.PackId, x.Code });
                });

            migrationBuilder.CreateTable(
                name: "EmoteImages",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "TEXT", nullable: false),
                    Bytes = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Width = table.Column<int>(type: "INTEGER", nullable: false),
                    Height = table.Column<int>(type: "INTEGER", nullable: false),
                    Animated = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmoteImages", x => x.Hash);
                });

            migrationBuilder.CreateTable(
                name: "EmotePacks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Author = table.Column<string>(type: "TEXT", nullable: false),
                    IconCode = table.Column<string>(type: "TEXT", nullable: false),
                    AddedAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmotePacks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiAdjustedPrices",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    AdjustedPrice = table.Column<double>(type: "REAL", nullable: false),
                    AveragePrice = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiAdjustedPrices", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "EsiAgentResearch",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    AgentId = table.Column<int>(type: "INTEGER", nullable: false),
                    SkillTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    PointsPerDay = table.Column<float>(type: "REAL", nullable: false),
                    RemainderPoints = table.Column<float>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiAgentResearch", x => new { x.CharacterId, x.AgentId });
                });

            migrationBuilder.CreateTable(
                name: "EsiAssets",
                columns: table => new
                {
                    ItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationType = table.Column<string>(type: "TEXT", nullable: false),
                    LocationFlag = table.Column<string>(type: "TEXT", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    IsSingleton = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsBlueprintCopy = table.Column<bool>(type: "INTEGER", nullable: true),
                    RootLocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    RootLocationType = table.Column<string>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: true),
                    Pending = table.Column<string>(type: "TEXT", nullable: true),
                    PendingFrom = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiAssets", x => new { x.OwnerId, x.OwnerType, x.ItemId });
                });

            migrationBuilder.CreateTable(
                name: "EsiBlueprints",
                columns: table => new
                {
                    ItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationFlag = table.Column<string>(type: "TEXT", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    TimeEfficiency = table.Column<int>(type: "INTEGER", nullable: false),
                    MaterialEfficiency = table.Column<int>(type: "INTEGER", nullable: false),
                    Runs = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiBlueprints", x => new { x.OwnerId, x.OwnerType, x.ItemId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCallRecords",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    Endpoint = table.Column<string>(type: "TEXT", nullable: false),
                    LastCalledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LastStatusCode = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ETag = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCallRecords", x => new { x.OwnerId, x.OwnerType, x.Endpoint });
                });

            migrationBuilder.CreateTable(
                name: "EsiCharacterAttributes",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Charisma = table.Column<int>(type: "INTEGER", nullable: false),
                    Intelligence = table.Column<int>(type: "INTEGER", nullable: false),
                    Memory = table.Column<int>(type: "INTEGER", nullable: false),
                    Perception = table.Column<int>(type: "INTEGER", nullable: false),
                    Willpower = table.Column<int>(type: "INTEGER", nullable: false),
                    BonusRemaps = table.Column<int>(type: "INTEGER", nullable: false),
                    LastRemapDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    AccruingRemapCooldownDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCharacterAttributes", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "EsiCharacterFatigues",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    LastJumpDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    JumpFatigueExpireDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastUpdateDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCharacterFatigues", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "EsiCloneStates",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    HomeLocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    HomeLocationType = table.Column<string>(type: "TEXT", nullable: true),
                    LastCloneJumpDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastStationChangeDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCloneStates", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "EsiContacts",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    ContactId = table.Column<long>(type: "INTEGER", nullable: false),
                    ContactType = table.Column<string>(type: "TEXT", nullable: false),
                    Standing = table.Column<float>(type: "REAL", nullable: false),
                    IsWatched = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsBlocked = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiContacts", x => new { x.OwnerId, x.OwnerType, x.ContactId });
                });

            migrationBuilder.CreateTable(
                name: "EsiContractItems",
                columns: table => new
                {
                    ContractId = table.Column<int>(type: "INTEGER", nullable: false),
                    RecordId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    IsIncluded = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsSingleton = table.Column<bool>(type: "INTEGER", nullable: false),
                    RawQuantity = table.Column<int>(type: "INTEGER", nullable: true),
                    IsBlueprintCopy = table.Column<bool>(type: "INTEGER", nullable: true),
                    MaterialEfficiency = table.Column<int>(type: "INTEGER", nullable: true),
                    TimeEfficiency = table.Column<int>(type: "INTEGER", nullable: true),
                    Runs = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiContractItems", x => new { x.ContractId, x.RecordId });
                });

            migrationBuilder.CreateTable(
                name: "EsiContracts",
                columns: table => new
                {
                    ContractId = table.Column<int>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    IssuerId = table.Column<long>(type: "INTEGER", nullable: false),
                    IssuerCorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    AssigneeId = table.Column<long>(type: "INTEGER", nullable: true),
                    AcceptorId = table.Column<long>(type: "INTEGER", nullable: true),
                    StartLocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    EndLocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    Type = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: true),
                    ForCorporation = table.Column<bool>(type: "INTEGER", nullable: false),
                    Availability = table.Column<string>(type: "TEXT", nullable: false),
                    DateIssued = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    DateExpired = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    DateAccepted = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    DateCompleted = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    DaysToComplete = table.Column<int>(type: "INTEGER", nullable: false),
                    Price = table.Column<decimal>(type: "TEXT", nullable: false),
                    Reward = table.Column<decimal>(type: "TEXT", nullable: false),
                    Collateral = table.Column<decimal>(type: "TEXT", nullable: false),
                    Buyout = table.Column<decimal>(type: "TEXT", nullable: false),
                    Volume = table.Column<decimal>(type: "TEXT", nullable: false),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsPulled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ItemsStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    StatusChangedAfter = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiContracts", x => new { x.OwnerId, x.OwnerType, x.ContractId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpDivisions",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    Division = table.Column<int>(type: "INTEGER", nullable: false),
                    DivisionType = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpDivisions", x => new { x.CorporationId, x.Division, x.DivisionType });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpFacilities",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    FacilityId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: true),
                    TaxRate = table.Column<float>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpFacilities", x => new { x.CorporationId, x.FacilityId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpFuelBays",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    BaselineQuantity = table.Column<long>(type: "INTEGER", nullable: false),
                    BaselineAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpFuelBays", x => new { x.CorporationId, x.LocationId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMedals",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    MedalId = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    CreatorId = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMedals", x => new { x.CorporationId, x.MedalId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMemberRoles",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Role = table.Column<string>(type: "TEXT", nullable: false),
                    RoleType = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMemberRoles", x => new { x.CorporationId, x.CharacterId, x.Role, x.RoleType });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMembers",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMembers", x => new { x.CorporationId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMemberSessions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    LogonDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LogoffDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    RecordedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMemberSessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMemberTracking",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    StartDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LogonDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LogoffDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    BaseId = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMemberTracking", x => new { x.CorporationId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMiningExtractions",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    MoonId = table.Column<long>(type: "INTEGER", nullable: false),
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    ExtractionStartTime = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ChunkArrivalTime = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    NaturalDecayTime = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMiningExtractions", x => new { x.CorporationId, x.MoonId, x.StructureId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMiningLedgerDays",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    ObserverId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    RecordedCorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LastUpdated = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Quantity = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMiningLedgerDays", x => new { x.CorporationId, x.ObserverId, x.LastUpdated, x.CharacterId, x.RecordedCorporationId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMiningObservers",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    ObserverId = table.Column<long>(type: "INTEGER", nullable: false),
                    ObserverType = table.Column<string>(type: "TEXT", nullable: false),
                    LastUpdated = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMiningObservers", x => new { x.CorporationId, x.ObserverId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpProjectContributors",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    ProjectId = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Contributed = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpProjectContributors", x => new { x.CorporationId, x.ProjectId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpProjects",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    ProjectId = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    LastModified = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ProgressCurrent = table.Column<long>(type: "INTEGER", nullable: false),
                    ProgressDesired = table.Column<long>(type: "INTEGER", nullable: false),
                    RewardInitial = table.Column<double>(type: "REAL", nullable: false),
                    RewardRemaining = table.Column<double>(type: "REAL", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Career = table.Column<string>(type: "TEXT", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    RewardPerContrib = table.Column<double>(type: "REAL", nullable: false),
                    CreatorId = table.Column<long>(type: "INTEGER", nullable: true),
                    CreatorName = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    IsStatic = table.Column<bool>(type: "INTEGER", nullable: false),
                    DetailUnavailable = table.Column<bool>(type: "INTEGER", nullable: false),
                    ContributorsPending = table.Column<bool>(type: "INTEGER", nullable: false),
                    ConfigType = table.Column<string>(type: "TEXT", nullable: true),
                    ConfigurationJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpProjects", x => new { x.CorporationId, x.ProjectId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpSkyhookReagents",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    SkyhookId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    SecuredStock = table.Column<long>(type: "INTEGER", nullable: false),
                    UnsecuredStock = table.Column<long>(type: "INTEGER", nullable: false),
                    LastCycle = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpSkyhookReagents", x => new { x.CorporationId, x.SkyhookId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpSkyhooks",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    SkyhookId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    EffectiveWorkforce = table.Column<long>(type: "INTEGER", nullable: true),
                    ReinforcedUntil = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    TheftStart = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    TheftEnd = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    PulledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpSkyhooks", x => new { x.CorporationId, x.SkyhookId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStarbaseDetails",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    StarbaseId = table.Column<long>(type: "INTEGER", nullable: false),
                    AllowAllianceMembers = table.Column<bool>(type: "INTEGER", nullable: false),
                    AllowCorporationMembers = table.Column<bool>(type: "INTEGER", nullable: false),
                    Anchor = table.Column<string>(type: "TEXT", nullable: false),
                    Unanchor = table.Column<string>(type: "TEXT", nullable: false),
                    Online = table.Column<string>(type: "TEXT", nullable: false),
                    Offline = table.Column<string>(type: "TEXT", nullable: false),
                    FuelBayTake = table.Column<string>(type: "TEXT", nullable: false),
                    FuelBayView = table.Column<string>(type: "TEXT", nullable: false),
                    AttackIfAtWar = table.Column<bool>(type: "INTEGER", nullable: false),
                    AttackIfSecurityDropping = table.Column<bool>(type: "INTEGER", nullable: false),
                    AttackSecurityThreshold = table.Column<double>(type: "REAL", nullable: true),
                    AttackStandingThreshold = table.Column<double>(type: "REAL", nullable: true),
                    UseAllianceStandings = table.Column<bool>(type: "INTEGER", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStarbaseDetails", x => new { x.CorporationId, x.StarbaseId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStarbases",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    StarbaseId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    MoonId = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    UnanchorAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ReinforcedUntil = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    OnlinedSince = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStarbases", x => new { x.CorporationId, x.StarbaseId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStructures",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProfileId = table.Column<int>(type: "INTEGER", nullable: true),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    StateTimerStart = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    StateTimerEnd = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    UnanchorsAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    FuelExpires = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    NextReinforceApply = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    NextReinforceHour = table.Column<int>(type: "INTEGER", nullable: true),
                    ReinforceHour = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStructures", x => new { x.CorporationId, x.StructureId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStructureServices",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStructureServices", x => new { x.CorporationId, x.StructureId, x.Name });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpTitles",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    TitleId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpTitles", x => new { x.CorporationId, x.TitleId });
                });

            migrationBuilder.CreateTable(
                name: "EsiFittingItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FittingId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Flag = table.Column<string>(type: "TEXT", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiFittingItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiFittings",
                columns: table => new
                {
                    FittingId = table.Column<int>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiFittings", x => new { x.CharacterId, x.FittingId });
                });

            migrationBuilder.CreateTable(
                name: "EsiImplants",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiImplants", x => new { x.CharacterId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiIndustryJobs",
                columns: table => new
                {
                    JobId = table.Column<int>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    InstallerId = table.Column<long>(type: "INTEGER", nullable: false),
                    FacilityId = table.Column<long>(type: "INTEGER", nullable: false),
                    StationId = table.Column<long>(type: "INTEGER", nullable: false),
                    ActivityId = table.Column<int>(type: "INTEGER", nullable: false),
                    BlueprintId = table.Column<long>(type: "INTEGER", nullable: false),
                    BlueprintTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    BlueprintLocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    OutputLocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    Runs = table.Column<int>(type: "INTEGER", nullable: false),
                    Cost = table.Column<decimal>(type: "TEXT", nullable: false),
                    LicensedRuns = table.Column<int>(type: "INTEGER", nullable: true),
                    Probability = table.Column<float>(type: "REAL", nullable: true),
                    ProductTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    Duration = table.Column<int>(type: "INTEGER", nullable: false),
                    StartDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    EndDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    PauseDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    CompletedDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    CompletedCharacterId = table.Column<long>(type: "INTEGER", nullable: true),
                    SuccessfulRuns = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiIndustryJobs", x => new { x.OwnerId, x.OwnerType, x.JobId });
                });

            migrationBuilder.CreateTable(
                name: "EsiJumpCloneImplants",
                columns: table => new
                {
                    JumpCloneId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiJumpCloneImplants", x => new { x.JumpCloneId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiJumpClones",
                columns: table => new
                {
                    JumpCloneId = table.Column<int>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationType = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiJumpClones", x => x.JumpCloneId);
                });

            migrationBuilder.CreateTable(
                name: "EsiKillMailRefs",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    KillMailId = table.Column<int>(type: "INTEGER", nullable: false),
                    KillMailHash = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiKillMailRefs", x => new { x.OwnerId, x.OwnerType, x.KillMailId });
                });

            migrationBuilder.CreateTable(
                name: "EsiLoyaltyPoints",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    Points = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLoyaltyPoints", x => new { x.CharacterId, x.CorporationId });
                });

            migrationBuilder.CreateTable(
                name: "EsiLpStoreCorps",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    HasStore = table.Column<bool>(type: "INTEGER", nullable: false),
                    OfferCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastCheckedAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLpStoreCorps", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "EsiLpStoreOfferItems",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    OfferId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLpStoreOfferItems", x => new { x.CorporationId, x.OfferId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiLpStoreOffers",
                columns: table => new
                {
                    OfferId = table.Column<int>(type: "INTEGER", nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    LpCost = table.Column<int>(type: "INTEGER", nullable: false),
                    IskCost = table.Column<long>(type: "INTEGER", nullable: false),
                    AkCost = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLpStoreOffers", x => new { x.CorporationId, x.OfferId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMailBodies",
                columns: table => new
                {
                    MailId = table.Column<int>(type: "INTEGER", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailBodies", x => x.MailId);
                });

            migrationBuilder.CreateTable(
                name: "EsiMailHeaders",
                columns: table => new
                {
                    MailId = table.Column<int>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    FromId = table.Column<long>(type: "INTEGER", nullable: false),
                    FromName = table.Column<string>(type: "TEXT", nullable: false),
                    Subject = table.Column<string>(type: "TEXT", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    IsRead = table.Column<bool>(type: "INTEGER", nullable: false),
                    Labels = table.Column<string>(type: "TEXT", nullable: false),
                    BodyFetched = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailHeaders", x => new { x.MailId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMailLabels",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    LabelId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Color = table.Column<string>(type: "TEXT", nullable: false),
                    UnreadCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailLabels", x => new { x.CharacterId, x.LabelId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMailRecipients",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    MailId = table.Column<int>(type: "INTEGER", nullable: false),
                    RecipientId = table.Column<long>(type: "INTEGER", nullable: false),
                    RecipientType = table.Column<string>(type: "TEXT", nullable: false),
                    RecipientName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailRecipients", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiMarketOrders",
                columns: table => new
                {
                    OrderId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    IsHistory = table.Column<bool>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    VolumeTotal = table.Column<int>(type: "INTEGER", nullable: false),
                    VolumeRemain = table.Column<int>(type: "INTEGER", nullable: false),
                    MinVolume = table.Column<int>(type: "INTEGER", nullable: false),
                    Price = table.Column<decimal>(type: "TEXT", nullable: false),
                    IsBuyOrder = table.Column<bool>(type: "INTEGER", nullable: false),
                    Duration = table.Column<int>(type: "INTEGER", nullable: false),
                    Issued = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Range = table.Column<string>(type: "TEXT", nullable: false),
                    Escrow = table.Column<decimal>(type: "TEXT", nullable: true),
                    IsCorporation = table.Column<bool>(type: "INTEGER", nullable: true),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: true),
                    State = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMarketOrders", x => new { x.OwnerId, x.OwnerType, x.OrderId, x.IsHistory });
                });

            migrationBuilder.CreateTable(
                name: "EsiMedals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    MedalId = table.Column<int>(type: "INTEGER", nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    IssuerId = table.Column<long>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMedals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiMercenaryDens",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    DenId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    SkyhookId = table.Column<long>(type: "INTEGER", nullable: false),
                    SkyhookCorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    Infomorphs = table.Column<long>(type: "INTEGER", nullable: false),
                    DevelopmentAmount = table.Column<long>(type: "INTEGER", nullable: false),
                    DevelopmentLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    AnarchyAmount = table.Column<long>(type: "INTEGER", nullable: false),
                    AnarchyLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    ReinforcedUntil = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    PulledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    PrevInfomorphs = table.Column<long>(type: "INTEGER", nullable: true),
                    PrevPulledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMercenaryDens", x => new { x.CharacterId, x.DenId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMercenaryOperations",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    OperationId = table.Column<string>(type: "TEXT", nullable: false),
                    DenId = table.Column<long>(type: "INTEGER", nullable: false),
                    DungeonTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMercenaryOperations", x => new { x.CharacterId, x.OperationId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMining",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Date = table.Column<string>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMining", x => new { x.CharacterId, x.Date, x.SolarSystemId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiNotifications",
                columns: table => new
                {
                    NotificationId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Type = table.Column<string>(type: "TEXT", nullable: false),
                    SenderId = table.Column<long>(type: "INTEGER", nullable: false),
                    SenderType = table.Column<string>(type: "TEXT", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    IsRead = table.Column<bool>(type: "INTEGER", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiNotifications", x => new { x.CharacterId, x.NotificationId });
                });

            migrationBuilder.CreateTable(
                name: "EsiNpcCorpProfiles",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    Ticker = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false),
                    CeoId = table.Column<long>(type: "INTEGER", nullable: false),
                    HomeStationId = table.Column<long>(type: "INTEGER", nullable: false),
                    MemberCount = table.Column<int>(type: "INTEGER", nullable: false),
                    TaxRate = table.Column<double>(type: "REAL", nullable: false),
                    FetchedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiNpcCorpProfiles", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryColonies",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    PlanetType = table.Column<string>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    LastUpdate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    NumPins = table.Column<int>(type: "INTEGER", nullable: false),
                    UpgradeLevel = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryColonies", x => new { x.CharacterId, x.PlanetId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryLayouts",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    LastUpdate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryLayouts", x => new { x.CharacterId, x.PlanetId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryLinks",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    SourcePinId = table.Column<long>(type: "INTEGER", nullable: false),
                    DestinationPinId = table.Column<long>(type: "INTEGER", nullable: false),
                    LinkLevel = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryLinks", x => new { x.CharacterId, x.PlanetId, x.SourcePinId, x.DestinationPinId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryPinContents",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    PinId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryPinContents", x => new { x.CharacterId, x.PlanetId, x.PinId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryPins",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    PinId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    SchematicId = table.Column<int>(type: "INTEGER", nullable: true),
                    InstallTime = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ExpiryTime = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastCycleStart = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Latitude = table.Column<double>(type: "REAL", nullable: false),
                    Longitude = table.Column<double>(type: "REAL", nullable: false),
                    ExtractorProductTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    ExtractorCycleTime = table.Column<int>(type: "INTEGER", nullable: true),
                    ExtractorQtyPerCycle = table.Column<int>(type: "INTEGER", nullable: true),
                    ExtractorHeadRadius = table.Column<double>(type: "REAL", nullable: true),
                    ExtractorHeadCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryPins", x => new { x.CharacterId, x.PlanetId, x.PinId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryRoutes",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    RouteId = table.Column<long>(type: "INTEGER", nullable: false),
                    SourcePinId = table.Column<long>(type: "INTEGER", nullable: false),
                    DestinationPinId = table.Column<long>(type: "INTEGER", nullable: false),
                    ContentTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<double>(type: "REAL", nullable: false),
                    Waypoints = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryRoutes", x => new { x.CharacterId, x.PlanetId, x.RouteId });
                });

            migrationBuilder.CreateTable(
                name: "EsiRoles",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Role = table.Column<string>(type: "TEXT", nullable: false),
                    RoleType = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiRoles", x => new { x.CharacterId, x.Role, x.RoleType });
                });

            migrationBuilder.CreateTable(
                name: "EsiSkillQueue",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    QueuePosition = table.Column<int>(type: "INTEGER", nullable: false),
                    SkillId = table.Column<int>(type: "INTEGER", nullable: false),
                    FinishedLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    TrainingStartSp = table.Column<int>(type: "INTEGER", nullable: false),
                    LevelStartSp = table.Column<int>(type: "INTEGER", nullable: false),
                    LevelEndSp = table.Column<int>(type: "INTEGER", nullable: false),
                    StartDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    FinishDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiSkillQueue", x => new { x.CharacterId, x.QueuePosition });
                });

            migrationBuilder.CreateTable(
                name: "EsiSkills",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    SkillId = table.Column<int>(type: "INTEGER", nullable: false),
                    TrainedSkillLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    ActiveSkillLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    SkillpointsInSkill = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiSkills", x => new { x.CharacterId, x.SkillId });
                });

            migrationBuilder.CreateTable(
                name: "EsiStandings",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    FromId = table.Column<long>(type: "INTEGER", nullable: false),
                    FromType = table.Column<string>(type: "TEXT", nullable: false),
                    Standing = table.Column<float>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiStandings", x => new { x.OwnerId, x.OwnerType, x.FromId });
                });

            migrationBuilder.CreateTable(
                name: "EsiStructureNameFailures",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    FailedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    StatusCode = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiStructureNameFailures", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "EsiStructureNames",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    X = table.Column<double>(type: "REAL", nullable: false),
                    Y = table.Column<double>(type: "REAL", nullable: false),
                    Z = table.Column<double>(type: "REAL", nullable: false),
                    NearestCelestialId = table.Column<long>(type: "INTEGER", nullable: false),
                    NearestCelestial = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiStructureNames", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "EsiTitles",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    TitleId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiTitles", x => new { x.CharacterId, x.TitleId });
                });

            migrationBuilder.CreateTable(
                name: "EsiWalletBalances",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    Division = table.Column<int>(type: "INTEGER", nullable: false),
                    Balance = table.Column<decimal>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiWalletBalances", x => new { x.OwnerId, x.OwnerType, x.Division });
                });

            migrationBuilder.CreateTable(
                name: "EsiWalletJournal",
                columns: table => new
                {
                    EsiId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    Division = table.Column<int>(type: "INTEGER", nullable: true),
                    Date = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    RefType = table.Column<string>(type: "TEXT", nullable: false),
                    FirstPartyId = table.Column<long>(type: "INTEGER", nullable: true),
                    SecondPartyId = table.Column<long>(type: "INTEGER", nullable: true),
                    Amount = table.Column<decimal>(type: "TEXT", nullable: false),
                    Balance = table.Column<decimal>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    Reason = table.Column<string>(type: "TEXT", nullable: true),
                    Tax = table.Column<decimal>(type: "TEXT", nullable: true),
                    TaxReceiverId = table.Column<long>(type: "INTEGER", nullable: true),
                    ContextId = table.Column<long>(type: "INTEGER", nullable: true),
                    ContextIdType = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiWalletJournal", x => new { x.OwnerId, x.OwnerType, x.EsiId });
                });

            migrationBuilder.CreateTable(
                name: "EsiWalletTransactions",
                columns: table => new
                {
                    TransactionId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    Division = table.Column<int>(type: "INTEGER", nullable: true),
                    Date = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ClientId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "TEXT", nullable: false),
                    IsBuy = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsPersonal = table.Column<bool>(type: "INTEGER", nullable: false),
                    JournalRefId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiWalletTransactions", x => new { x.OwnerId, x.OwnerType, x.TransactionId });
                });

            migrationBuilder.CreateTable(
                name: "EveRefStructures",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    IsPublic = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsMarket = table.Column<bool>(type: "INTEGER", nullable: false),
                    FirstSeen = table.Column<string>(type: "TEXT", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EveRefStructures", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "EveScoutConnections",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    HubSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    HubSystemName = table.Column<string>(type: "TEXT", nullable: false),
                    HubSignature = table.Column<string>(type: "TEXT", nullable: false),
                    OtherSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    OtherSystemName = table.Column<string>(type: "TEXT", nullable: false),
                    OtherSignature = table.Column<string>(type: "TEXT", nullable: false),
                    OtherRegionId = table.Column<int>(type: "INTEGER", nullable: true),
                    OtherRegionName = table.Column<string>(type: "TEXT", nullable: false),
                    OtherClass = table.Column<string>(type: "TEXT", nullable: false),
                    WormholeType = table.Column<string>(type: "TEXT", nullable: false),
                    MaxShipSize = table.Column<string>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    ReadAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EveScoutConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EveScoutStorms",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    SystemName = table.Column<string>(type: "TEXT", nullable: false),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: true),
                    RegionName = table.Column<string>(type: "TEXT", nullable: false),
                    StormType = table.Column<string>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false),
                    HoursInSystem = table.Column<int>(type: "INTEGER", nullable: false),
                    ReportedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EveScoutStorms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GameLogEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OccurredAt = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: true),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: true),
                    SourceFile = table.Column<string>(type: "TEXT", nullable: false),
                    LineNumber = table.Column<long>(type: "INTEGER", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", nullable: true),
                    SecondaryAmount = table.Column<long>(type: "INTEGER", nullable: true),
                    SourceName = table.Column<string>(type: "TEXT", nullable: true),
                    SourceShip = table.Column<string>(type: "TEXT", nullable: true),
                    SourceCorp = table.Column<string>(type: "TEXT", nullable: true),
                    SourceAlliance = table.Column<string>(type: "TEXT", nullable: true),
                    TargetName = table.Column<string>(type: "TEXT", nullable: true),
                    TargetShip = table.Column<string>(type: "TEXT", nullable: true),
                    TargetCorp = table.Column<string>(type: "TEXT", nullable: true),
                    TargetAlliance = table.Column<string>(type: "TEXT", nullable: true),
                    Weapon = table.Column<string>(type: "TEXT", nullable: true),
                    Quality = table.Column<string>(type: "TEXT", nullable: true),
                    FromSystem = table.Column<string>(type: "TEXT", nullable: true),
                    ToSystem = table.Column<string>(type: "TEXT", nullable: true),
                    LocationName = table.Column<string>(type: "TEXT", nullable: true),
                    RawText = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLogEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GameLogFiles",
                columns: table => new
                {
                    Path = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: true),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: true),
                    LastOffset = table.Column<long>(type: "INTEGER", nullable: false),
                    LastLineNumber = table.Column<long>(type: "INTEGER", nullable: false),
                    LastFileLength = table.Column<long>(type: "INTEGER", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LastParsedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLogFiles", x => x.Path);
                });

            migrationBuilder.CreateTable(
                name: "HaulMarks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PilotId = table.Column<long>(type: "INTEGER", nullable: false),
                    FromId = table.Column<long>(type: "INTEGER", nullable: false),
                    ToId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Units = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    PickedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    DeliveredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HaulMarks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintActivities",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    Time = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintActivities", x => new { x.TypeId, x.Activity });
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintMaterials", x => new { x.TypeId, x.Activity, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintProducts",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    ProductTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    Probability = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintProducts", x => new { x.TypeId, x.Activity, x.ProductTypeId });
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprints",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxProductionLimit = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprints", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintSkills",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    SkillTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintSkills", x => new { x.TypeId, x.Activity, x.SkillTypeId });
                });

            migrationBuilder.CreateTable(
                name: "HoboBuildInfos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBuildInfos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HoboCompressibleTypes",
                columns: table => new
                {
                    SourceTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    CompressedTypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboCompressibleTypes", x => x.SourceTypeId);
                });

            migrationBuilder.CreateTable(
                name: "HoboRepackagedVolumes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Volume = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboRepackagedVolumes", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "HoboTypeMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboTypeMaterials", x => new { x.TypeId, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "IndustryCostIndices",
                columns: table => new
                {
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    CostIndex = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndustryCostIndices", x => new { x.SolarSystemId, x.Activity });
                });

            migrationBuilder.CreateTable(
                name: "IndyCategoryAssignments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ParkId = table.Column<int>(type: "INTEGER", nullable: false),
                    CategoryKey = table.Column<string>(type: "TEXT", nullable: false),
                    StructureId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyCategoryAssignments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyItemExceptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ParkId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeName = table.Column<string>(type: "TEXT", nullable: false),
                    StructureId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyItemExceptions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyParks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    DefaultStructureId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyParks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyStructureRigs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StructureId = table.Column<int>(type: "INTEGER", nullable: false),
                    SlotIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    RigTypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyStructureRigs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyStructures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ParkId = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false),
                    StructureTypeKey = table.Column<string>(type: "TEXT", nullable: false),
                    SystemName = table.Column<string>(type: "TEXT", nullable: false),
                    SecurityClass = table.Column<string>(type: "TEXT", nullable: false),
                    FacilityTax = table.Column<decimal>(type: "TEXT", nullable: false),
                    RealStructureId = table.Column<long>(type: "INTEGER", nullable: true),
                    RealStructureName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyStructures", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyStructureServices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StructureId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyStructureServices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IntelLastSeen",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: true),
                    SeenAt = table.Column<string>(type: "TEXT", nullable: false),
                    SourceRank = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<int>(type: "INTEGER", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ReportId = table.Column<int>(type: "INTEGER", nullable: true),
                    KillMailId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShipName = table.Column<string>(type: "TEXT", nullable: true),
                    NoVisual = table.Column<bool>(type: "INTEGER", nullable: false),
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: true),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: true),
                    AffiliationAt = table.Column<string>(type: "TEXT", nullable: true),
                    AffiliationSource = table.Column<int>(type: "INTEGER", nullable: false),
                    PrevSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    PrevSeenAt = table.Column<string>(type: "TEXT", nullable: true),
                    InSystemSince = table.Column<string>(type: "TEXT", nullable: true),
                    WrittenAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelLastSeen", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "IntelReportCharacters",
                columns: table => new
                {
                    IntelReportId = table.Column<int>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShipName = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelReportCharacters", x => new { x.IntelReportId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "IntelReports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReportedAt = table.Column<string>(type: "TEXT", nullable: false),
                    ChannelName = table.Column<string>(type: "TEXT", nullable: false),
                    ReporterName = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    SystemName = table.Column<string>(type: "TEXT", nullable: false),
                    PlayerCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: true),
                    Obsolete = table.Column<bool>(type: "INTEGER", nullable: false),
                    ObsoleteSetOn = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Message = table.Column<string>(type: "TEXT", nullable: false),
                    NoVisual = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReporterCharacterId = table.Column<long>(type: "INTEGER", nullable: true),
                    ChatMessageId = table.Column<int>(type: "INTEGER", nullable: false),
                    Flags = table.Column<int>(type: "INTEGER", nullable: false),
                    Gate = table.Column<string>(type: "TEXT", nullable: true),
                    Ships = table.Column<string>(type: "TEXT", nullable: true),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Source = table.Column<int>(type: "INTEGER", nullable: false),
                    ParentReportId = table.Column<int>(type: "INTEGER", nullable: true),
                    FromSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    HeadingSystemId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelReports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IntelWatchEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    EntityId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: true),
                    AddedBy = table.Column<string>(type: "TEXT", nullable: false),
                    AddedAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelWatchEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvLevelCollections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvLevelCollections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvLevelGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Multiplier = table.Column<int>(type: "INTEGER", nullable: false),
                    CollectionId = table.Column<int>(type: "INTEGER", nullable: true),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    IncludeAssets = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeIndustryJobs = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeMarketBuyOrders = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeContractsBuying = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeMarketSellOrders = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeContractsSelling = table.Column<bool>(type: "INTEGER", nullable: false),
                    PackagedOnly = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvLevelGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvLevelItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    TargetQuantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvLevelItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcChannels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    AutoJoin = table.Column<bool>(type: "INTEGER", nullable: false),
                    Left = table.Column<bool>(type: "INTEGER", nullable: false),
                    AlertMode = table.Column<int>(type: "INTEGER", nullable: false),
                    RoomType = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcChannels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcCommands",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Args = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUnix = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    Result = table.Column<string>(type: "TEXT", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcCommands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcLiveStates",
                columns: table => new
                {
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Part = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    Json = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcLiveStates", x => new { x.ServerId, x.Part });
                });

            migrationBuilder.CreateTable(
                name: "IrcMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Conversation = table.Column<string>(type: "TEXT", nullable: false),
                    IsChannel = table.Column<bool>(type: "INTEGER", nullable: false),
                    Sender = table.Column<string>(type: "TEXT", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    SentAt = table.Column<string>(type: "TEXT", nullable: false),
                    IsOutgoing = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsRead = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsAlert = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsMention = table.Column<bool>(type: "INTEGER", nullable: false),
                    DedupeKey = table.Column<string>(type: "TEXT", nullable: false),
                    MessageId = table.Column<string>(type: "TEXT", nullable: false),
                    ReplyId = table.Column<string>(type: "TEXT", nullable: false),
                    PeerName = table.Column<string>(type: "TEXT", nullable: false),
                    Deleted = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletedReason = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcReactions",
                columns: table => new
                {
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Conversation = table.Column<string>(type: "TEXT", nullable: false),
                    Target = table.Column<string>(type: "TEXT", nullable: false),
                    Sender = table.Column<string>(type: "TEXT", nullable: false),
                    Emojis = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcReactions", x => new { x.ServerId, x.Conversation, x.Target, x.Sender });
                });

            migrationBuilder.CreateTable(
                name: "IrcServers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Host = table.Column<string>(type: "TEXT", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    Tls = table.Column<bool>(type: "INTEGER", nullable: false),
                    Nickname = table.Column<string>(type: "TEXT", nullable: false),
                    Username = table.Column<string>(type: "TEXT", nullable: false),
                    RealName = table.Column<string>(type: "TEXT", nullable: false),
                    LoginKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Account = table.Column<string>(type: "TEXT", nullable: false),
                    TrustedCertificate = table.Column<string>(type: "TEXT", nullable: false),
                    AlertWords = table.Column<string>(type: "TEXT", nullable: false),
                    AwayMessage = table.Column<string>(type: "TEXT", nullable: false),
                    OnConnect = table.Column<string>(type: "TEXT", nullable: false),
                    AutoConnect = table.Column<bool>(type: "INTEGER", nullable: false),
                    StsHost = table.Column<string>(type: "TEXT", nullable: false),
                    StsPort = table.Column<int>(type: "INTEGER", nullable: false),
                    StsUntil = table.Column<string>(type: "TEXT", nullable: false),
                    AvatarUrl = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcServers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberAccounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Address = table.Column<string>(type: "TEXT", nullable: false),
                    Host = table.Column<string>(type: "TEXT", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    DirectTls = table.Column<bool>(type: "INTEGER", nullable: false),
                    Resource = table.Column<string>(type: "TEXT", nullable: false),
                    Nickname = table.Column<string>(type: "TEXT", nullable: false),
                    TrustedCertificate = table.Column<string>(type: "TEXT", nullable: false),
                    AutoConnect = table.Column<bool>(type: "INTEGER", nullable: false),
                    AlertWords = table.Column<string>(type: "TEXT", nullable: false),
                    SavedShow = table.Column<int>(type: "INTEGER", nullable: false),
                    SavedStatus = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberCommands",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Args = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedUnix = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<int>(type: "INTEGER", nullable: false),
                    Result = table.Column<string>(type: "TEXT", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberCommands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberEmotePacks",
                columns: table => new
                {
                    AccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    PackId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberEmotePacks", x => new { x.AccountId, x.PackId });
                });

            migrationBuilder.CreateTable(
                name: "JabberLiveStates",
                columns: table => new
                {
                    AccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    Part = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    Json = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberLiveStates", x => new { x.AccountId, x.Part });
                });

            migrationBuilder.CreateTable(
                name: "JabberMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    Conversation = table.Column<string>(type: "TEXT", nullable: false),
                    IsRoom = table.Column<bool>(type: "INTEGER", nullable: false),
                    Sender = table.Column<string>(type: "TEXT", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false),
                    SentAt = table.Column<string>(type: "TEXT", nullable: false),
                    IsOutgoing = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsRead = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsAlert = table.Column<bool>(type: "INTEGER", nullable: false),
                    DedupeKey = table.Column<string>(type: "TEXT", nullable: false),
                    MessageId = table.Column<string>(type: "TEXT", nullable: false),
                    IsMention = table.Column<bool>(type: "INTEGER", nullable: false),
                    StanzaId = table.Column<string>(type: "TEXT", nullable: false),
                    Deleted = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletedReason = table.Column<string>(type: "TEXT", nullable: false),
                    ReplyId = table.Column<string>(type: "TEXT", nullable: false),
                    ReplyQuote = table.Column<string>(type: "TEXT", nullable: false),
                    OccupantId = table.Column<string>(type: "TEXT", nullable: false),
                    Markable = table.Column<bool>(type: "INTEGER", nullable: false),
                    SeenByThem = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberReactions",
                columns: table => new
                {
                    AccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    Conversation = table.Column<string>(type: "TEXT", nullable: false),
                    Target = table.Column<string>(type: "TEXT", nullable: false),
                    Sender = table.Column<string>(type: "TEXT", nullable: false),
                    SenderName = table.Column<string>(type: "TEXT", nullable: false),
                    Emojis = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberReactions", x => new { x.AccountId, x.Conversation, x.Target, x.Sender });
                });

            migrationBuilder.CreateTable(
                name: "JabberRooms",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    RoomJid = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Nickname = table.Column<string>(type: "TEXT", nullable: false),
                    AutoJoin = table.Column<bool>(type: "INTEGER", nullable: false),
                    Left = table.Column<bool>(type: "INTEGER", nullable: false),
                    AlertMode = table.Column<int>(type: "INTEGER", nullable: false),
                    RoomType = table.Column<int>(type: "INTEGER", nullable: false),
                    ArchiveResumeFrom = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberRooms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KillMailAttackers",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    KillMailId = table.Column<int>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: true),
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: true),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: true),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    DamageDone = table.Column<int>(type: "INTEGER", nullable: false),
                    FinalBlow = table.Column<bool>(type: "INTEGER", nullable: false),
                    SecurityStatus = table.Column<float>(type: "REAL", nullable: false),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    WeaponTypeId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KillMailAttackers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KillMailDetails",
                columns: table => new
                {
                    KillMailId = table.Column<int>(type: "INTEGER", nullable: false),
                    KillMailHash = table.Column<string>(type: "TEXT", nullable: false),
                    KillMailTime = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    MoonId = table.Column<int>(type: "INTEGER", nullable: true),
                    WarId = table.Column<int>(type: "INTEGER", nullable: true),
                    VictimCharId = table.Column<long>(type: "INTEGER", nullable: false),
                    VictimCorpId = table.Column<long>(type: "INTEGER", nullable: false),
                    VictimAllianceId = table.Column<long>(type: "INTEGER", nullable: true),
                    VictimFactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    VictimShipTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    VictimDamageTaken = table.Column<int>(type: "INTEGER", nullable: false),
                    VictimPosX = table.Column<double>(type: "REAL", nullable: true),
                    VictimPosY = table.Column<double>(type: "REAL", nullable: true),
                    VictimPosZ = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KillMailDetails", x => x.KillMailId);
                });

            migrationBuilder.CreateTable(
                name: "KillMailItems",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    KillMailId = table.Column<int>(type: "INTEGER", nullable: false),
                    Flag = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    QuantityDestroyed = table.Column<long>(type: "INTEGER", nullable: true),
                    QuantityDropped = table.Column<long>(type: "INTEGER", nullable: true),
                    Singleton = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KillMailItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LinkedAccounts",
                columns: table => new
                {
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    MainCharacterId = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedAccounts", x => new { x.Source, x.AccountId });
                });

            migrationBuilder.CreateTable(
                name: "LinkedCharacters",
                columns: table => new
                {
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    IsMain = table.Column<bool>(type: "INTEGER", nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    AllianceId = table.Column<int>(type: "INTEGER", nullable: true),
                    TokenValid = table.Column<bool>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedCharacters", x => new { x.Source, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "LinkedSources",
                columns: table => new
                {
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false),
                    GeneratedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Accounts = table.Column<int>(type: "INTEGER", nullable: false),
                    Characters = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedSources", x => x.Source);
                });

            migrationBuilder.CreateTable(
                name: "LpCorpValues",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    IskPerLp = table.Column<double>(type: "REAL", nullable: false),
                    MedianIskPerLp = table.Column<double>(type: "REAL", nullable: false),
                    ValuedOffers = table.Column<int>(type: "INTEGER", nullable: false),
                    TotalOffers = table.Column<int>(type: "INTEGER", nullable: false),
                    BestIskPerLp = table.Column<double>(type: "REAL", nullable: false),
                    BestTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LpCorpValues", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "LpCorpValueSnapshots",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<string>(type: "TEXT", nullable: false),
                    IskPerLp = table.Column<double>(type: "REAL", nullable: false),
                    MedianIskPerLp = table.Column<double>(type: "REAL", nullable: false),
                    ValuedOffers = table.Column<int>(type: "INTEGER", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LpCorpValueSnapshots", x => new { x.CorporationId, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "ManualJumpBridges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    FromSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ToSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualJumpBridges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MapFactionWarfares",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    OwnerFactionId = table.Column<int>(type: "INTEGER", nullable: false),
                    OccupierFactionId = table.Column<int>(type: "INTEGER", nullable: false),
                    ContestedState = table.Column<string>(type: "TEXT", nullable: false),
                    VictoryPoints = table.Column<int>(type: "INTEGER", nullable: false),
                    VictoryPointsThreshold = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapFactionWarfares", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapIncursions",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    ConstellationId = table.Column<int>(type: "INTEGER", nullable: false),
                    StagingSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    Influence = table.Column<double>(type: "REAL", nullable: false),
                    HasBoss = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapIncursions", x => new { x.Bucket, x.ConstellationId });
                });

            migrationBuilder.CreateTable(
                name: "MapIndustryIndices",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    CostIndex = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapIndustryIndices", x => new { x.Bucket, x.SystemId, x.Activity });
                });

            migrationBuilder.CreateTable(
                name: "MapSovereignties",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: true),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSovereignties", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapSovStructures",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: true),
                    StructureTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Adm = table.Column<double>(type: "REAL", nullable: true),
                    VulnerableStart = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    VulnerableEnd = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSovStructures", x => new { x.Bucket, x.StructureId });
                });

            migrationBuilder.CreateTable(
                name: "MapStatBuckets",
                columns: table => new
                {
                    Dataset = table.Column<string>(type: "TEXT", nullable: false),
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    StoredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    RowCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapStatBuckets", x => new { x.Dataset, x.Bucket });
                });

            migrationBuilder.CreateTable(
                name: "MapSystemDailies",
                columns: table => new
                {
                    Day = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShipJumps = table.Column<int>(type: "INTEGER", nullable: false),
                    ShipKills = table.Column<int>(type: "INTEGER", nullable: false),
                    PodKills = table.Column<int>(type: "INTEGER", nullable: false),
                    NpcKills = table.Column<int>(type: "INTEGER", nullable: false),
                    Hours = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSystemDailies", x => new { x.Day, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapSystemJumps",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShipJumps = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSystemJumps", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapSystemKills",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "TEXT", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShipKills = table.Column<int>(type: "INTEGER", nullable: false),
                    PodKills = table.Column<int>(type: "INTEGER", nullable: false),
                    NpcKills = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSystemKills", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MarketDefaultSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    AssetValueConfigId = table.Column<int>(type: "INTEGER", nullable: true),
                    AssetValuePriceType = table.Column<string>(type: "TEXT", nullable: false),
                    ManufacturingConfigId = table.Column<int>(type: "INTEGER", nullable: true),
                    ManufacturingPriceType = table.Column<string>(type: "TEXT", nullable: false),
                    MissingPriceMarkupPct = table.Column<decimal>(type: "TEXT", nullable: false),
                    FilterLowballBuyOrders = table.Column<bool>(type: "INTEGER", nullable: false),
                    LowballBuyOrderThresholdPct = table.Column<decimal>(type: "TEXT", nullable: false),
                    PurchaseWhenCheaper = table.Column<bool>(type: "INTEGER", nullable: false),
                    PurchaseThresholdPct = table.Column<decimal>(type: "TEXT", nullable: false),
                    ContractAverageDays = table.Column<int>(type: "INTEGER", nullable: false),
                    ContractCheckEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ContractCheckPct = table.Column<decimal>(type: "TEXT", nullable: false),
                    ContractMinCountEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ContractMinCount = table.Column<int>(type: "INTEGER", nullable: false),
                    IgnoreContractPrices = table.Column<bool>(type: "INTEGER", nullable: false),
                    NetWorthBuildCapEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    NetWorthBuildCapPct = table.Column<decimal>(type: "TEXT", nullable: false),
                    AcquisitionDays = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketDefaultSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketHistoryFetches",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    HadData = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketHistoryFetches", x => new { x.RegionId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "MarketItemPrices",
                columns: table => new
                {
                    ConfigId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    BuyPrice = table.Column<double>(type: "REAL", nullable: false),
                    SellPrice = table.Column<double>(type: "REAL", nullable: false),
                    Midpoint = table.Column<double>(type: "REAL", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    FromMarketData = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketItemPrices", x => new { x.ConfigId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "MarketLevelCollections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketLevelCollections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketLevelGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CollectionId = table.Column<int>(type: "INTEGER", nullable: true),
                    StationId = table.Column<long>(type: "INTEGER", nullable: false),
                    StationName = table.Column<string>(type: "TEXT", nullable: false),
                    MarketSourceId = table.Column<int>(type: "INTEGER", nullable: true),
                    MaxPriceOverPct = table.Column<double>(type: "REAL", nullable: true),
                    Multiplier = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketLevelGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketLevelItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    TargetQuantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketLevelItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketOrderSightings",
                columns: table => new
                {
                    OrderId = table.Column<long>(type: "INTEGER", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketOrderSightings", x => x.OrderId);
                });

            migrationBuilder.CreateTable(
                name: "MarketPricingConfigs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Method = table.Column<string>(type: "TEXT", nullable: false),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    PriceType = table.Column<string>(type: "TEXT", nullable: false),
                    AuthCharId = table.Column<long>(type: "INTEGER", nullable: true),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    LastRefreshed = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastStatus = table.Column<string>(type: "TEXT", nullable: false),
                    StationFilter = table.Column<long>(type: "INTEGER", nullable: true),
                    UsePercentileFilter = table.Column<bool>(type: "INTEGER", nullable: false),
                    PercentilePercent = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketPricingConfigs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketRawOrders",
                columns: table => new
                {
                    ConfigId = table.Column<int>(type: "INTEGER", nullable: false),
                    OrderId = table.Column<long>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    IsBuyOrder = table.Column<bool>(type: "INTEGER", nullable: false),
                    Price = table.Column<double>(type: "REAL", nullable: false),
                    VolumeRemain = table.Column<int>(type: "INTEGER", nullable: false),
                    VolumeTotal = table.Column<int>(type: "INTEGER", nullable: false),
                    MinVolume = table.Column<int>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    Range = table.Column<string>(type: "TEXT", nullable: false),
                    Issued = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Duration = table.Column<int>(type: "INTEGER", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketRawOrders", x => new { x.ConfigId, x.OrderId });
                });

            migrationBuilder.CreateTable(
                name: "MarketTypeHistories",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<string>(type: "TEXT", nullable: false),
                    Average = table.Column<double>(type: "REAL", nullable: false),
                    Highest = table.Column<double>(type: "REAL", nullable: false),
                    Lowest = table.Column<double>(type: "REAL", nullable: false),
                    Volume = table.Column<long>(type: "INTEGER", nullable: false),
                    OrderCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketTypeHistories", x => new { x.RegionId, x.TypeId, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "MumbleDirectMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    Sender = table.Column<string>(type: "TEXT", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false),
                    SentAt = table.Column<string>(type: "TEXT", nullable: false),
                    PeerKey = table.Column<string>(type: "TEXT", nullable: false),
                    PeerName = table.Column<string>(type: "TEXT", nullable: false),
                    IsOutgoing = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsRead = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsAlert = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MumbleDirectMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MumbleServers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Host = table.Column<string>(type: "TEXT", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    Username = table.Column<string>(type: "TEXT", nullable: false),
                    Tokens = table.Column<string>(type: "TEXT", nullable: false),
                    TrustedCertificate = table.Column<string>(type: "TEXT", nullable: false),
                    AutoConnect = table.Column<bool>(type: "INTEGER", nullable: false),
                    WhisperKey = table.Column<int>(type: "INTEGER", nullable: false),
                    ShoutKey = table.Column<int>(type: "INTEGER", nullable: false),
                    MuteKey = table.Column<int>(type: "INTEGER", nullable: false),
                    DeafenKey = table.Column<int>(type: "INTEGER", nullable: false),
                    PickKey = table.Column<int>(type: "INTEGER", nullable: false),
                    PickLinks = table.Column<bool>(type: "INTEGER", nullable: false),
                    PickSubchannels = table.Column<bool>(type: "INTEGER", nullable: false),
                    TalkTargets = table.Column<string>(type: "TEXT", nullable: false),
                    SelfMuted = table.Column<bool>(type: "INTEGER", nullable: false),
                    SelfDeafened = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastChannel = table.Column<string>(type: "TEXT", nullable: false),
                    VoiceActivated = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MumbleServers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MumbleUserVolumes",
                columns: table => new
                {
                    ServerId = table.Column<int>(type: "INTEGER", nullable: false),
                    UserKey = table.Column<string>(type: "TEXT", nullable: false),
                    Volume = table.Column<double>(type: "REAL", nullable: false),
                    LocalMute = table.Column<bool>(type: "INTEGER", nullable: false),
                    IgnoreText = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MumbleUserVolumes", x => new { x.ServerId, x.UserKey });
                });

            migrationBuilder.CreateTable(
                name: "NameLookupMisses",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CheckedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameLookupMisses", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "NetWorthSnapshots",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    Date = table.Column<string>(type: "TEXT", nullable: false),
                    AssetValue = table.Column<double>(type: "REAL", nullable: false),
                    IndustryJobValue = table.Column<double>(type: "REAL", nullable: false),
                    WalletBalance = table.Column<double>(type: "REAL", nullable: false),
                    SellOrderValue = table.Column<double>(type: "REAL", nullable: false),
                    BuyOrderEscrow = table.Column<double>(type: "REAL", nullable: false),
                    ContractCollateral = table.Column<double>(type: "REAL", nullable: false),
                    ContractValue = table.Column<double>(type: "REAL", nullable: false),
                    Total = table.Column<double>(type: "REAL", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NetWorthSnapshots", x => new { x.OwnerId, x.OwnerType, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "OrderLabels",
                columns: table => new
                {
                    OrderId = table.Column<int>(type: "INTEGER", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLabels", x => new { x.OrderId, x.Label });
                });

            migrationBuilder.CreateTable(
                name: "PiColonyMovements",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    FromUpdate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ToUpdate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Removed = table.Column<long>(type: "INTEGER", nullable: false),
                    Added = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PiColonyMovements", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PiPlanetTaxRates",
                columns: table => new
                {
                    PlanetId = table.Column<int>(type: "INTEGER", nullable: false),
                    Rate = table.Column<double>(type: "REAL", nullable: false),
                    LearnedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    JournalId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Source = table.Column<string>(type: "TEXT", nullable: false),
                    Units = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PiPlanetTaxRates", x => x.PlanetId);
                });

            migrationBuilder.CreateTable(
                name: "PriceHistoryRegions",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    RegionName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceHistoryRegions", x => x.RegionId);
                });

            migrationBuilder.CreateTable(
                name: "PriceOverrides",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeName = table.Column<string>(type: "TEXT", nullable: false),
                    BuildCost = table.Column<decimal>(type: "TEXT", nullable: true),
                    MarketValue = table.Column<decimal>(type: "TEXT", nullable: true),
                    ContractValue = table.Column<decimal>(type: "TEXT", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceOverrides", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "ReprocessingValues",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReprocessingValues", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "SaleExclusions",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    SaleId = table.Column<long>(type: "INTEGER", nullable: false),
                    MarkedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SaleExclusions", x => new { x.Kind, x.SaleId });
                });

            migrationBuilder.CreateTable(
                name: "SaleLabels",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    SaleId = table.Column<long>(type: "INTEGER", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SaleLabels", x => new { x.Kind, x.SaleId, x.Label });
                });

            migrationBuilder.CreateTable(
                name: "SalePostingItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SectionId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    NameOverride = table.Column<string>(type: "TEXT", nullable: true),
                    NamePrefix = table.Column<string>(type: "TEXT", nullable: true),
                    InStockOverride = table.Column<int>(type: "INTEGER", nullable: true),
                    InBuildOverride = table.Column<int>(type: "INTEGER", nullable: true),
                    ReservedOverride = table.Column<int>(type: "INTEGER", nullable: true),
                    Color = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostingLocations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PostingId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    StationId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    Flag = table.Column<string>(type: "TEXT", nullable: false),
                    ContainerId = table.Column<long>(type: "INTEGER", nullable: false),
                    Path = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingLocations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostingPosts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PostingId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    PostType = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    StaticContent = table.Column<string>(type: "TEXT", nullable: true),
                    Header = table.Column<string>(type: "TEXT", nullable: false),
                    Footer = table.Column<string>(type: "TEXT", nullable: false),
                    HeaderColor = table.Column<string>(type: "TEXT", nullable: false),
                    FooterColor = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingPosts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    PricingBasis = table.Column<string>(type: "TEXT", nullable: false),
                    PricePercent = table.Column<double>(type: "REAL", nullable: false),
                    MarketStationId = table.Column<long>(type: "INTEGER", nullable: true),
                    MarketStationName = table.Column<string>(type: "TEXT", nullable: false),
                    MarketPriceType = table.Column<string>(type: "TEXT", nullable: false),
                    ShowInStock = table.Column<bool>(type: "INTEGER", nullable: false),
                    ShowInBuild = table.Column<bool>(type: "INTEGER", nullable: false),
                    ShowReserved = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeCompletionDate = table.Column<bool>(type: "INTEGER", nullable: false),
                    OnlyPackaged = table.Column<bool>(type: "INTEGER", nullable: false),
                    ColorByState = table.Column<bool>(type: "INTEGER", nullable: false),
                    ColorInStock = table.Column<string>(type: "TEXT", nullable: false),
                    ColorInBuild = table.Column<string>(type: "TEXT", nullable: false),
                    ColorNone = table.Column<string>(type: "TEXT", nullable: false),
                    ShowNeed = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostingSections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PostingId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Prefix = table.Column<string>(type: "TEXT", nullable: false),
                    OverrideScope = table.Column<bool>(type: "INTEGER", nullable: false),
                    Scope = table.Column<string>(type: "TEXT", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: true),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    OverridePricing = table.Column<bool>(type: "INTEGER", nullable: false),
                    PricingBasis = table.Column<string>(type: "TEXT", nullable: false),
                    PricePercent = table.Column<double>(type: "REAL", nullable: false),
                    MarketStationId = table.Column<long>(type: "INTEGER", nullable: true),
                    MarketStationName = table.Column<string>(type: "TEXT", nullable: false),
                    MarketPriceType = table.Column<string>(type: "TEXT", nullable: false),
                    OverrideOnlyPackaged = table.Column<bool>(type: "INTEGER", nullable: false),
                    OnlyPackaged = table.Column<bool>(type: "INTEGER", nullable: false),
                    Color = table.Column<string>(type: "TEXT", nullable: false),
                    HeaderColor = table.Column<string>(type: "TEXT", nullable: false),
                    RowColor = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingSections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedBattles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Definition = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedBattles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedFits",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Eft = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedFits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScheduledTasks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    DaysOfWeek = table.Column<int>(type: "INTEGER", nullable: false),
                    TimeOfDayMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    DayOfMonth = table.Column<int>(type: "INTEGER", nullable: false),
                    MonthOfYear = table.Column<int>(type: "INTEGER", nullable: false),
                    SkipIfMissed = table.Column<bool>(type: "INTEGER", nullable: false),
                    TaskType = table.Column<string>(type: "TEXT", nullable: false),
                    Config = table.Column<string>(type: "TEXT", nullable: false),
                    LastRunUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    LastResult = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduledTasks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SdeAccountingEntryTypes",
                columns: table => new
                {
                    EntryTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    InternalName = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    JournalMessage = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeAccountingEntryTypes", x => x.EntryTypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeAgents",
                columns: table => new
                {
                    AgentId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    AgentTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    DivisionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: false),
                    IsLocator = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeAgents", x => x.AgentId);
                });

            migrationBuilder.CreateTable(
                name: "SdeAgentTypes",
                columns: table => new
                {
                    AgentTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeAgentTypes", x => x.AgentTypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprintMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprintMaterials", x => new { x.TypeId, x.Activity, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprintProducts",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    ProductTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false),
                    Probability = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprintProducts", x => new { x.TypeId, x.Activity, x.ProductTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprints",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxProductionLimit = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprints", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprintSkills",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    SkillTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprintSkills", x => new { x.TypeId, x.Activity, x.SkillTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeBuildInfos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    BuildNumber = table.Column<int>(type: "INTEGER", nullable: false),
                    ReleaseDate = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBuildInfos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SdeCategories",
                columns: table => new
                {
                    CategoryId = table.Column<int>(type: "INTEGER", nullable: false),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Published = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCategories", x => x.CategoryId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCelestials",
                columns: table => new
                {
                    ItemId = table.Column<long>(type: "INTEGER", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    X = table.Column<double>(type: "REAL", nullable: false),
                    Y = table.Column<double>(type: "REAL", nullable: false),
                    Z = table.Column<double>(type: "REAL", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    OrbitId = table.Column<long>(type: "INTEGER", nullable: true),
                    Radius = table.Column<double>(type: "REAL", nullable: true),
                    Attributes = table.Column<string>(type: "TEXT", nullable: true),
                    Statistics = table.Column<string>(type: "TEXT", nullable: true),
                    MoonIds = table.Column<string>(type: "TEXT", nullable: true),
                    AsteroidBeltIds = table.Column<string>(type: "TEXT", nullable: true),
                    NpcStationIds = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCelestials", x => x.ItemId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCertificateRecommendations",
                columns: table => new
                {
                    CertificateId = table.Column<int>(type: "INTEGER", nullable: false),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCertificateRecommendations", x => new { x.CertificateId, x.ShipTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeCertificates",
                columns: table => new
                {
                    CertificateId = table.Column<int>(type: "INTEGER", nullable: false),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCertificates", x => x.CertificateId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCertificateSkills",
                columns: table => new
                {
                    CertificateId = table.Column<int>(type: "INTEGER", nullable: false),
                    SkillTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Basic = table.Column<int>(type: "INTEGER", nullable: false),
                    Standard = table.Column<int>(type: "INTEGER", nullable: false),
                    Improved = table.Column<int>(type: "INTEGER", nullable: false),
                    Advanced = table.Column<int>(type: "INTEGER", nullable: false),
                    Elite = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCertificateSkills", x => new { x.CertificateId, x.SkillTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeCompressibleTypes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    CompressedTypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCompressibleTypes", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeConstellations",
                columns: table => new
                {
                    ConstellationId = table.Column<int>(type: "INTEGER", nullable: false),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    IsWormhole = table.Column<bool>(type: "INTEGER", nullable: false),
                    WormholeClassId = table.Column<int>(type: "INTEGER", nullable: true),
                    X = table.Column<double>(type: "REAL", nullable: false),
                    Y = table.Column<double>(type: "REAL", nullable: false),
                    Z = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeConstellations", x => x.ConstellationId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCorpDivisions",
                columns: table => new
                {
                    DivisionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCorpDivisions", x => x.DivisionId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDbuffModifiers",
                columns: table => new
                {
                    DbuffId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    AttributeId = table.Column<int>(type: "INTEGER", nullable: false),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: true),
                    SkillTypeId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDbuffModifiers", x => new { x.DbuffId, x.Ordinal });
                });

            migrationBuilder.CreateTable(
                name: "SdeDbuffs",
                columns: table => new
                {
                    DbuffId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    AggregateMode = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<string>(type: "TEXT", nullable: false),
                    ShowInUi = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDbuffs", x => x.DbuffId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaAttributeCategories",
                columns: table => new
                {
                    CategoryId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaAttributeCategories", x => x.CategoryId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaAttributes",
                columns: table => new
                {
                    AttributeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    MinAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    MaxAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    TooltipTitle = table.Column<string>(type: "TEXT", nullable: false),
                    TooltipDescription = table.Column<string>(type: "TEXT", nullable: false),
                    DataType = table.Column<int>(type: "INTEGER", nullable: true),
                    DisplayWhenZero = table.Column<bool>(type: "INTEGER", nullable: false),
                    ChargeRechargeTimeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false),
                    CategoryId = table.Column<int>(type: "INTEGER", nullable: true),
                    DefaultValue = table.Column<double>(type: "REAL", nullable: false),
                    HighIsGood = table.Column<bool>(type: "INTEGER", nullable: false),
                    Stackable = table.Column<bool>(type: "INTEGER", nullable: false),
                    UnitId = table.Column<int>(type: "INTEGER", nullable: true),
                    Published = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaAttributes", x => x.AttributeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaEffectModifiers",
                columns: table => new
                {
                    EffectId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    Func = table.Column<string>(type: "TEXT", nullable: false),
                    Domain = table.Column<string>(type: "TEXT", nullable: false),
                    Operation = table.Column<int>(type: "INTEGER", nullable: true),
                    ModifiedAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    ModifyingAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: true),
                    SkillTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    StoppedEffectId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaEffectModifiers", x => new { x.EffectId, x.Ordinal });
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaEffects",
                columns: table => new
                {
                    EffectId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    IsOffensive = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsAssistance = table.Column<bool>(type: "INTEGER", nullable: false),
                    Published = table.Column<bool>(type: "INTEGER", nullable: false),
                    EffectCategory = table.Column<int>(type: "INTEGER", nullable: false),
                    IsWarpSafe = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisallowAutoRepeat = table.Column<bool>(type: "INTEGER", nullable: false),
                    DurationAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    DischargeAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    RangeAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    FalloffAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    TrackingSpeedAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    ResistanceAttributeId = table.Column<int>(type: "INTEGER", nullable: true),
                    FittingUsageChanceAttributeId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaEffects", x => x.EffectId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaUnits",
                columns: table => new
                {
                    UnitId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaUnits", x => x.UnitId);
                });

            migrationBuilder.CreateTable(
                name: "SdeFactions",
                columns: table => new
                {
                    FactionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: true),
                    MilitiaCorporationId = table.Column<int>(type: "INTEGER", nullable: true),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShortDescription = table.Column<string>(type: "TEXT", nullable: false),
                    SizeFactor = table.Column<double>(type: "REAL", nullable: false),
                    UniqueName = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeFactions", x => x.FactionId);
                });

            migrationBuilder.CreateTable(
                name: "SdeFighterAbilities",
                columns: table => new
                {
                    AbilityId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Tooltip = table.Column<string>(type: "TEXT", nullable: false),
                    TargetMode = table.Column<string>(type: "TEXT", nullable: false),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    DisallowInHighSec = table.Column<bool>(type: "INTEGER", nullable: false),
                    DisallowInLowSec = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeFighterAbilities", x => x.AbilityId);
                });

            migrationBuilder.CreateTable(
                name: "SdeFighterTypeAbilities",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Slot = table.Column<int>(type: "INTEGER", nullable: false),
                    AbilityId = table.Column<int>(type: "INTEGER", nullable: false),
                    CooldownSeconds = table.Column<double>(type: "REAL", nullable: true),
                    ChargeCount = table.Column<int>(type: "INTEGER", nullable: true),
                    RearmSeconds = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeFighterTypeAbilities", x => new { x.TypeId, x.Slot });
                });

            migrationBuilder.CreateTable(
                name: "SdeGraphics",
                columns: table => new
                {
                    GraphicId = table.Column<int>(type: "INTEGER", nullable: false),
                    GraphicFile = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeGraphics", x => x.GraphicId);
                });

            migrationBuilder.CreateTable(
                name: "SdeGroups",
                columns: table => new
                {
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    CategoryId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Published = table.Column<bool>(type: "INTEGER", nullable: false),
                    Anchorable = table.Column<bool>(type: "INTEGER", nullable: false),
                    Anchored = table.Column<bool>(type: "INTEGER", nullable: false),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    FittableNonSingleton = table.Column<bool>(type: "INTEGER", nullable: false),
                    UseBasePrice = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeGroups", x => x.GroupId);
                });

            migrationBuilder.CreateTable(
                name: "SdeIcons",
                columns: table => new
                {
                    IconId = table.Column<int>(type: "INTEGER", nullable: false),
                    IconFile = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeIcons", x => x.IconId);
                });

            migrationBuilder.CreateTable(
                name: "SdeIndustryModifierSources",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Activity = table.Column<string>(type: "TEXT", nullable: false),
                    BonusKind = table.Column<string>(type: "TEXT", nullable: false),
                    DogmaAttributeId = table.Column<int>(type: "INTEGER", nullable: false),
                    FilterId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeIndustryModifierSources", x => new { x.TypeId, x.Activity, x.BonusKind, x.DogmaAttributeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeMarketGroups",
                columns: table => new
                {
                    MarketGroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    ParentGroupId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    HasTypes = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeMarketGroups", x => x.MarketGroupId);
                });

            migrationBuilder.CreateTable(
                name: "SdeMetaGroups",
                columns: table => new
                {
                    MetaGroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    IconSuffix = table.Column<string>(type: "TEXT", nullable: false),
                    ColorHex = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeMetaGroups", x => x.MetaGroupId);
                });

            migrationBuilder.CreateTable(
                name: "SdeNames",
                columns: table => new
                {
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Id = table.Column<long>(type: "INTEGER", nullable: false),
                    Lang = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeNames", x => new { x.Kind, x.Id, x.Lang });
                });

            migrationBuilder.CreateTable(
                name: "SdeNpcCorporations",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    StationId = table.Column<int>(type: "INTEGER", nullable: true),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: true),
                    Ticker = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    CeoId = table.Column<int>(type: "INTEGER", nullable: true),
                    TaxRate = table.Column<double>(type: "REAL", nullable: false),
                    Size = table.Column<string>(type: "TEXT", nullable: false),
                    Extent = table.Column<string>(type: "TEXT", nullable: false),
                    MemberLimit = table.Column<int>(type: "INTEGER", nullable: true),
                    MinSecurity = table.Column<double>(type: "REAL", nullable: false),
                    MinimumJoinStanding = table.Column<int>(type: "INTEGER", nullable: true),
                    EnemyId = table.Column<int>(type: "INTEGER", nullable: true),
                    FriendId = table.Column<int>(type: "INTEGER", nullable: true),
                    RaceId = table.Column<int>(type: "INTEGER", nullable: true),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    MainActivityId = table.Column<int>(type: "INTEGER", nullable: true),
                    SecondaryActivityId = table.Column<int>(type: "INTEGER", nullable: true),
                    Deleted = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeNpcCorporations", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetResources",
                columns: table => new
                {
                    PlanetId = table.Column<long>(type: "INTEGER", nullable: false),
                    Power = table.Column<int>(type: "INTEGER", nullable: false),
                    Workforce = table.Column<int>(type: "INTEGER", nullable: false),
                    ReagentPerCycle = table.Column<int>(type: "INTEGER", nullable: false),
                    ReagentCycleTime = table.Column<int>(type: "INTEGER", nullable: false),
                    SecuredCapacity = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetResources", x => x.PlanetId);
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetSchematicPins",
                columns: table => new
                {
                    SchematicId = table.Column<int>(type: "INTEGER", nullable: false),
                    PinTypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetSchematicPins", x => new { x.SchematicId, x.PinTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetSchematics",
                columns: table => new
                {
                    SchematicId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CycleTime = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetSchematics", x => x.SchematicId);
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetSchematicTypes",
                columns: table => new
                {
                    SchematicId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    IsInput = table.Column<bool>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetSchematicTypes", x => new { x.SchematicId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetTypeResources",
                columns: table => new
                {
                    PlanetTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    ResourceTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    PlanetType = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetTypeResources", x => new { x.PlanetTypeId, x.ResourceTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeRaces",
                columns: table => new
                {
                    RaceId = table.Column<int>(type: "INTEGER", nullable: false),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShipTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeRaces", x => x.RaceId);
                });

            migrationBuilder.CreateTable(
                name: "SdeRegions",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    IsWormhole = table.Column<bool>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    NebulaId = table.Column<int>(type: "INTEGER", nullable: true),
                    WormholeClassId = table.Column<int>(type: "INTEGER", nullable: true),
                    X = table.Column<double>(type: "REAL", nullable: false),
                    Y = table.Column<double>(type: "REAL", nullable: false),
                    Z = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeRegions", x => x.RegionId);
                });

            migrationBuilder.CreateTable(
                name: "SdeSkinLicenses",
                columns: table => new
                {
                    LicenseTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    SkinId = table.Column<int>(type: "INTEGER", nullable: false),
                    Duration = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSkinLicenses", x => x.LicenseTypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeSkins",
                columns: table => new
                {
                    SkinId = table.Column<int>(type: "INTEGER", nullable: false),
                    InternalName = table.Column<string>(type: "TEXT", nullable: false),
                    SkinMaterialId = table.Column<int>(type: "INTEGER", nullable: true),
                    VisibleTranquility = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSkins", x => x.SkinId);
                });

            migrationBuilder.CreateTable(
                name: "SdeSkinTypes",
                columns: table => new
                {
                    SkinId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSkinTypes", x => new { x.SkinId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeSolarSystems",
                columns: table => new
                {
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ConstellationId = table.Column<int>(type: "INTEGER", nullable: false),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Security = table.Column<double>(type: "REAL", nullable: false),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    IsWormhole = table.Column<bool>(type: "INTEGER", nullable: false),
                    X = table.Column<double>(type: "REAL", nullable: false),
                    Y = table.Column<double>(type: "REAL", nullable: false),
                    Z = table.Column<double>(type: "REAL", nullable: false),
                    X2D = table.Column<double>(type: "REAL", nullable: true),
                    Y2D = table.Column<double>(type: "REAL", nullable: true),
                    SecurityClass = table.Column<string>(type: "TEXT", nullable: false),
                    WormholeClassId = table.Column<int>(type: "INTEGER", nullable: true),
                    Border = table.Column<bool>(type: "INTEGER", nullable: false),
                    Corridor = table.Column<bool>(type: "INTEGER", nullable: false),
                    Fringe = table.Column<bool>(type: "INTEGER", nullable: false),
                    Hub = table.Column<bool>(type: "INTEGER", nullable: false),
                    International = table.Column<bool>(type: "INTEGER", nullable: false),
                    Regional = table.Column<bool>(type: "INTEGER", nullable: false),
                    Luminosity = table.Column<double>(type: "REAL", nullable: false),
                    VisualEffect = table.Column<string>(type: "TEXT", nullable: false),
                    StarId = table.Column<int>(type: "INTEGER", nullable: true),
                    Radius = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSolarSystems", x => x.SolarSystemId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStargates",
                columns: table => new
                {
                    StargateId = table.Column<int>(type: "INTEGER", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    DestinationStargateId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStargates", x => x.StargateId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStationOperations",
                columns: table => new
                {
                    OperationId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    ActivityId = table.Column<int>(type: "INTEGER", nullable: true),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    ManufacturingFactor = table.Column<double>(type: "REAL", nullable: false),
                    ResearchFactor = table.Column<double>(type: "REAL", nullable: false),
                    Ratio = table.Column<double>(type: "REAL", nullable: false),
                    Border = table.Column<double>(type: "REAL", nullable: false),
                    Corridor = table.Column<double>(type: "REAL", nullable: false),
                    Fringe = table.Column<double>(type: "REAL", nullable: false),
                    Hub = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStationOperations", x => x.OperationId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStationOperationServices",
                columns: table => new
                {
                    OperationId = table.Column<int>(type: "INTEGER", nullable: false),
                    ServiceId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStationOperationServices", x => new { x.OperationId, x.ServiceId });
                });

            migrationBuilder.CreateTable(
                name: "SdeStations",
                columns: table => new
                {
                    StationId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    ConstellationId = table.Column<int>(type: "INTEGER", nullable: false),
                    RegionId = table.Column<int>(type: "INTEGER", nullable: false),
                    CorporationId = table.Column<int>(type: "INTEGER", nullable: true),
                    StationTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    Security = table.Column<double>(type: "REAL", nullable: false),
                    ReprocessingEfficiency = table.Column<double>(type: "REAL", nullable: false),
                    ReprocessingTax = table.Column<double>(type: "REAL", nullable: false),
                    OperationId = table.Column<int>(type: "INTEGER", nullable: true),
                    CelestialIndex = table.Column<int>(type: "INTEGER", nullable: true),
                    OrbitId = table.Column<long>(type: "INTEGER", nullable: true),
                    OrbitIndex = table.Column<int>(type: "INTEGER", nullable: true),
                    ReprocessingHangarFlag = table.Column<int>(type: "INTEGER", nullable: true),
                    UseOperationName = table.Column<bool>(type: "INTEGER", nullable: false),
                    X = table.Column<double>(type: "REAL", nullable: false),
                    Y = table.Column<double>(type: "REAL", nullable: false),
                    Z = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStations", x => x.StationId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStationServices",
                columns: table => new
                {
                    ServiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStationServices", x => x.ServiceId);
                });

            migrationBuilder.CreateTable(
                name: "SdeTexts",
                columns: table => new
                {
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Id = table.Column<long>(type: "INTEGER", nullable: false),
                    Lang = table.Column<string>(type: "TEXT", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTexts", x => new { x.Kind, x.Id, x.Lang });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypeDogmaAttributes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    AttributeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<double>(type: "REAL", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypeDogmaAttributes", x => new { x.TypeId, x.AttributeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypeDogmaEffects",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    EffectId = table.Column<int>(type: "INTEGER", nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypeDogmaEffects", x => new { x.TypeId, x.EffectId });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypeMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Quantity = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypeMaterials", x => new { x.TypeId, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Volume = table.Column<double>(type: "REAL", nullable: false),
                    PackagedVolume = table.Column<double>(type: "REAL", nullable: false),
                    MetaLevel = table.Column<int>(type: "INTEGER", nullable: true),
                    TechLevel = table.Column<int>(type: "INTEGER", nullable: true),
                    IsRepackable = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDynamicType = table.Column<bool>(type: "INTEGER", nullable: false),
                    Radius = table.Column<double>(type: "REAL", nullable: false),
                    VariationParentTypeId = table.Column<int>(type: "INTEGER", nullable: true),
                    SoundId = table.Column<int>(type: "INTEGER", nullable: true),
                    ShipTreeGroupId = table.Column<int>(type: "INTEGER", nullable: true),
                    Mass = table.Column<double>(type: "REAL", nullable: false),
                    Capacity = table.Column<double>(type: "REAL", nullable: false),
                    PortionSize = table.Column<int>(type: "INTEGER", nullable: false),
                    BasePrice = table.Column<double>(type: "REAL", nullable: true),
                    MarketGroupId = table.Column<int>(type: "INTEGER", nullable: true),
                    IconId = table.Column<int>(type: "INTEGER", nullable: true),
                    GraphicId = table.Column<int>(type: "INTEGER", nullable: true),
                    FactionId = table.Column<int>(type: "INTEGER", nullable: true),
                    RaceId = table.Column<int>(type: "INTEGER", nullable: true),
                    MetaGroupId = table.Column<int>(type: "INTEGER", nullable: true),
                    Published = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypes", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "ServiceRates",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", nullable: false),
                    Model = table.Column<string>(type: "TEXT", nullable: false),
                    InputPerUnit = table.Column<decimal>(type: "TEXT", precision: 18, scale: 10, nullable: false),
                    OutputPerUnit = table.Column<decimal>(type: "TEXT", precision: 18, scale: 10, nullable: false),
                    CacheReadPerUnit = table.Column<decimal>(type: "TEXT", precision: 18, scale: 10, nullable: false),
                    CacheWritePerUnit = table.Column<decimal>(type: "TEXT", precision: 18, scale: 10, nullable: false),
                    Notes = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceRates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ServiceUsage",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    InteractionId = table.Column<long>(type: "INTEGER", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", nullable: false),
                    Model = table.Column<string>(type: "TEXT", nullable: false),
                    IsLocal = table.Column<bool>(type: "INTEGER", nullable: false),
                    UnitKind = table.Column<string>(type: "TEXT", nullable: false),
                    InputUnits = table.Column<long>(type: "INTEGER", nullable: false),
                    OutputUnits = table.Column<long>(type: "INTEGER", nullable: false),
                    CacheReadUnits = table.Column<long>(type: "INTEGER", nullable: false),
                    CacheWriteUnits = table.Column<long>(type: "INTEGER", nullable: false),
                    UnitsAreEstimated = table.Column<bool>(type: "INTEGER", nullable: false),
                    DurationMs = table.Column<int>(type: "INTEGER", nullable: false),
                    Error = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceUsage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SlackWebhooks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SlackWebhooks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StandingBuyOrders",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeName = table.Column<string>(type: "TEXT", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StandingBuyOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreMails",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StoreId = table.Column<int>(type: "INTEGER", nullable: false),
                    Direction = table.Column<string>(type: "TEXT", nullable: false),
                    MailId = table.Column<int>(type: "INTEGER", nullable: false),
                    PartyId = table.Column<long>(type: "INTEGER", nullable: false),
                    PartyName = table.Column<string>(type: "TEXT", nullable: false),
                    Subject = table.Column<string>(type: "TEXT", nullable: false),
                    Body = table.Column<string>(type: "TEXT", nullable: false),
                    Command = table.Column<string>(type: "TEXT", nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", nullable: false),
                    Detail = table.Column<string>(type: "TEXT", nullable: false),
                    OrderRef = table.Column<string>(type: "TEXT", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreMails", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StorePostings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StoreId = table.Column<int>(type: "INTEGER", nullable: false),
                    PostingId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    Side = table.Column<string>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", nullable: false),
                    TrackNeed = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorePostings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Stores",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false),
                    PostingId = table.Column<int>(type: "INTEGER", nullable: false),
                    Language = table.Column<string>(type: "TEXT", nullable: false),
                    SenderPolicy = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ListenFrom = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    IsDeleted = table.Column<bool>(type: "INTEGER", nullable: false),
                    OrderLabels = table.Column<string>(type: "TEXT", nullable: false),
                    UseCustomUsage = table.Column<bool>(type: "INTEGER", nullable: false),
                    CustomUsage = table.Column<string>(type: "TEXT", nullable: false),
                    Info = table.Column<string>(type: "TEXT", nullable: false),
                    MessageHeader = table.Column<string>(type: "TEXT", nullable: false),
                    MessageHeaderColor = table.Column<string>(type: "TEXT", nullable: false),
                    MessageFooter = table.Column<string>(type: "TEXT", nullable: false),
                    MessageFooterColor = table.Column<string>(type: "TEXT", nullable: false),
                    AutoEstimateInStock = table.Column<bool>(type: "INTEGER", nullable: false),
                    AutoEstimateDays = table.Column<int>(type: "INTEGER", nullable: false),
                    LimitEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    LimitUnits = table.Column<int>(type: "INTEGER", nullable: false),
                    LimitScope = table.Column<string>(type: "TEXT", nullable: false),
                    LimitPeriod = table.Column<string>(type: "TEXT", nullable: false),
                    LimitPeriodCount = table.Column<int>(type: "INTEGER", nullable: false),
                    WebEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    WebUrl = table.Column<string>(type: "TEXT", nullable: false),
                    WebSecret = table.Column<string>(type: "TEXT", nullable: false),
                    WebTheme = table.Column<string>(type: "TEXT", nullable: false),
                    WebBuyerMaySwitch = table.Column<bool>(type: "INTEGER", nullable: false),
                    WebThemes = table.Column<string>(type: "TEXT", nullable: false),
                    WebMailUpdates = table.Column<bool>(type: "INTEGER", nullable: false),
                    WebPollMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    WebBlurb = table.Column<string>(type: "TEXT", nullable: false),
                    WebCursor = table.Column<long>(type: "INTEGER", nullable: false),
                    WebGeneration = table.Column<string>(type: "TEXT", nullable: false),
                    WebSiteVersion = table.Column<string>(type: "TEXT", nullable: false),
                    WebLastSyncAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    WebLastError = table.Column<string>(type: "TEXT", nullable: false),
                    WebCloudflareAccountId = table.Column<string>(type: "TEXT", nullable: false),
                    WebWorkerName = table.Column<string>(type: "TEXT", nullable: false),
                    WebCustomHostname = table.Column<string>(type: "TEXT", nullable: false),
                    WebEveClientId = table.Column<string>(type: "TEXT", nullable: false),
                    WebEveClientSecret = table.Column<string>(type: "TEXT", nullable: false),
                    BuyAssigneeId = table.Column<long>(type: "INTEGER", nullable: false),
                    BuyAssigneeType = table.Column<string>(type: "TEXT", nullable: false),
                    BuyAssigneeName = table.Column<string>(type: "TEXT", nullable: false),
                    BuyLocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    BuyLocationName = table.Column<string>(type: "TEXT", nullable: false),
                    BuyLocations = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Stores", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreSenders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StoreId = table.Column<int>(type: "INTEGER", nullable: false),
                    EntityId = table.Column<long>(type: "INTEGER", nullable: false),
                    EntityType = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreSenders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreWebAssets",
                columns: table => new
                {
                    StoreId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    Width = table.Column<int>(type: "INTEGER", nullable: false),
                    Height = table.Column<int>(type: "INTEGER", nullable: false),
                    Bytes = table.Column<byte[]>(type: "BLOB", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreWebAssets", x => new { x.StoreId, x.Kind });
                });

            migrationBuilder.CreateTable(
                name: "StoreWebEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StoreId = table.Column<int>(type: "INTEGER", nullable: false),
                    Seq = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    WebOrderId = table.Column<string>(type: "TEXT", nullable: false),
                    BuyerId = table.Column<long>(type: "INTEGER", nullable: false),
                    BuyerName = table.Column<string>(type: "TEXT", nullable: false),
                    Payload = table.Column<string>(type: "TEXT", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", nullable: false),
                    Detail = table.Column<string>(type: "TEXT", nullable: false),
                    OrderRef = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreWebEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreWebPushes",
                columns: table => new
                {
                    StoreId = table.Column<int>(type: "INTEGER", nullable: false),
                    OrderId = table.Column<int>(type: "INTEGER", nullable: false),
                    Hash = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreWebPushes", x => new { x.StoreId, x.OrderId });
                });

            migrationBuilder.CreateTable(
                name: "StructureFittings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    Band = table.Column<string>(type: "TEXT", nullable: false),
                    SlotIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StructureFittings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Structures",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    SolarSystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    AllianceId = table.Column<long>(type: "INTEGER", nullable: false),
                    X = table.Column<double>(type: "REAL", nullable: false),
                    Y = table.Column<double>(type: "REAL", nullable: false),
                    Z = table.Column<double>(type: "REAL", nullable: false),
                    NearestCelestialId = table.Column<long>(type: "INTEGER", nullable: false),
                    NearestCelestial = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Notes = table.Column<string>(type: "TEXT", nullable: false),
                    FacesTowardId = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedBy = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Structures", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "TrackedOrders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Units = table.Column<int>(type: "INTEGER", nullable: false),
                    Buyer = table.Column<string>(type: "TEXT", nullable: false),
                    BuyerId = table.Column<long>(type: "INTEGER", nullable: false),
                    BuyerType = table.Column<string>(type: "TEXT", nullable: false),
                    EstimatedDate = table.Column<string>(type: "TEXT", nullable: true),
                    PurchasePrice = table.Column<double>(type: "REAL", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    FulfilmentSource = table.Column<string>(type: "TEXT", nullable: false),
                    LinkedJobId = table.Column<int>(type: "INTEGER", nullable: true),
                    LinkedJobIds = table.Column<string>(type: "TEXT", nullable: false),
                    StockOnHand = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitsInBuild = table.Column<int>(type: "INTEGER", nullable: false),
                    LinkedContractId = table.Column<int>(type: "INTEGER", nullable: true),
                    LinkedContracts = table.Column<string>(type: "TEXT", nullable: false),
                    UnitsDelivered = table.Column<int>(type: "INTEGER", nullable: false),
                    UnitsContracted = table.Column<int>(type: "INTEGER", nullable: false),
                    CompletedOn = table.Column<string>(type: "TEXT", nullable: true),
                    IsPriority = table.Column<bool>(type: "INTEGER", nullable: false),
                    StoreId = table.Column<int>(type: "INTEGER", nullable: false),
                    OrderRef = table.Column<string>(type: "TEXT", nullable: false),
                    WebOrderId = table.Column<string>(type: "TEXT", nullable: false),
                    MailUpdates = table.Column<bool>(type: "INTEGER", nullable: false),
                    NotifiedState = table.Column<string>(type: "TEXT", nullable: false),
                    ContractToId = table.Column<long>(type: "INTEGER", nullable: false),
                    ContractToName = table.Column<string>(type: "TEXT", nullable: false),
                    ContractToType = table.Column<string>(type: "TEXT", nullable: false),
                    Side = table.Column<string>(type: "TEXT", nullable: false),
                    PostingId = table.Column<int>(type: "INTEGER", nullable: false),
                    ContractedPrice = table.Column<double>(type: "REAL", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrackedOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TypePriceSnapshots",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<string>(type: "TEXT", nullable: false),
                    MarketValue = table.Column<double>(type: "REAL", nullable: true),
                    BuildCost = table.Column<double>(type: "REAL", nullable: true),
                    ContractPrice = table.Column<double>(type: "REAL", nullable: true),
                    ReprocessValue = table.Column<double>(type: "REAL", nullable: true),
                    AcquisitionCost = table.Column<double>(type: "REAL", nullable: true),
                    ComputedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TypePriceSnapshots", x => new { x.TypeId, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "UniverseNames",
                columns: table => new
                {
                    EntityId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Category = table.Column<string>(type: "TEXT", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UniverseNames", x => x.EntityId);
                });

            migrationBuilder.CreateTable(
                name: "WalletBackfillState",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "INTEGER", nullable: false),
                    OwnerType = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    Division = table.Column<int>(type: "INTEGER", nullable: false),
                    Complete = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletBackfillState", x => new { x.OwnerId, x.OwnerType, x.Kind, x.Division });
                });

            migrationBuilder.CreateTable(
                name: "WorkerActivity",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    Running = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastRunUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    NextRunUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    Count = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerActivity", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "WorklistCharacterLevels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistCharacterLevels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistCorpAlts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CorporationId = table.Column<long>(type: "INTEGER", nullable: false),
                    CorporationName = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistCorpAlts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistIndyChars",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false),
                    Manufacturing = table.Column<bool>(type: "INTEGER", nullable: false),
                    Reactions = table.Column<bool>(type: "INTEGER", nullable: false),
                    Science = table.Column<bool>(type: "INTEGER", nullable: false),
                    SkillQueue = table.Column<bool>(type: "INTEGER", nullable: false),
                    PlanetaryIndustry = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludeCorpAssets = table.Column<bool>(type: "INTEGER", nullable: false),
                    IncludePersonalAssets = table.Column<bool>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistIndyChars", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistIndyScopeStations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistIndyScopeStations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistInvRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    ThresholdPercent = table.Column<double>(type: "REAL", nullable: false),
                    FillTargetPercent = table.Column<double>(type: "REAL", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Action = table.Column<string>(type: "TEXT", nullable: false),
                    IsFinalProduct = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistInvRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistItemStates",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    SnoozedUntil = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistItemStates", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "WorklistMarketAlts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    CharacterName = table.Column<string>(type: "TEXT", nullable: false),
                    Note = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistMarketAlts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistStationLevels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    LocationId = table.Column<long>(type: "INTEGER", nullable: false),
                    LocationName = table.Column<string>(type: "TEXT", nullable: false),
                    AcceptsSurplus = table.Column<bool>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistStationLevels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ZkbKillFlags",
                columns: table => new
                {
                    KillMailId = table.Column<int>(type: "INTEGER", nullable: false),
                    SeenOnZkbAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    PostedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    PostResult = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZkbKillFlags", x => x.KillMailId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgentInteractions_Conversation",
                table: "AgentInteractions",
                columns: new[] { "ConversationId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentInteractions_StartedAt",
                table: "AgentInteractions",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AgentToolCalls_Interaction",
                table: "AgentToolCalls",
                columns: new[] { "InteractionId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentToolCalls_OccurredAt",
                table: "AgentToolCalls",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmActions_AlarmId",
                table: "AlarmActions",
                column: "AlarmId");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmAlerts_Dismissed_Created",
                table: "AlarmAlerts",
                columns: new[] { "Dismissed", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AlarmEvents_Alarm_Fired",
                table: "AlarmEvents",
                columns: new[] { "AlarmId", "FiredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Alarms_Enabled",
                table: "Alarms",
                column: "Enabled");

            migrationBuilder.CreateIndex(
                name: "IX_AlarmSeenKeys_Alarm_Seen",
                table: "AlarmSeenKeys",
                columns: new[] { "AlarmId", "FirstSeenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_ChannelName_OccurredAt",
                table: "ChatMessages",
                columns: new[] { "ChannelName", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_OccurredAt",
                table: "ChatMessages",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_SourceFile_LineNumber",
                table: "ChatMessages",
                columns: new[] { "SourceFile", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClientLayoutCharacters_MonitorId",
                table: "ClientLayoutCharacters",
                column: "MonitorId");

            migrationBuilder.CreateIndex(
                name: "IX_ClientLayoutMonitors_DeviceId_ProfileId_HardwareKey",
                table: "ClientLayoutMonitors",
                columns: new[] { "DeviceId", "ProfileId", "HardwareKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CourierCargo_ContractId",
                table: "CourierCargo",
                column: "ContractId");

            migrationBuilder.CreateIndex(
                name: "IX_EmoteCodes_Image",
                table: "EmoteCodes",
                column: "ImageHash");

            migrationBuilder.CreateIndex(
                name: "IX_EsiCorpMemberSessions_Key",
                table: "EsiCorpMemberSessions",
                columns: new[] { "CorporationId", "CharacterId", "LogonDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EsiLpStoreOffers_Type",
                table: "EsiLpStoreOffers",
                column: "TypeId");

            migrationBuilder.CreateIndex(
                name: "IX_EsiStructureNames_SolarSystemId",
                table: "EsiStructureNames",
                column: "SolarSystemId");

            migrationBuilder.CreateIndex(
                name: "IX_GameLogEvents_CharacterId_Kind",
                table: "GameLogEvents",
                columns: new[] { "CharacterId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_GameLogEvents_OccurredAt",
                table: "GameLogEvents",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_GameLogEvents_SourceFile_LineNumber",
                table: "GameLogEvents",
                columns: new[] { "SourceFile", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IndyStructureServices_StructureId",
                table: "IndyStructureServices",
                column: "StructureId");

            migrationBuilder.CreateIndex(
                name: "IX_IntelLastSeen_Alliance",
                table: "IntelLastSeen",
                column: "AllianceId");

            migrationBuilder.CreateIndex(
                name: "IX_IntelLastSeen_Corporation",
                table: "IntelLastSeen",
                column: "CorporationId");

            migrationBuilder.CreateIndex(
                name: "IX_IntelLastSeen_Name",
                table: "IntelLastSeen",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_IntelLastSeen_SeenAt",
                table: "IntelLastSeen",
                column: "SeenAt");

            migrationBuilder.CreateIndex(
                name: "IX_IntelLastSeen_System",
                table: "IntelLastSeen",
                columns: new[] { "SystemId", "SeenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_IntelLastSeen_WrittenAt",
                table: "IntelLastSeen",
                column: "WrittenAt");

            migrationBuilder.CreateIndex(
                name: "IX_IntelReportCharacters_CharacterId",
                table: "IntelReportCharacters",
                column: "CharacterId");

            migrationBuilder.CreateIndex(
                name: "IX_IntelReports_ChatMessage",
                table: "IntelReports",
                column: "ChatMessageId",
                unique: true,
                filter: "\"ChatMessageId\" > 0");

            migrationBuilder.CreateIndex(
                name: "IX_IntelReports_Obsolete_Time",
                table: "IntelReports",
                columns: new[] { "Obsolete", "ReportedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_IntelReports_Reporter",
                table: "IntelReports",
                columns: new[] { "ChannelName", "ReporterName", "ReportedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_IntelReports_System_Time",
                table: "IntelReports",
                columns: new[] { "SystemId", "ReportedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_IntelReports_Time",
                table: "IntelReports",
                column: "ReportedAt");

            migrationBuilder.CreateIndex(
                name: "IX_IntelWatchEntries_Kind_Entity",
                table: "IntelWatchEntries",
                columns: new[] { "Kind", "EntityId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IrcChannels_Name",
                table: "IrcChannels",
                columns: new[] { "ServerId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IrcMessages_Conversation",
                table: "IrcMessages",
                columns: new[] { "ServerId", "Conversation", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_IrcMessages_Dedupe",
                table: "IrcMessages",
                columns: new[] { "ServerId", "DedupeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IrcMessages_Unread",
                table: "IrcMessages",
                columns: new[] { "IsRead", "IsAlert" });

            migrationBuilder.CreateIndex(
                name: "IX_JabberMessages_Conversation",
                table: "JabberMessages",
                columns: new[] { "AccountId", "Conversation", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_JabberMessages_Dedupe",
                table: "JabberMessages",
                columns: new[] { "AccountId", "DedupeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JabberMessages_Unread",
                table: "JabberMessages",
                columns: new[] { "IsRead", "IsAlert" });

            migrationBuilder.CreateIndex(
                name: "IX_JabberRooms_Room",
                table: "JabberRooms",
                columns: new[] { "AccountId", "RoomJid" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KillMailAttackers_Alliance",
                table: "KillMailAttackers",
                columns: new[] { "AllianceId", "KillMailId", "CorporationId" });

            migrationBuilder.CreateIndex(
                name: "IX_KillMailAttackers_CharacterId",
                table: "KillMailAttackers",
                columns: new[] { "CharacterId", "KillMailId" });

            migrationBuilder.CreateIndex(
                name: "IX_KillMailAttackers_Corp",
                table: "KillMailAttackers",
                columns: new[] { "CorporationId", "KillMailId", "CharacterId" });

            migrationBuilder.CreateIndex(
                name: "IX_KillMailAttackers_KillMailId",
                table: "KillMailAttackers",
                column: "KillMailId");

            migrationBuilder.CreateIndex(
                name: "IX_KillMailDetails_KillMailTime",
                table: "KillMailDetails",
                column: "KillMailTime");

            migrationBuilder.CreateIndex(
                name: "IX_KillMailDetails_SolarSystemId",
                table: "KillMailDetails",
                column: "SolarSystemId");

            migrationBuilder.CreateIndex(
                name: "IX_KillMailItems_KillMailId",
                table: "KillMailItems",
                column: "KillMailId");

            migrationBuilder.CreateIndex(
                name: "IX_LinkedCharacters_Account",
                table: "LinkedCharacters",
                columns: new[] { "Source", "AccountId" });

            migrationBuilder.CreateIndex(
                name: "IX_ManualJumpBridges_Pair",
                table: "ManualJumpBridges",
                columns: new[] { "FromSystemId", "ToSystemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MapSovereignties_Bucket",
                table: "MapSovereignties",
                column: "Bucket");

            migrationBuilder.CreateIndex(
                name: "IX_MapSovStructures_SystemId",
                table: "MapSovStructures",
                column: "SystemId");

            migrationBuilder.CreateIndex(
                name: "IX_MapSystemDailies_Day",
                table: "MapSystemDailies",
                column: "Day");

            migrationBuilder.CreateIndex(
                name: "IX_MapSystemJumps_Bucket",
                table: "MapSystemJumps",
                column: "Bucket");

            migrationBuilder.CreateIndex(
                name: "IX_MapSystemKills_Bucket",
                table: "MapSystemKills",
                column: "Bucket");

            migrationBuilder.CreateIndex(
                name: "IX_MarketRawOrders_TypeId",
                table: "MarketRawOrders",
                columns: new[] { "ConfigId", "TypeId", "IsBuyOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_MumbleDirectMessages_Peer",
                table: "MumbleDirectMessages",
                columns: new[] { "ServerId", "PeerKey", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_OrderLabels_Label",
                table: "OrderLabels",
                column: "Label");

            migrationBuilder.CreateIndex(
                name: "IX_SaleLabels_Label",
                table: "SaleLabels",
                column: "Label");

            migrationBuilder.CreateIndex(
                name: "IX_SavedFits_ShipTypeId",
                table: "SavedFits",
                column: "ShipTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_SdeAgents_Location",
                table: "SdeAgents",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_SdeCelestials_System",
                table: "SdeCelestials",
                column: "SolarSystemId");

            migrationBuilder.CreateIndex(
                name: "IX_ServiceRates_Key",
                table: "ServiceRates",
                columns: new[] { "Kind", "Provider", "Model" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ServiceUsage_Kind_OccurredAt",
                table: "ServiceUsage",
                columns: new[] { "Kind", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ServiceUsage_OccurredAt",
                table: "ServiceUsage",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_StandingBuyOrders_TypeId_LocationId",
                table: "StandingBuyOrders",
                columns: new[] { "TypeId", "LocationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StoreMails_In",
                table: "StoreMails",
                columns: new[] { "StoreId", "MailId", "Direction" });

            migrationBuilder.CreateIndex(
                name: "IX_StoreMails_Store_At",
                table: "StoreMails",
                columns: new[] { "StoreId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_StorePostings_StoreId",
                table: "StorePostings",
                column: "StoreId");

            migrationBuilder.CreateIndex(
                name: "IX_StoreWebEvents_Store_Seq",
                table: "StoreWebEvents",
                columns: new[] { "StoreId", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_StructureFittings_Slot",
                table: "StructureFittings",
                columns: new[] { "StructureId", "Band", "SlotIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorklistCharacterLevels_Group_Location_Character",
                table: "WorklistCharacterLevels",
                columns: new[] { "GroupId", "LocationId", "CharacterId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorklistCorpAlts_CorporationId",
                table: "WorklistCorpAlts",
                column: "CorporationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorklistIndyChars_CharacterId",
                table: "WorklistIndyChars",
                column: "CharacterId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorklistIndyScopeStations_LocationId",
                table: "WorklistIndyScopeStations",
                column: "LocationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorklistMarketAlts_LocationId",
                table: "WorklistMarketAlts",
                column: "LocationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorklistStationLevels_GroupId_LocationId",
                table: "WorklistStationLevels",
                columns: new[] { "GroupId", "LocationId" },
                unique: true);

            BaselineTables.Create(migrationBuilder, postgres: false);
        }
    }
}
