using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EveConsole.Data.Migrations.Postgres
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
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    UnitCost = table.Column<double>(type: "double precision", nullable: false),
                    Units = table.Column<long>(type: "bigint", nullable: false),
                    TotalCost = table.Column<double>(type: "double precision", nullable: false),
                    Purchases = table.Column<int>(type: "integer", nullable: false),
                    Days = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AcquisitionCosts", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "AgentInteractions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ConversationId = table.Column<string>(type: "text", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DurationMs = table.Column<int>(type: "integer", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    RoundTrips = table.Column<int>(type: "integer", nullable: false),
                    ToolCallCount = table.Column<int>(type: "integer", nullable: false),
                    QueryCount = table.Column<int>(type: "integer", nullable: false),
                    ToolsUsed = table.Column<string>(type: "text", nullable: false),
                    StopReason = table.Column<string>(type: "text", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: false),
                    UserChars = table.Column<int>(type: "integer", nullable: false),
                    ResponseChars = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentInteractions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AgentToolCalls",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    InteractionId = table.Column<long>(type: "bigint", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ToolName = table.Column<string>(type: "text", nullable: false),
                    DurationMs = table.Column<int>(type: "integer", nullable: false),
                    InputJson = table.Column<string>(type: "text", nullable: false),
                    ResultChars = table.Column<int>(type: "integer", nullable: false),
                    RowCount = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentToolCalls", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmActions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AlarmId = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    ConfigJson = table.Column<string>(type: "text", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmActions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmAlerts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AlarmId = table.Column<long>(type: "bigint", nullable: false),
                    AlarmEventId = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: true),
                    Dismissed = table.Column<bool>(type: "boolean", nullable: false),
                    DismissedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmAlerts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AlarmId = table.Column<long>(type: "bigint", nullable: false),
                    FiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Summary = table.Column<string>(type: "text", nullable: false),
                    DetailJson = table.Column<string>(type: "text", nullable: true),
                    MatchCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Alarms",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    ConditionType = table.Column<string>(type: "text", nullable: false),
                    ConditionJson = table.Column<string>(type: "text", nullable: false),
                    Repeat = table.Column<int>(type: "integer", nullable: false),
                    PollSeconds = table.Column<int>(type: "integer", nullable: false),
                    CooldownSeconds = table.Column<int>(type: "integer", nullable: false),
                    ActiveFrom = table.Column<string>(type: "text", nullable: true),
                    ActiveThru = table.Column<string>(type: "text", nullable: true),
                    Primed = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastFiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FireCount = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Alarms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AlarmSeenKeys",
                columns: table => new
                {
                    AlarmId = table.Column<long>(type: "bigint", nullable: false),
                    MatchKey = table.Column<string>(type: "text", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmSeenKeys", x => new { x.AlarmId, x.MatchKey });
                });

            migrationBuilder.CreateTable(
                name: "AlarmSnoozes",
                columns: table => new
                {
                    AlarmId = table.Column<long>(type: "bigint", nullable: false),
                    ScopeKey = table.Column<string>(type: "text", nullable: false),
                    Episode = table.Column<string>(type: "text", nullable: false),
                    Until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlarmSnoozes", x => new { x.AlarmId, x.ScopeKey });
                });

            migrationBuilder.CreateTable(
                name: "AlertSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    SkillQueueEmpty = table.Column<bool>(type: "boolean", nullable: false),
                    SkillQueuePaused = table.Column<bool>(type: "boolean", nullable: false),
                    SkillQueueEmptyInDays = table.Column<bool>(type: "boolean", nullable: false),
                    SkillQueueEmptyDays = table.Column<int>(type: "integer", nullable: false),
                    AssetSafety = table.Column<bool>(type: "boolean", nullable: false),
                    InactiveStandingProjects = table.Column<bool>(type: "boolean", nullable: false),
                    StandingBuyOrdersAttention = table.Column<bool>(type: "boolean", nullable: false),
                    UnriggedIndustryJobs = table.Column<bool>(type: "boolean", nullable: false),
                    IndustryJobsReady = table.Column<bool>(type: "boolean", nullable: false),
                    OutstandingContracts = table.Column<bool>(type: "boolean", nullable: false),
                    ExpiringContracts = table.Column<bool>(type: "boolean", nullable: false),
                    PiExtractors = table.Column<bool>(type: "boolean", nullable: false),
                    PiStorage = table.Column<bool>(type: "boolean", nullable: false),
                    PiInputs = table.Column<bool>(type: "boolean", nullable: false),
                    PiFreeSlots = table.Column<bool>(type: "boolean", nullable: false),
                    PiStaleData = table.Column<bool>(type: "boolean", nullable: false),
                    UnreadMail = table.Column<bool>(type: "boolean", nullable: false),
                    StructureFuel = table.Column<bool>(type: "boolean", nullable: false),
                    StructureFuelDays = table.Column<int>(type: "integer", nullable: false),
                    StructureAttacked = table.Column<bool>(type: "boolean", nullable: false),
                    StructureFitMissing = table.Column<bool>(type: "boolean", nullable: false),
                    StructureFitWrong = table.Column<bool>(type: "boolean", nullable: false),
                    StructureAmmoLow = table.Column<bool>(type: "boolean", nullable: false),
                    StructureAmmoPct = table.Column<int>(type: "integer", nullable: false),
                    StructureFightersLow = table.Column<bool>(type: "boolean", nullable: false),
                    StructureFightersPct = table.Column<int>(type: "integer", nullable: false),
                    DenAnarchy = table.Column<bool>(type: "boolean", nullable: false),
                    DenAnarchyLevel = table.Column<int>(type: "integer", nullable: false),
                    DenAttacked = table.Column<bool>(type: "boolean", nullable: false),
                    DenNewMto = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AlertSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ApiTimerSettings",
                columns: table => new
                {
                    Key = table.Column<string>(type: "text", nullable: false),
                    IntervalSeconds = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiTimerSettings", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "AppErrorLog",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false),
                    Context = table.Column<string>(type: "text", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    InnerMessage = table.Column<string>(type: "text", nullable: true),
                    HostName = table.Column<string>(type: "text", nullable: false),
                    Headless = table.Column<bool>(type: "boolean", nullable: false),
                    Severity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppErrorLog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppPreferences",
                columns: table => new
                {
                    Key = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppPreferences", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "AssetSnapshots",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    AsOf = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PolledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AppliedKey = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssetSnapshots", x => new { x.OwnerId, x.OwnerType, x.Kind });
                });

            migrationBuilder.CreateTable(
                name: "BackgroundWorkerStatus",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<string>(type: "text", nullable: false),
                    HostName = table.Column<string>(type: "text", nullable: false),
                    ProcessId = table.Column<int>(type: "integer", nullable: false),
                    Headless = table.Column<bool>(type: "boolean", nullable: false),
                    LeaseTakenUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HeartbeatUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BackgroundWorkerStatus", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BuildCosts",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    TypeName = table.Column<string>(type: "text", nullable: false),
                    TotalCost = table.Column<decimal>(type: "numeric", nullable: false),
                    MaterialCost = table.Column<decimal>(type: "numeric", nullable: false),
                    JobCost = table.Column<decimal>(type: "numeric", nullable: false),
                    BuildSeconds = table.Column<double>(type: "double precision", nullable: false),
                    Bought = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BuildCosts", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "CharacterAffiliations",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    AllianceId = table.Column<long>(type: "bigint", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterAffiliations", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "CharacterRoutes",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    DestinationSystemId = table.Column<int>(type: "integer", nullable: false),
                    SystemIds = table.Column<string>(type: "text", nullable: false),
                    AtIndex = table.Column<int>(type: "integer", nullable: false),
                    SetAt = table.Column<string>(type: "text", nullable: false),
                    ClearedAt = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterRoutes", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "Characters",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    AllianceId = table.Column<int>(type: "integer", nullable: true),
                    SecurityStatus = table.Column<float>(type: "real", nullable: false),
                    TotalSp = table.Column<long>(type: "bigint", nullable: false),
                    UnallocatedSp = table.Column<int>(type: "integer", nullable: false),
                    RefreshToken = table.Column<string>(type: "text", nullable: false),
                    GrantedScopes = table.Column<string>(type: "text", nullable: false),
                    AccessTokenExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastUpdated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TokenError = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Characters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CharacterStatuses",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Online = table.Column<bool>(type: "boolean", nullable: false),
                    LastLogin = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastLogout = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LoginCount = table.Column<int>(type: "integer", nullable: true),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: true),
                    StationId = table.Column<long>(type: "bigint", nullable: true),
                    StructureId = table.Column<long>(type: "bigint", nullable: true),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    ShipItemId = table.Column<long>(type: "bigint", nullable: true),
                    ShipName = table.Column<string>(type: "text", nullable: true),
                    OnlineCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LocationCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ShipCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UndockedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UndockedFromId = table.Column<long>(type: "bigint", nullable: true),
                    UndockedSystemId = table.Column<int>(type: "integer", nullable: true),
                    UndockedShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    UndockedShipItemId = table.Column<long>(type: "bigint", nullable: true),
                    UndockedShipName = table.Column<string>(type: "text", nullable: true),
                    SystemChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PreviousSystemId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CharacterStatuses", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "ChatAvatarOwners",
                columns: table => new
                {
                    Service = table.Column<string>(type: "text", nullable: false),
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    Person = table.Column<string>(type: "text", nullable: false),
                    Hash = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatAvatarOwners", x => new { x.Service, x.ServerId, x.Person });
                });

            migrationBuilder.CreateTable(
                name: "ChatAvatars",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatAvatars", x => x.Hash);
                });

            migrationBuilder.CreateTable(
                name: "ChatLogFiles",
                columns: table => new
                {
                    Path = table.Column<string>(type: "text", nullable: false),
                    ChannelName = table.Column<string>(type: "text", nullable: false),
                    ChannelId = table.Column<string>(type: "text", nullable: true),
                    ListenerCharacterId = table.Column<long>(type: "bigint", nullable: true),
                    ListenerName = table.Column<string>(type: "text", nullable: true),
                    LastOffset = table.Column<long>(type: "bigint", nullable: false),
                    LastLineNumber = table.Column<long>(type: "bigint", nullable: false),
                    LastFileLength = table.Column<long>(type: "bigint", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastParsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatLogFiles", x => x.Path);
                });

            migrationBuilder.CreateTable(
                name: "ChatMessages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OccurredAt = table.Column<string>(type: "text", nullable: false),
                    ChannelName = table.Column<string>(type: "text", nullable: false),
                    ChannelId = table.Column<string>(type: "text", nullable: true),
                    ListenerCharacterId = table.Column<long>(type: "bigint", nullable: true),
                    ListenerName = table.Column<string>(type: "text", nullable: true),
                    SenderName = table.Column<string>(type: "text", nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    IsSystemMessage = table.Column<bool>(type: "boolean", nullable: false),
                    SystemName = table.Column<string>(type: "text", nullable: true),
                    SourceFile = table.Column<string>(type: "text", nullable: false),
                    LineNumber = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutCharacters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MonitorId = table.Column<int>(type: "integer", nullable: false),
                    AreaId = table.Column<string>(type: "text", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutCharacters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutDevices",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    PlacementOn = table.Column<bool>(type: "boolean", nullable: false),
                    Applied = table.Column<string>(type: "text", nullable: false),
                    SeenCharacters = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutDevices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutMonitors",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<string>(type: "text", nullable: false),
                    ProfileId = table.Column<int>(type: "integer", nullable: false),
                    HardwareKey = table.Column<string>(type: "text", nullable: false),
                    LayoutId = table.Column<int>(type: "integer", nullable: true),
                    FullMonitor = table.Column<bool>(type: "boolean", nullable: false),
                    PanelStart = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutMonitors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayoutProfiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DeviceId = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayoutProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClientLayouts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Definition = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientLayouts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Connectors",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Url = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Key = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false),
                    Capabilities = table.Column<string>(type: "text", nullable: false),
                    Offers = table.Column<string>(type: "text", nullable: false),
                    Corporations = table.Column<string>(type: "text", nullable: false),
                    Alliances = table.Column<string>(type: "text", nullable: false),
                    Functions = table.Column<string>(type: "text", nullable: false),
                    FunctionsChosen = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Connectors", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ContractBpcPrices",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Me = table.Column<int>(type: "integer", nullable: false),
                    BestPerRun = table.Column<decimal>(type: "numeric", nullable: true),
                    Avg30PerRun = table.Column<decimal>(type: "numeric", nullable: true),
                    LastPerRun = table.Column<decimal>(type: "numeric", nullable: true),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ActiveCount = table.Column<int>(type: "integer", nullable: false),
                    SampleDays = table.Column<int>(type: "integer", nullable: false),
                    ContractCount30 = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractBpcPrices", x => new { x.TypeId, x.Me });
                });

            migrationBuilder.CreateTable(
                name: "ContractPrices",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    BestPrice = table.Column<decimal>(type: "numeric", nullable: true),
                    Avg30Best = table.Column<decimal>(type: "numeric", nullable: true),
                    ActiveCount = table.Column<int>(type: "integer", nullable: false),
                    SampleDays = table.Column<int>(type: "integer", nullable: false),
                    ContractCount30 = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContractPrices", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "Corporations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Ticker = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AuthCharacterId = table.Column<long>(type: "bigint", nullable: false),
                    RefreshToken = table.Column<string>(type: "text", nullable: false),
                    GrantedScopes = table.Column<string>(type: "text", nullable: false),
                    AccessTokenExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastUpdated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsPersonal = table.Column<bool>(type: "boolean", nullable: false),
                    StructureAlerts = table.Column<bool>(type: "boolean", nullable: false),
                    TokenError = table.Column<string>(type: "text", nullable: false),
                    DeniedEndpoints = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Corporations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CorpStandingProjects",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectType = table.Column<string>(type: "text", nullable: false),
                    ItemTypeId = table.Column<int>(type: "integer", nullable: true),
                    ItemTypeName = table.Column<string>(type: "text", nullable: false),
                    StationId = table.Column<long>(type: "bigint", nullable: true),
                    StationName = table.Column<string>(type: "text", nullable: false),
                    ScopeType = table.Column<string>(type: "text", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: true),
                    SolarSystemName = table.Column<string>(type: "text", nullable: false),
                    ScopeEntityId = table.Column<int>(type: "integer", nullable: true),
                    ScopeEntityName = table.Column<string>(type: "text", nullable: false),
                    MinAdm = table.Column<double>(type: "double precision", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorpStandingProjects", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CorpStructureFits",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    StructureTypeId = table.Column<int>(type: "integer", nullable: false),
                    FitSource = table.Column<string>(type: "text", nullable: false),
                    FitId = table.Column<long>(type: "bigint", nullable: false),
                    FitOwnerId = table.Column<long>(type: "bigint", nullable: false),
                    FitName = table.Column<string>(type: "text", nullable: false),
                    Items = table.Column<string>(type: "text", nullable: false),
                    ItemsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorpStructureFits", x => new { x.CorporationId, x.StructureTypeId });
                });

            migrationBuilder.CreateTable(
                name: "CorpTop10Excludes",
                columns: table => new
                {
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    EntityType = table.Column<string>(type: "text", nullable: false),
                    EntityName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CorpTop10Excludes", x => new { x.EntityId, x.EntityType });
                });

            migrationBuilder.CreateTable(
                name: "CourierCargo",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ContractId = table.Column<int>(type: "integer", nullable: false),
                    FromId = table.Column<long>(type: "bigint", nullable: false),
                    ToId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourierCargo", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DiscordWebhooks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Url = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiscordWebhooks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DismissedAlerts",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    NotificationId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DismissedAlerts", x => new { x.CharacterId, x.NotificationId });
                });

            migrationBuilder.CreateTable(
                name: "EmoteCodes",
                columns: table => new
                {
                    PackId = table.Column<int>(type: "integer", nullable: false),
                    Code = table.Column<string>(type: "text", nullable: false),
                    ImageHash = table.Column<string>(type: "text", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmoteCodes", x => new { x.PackId, x.Code });
                });

            migrationBuilder.CreateTable(
                name: "EmoteImages",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "text", nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    Animated = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmoteImages", x => x.Hash);
                });

            migrationBuilder.CreateTable(
                name: "EmotePacks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Author = table.Column<string>(type: "text", nullable: false),
                    IconCode = table.Column<string>(type: "text", nullable: false),
                    AddedAt = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmotePacks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiAdjustedPrices",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    AdjustedPrice = table.Column<double>(type: "double precision", nullable: false),
                    AveragePrice = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiAdjustedPrices", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "EsiAgentResearch",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    AgentId = table.Column<int>(type: "integer", nullable: false),
                    SkillTypeId = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PointsPerDay = table.Column<float>(type: "real", nullable: false),
                    RemainderPoints = table.Column<float>(type: "real", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiAgentResearch", x => new { x.CharacterId, x.AgentId });
                });

            migrationBuilder.CreateTable(
                name: "EsiAssets",
                columns: table => new
                {
                    ItemId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationType = table.Column<string>(type: "text", nullable: false),
                    LocationFlag = table.Column<string>(type: "text", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    IsSingleton = table.Column<bool>(type: "boolean", nullable: false),
                    IsBlueprintCopy = table.Column<bool>(type: "boolean", nullable: true),
                    RootLocationId = table.Column<long>(type: "bigint", nullable: false),
                    RootLocationType = table.Column<string>(type: "text", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: true),
                    RegionId = table.Column<int>(type: "integer", nullable: true),
                    Pending = table.Column<string>(type: "text", nullable: true),
                    PendingFrom = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiAssets", x => new { x.OwnerId, x.OwnerType, x.ItemId });
                });

            migrationBuilder.CreateTable(
                name: "EsiBlueprints",
                columns: table => new
                {
                    ItemId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationFlag = table.Column<string>(type: "text", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    TimeEfficiency = table.Column<int>(type: "integer", nullable: false),
                    MaterialEfficiency = table.Column<int>(type: "integer", nullable: false),
                    Runs = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiBlueprints", x => new { x.OwnerId, x.OwnerType, x.ItemId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCallRecords",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    Endpoint = table.Column<string>(type: "text", nullable: false),
                    LastCalledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastStatusCode = table.Column<int>(type: "integer", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ETag = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCallRecords", x => new { x.OwnerId, x.OwnerType, x.Endpoint });
                });

            migrationBuilder.CreateTable(
                name: "EsiCharacterAttributes",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Charisma = table.Column<int>(type: "integer", nullable: false),
                    Intelligence = table.Column<int>(type: "integer", nullable: false),
                    Memory = table.Column<int>(type: "integer", nullable: false),
                    Perception = table.Column<int>(type: "integer", nullable: false),
                    Willpower = table.Column<int>(type: "integer", nullable: false),
                    BonusRemaps = table.Column<int>(type: "integer", nullable: false),
                    LastRemapDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AccruingRemapCooldownDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCharacterAttributes", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "EsiCharacterFatigues",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    LastJumpDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    JumpFatigueExpireDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastUpdateDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCharacterFatigues", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "EsiCloneStates",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    HomeLocationId = table.Column<long>(type: "bigint", nullable: true),
                    HomeLocationType = table.Column<string>(type: "text", nullable: true),
                    LastCloneJumpDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastStationChangeDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCloneStates", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "EsiContacts",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    ContactId = table.Column<long>(type: "bigint", nullable: false),
                    ContactType = table.Column<string>(type: "text", nullable: false),
                    Standing = table.Column<float>(type: "real", nullable: false),
                    IsWatched = table.Column<bool>(type: "boolean", nullable: false),
                    IsBlocked = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiContacts", x => new { x.OwnerId, x.OwnerType, x.ContactId });
                });

            migrationBuilder.CreateTable(
                name: "EsiContractItems",
                columns: table => new
                {
                    ContractId = table.Column<int>(type: "integer", nullable: false),
                    RecordId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    IsIncluded = table.Column<bool>(type: "boolean", nullable: false),
                    IsSingleton = table.Column<bool>(type: "boolean", nullable: false),
                    RawQuantity = table.Column<int>(type: "integer", nullable: true),
                    IsBlueprintCopy = table.Column<bool>(type: "boolean", nullable: true),
                    MaterialEfficiency = table.Column<int>(type: "integer", nullable: true),
                    TimeEfficiency = table.Column<int>(type: "integer", nullable: true),
                    Runs = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiContractItems", x => new { x.ContractId, x.RecordId });
                });

            migrationBuilder.CreateTable(
                name: "EsiContracts",
                columns: table => new
                {
                    ContractId = table.Column<int>(type: "integer", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    IssuerId = table.Column<long>(type: "bigint", nullable: false),
                    IssuerCorporationId = table.Column<int>(type: "integer", nullable: false),
                    AssigneeId = table.Column<long>(type: "bigint", nullable: true),
                    AcceptorId = table.Column<long>(type: "bigint", nullable: true),
                    StartLocationId = table.Column<long>(type: "bigint", nullable: true),
                    EndLocationId = table.Column<long>(type: "bigint", nullable: true),
                    Type = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: true),
                    ForCorporation = table.Column<bool>(type: "boolean", nullable: false),
                    Availability = table.Column<string>(type: "text", nullable: false),
                    DateIssued = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DateExpired = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DateAccepted = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DateCompleted = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DaysToComplete = table.Column<int>(type: "integer", nullable: false),
                    Price = table.Column<decimal>(type: "numeric", nullable: false),
                    Reward = table.Column<decimal>(type: "numeric", nullable: false),
                    Collateral = table.Column<decimal>(type: "numeric", nullable: false),
                    Buyout = table.Column<decimal>(type: "numeric", nullable: false),
                    Volume = table.Column<decimal>(type: "numeric", nullable: false),
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    ItemsPulled = table.Column<bool>(type: "boolean", nullable: false),
                    ItemsStatus = table.Column<int>(type: "integer", nullable: false),
                    StatusChangedAfter = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiContracts", x => new { x.OwnerId, x.OwnerType, x.ContractId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpDivisions",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    Division = table.Column<int>(type: "integer", nullable: false),
                    DivisionType = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpDivisions", x => new { x.CorporationId, x.Division, x.DivisionType });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpFacilities",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    FacilityId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    RegionId = table.Column<int>(type: "integer", nullable: true),
                    TaxRate = table.Column<float>(type: "real", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpFacilities", x => new { x.CorporationId, x.FacilityId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpFuelBays",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    BaselineQuantity = table.Column<long>(type: "bigint", nullable: false),
                    BaselineAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpFuelBays", x => new { x.CorporationId, x.LocationId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMedals",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    MedalId = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    CreatorId = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMedals", x => new { x.CorporationId, x.MedalId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMemberRoles",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    RoleType = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMemberRoles", x => new { x.CorporationId, x.CharacterId, x.Role, x.RoleType });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMembers",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMembers", x => new { x.CorporationId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMemberSessions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    LogonDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LogoffDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LocationId = table.Column<long>(type: "bigint", nullable: true),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMemberSessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMemberTracking",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    StartDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LogonDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LogoffDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LocationId = table.Column<long>(type: "bigint", nullable: true),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    BaseId = table.Column<long>(type: "bigint", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMemberTracking", x => new { x.CorporationId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMiningExtractions",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    MoonId = table.Column<long>(type: "bigint", nullable: false),
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    ExtractionStartTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ChunkArrivalTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NaturalDecayTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMiningExtractions", x => new { x.CorporationId, x.MoonId, x.StructureId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMiningLedgerDays",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    ObserverId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    RecordedCorporationId = table.Column<long>(type: "bigint", nullable: false),
                    LastUpdated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMiningLedgerDays", x => new { x.CorporationId, x.ObserverId, x.LastUpdated, x.CharacterId, x.RecordedCorporationId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpMiningObservers",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    ObserverId = table.Column<long>(type: "bigint", nullable: false),
                    ObserverType = table.Column<string>(type: "text", nullable: false),
                    LastUpdated = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpMiningObservers", x => new { x.CorporationId, x.ObserverId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpProjectContributors",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Contributed = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpProjectContributors", x => new { x.CorporationId, x.ProjectId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpProjects",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    ProjectId = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    LastModified = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ProgressCurrent = table.Column<long>(type: "bigint", nullable: false),
                    ProgressDesired = table.Column<long>(type: "bigint", nullable: false),
                    RewardInitial = table.Column<double>(type: "double precision", nullable: false),
                    RewardRemaining = table.Column<double>(type: "double precision", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Career = table.Column<string>(type: "text", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RewardPerContrib = table.Column<double>(type: "double precision", nullable: false),
                    CreatorId = table.Column<long>(type: "bigint", nullable: true),
                    CreatorName = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsStatic = table.Column<bool>(type: "boolean", nullable: false),
                    DetailUnavailable = table.Column<bool>(type: "boolean", nullable: false),
                    ContributorsPending = table.Column<bool>(type: "boolean", nullable: false),
                    ConfigType = table.Column<string>(type: "text", nullable: true),
                    ConfigurationJson = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpProjects", x => new { x.CorporationId, x.ProjectId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpSkyhookReagents",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    SkyhookId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    SecuredStock = table.Column<long>(type: "bigint", nullable: false),
                    UnsecuredStock = table.Column<long>(type: "bigint", nullable: false),
                    LastCycle = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpSkyhookReagents", x => new { x.CorporationId, x.SkyhookId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpSkyhooks",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    SkyhookId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    EffectiveWorkforce = table.Column<long>(type: "bigint", nullable: true),
                    ReinforcedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TheftStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    TheftEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PulledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpSkyhooks", x => new { x.CorporationId, x.SkyhookId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStarbaseDetails",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    StarbaseId = table.Column<long>(type: "bigint", nullable: false),
                    AllowAllianceMembers = table.Column<bool>(type: "boolean", nullable: false),
                    AllowCorporationMembers = table.Column<bool>(type: "boolean", nullable: false),
                    Anchor = table.Column<string>(type: "text", nullable: false),
                    Unanchor = table.Column<string>(type: "text", nullable: false),
                    Online = table.Column<string>(type: "text", nullable: false),
                    Offline = table.Column<string>(type: "text", nullable: false),
                    FuelBayTake = table.Column<string>(type: "text", nullable: false),
                    FuelBayView = table.Column<string>(type: "text", nullable: false),
                    AttackIfAtWar = table.Column<bool>(type: "boolean", nullable: false),
                    AttackIfSecurityDropping = table.Column<bool>(type: "boolean", nullable: false),
                    AttackSecurityThreshold = table.Column<double>(type: "double precision", nullable: true),
                    AttackStandingThreshold = table.Column<double>(type: "double precision", nullable: true),
                    UseAllianceStandings = table.Column<bool>(type: "boolean", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStarbaseDetails", x => new { x.CorporationId, x.StarbaseId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStarbases",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    StarbaseId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    MoonId = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    UnanchorAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReinforcedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    OnlinedSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStarbases", x => new { x.CorporationId, x.StarbaseId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStructures",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    ProfileId = table.Column<int>(type: "integer", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false),
                    StateTimerStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    StateTimerEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UnanchorsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FuelExpires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextReinforceApply = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextReinforceHour = table.Column<int>(type: "integer", nullable: true),
                    ReinforceHour = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStructures", x => new { x.CorporationId, x.StructureId });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpStructureServices",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpStructureServices", x => new { x.CorporationId, x.StructureId, x.Name });
                });

            migrationBuilder.CreateTable(
                name: "EsiCorpTitles",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    TitleId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiCorpTitles", x => new { x.CorporationId, x.TitleId });
                });

            migrationBuilder.CreateTable(
                name: "EsiFittingItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FittingId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Flag = table.Column<string>(type: "text", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiFittingItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiFittings",
                columns: table => new
                {
                    FittingId = table.Column<int>(type: "integer", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiFittings", x => new { x.CharacterId, x.FittingId });
                });

            migrationBuilder.CreateTable(
                name: "EsiImplants",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiImplants", x => new { x.CharacterId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiIndustryJobs",
                columns: table => new
                {
                    JobId = table.Column<int>(type: "integer", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    InstallerId = table.Column<long>(type: "bigint", nullable: false),
                    FacilityId = table.Column<long>(type: "bigint", nullable: false),
                    StationId = table.Column<long>(type: "bigint", nullable: false),
                    ActivityId = table.Column<int>(type: "integer", nullable: false),
                    BlueprintId = table.Column<long>(type: "bigint", nullable: false),
                    BlueprintTypeId = table.Column<int>(type: "integer", nullable: false),
                    BlueprintLocationId = table.Column<long>(type: "bigint", nullable: false),
                    OutputLocationId = table.Column<long>(type: "bigint", nullable: false),
                    Runs = table.Column<int>(type: "integer", nullable: false),
                    Cost = table.Column<decimal>(type: "numeric", nullable: false),
                    LicensedRuns = table.Column<int>(type: "integer", nullable: true),
                    Probability = table.Column<float>(type: "real", nullable: true),
                    ProductTypeId = table.Column<int>(type: "integer", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Duration = table.Column<int>(type: "integer", nullable: false),
                    StartDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PauseDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedCharacterId = table.Column<long>(type: "bigint", nullable: true),
                    SuccessfulRuns = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiIndustryJobs", x => new { x.OwnerId, x.OwnerType, x.JobId });
                });

            migrationBuilder.CreateTable(
                name: "EsiJumpCloneImplants",
                columns: table => new
                {
                    JumpCloneId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiJumpCloneImplants", x => new { x.JumpCloneId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiJumpClones",
                columns: table => new
                {
                    JumpCloneId = table.Column<int>(type: "integer", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationType = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiJumpClones", x => x.JumpCloneId);
                });

            migrationBuilder.CreateTable(
                name: "EsiKillMailRefs",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    KillMailId = table.Column<int>(type: "integer", nullable: false),
                    KillMailHash = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiKillMailRefs", x => new { x.OwnerId, x.OwnerType, x.KillMailId });
                });

            migrationBuilder.CreateTable(
                name: "EsiLoyaltyPoints",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    Points = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLoyaltyPoints", x => new { x.CharacterId, x.CorporationId });
                });

            migrationBuilder.CreateTable(
                name: "EsiLpStoreCorps",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    HasStore = table.Column<bool>(type: "boolean", nullable: false),
                    OfferCount = table.Column<int>(type: "integer", nullable: false),
                    LastCheckedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLpStoreCorps", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "EsiLpStoreOfferItems",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    OfferId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLpStoreOfferItems", x => new { x.CorporationId, x.OfferId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiLpStoreOffers",
                columns: table => new
                {
                    OfferId = table.Column<int>(type: "integer", nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    LpCost = table.Column<int>(type: "integer", nullable: false),
                    IskCost = table.Column<long>(type: "bigint", nullable: false),
                    AkCost = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiLpStoreOffers", x => new { x.CorporationId, x.OfferId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMailBodies",
                columns: table => new
                {
                    MailId = table.Column<int>(type: "integer", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailBodies", x => x.MailId);
                });

            migrationBuilder.CreateTable(
                name: "EsiMailHeaders",
                columns: table => new
                {
                    MailId = table.Column<int>(type: "integer", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    FromId = table.Column<long>(type: "bigint", nullable: false),
                    FromName = table.Column<string>(type: "text", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    Labels = table.Column<string>(type: "text", nullable: false),
                    BodyFetched = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailHeaders", x => new { x.MailId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMailLabels",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    LabelId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Color = table.Column<string>(type: "text", nullable: false),
                    UnreadCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailLabels", x => new { x.CharacterId, x.LabelId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMailRecipients",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MailId = table.Column<int>(type: "integer", nullable: false),
                    RecipientId = table.Column<long>(type: "bigint", nullable: false),
                    RecipientType = table.Column<string>(type: "text", nullable: false),
                    RecipientName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMailRecipients", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiMarketOrders",
                columns: table => new
                {
                    OrderId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    IsHistory = table.Column<bool>(type: "boolean", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    VolumeTotal = table.Column<int>(type: "integer", nullable: false),
                    VolumeRemain = table.Column<int>(type: "integer", nullable: false),
                    MinVolume = table.Column<int>(type: "integer", nullable: false),
                    Price = table.Column<decimal>(type: "numeric", nullable: false),
                    IsBuyOrder = table.Column<bool>(type: "boolean", nullable: false),
                    Duration = table.Column<int>(type: "integer", nullable: false),
                    Issued = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Range = table.Column<string>(type: "text", nullable: false),
                    Escrow = table.Column<decimal>(type: "numeric", nullable: true),
                    IsCorporation = table.Column<bool>(type: "boolean", nullable: true),
                    RegionId = table.Column<int>(type: "integer", nullable: true),
                    State = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMarketOrders", x => new { x.OwnerId, x.OwnerType, x.OrderId, x.IsHistory });
                });

            migrationBuilder.CreateTable(
                name: "EsiMedals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    MedalId = table.Column<int>(type: "integer", nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    IssuerId = table.Column<long>(type: "bigint", nullable: false),
                    Date = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMedals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EsiMercenaryDens",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    DenId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    SkyhookId = table.Column<long>(type: "bigint", nullable: false),
                    SkyhookCorporationId = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Infomorphs = table.Column<long>(type: "bigint", nullable: false),
                    DevelopmentAmount = table.Column<long>(type: "bigint", nullable: false),
                    DevelopmentLevel = table.Column<int>(type: "integer", nullable: false),
                    AnarchyAmount = table.Column<long>(type: "bigint", nullable: false),
                    AnarchyLevel = table.Column<int>(type: "integer", nullable: false),
                    ReinforcedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PulledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PrevInfomorphs = table.Column<long>(type: "bigint", nullable: true),
                    PrevPulledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMercenaryDens", x => new { x.CharacterId, x.DenId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMercenaryOperations",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    OperationId = table.Column<string>(type: "text", nullable: false),
                    DenId = table.Column<long>(type: "bigint", nullable: false),
                    DungeonTypeId = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Expires = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMercenaryOperations", x => new { x.CharacterId, x.OperationId });
                });

            migrationBuilder.CreateTable(
                name: "EsiMining",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Date = table.Column<string>(type: "text", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiMining", x => new { x.CharacterId, x.Date, x.SolarSystemId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiNotifications",
                columns: table => new
                {
                    NotificationId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Type = table.Column<string>(type: "text", nullable: false),
                    SenderId = table.Column<long>(type: "bigint", nullable: false),
                    SenderType = table.Column<string>(type: "text", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiNotifications", x => new { x.CharacterId, x.NotificationId });
                });

            migrationBuilder.CreateTable(
                name: "EsiNpcCorpProfiles",
                columns: table => new
                {
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    Ticker = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Url = table.Column<string>(type: "text", nullable: false),
                    CeoId = table.Column<long>(type: "bigint", nullable: false),
                    HomeStationId = table.Column<long>(type: "bigint", nullable: false),
                    MemberCount = table.Column<int>(type: "integer", nullable: false),
                    TaxRate = table.Column<double>(type: "double precision", nullable: false),
                    FetchedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiNpcCorpProfiles", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryColonies",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    PlanetType = table.Column<string>(type: "text", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    LastUpdate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NumPins = table.Column<int>(type: "integer", nullable: false),
                    UpgradeLevel = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryColonies", x => new { x.CharacterId, x.PlanetId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryLayouts",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    LastUpdate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryLayouts", x => new { x.CharacterId, x.PlanetId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryLinks",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    SourcePinId = table.Column<long>(type: "bigint", nullable: false),
                    DestinationPinId = table.Column<long>(type: "bigint", nullable: false),
                    LinkLevel = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryLinks", x => new { x.CharacterId, x.PlanetId, x.SourcePinId, x.DestinationPinId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryPinContents",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    PinId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryPinContents", x => new { x.CharacterId, x.PlanetId, x.PinId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryPins",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    PinId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    SchematicId = table.Column<int>(type: "integer", nullable: true),
                    InstallTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiryTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastCycleStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Latitude = table.Column<double>(type: "double precision", nullable: false),
                    Longitude = table.Column<double>(type: "double precision", nullable: false),
                    ExtractorProductTypeId = table.Column<int>(type: "integer", nullable: true),
                    ExtractorCycleTime = table.Column<int>(type: "integer", nullable: true),
                    ExtractorQtyPerCycle = table.Column<int>(type: "integer", nullable: true),
                    ExtractorHeadRadius = table.Column<double>(type: "double precision", nullable: true),
                    ExtractorHeadCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryPins", x => new { x.CharacterId, x.PlanetId, x.PinId });
                });

            migrationBuilder.CreateTable(
                name: "EsiPlanetaryRoutes",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    RouteId = table.Column<long>(type: "bigint", nullable: false),
                    SourcePinId = table.Column<long>(type: "bigint", nullable: false),
                    DestinationPinId = table.Column<long>(type: "bigint", nullable: false),
                    ContentTypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<double>(type: "double precision", nullable: false),
                    Waypoints = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiPlanetaryRoutes", x => new { x.CharacterId, x.PlanetId, x.RouteId });
                });

            migrationBuilder.CreateTable(
                name: "EsiRoles",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    RoleType = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiRoles", x => new { x.CharacterId, x.Role, x.RoleType });
                });

            migrationBuilder.CreateTable(
                name: "EsiSkillQueue",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    QueuePosition = table.Column<int>(type: "integer", nullable: false),
                    SkillId = table.Column<int>(type: "integer", nullable: false),
                    FinishedLevel = table.Column<int>(type: "integer", nullable: false),
                    TrainingStartSp = table.Column<int>(type: "integer", nullable: false),
                    LevelStartSp = table.Column<int>(type: "integer", nullable: false),
                    LevelEndSp = table.Column<int>(type: "integer", nullable: false),
                    StartDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiSkillQueue", x => new { x.CharacterId, x.QueuePosition });
                });

            migrationBuilder.CreateTable(
                name: "EsiSkills",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    SkillId = table.Column<int>(type: "integer", nullable: false),
                    TrainedSkillLevel = table.Column<int>(type: "integer", nullable: false),
                    ActiveSkillLevel = table.Column<int>(type: "integer", nullable: false),
                    SkillpointsInSkill = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiSkills", x => new { x.CharacterId, x.SkillId });
                });

            migrationBuilder.CreateTable(
                name: "EsiStandings",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    FromId = table.Column<long>(type: "bigint", nullable: false),
                    FromType = table.Column<string>(type: "text", nullable: false),
                    Standing = table.Column<float>(type: "real", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiStandings", x => new { x.OwnerId, x.OwnerType, x.FromId });
                });

            migrationBuilder.CreateTable(
                name: "EsiStructureNameFailures",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    FailedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StatusCode = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiStructureNameFailures", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "EsiStructureNames",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    AllianceId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    X = table.Column<double>(type: "double precision", nullable: false),
                    Y = table.Column<double>(type: "double precision", nullable: false),
                    Z = table.Column<double>(type: "double precision", nullable: false),
                    NearestCelestialId = table.Column<long>(type: "bigint", nullable: false),
                    NearestCelestial = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiStructureNames", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "EsiTitles",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    TitleId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiTitles", x => new { x.CharacterId, x.TitleId });
                });

            migrationBuilder.CreateTable(
                name: "EsiWalletBalances",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    Division = table.Column<int>(type: "integer", nullable: false),
                    Balance = table.Column<decimal>(type: "numeric", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiWalletBalances", x => new { x.OwnerId, x.OwnerType, x.Division });
                });

            migrationBuilder.CreateTable(
                name: "EsiWalletJournal",
                columns: table => new
                {
                    EsiId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    Division = table.Column<int>(type: "integer", nullable: true),
                    Date = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RefType = table.Column<string>(type: "text", nullable: false),
                    FirstPartyId = table.Column<long>(type: "bigint", nullable: true),
                    SecondPartyId = table.Column<long>(type: "bigint", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric", nullable: false),
                    Balance = table.Column<decimal>(type: "numeric", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    Tax = table.Column<decimal>(type: "numeric", nullable: true),
                    TaxReceiverId = table.Column<long>(type: "bigint", nullable: true),
                    ContextId = table.Column<long>(type: "bigint", nullable: true),
                    ContextIdType = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiWalletJournal", x => new { x.OwnerId, x.OwnerType, x.EsiId });
                });

            migrationBuilder.CreateTable(
                name: "EsiWalletTransactions",
                columns: table => new
                {
                    TransactionId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    Division = table.Column<int>(type: "integer", nullable: true),
                    Date = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClientId = table.Column<long>(type: "bigint", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "numeric", nullable: false),
                    IsBuy = table.Column<bool>(type: "boolean", nullable: false),
                    IsPersonal = table.Column<bool>(type: "boolean", nullable: false),
                    JournalRefId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EsiWalletTransactions", x => new { x.OwnerId, x.OwnerType, x.TransactionId });
                });

            migrationBuilder.CreateTable(
                name: "EveRefStructures",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    IsPublic = table.Column<bool>(type: "boolean", nullable: false),
                    IsMarket = table.Column<bool>(type: "boolean", nullable: false),
                    FirstSeen = table.Column<string>(type: "text", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EveRefStructures", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "EveScoutConnections",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    HubSystemId = table.Column<int>(type: "integer", nullable: false),
                    HubSystemName = table.Column<string>(type: "text", nullable: false),
                    HubSignature = table.Column<string>(type: "text", nullable: false),
                    OtherSystemId = table.Column<int>(type: "integer", nullable: false),
                    OtherSystemName = table.Column<string>(type: "text", nullable: false),
                    OtherSignature = table.Column<string>(type: "text", nullable: false),
                    OtherRegionId = table.Column<int>(type: "integer", nullable: true),
                    OtherRegionName = table.Column<string>(type: "text", nullable: false),
                    OtherClass = table.Column<string>(type: "text", nullable: false),
                    WormholeType = table.Column<string>(type: "text", nullable: false),
                    MaxShipSize = table.Column<string>(type: "text", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EveScoutConnections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EveScoutStorms",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    SystemName = table.Column<string>(type: "text", nullable: false),
                    RegionId = table.Column<int>(type: "integer", nullable: true),
                    RegionName = table.Column<string>(type: "text", nullable: false),
                    StormType = table.Column<string>(type: "text", nullable: false),
                    DisplayName = table.Column<string>(type: "text", nullable: false),
                    HoursInSystem = table.Column<int>(type: "integer", nullable: false),
                    ReportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EveScoutStorms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GameLogEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OccurredAt = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: true),
                    CharacterName = table.Column<string>(type: "text", nullable: true),
                    SourceFile = table.Column<string>(type: "text", nullable: false),
                    LineNumber = table.Column<long>(type: "bigint", nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: true),
                    SecondaryAmount = table.Column<long>(type: "bigint", nullable: true),
                    SourceName = table.Column<string>(type: "text", nullable: true),
                    SourceShip = table.Column<string>(type: "text", nullable: true),
                    SourceCorp = table.Column<string>(type: "text", nullable: true),
                    SourceAlliance = table.Column<string>(type: "text", nullable: true),
                    TargetName = table.Column<string>(type: "text", nullable: true),
                    TargetShip = table.Column<string>(type: "text", nullable: true),
                    TargetCorp = table.Column<string>(type: "text", nullable: true),
                    TargetAlliance = table.Column<string>(type: "text", nullable: true),
                    Weapon = table.Column<string>(type: "text", nullable: true),
                    Quality = table.Column<string>(type: "text", nullable: true),
                    FromSystem = table.Column<string>(type: "text", nullable: true),
                    ToSystem = table.Column<string>(type: "text", nullable: true),
                    LocationName = table.Column<string>(type: "text", nullable: true),
                    RawText = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLogEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GameLogFiles",
                columns: table => new
                {
                    Path = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: true),
                    CharacterName = table.Column<string>(type: "text", nullable: true),
                    LastOffset = table.Column<long>(type: "bigint", nullable: false),
                    LastLineNumber = table.Column<long>(type: "bigint", nullable: false),
                    LastFileLength = table.Column<long>(type: "bigint", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastParsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameLogFiles", x => x.Path);
                });

            migrationBuilder.CreateTable(
                name: "HaulMarks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PilotId = table.Column<long>(type: "bigint", nullable: false),
                    FromId = table.Column<long>(type: "bigint", nullable: false),
                    ToId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Units = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    PickedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeliveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HaulMarks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintActivities",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    Time = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintActivities", x => new { x.TypeId, x.Activity });
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintMaterials", x => new { x.TypeId, x.Activity, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintProducts",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    ProductTypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    Probability = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintProducts", x => new { x.TypeId, x.Activity, x.ProductTypeId });
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprints",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    MaxProductionLimit = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprints", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "HoboBlueprintSkills",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    SkillTypeId = table.Column<int>(type: "integer", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBlueprintSkills", x => new { x.TypeId, x.Activity, x.SkillTypeId });
                });

            migrationBuilder.CreateTable(
                name: "HoboBuildInfos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboBuildInfos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "HoboCompressibleTypes",
                columns: table => new
                {
                    SourceTypeId = table.Column<int>(type: "integer", nullable: false),
                    CompressedTypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboCompressibleTypes", x => x.SourceTypeId);
                });

            migrationBuilder.CreateTable(
                name: "HoboRepackagedVolumes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Volume = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboRepackagedVolumes", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "HoboTypeMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HoboTypeMaterials", x => new { x.TypeId, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "IndustryCostIndices",
                columns: table => new
                {
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    CostIndex = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndustryCostIndices", x => new { x.SolarSystemId, x.Activity });
                });

            migrationBuilder.CreateTable(
                name: "IndyCategoryAssignments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ParkId = table.Column<int>(type: "integer", nullable: false),
                    CategoryKey = table.Column<string>(type: "text", nullable: false),
                    StructureId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyCategoryAssignments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyItemExceptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ParkId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    TypeName = table.Column<string>(type: "text", nullable: false),
                    StructureId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyItemExceptions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyParks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    DefaultStructureId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyParks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyStructureRigs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StructureId = table.Column<int>(type: "integer", nullable: false),
                    SlotIndex = table.Column<int>(type: "integer", nullable: false),
                    RigTypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyStructureRigs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyStructures",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ParkId = table.Column<int>(type: "integer", nullable: false),
                    DisplayName = table.Column<string>(type: "text", nullable: false),
                    StructureTypeKey = table.Column<string>(type: "text", nullable: false),
                    SystemName = table.Column<string>(type: "text", nullable: false),
                    SecurityClass = table.Column<string>(type: "text", nullable: false),
                    FacilityTax = table.Column<decimal>(type: "numeric", nullable: false),
                    RealStructureId = table.Column<long>(type: "bigint", nullable: true),
                    RealStructureName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyStructures", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IndyStructureServices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StructureId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IndyStructureServices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IntelLastSeen",
                columns: table => new
                {
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: true),
                    SeenAt = table.Column<string>(type: "text", nullable: false),
                    SourceRank = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    ReportId = table.Column<int>(type: "integer", nullable: true),
                    KillMailId = table.Column<int>(type: "integer", nullable: true),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    ShipName = table.Column<string>(type: "text", nullable: true),
                    NoVisual = table.Column<bool>(type: "boolean", nullable: false),
                    CorporationId = table.Column<long>(type: "bigint", nullable: true),
                    AllianceId = table.Column<long>(type: "bigint", nullable: true),
                    AffiliationAt = table.Column<string>(type: "text", nullable: true),
                    AffiliationSource = table.Column<int>(type: "integer", nullable: false),
                    PrevSystemId = table.Column<int>(type: "integer", nullable: true),
                    PrevSeenAt = table.Column<string>(type: "text", nullable: true),
                    InSystemSince = table.Column<string>(type: "text", nullable: true),
                    WrittenAt = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelLastSeen", x => x.CharacterId);
                });

            migrationBuilder.CreateTable(
                name: "IntelReportCharacters",
                columns: table => new
                {
                    IntelReportId = table.Column<int>(type: "integer", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    ShipName = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelReportCharacters", x => new { x.IntelReportId, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "IntelReports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ReportedAt = table.Column<string>(type: "text", nullable: false),
                    ChannelName = table.Column<string>(type: "text", nullable: false),
                    ReporterName = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    SystemName = table.Column<string>(type: "text", nullable: false),
                    PlayerCount = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    Obsolete = table.Column<bool>(type: "boolean", nullable: false),
                    ObsoleteSetOn = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Message = table.Column<string>(type: "text", nullable: false),
                    NoVisual = table.Column<bool>(type: "boolean", nullable: false),
                    ReporterCharacterId = table.Column<long>(type: "bigint", nullable: true),
                    ChatMessageId = table.Column<int>(type: "integer", nullable: false),
                    Flags = table.Column<int>(type: "integer", nullable: false),
                    Gate = table.Column<string>(type: "text", nullable: true),
                    Ships = table.Column<string>(type: "text", nullable: true),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    ParentReportId = table.Column<int>(type: "integer", nullable: true),
                    FromSystemId = table.Column<int>(type: "integer", nullable: true),
                    HeadingSystemId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelReports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IntelWatchEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Mode = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: true),
                    AddedBy = table.Column<string>(type: "text", nullable: false),
                    AddedAt = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IntelWatchEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvLevelCollections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvLevelCollections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvLevelGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Multiplier = table.Column<int>(type: "integer", nullable: false),
                    CollectionId = table.Column<int>(type: "integer", nullable: true),
                    Scope = table.Column<string>(type: "text", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: true),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    IncludeAssets = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeIndustryJobs = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeMarketBuyOrders = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeContractsBuying = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeMarketSellOrders = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeContractsSelling = table.Column<bool>(type: "boolean", nullable: false),
                    PackagedOnly = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvLevelGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvLevelItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    TargetQuantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvLevelItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcChannels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    AutoJoin = table.Column<bool>(type: "boolean", nullable: false),
                    Left = table.Column<bool>(type: "boolean", nullable: false),
                    AlertMode = table.Column<int>(type: "integer", nullable: false),
                    RoomType = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcChannels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcCommands",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Args = table.Column<string>(type: "text", nullable: false),
                    CreatedUnix = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    Result = table.Column<string>(type: "text", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcCommands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcLiveStates",
                columns: table => new
                {
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    Part = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcLiveStates", x => new { x.ServerId, x.Part });
                });

            migrationBuilder.CreateTable(
                name: "IrcMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    Conversation = table.Column<string>(type: "text", nullable: false),
                    IsChannel = table.Column<bool>(type: "boolean", nullable: false),
                    Sender = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    SentAt = table.Column<string>(type: "text", nullable: false),
                    IsOutgoing = table.Column<bool>(type: "boolean", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    IsAlert = table.Column<bool>(type: "boolean", nullable: false),
                    IsMention = table.Column<bool>(type: "boolean", nullable: false),
                    DedupeKey = table.Column<string>(type: "text", nullable: false),
                    MessageId = table.Column<string>(type: "text", nullable: false),
                    ReplyId = table.Column<string>(type: "text", nullable: false),
                    PeerName = table.Column<string>(type: "text", nullable: false),
                    Deleted = table.Column<int>(type: "integer", nullable: false),
                    DeletedReason = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IrcReactions",
                columns: table => new
                {
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    Conversation = table.Column<string>(type: "text", nullable: false),
                    Target = table.Column<string>(type: "text", nullable: false),
                    Sender = table.Column<string>(type: "text", nullable: false),
                    Emojis = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcReactions", x => new { x.ServerId, x.Conversation, x.Target, x.Sender });
                });

            migrationBuilder.CreateTable(
                name: "IrcServers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Host = table.Column<string>(type: "text", nullable: false),
                    Port = table.Column<int>(type: "integer", nullable: false),
                    Tls = table.Column<bool>(type: "boolean", nullable: false),
                    Nickname = table.Column<string>(type: "text", nullable: false),
                    Username = table.Column<string>(type: "text", nullable: false),
                    RealName = table.Column<string>(type: "text", nullable: false),
                    LoginKind = table.Column<int>(type: "integer", nullable: false),
                    Account = table.Column<string>(type: "text", nullable: false),
                    TrustedCertificate = table.Column<string>(type: "text", nullable: false),
                    AlertWords = table.Column<string>(type: "text", nullable: false),
                    AwayMessage = table.Column<string>(type: "text", nullable: false),
                    OnConnect = table.Column<string>(type: "text", nullable: false),
                    AutoConnect = table.Column<bool>(type: "boolean", nullable: false),
                    StsHost = table.Column<string>(type: "text", nullable: false),
                    StsPort = table.Column<int>(type: "integer", nullable: false),
                    StsUntil = table.Column<string>(type: "text", nullable: false),
                    AvatarUrl = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IrcServers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberAccounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Address = table.Column<string>(type: "text", nullable: false),
                    Host = table.Column<string>(type: "text", nullable: false),
                    Port = table.Column<int>(type: "integer", nullable: false),
                    DirectTls = table.Column<bool>(type: "boolean", nullable: false),
                    Resource = table.Column<string>(type: "text", nullable: false),
                    Nickname = table.Column<string>(type: "text", nullable: false),
                    TrustedCertificate = table.Column<string>(type: "text", nullable: false),
                    AutoConnect = table.Column<bool>(type: "boolean", nullable: false),
                    AlertWords = table.Column<string>(type: "text", nullable: false),
                    SavedShow = table.Column<int>(type: "integer", nullable: false),
                    SavedStatus = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberCommands",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Args = table.Column<string>(type: "text", nullable: false),
                    CreatedUnix = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<int>(type: "integer", nullable: false),
                    Result = table.Column<string>(type: "text", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberCommands", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberEmotePacks",
                columns: table => new
                {
                    AccountId = table.Column<int>(type: "integer", nullable: false),
                    PackId = table.Column<int>(type: "integer", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberEmotePacks", x => new { x.AccountId, x.PackId });
                });

            migrationBuilder.CreateTable(
                name: "JabberLiveStates",
                columns: table => new
                {
                    AccountId = table.Column<int>(type: "integer", nullable: false),
                    Part = table.Column<string>(type: "text", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberLiveStates", x => new { x.AccountId, x.Part });
                });

            migrationBuilder.CreateTable(
                name: "JabberMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<int>(type: "integer", nullable: false),
                    Conversation = table.Column<string>(type: "text", nullable: false),
                    IsRoom = table.Column<bool>(type: "boolean", nullable: false),
                    Sender = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    SentAt = table.Column<string>(type: "text", nullable: false),
                    IsOutgoing = table.Column<bool>(type: "boolean", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    IsAlert = table.Column<bool>(type: "boolean", nullable: false),
                    DedupeKey = table.Column<string>(type: "text", nullable: false),
                    MessageId = table.Column<string>(type: "text", nullable: false),
                    IsMention = table.Column<bool>(type: "boolean", nullable: false),
                    StanzaId = table.Column<string>(type: "text", nullable: false),
                    Deleted = table.Column<int>(type: "integer", nullable: false),
                    DeletedReason = table.Column<string>(type: "text", nullable: false),
                    ReplyId = table.Column<string>(type: "text", nullable: false),
                    ReplyQuote = table.Column<string>(type: "text", nullable: false),
                    OccupantId = table.Column<string>(type: "text", nullable: false),
                    Markable = table.Column<bool>(type: "boolean", nullable: false),
                    SeenByThem = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "JabberReactions",
                columns: table => new
                {
                    AccountId = table.Column<int>(type: "integer", nullable: false),
                    Conversation = table.Column<string>(type: "text", nullable: false),
                    Target = table.Column<string>(type: "text", nullable: false),
                    Sender = table.Column<string>(type: "text", nullable: false),
                    SenderName = table.Column<string>(type: "text", nullable: false),
                    Emojis = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberReactions", x => new { x.AccountId, x.Conversation, x.Target, x.Sender });
                });

            migrationBuilder.CreateTable(
                name: "JabberRooms",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<int>(type: "integer", nullable: false),
                    RoomJid = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Nickname = table.Column<string>(type: "text", nullable: false),
                    AutoJoin = table.Column<bool>(type: "boolean", nullable: false),
                    Left = table.Column<bool>(type: "boolean", nullable: false),
                    AlertMode = table.Column<int>(type: "integer", nullable: false),
                    RoomType = table.Column<int>(type: "integer", nullable: false),
                    ArchiveResumeFrom = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JabberRooms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KillMailAttackers",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    KillMailId = table.Column<int>(type: "integer", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: true),
                    CorporationId = table.Column<long>(type: "bigint", nullable: true),
                    AllianceId = table.Column<long>(type: "bigint", nullable: true),
                    FactionId = table.Column<int>(type: "integer", nullable: true),
                    DamageDone = table.Column<int>(type: "integer", nullable: false),
                    FinalBlow = table.Column<bool>(type: "boolean", nullable: false),
                    SecurityStatus = table.Column<float>(type: "real", nullable: false),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    WeaponTypeId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KillMailAttackers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KillMailDetails",
                columns: table => new
                {
                    KillMailId = table.Column<int>(type: "integer", nullable: false),
                    KillMailHash = table.Column<string>(type: "text", nullable: false),
                    KillMailTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    MoonId = table.Column<int>(type: "integer", nullable: true),
                    WarId = table.Column<int>(type: "integer", nullable: true),
                    VictimCharId = table.Column<long>(type: "bigint", nullable: false),
                    VictimCorpId = table.Column<long>(type: "bigint", nullable: false),
                    VictimAllianceId = table.Column<long>(type: "bigint", nullable: true),
                    VictimFactionId = table.Column<int>(type: "integer", nullable: true),
                    VictimShipTypeId = table.Column<int>(type: "integer", nullable: false),
                    VictimDamageTaken = table.Column<int>(type: "integer", nullable: false),
                    VictimPosX = table.Column<double>(type: "double precision", nullable: true),
                    VictimPosY = table.Column<double>(type: "double precision", nullable: true),
                    VictimPosZ = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KillMailDetails", x => x.KillMailId);
                });

            migrationBuilder.CreateTable(
                name: "KillMailItems",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    KillMailId = table.Column<int>(type: "integer", nullable: false),
                    Flag = table.Column<int>(type: "integer", nullable: false),
                    ItemTypeId = table.Column<int>(type: "integer", nullable: false),
                    QuantityDestroyed = table.Column<long>(type: "bigint", nullable: true),
                    QuantityDropped = table.Column<long>(type: "bigint", nullable: true),
                    Singleton = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KillMailItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LinkedAccounts",
                columns: table => new
                {
                    Source = table.Column<string>(type: "text", nullable: false),
                    AccountId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    MainCharacterId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedAccounts", x => new { x.Source, x.AccountId });
                });

            migrationBuilder.CreateTable(
                name: "LinkedCharacters",
                columns: table => new
                {
                    Source = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    AccountId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    IsMain = table.Column<bool>(type: "boolean", nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    AllianceId = table.Column<int>(type: "integer", nullable: true),
                    TokenValid = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedCharacters", x => new { x.Source, x.CharacterId });
                });

            migrationBuilder.CreateTable(
                name: "LinkedSources",
                columns: table => new
                {
                    Source = table.Column<string>(type: "text", nullable: false),
                    Label = table.Column<string>(type: "text", nullable: false),
                    GeneratedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Accounts = table.Column<int>(type: "integer", nullable: false),
                    Characters = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedSources", x => x.Source);
                });

            migrationBuilder.CreateTable(
                name: "LpCorpValues",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    IskPerLp = table.Column<double>(type: "double precision", nullable: false),
                    MedianIskPerLp = table.Column<double>(type: "double precision", nullable: false),
                    ValuedOffers = table.Column<int>(type: "integer", nullable: false),
                    TotalOffers = table.Column<int>(type: "integer", nullable: false),
                    BestIskPerLp = table.Column<double>(type: "double precision", nullable: false),
                    BestTypeId = table.Column<int>(type: "integer", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LpCorpValues", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "LpCorpValueSnapshots",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<string>(type: "text", nullable: false),
                    IskPerLp = table.Column<double>(type: "double precision", nullable: false),
                    MedianIskPerLp = table.Column<double>(type: "double precision", nullable: false),
                    ValuedOffers = table.Column<int>(type: "integer", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LpCorpValueSnapshots", x => new { x.CorporationId, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "ManualJumpBridges",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FromSystemId = table.Column<int>(type: "integer", nullable: false),
                    ToSystemId = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualJumpBridges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MapFactionWarfares",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    OwnerFactionId = table.Column<int>(type: "integer", nullable: false),
                    OccupierFactionId = table.Column<int>(type: "integer", nullable: false),
                    ContestedState = table.Column<string>(type: "text", nullable: false),
                    VictoryPoints = table.Column<int>(type: "integer", nullable: false),
                    VictoryPointsThreshold = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapFactionWarfares", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapIncursions",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    ConstellationId = table.Column<int>(type: "integer", nullable: false),
                    StagingSystemId = table.Column<int>(type: "integer", nullable: false),
                    FactionId = table.Column<int>(type: "integer", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Influence = table.Column<double>(type: "double precision", nullable: false),
                    HasBoss = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapIncursions", x => new { x.Bucket, x.ConstellationId });
                });

            migrationBuilder.CreateTable(
                name: "MapIndustryIndices",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    CostIndex = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapIndustryIndices", x => new { x.Bucket, x.SystemId, x.Activity });
                });

            migrationBuilder.CreateTable(
                name: "MapSovereignties",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    FactionId = table.Column<int>(type: "integer", nullable: true),
                    CorporationId = table.Column<long>(type: "bigint", nullable: true),
                    AllianceId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSovereignties", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapSovStructures",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    AllianceId = table.Column<long>(type: "bigint", nullable: true),
                    StructureTypeId = table.Column<int>(type: "integer", nullable: false),
                    Adm = table.Column<double>(type: "double precision", nullable: true),
                    VulnerableStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    VulnerableEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSovStructures", x => new { x.Bucket, x.StructureId });
                });

            migrationBuilder.CreateTable(
                name: "MapStatBuckets",
                columns: table => new
                {
                    Dataset = table.Column<string>(type: "text", nullable: false),
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    StoredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false),
                    RowCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapStatBuckets", x => new { x.Dataset, x.Bucket });
                });

            migrationBuilder.CreateTable(
                name: "MapSystemDailies",
                columns: table => new
                {
                    Day = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    ShipJumps = table.Column<int>(type: "integer", nullable: false),
                    ShipKills = table.Column<int>(type: "integer", nullable: false),
                    PodKills = table.Column<int>(type: "integer", nullable: false),
                    NpcKills = table.Column<int>(type: "integer", nullable: false),
                    Hours = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSystemDailies", x => new { x.Day, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapSystemJumps",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    ShipJumps = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSystemJumps", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MapSystemKills",
                columns: table => new
                {
                    Bucket = table.Column<string>(type: "text", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    ShipKills = table.Column<int>(type: "integer", nullable: false),
                    PodKills = table.Column<int>(type: "integer", nullable: false),
                    NpcKills = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MapSystemKills", x => new { x.Bucket, x.SystemId });
                });

            migrationBuilder.CreateTable(
                name: "MarketDefaultSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    AssetValueConfigId = table.Column<int>(type: "integer", nullable: true),
                    AssetValuePriceType = table.Column<string>(type: "text", nullable: false),
                    ManufacturingConfigId = table.Column<int>(type: "integer", nullable: true),
                    ManufacturingPriceType = table.Column<string>(type: "text", nullable: false),
                    MissingPriceMarkupPct = table.Column<decimal>(type: "numeric", nullable: false),
                    FilterLowballBuyOrders = table.Column<bool>(type: "boolean", nullable: false),
                    LowballBuyOrderThresholdPct = table.Column<decimal>(type: "numeric", nullable: false),
                    PurchaseWhenCheaper = table.Column<bool>(type: "boolean", nullable: false),
                    PurchaseThresholdPct = table.Column<decimal>(type: "numeric", nullable: false),
                    ContractAverageDays = table.Column<int>(type: "integer", nullable: false),
                    ContractCheckEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    ContractCheckPct = table.Column<decimal>(type: "numeric", nullable: false),
                    ContractMinCountEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    ContractMinCount = table.Column<int>(type: "integer", nullable: false),
                    IgnoreContractPrices = table.Column<bool>(type: "boolean", nullable: false),
                    NetWorthBuildCapEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    NetWorthBuildCapPct = table.Column<decimal>(type: "numeric", nullable: false),
                    AcquisitionDays = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketDefaultSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketHistoryFetches",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HadData = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketHistoryFetches", x => new { x.RegionId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "MarketItemPrices",
                columns: table => new
                {
                    ConfigId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    BuyPrice = table.Column<double>(type: "double precision", nullable: false),
                    SellPrice = table.Column<double>(type: "double precision", nullable: false),
                    Midpoint = table.Column<double>(type: "double precision", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FromMarketData = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketItemPrices", x => new { x.ConfigId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "MarketLevelCollections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketLevelCollections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketLevelGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    CollectionId = table.Column<int>(type: "integer", nullable: true),
                    StationId = table.Column<long>(type: "bigint", nullable: false),
                    StationName = table.Column<string>(type: "text", nullable: false),
                    MarketSourceId = table.Column<int>(type: "integer", nullable: true),
                    MaxPriceOverPct = table.Column<double>(type: "double precision", nullable: true),
                    Multiplier = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketLevelGroups", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketLevelItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    TargetQuantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketLevelItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketOrderSightings",
                columns: table => new
                {
                    OrderId = table.Column<long>(type: "bigint", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketOrderSightings", x => x.OrderId);
                });

            migrationBuilder.CreateTable(
                name: "MarketPricingConfigs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Method = table.Column<string>(type: "text", nullable: false),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    PriceType = table.Column<string>(type: "text", nullable: false),
                    AuthCharId = table.Column<long>(type: "bigint", nullable: true),
                    IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    LastRefreshed = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastStatus = table.Column<string>(type: "text", nullable: false),
                    StationFilter = table.Column<long>(type: "bigint", nullable: true),
                    UsePercentileFilter = table.Column<bool>(type: "boolean", nullable: false),
                    PercentilePercent = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketPricingConfigs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketRawOrders",
                columns: table => new
                {
                    ConfigId = table.Column<int>(type: "integer", nullable: false),
                    OrderId = table.Column<long>(type: "bigint", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    IsBuyOrder = table.Column<bool>(type: "boolean", nullable: false),
                    Price = table.Column<double>(type: "double precision", nullable: false),
                    VolumeRemain = table.Column<int>(type: "integer", nullable: false),
                    VolumeTotal = table.Column<int>(type: "integer", nullable: false),
                    MinVolume = table.Column<int>(type: "integer", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    SystemId = table.Column<int>(type: "integer", nullable: false),
                    Range = table.Column<string>(type: "text", nullable: false),
                    Issued = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Duration = table.Column<int>(type: "integer", nullable: false),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketRawOrders", x => new { x.ConfigId, x.OrderId });
                });

            migrationBuilder.CreateTable(
                name: "MarketTypeHistories",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<string>(type: "text", nullable: false),
                    Average = table.Column<double>(type: "double precision", nullable: false),
                    Highest = table.Column<double>(type: "double precision", nullable: false),
                    Lowest = table.Column<double>(type: "double precision", nullable: false),
                    Volume = table.Column<long>(type: "bigint", nullable: false),
                    OrderCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketTypeHistories", x => new { x.RegionId, x.TypeId, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "MumbleDirectMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    Sender = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    SentAt = table.Column<string>(type: "text", nullable: false),
                    PeerKey = table.Column<string>(type: "text", nullable: false),
                    PeerName = table.Column<string>(type: "text", nullable: false),
                    IsOutgoing = table.Column<bool>(type: "boolean", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    IsAlert = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MumbleDirectMessages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MumbleServers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Host = table.Column<string>(type: "text", nullable: false),
                    Port = table.Column<int>(type: "integer", nullable: false),
                    Username = table.Column<string>(type: "text", nullable: false),
                    Tokens = table.Column<string>(type: "text", nullable: false),
                    TrustedCertificate = table.Column<string>(type: "text", nullable: false),
                    AutoConnect = table.Column<bool>(type: "boolean", nullable: false),
                    WhisperKey = table.Column<int>(type: "integer", nullable: false),
                    ShoutKey = table.Column<int>(type: "integer", nullable: false),
                    MuteKey = table.Column<int>(type: "integer", nullable: false),
                    DeafenKey = table.Column<int>(type: "integer", nullable: false),
                    PickKey = table.Column<int>(type: "integer", nullable: false),
                    PickLinks = table.Column<bool>(type: "boolean", nullable: false),
                    PickSubchannels = table.Column<bool>(type: "boolean", nullable: false),
                    TalkTargets = table.Column<string>(type: "text", nullable: false),
                    SelfMuted = table.Column<bool>(type: "boolean", nullable: false),
                    SelfDeafened = table.Column<bool>(type: "boolean", nullable: false),
                    LastChannel = table.Column<string>(type: "text", nullable: false),
                    VoiceActivated = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MumbleServers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MumbleUserVolumes",
                columns: table => new
                {
                    ServerId = table.Column<int>(type: "integer", nullable: false),
                    UserKey = table.Column<string>(type: "text", nullable: false),
                    Volume = table.Column<double>(type: "double precision", nullable: false),
                    LocalMute = table.Column<bool>(type: "boolean", nullable: false),
                    IgnoreText = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MumbleUserVolumes", x => new { x.ServerId, x.UserKey });
                });

            migrationBuilder.CreateTable(
                name: "NameLookupMisses",
                columns: table => new
                {
                    Name = table.Column<string>(type: "text", nullable: false),
                    CheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NameLookupMisses", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "NetWorthSnapshots",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    Date = table.Column<string>(type: "text", nullable: false),
                    AssetValue = table.Column<double>(type: "double precision", nullable: false),
                    IndustryJobValue = table.Column<double>(type: "double precision", nullable: false),
                    WalletBalance = table.Column<double>(type: "double precision", nullable: false),
                    SellOrderValue = table.Column<double>(type: "double precision", nullable: false),
                    BuyOrderEscrow = table.Column<double>(type: "double precision", nullable: false),
                    ContractCollateral = table.Column<double>(type: "double precision", nullable: false),
                    ContractValue = table.Column<double>(type: "double precision", nullable: false),
                    Total = table.Column<double>(type: "double precision", nullable: false),
                    ComputedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NetWorthSnapshots", x => new { x.OwnerId, x.OwnerType, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "OrderLabels",
                columns: table => new
                {
                    OrderId = table.Column<int>(type: "integer", nullable: false),
                    Label = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLabels", x => new { x.OrderId, x.Label });
                });

            migrationBuilder.CreateTable(
                name: "PiColonyMovements",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    FromUpdate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ToUpdate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Removed = table.Column<long>(type: "bigint", nullable: false),
                    Added = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PiColonyMovements", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PiPlanetTaxRates",
                columns: table => new
                {
                    PlanetId = table.Column<int>(type: "integer", nullable: false),
                    Rate = table.Column<double>(type: "double precision", nullable: false),
                    LearnedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    JournalId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false),
                    Units = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PiPlanetTaxRates", x => x.PlanetId);
                });

            migrationBuilder.CreateTable(
                name: "PriceHistoryRegions",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    RegionName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceHistoryRegions", x => x.RegionId);
                });

            migrationBuilder.CreateTable(
                name: "PriceOverrides",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    TypeName = table.Column<string>(type: "text", nullable: false),
                    BuildCost = table.Column<decimal>(type: "numeric", nullable: true),
                    MarketValue = table.Column<decimal>(type: "numeric", nullable: true),
                    ContractValue = table.Column<decimal>(type: "numeric", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceOverrides", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "ReprocessingValues",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Value = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReprocessingValues", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "SaleExclusions",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "text", nullable: false),
                    SaleId = table.Column<long>(type: "bigint", nullable: false),
                    MarkedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SaleExclusions", x => new { x.Kind, x.SaleId });
                });

            migrationBuilder.CreateTable(
                name: "SaleLabels",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "text", nullable: false),
                    SaleId = table.Column<long>(type: "bigint", nullable: false),
                    Label = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SaleLabels", x => new { x.Kind, x.SaleId, x.Label });
                });

            migrationBuilder.CreateTable(
                name: "SalePostingItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SectionId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    NameOverride = table.Column<string>(type: "text", nullable: true),
                    NamePrefix = table.Column<string>(type: "text", nullable: true),
                    InStockOverride = table.Column<int>(type: "integer", nullable: true),
                    InBuildOverride = table.Column<int>(type: "integer", nullable: true),
                    ReservedOverride = table.Column<int>(type: "integer", nullable: true),
                    Color = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostingLocations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PostingId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    StationId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    Flag = table.Column<string>(type: "text", nullable: false),
                    ContainerId = table.Column<long>(type: "bigint", nullable: false),
                    Path = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingLocations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostingPosts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PostingId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    PostType = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    StaticContent = table.Column<string>(type: "text", nullable: true),
                    Header = table.Column<string>(type: "text", nullable: false),
                    Footer = table.Column<string>(type: "text", nullable: false),
                    HeaderColor = table.Column<string>(type: "text", nullable: false),
                    FooterColor = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingPosts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Scope = table.Column<string>(type: "text", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: true),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    PricingBasis = table.Column<string>(type: "text", nullable: false),
                    PricePercent = table.Column<double>(type: "double precision", nullable: false),
                    MarketStationId = table.Column<long>(type: "bigint", nullable: true),
                    MarketStationName = table.Column<string>(type: "text", nullable: false),
                    MarketPriceType = table.Column<string>(type: "text", nullable: false),
                    ShowInStock = table.Column<bool>(type: "boolean", nullable: false),
                    ShowInBuild = table.Column<bool>(type: "boolean", nullable: false),
                    ShowReserved = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeCompletionDate = table.Column<bool>(type: "boolean", nullable: false),
                    OnlyPackaged = table.Column<bool>(type: "boolean", nullable: false),
                    ColorByState = table.Column<bool>(type: "boolean", nullable: false),
                    ColorInStock = table.Column<string>(type: "text", nullable: false),
                    ColorInBuild = table.Column<string>(type: "text", nullable: false),
                    ColorNone = table.Column<string>(type: "text", nullable: false),
                    ShowNeed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalePostingSections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PostingId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Prefix = table.Column<string>(type: "text", nullable: false),
                    OverrideScope = table.Column<bool>(type: "boolean", nullable: false),
                    Scope = table.Column<string>(type: "text", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: true),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    OverridePricing = table.Column<bool>(type: "boolean", nullable: false),
                    PricingBasis = table.Column<string>(type: "text", nullable: false),
                    PricePercent = table.Column<double>(type: "double precision", nullable: false),
                    MarketStationId = table.Column<long>(type: "bigint", nullable: true),
                    MarketStationName = table.Column<string>(type: "text", nullable: false),
                    MarketPriceType = table.Column<string>(type: "text", nullable: false),
                    OverrideOnlyPackaged = table.Column<bool>(type: "boolean", nullable: false),
                    OnlyPackaged = table.Column<bool>(type: "boolean", nullable: false),
                    Color = table.Column<string>(type: "text", nullable: false),
                    HeaderColor = table.Column<string>(type: "text", nullable: false),
                    RowColor = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalePostingSections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedBattles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Definition = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedBattles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedFits",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: false),
                    Eft = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedFits", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScheduledTasks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "integer", nullable: false),
                    DaysOfWeek = table.Column<int>(type: "integer", nullable: false),
                    TimeOfDayMinutes = table.Column<int>(type: "integer", nullable: false),
                    DayOfMonth = table.Column<int>(type: "integer", nullable: false),
                    MonthOfYear = table.Column<int>(type: "integer", nullable: false),
                    SkipIfMissed = table.Column<bool>(type: "boolean", nullable: false),
                    TaskType = table.Column<string>(type: "text", nullable: false),
                    Config = table.Column<string>(type: "text", nullable: false),
                    LastRunUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastResult = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduledTasks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SdeAccountingEntryTypes",
                columns: table => new
                {
                    EntryTypeId = table.Column<int>(type: "integer", nullable: false),
                    InternalName = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    JournalMessage = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeAccountingEntryTypes", x => x.EntryTypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeAgents",
                columns: table => new
                {
                    AgentId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    AgentTypeId = table.Column<int>(type: "integer", nullable: false),
                    DivisionId = table.Column<int>(type: "integer", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: false),
                    IsLocator = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeAgents", x => x.AgentId);
                });

            migrationBuilder.CreateTable(
                name: "SdeAgentTypes",
                columns: table => new
                {
                    AgentTypeId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeAgentTypes", x => x.AgentTypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprintMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprintMaterials", x => new { x.TypeId, x.Activity, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprintProducts",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    ProductTypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    Probability = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprintProducts", x => new { x.TypeId, x.Activity, x.ProductTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprints",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    MaxProductionLimit = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprints", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeBlueprintSkills",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    SkillTypeId = table.Column<int>(type: "integer", nullable: false),
                    Level = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBlueprintSkills", x => new { x.TypeId, x.Activity, x.SkillTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeBuildInfos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    BuildNumber = table.Column<int>(type: "integer", nullable: false),
                    ReleaseDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeBuildInfos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SdeCategories",
                columns: table => new
                {
                    CategoryId = table.Column<int>(type: "integer", nullable: false),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Published = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCategories", x => x.CategoryId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCelestials",
                columns: table => new
                {
                    ItemId = table.Column<long>(type: "bigint", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    X = table.Column<double>(type: "double precision", nullable: false),
                    Y = table.Column<double>(type: "double precision", nullable: false),
                    Z = table.Column<double>(type: "double precision", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    OrbitId = table.Column<long>(type: "bigint", nullable: true),
                    Radius = table.Column<double>(type: "double precision", nullable: true),
                    Attributes = table.Column<string>(type: "text", nullable: true),
                    Statistics = table.Column<string>(type: "text", nullable: true),
                    MoonIds = table.Column<string>(type: "text", nullable: true),
                    AsteroidBeltIds = table.Column<string>(type: "text", nullable: true),
                    NpcStationIds = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCelestials", x => x.ItemId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCertificateRecommendations",
                columns: table => new
                {
                    CertificateId = table.Column<int>(type: "integer", nullable: false),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCertificateRecommendations", x => new { x.CertificateId, x.ShipTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeCertificates",
                columns: table => new
                {
                    CertificateId = table.Column<int>(type: "integer", nullable: false),
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCertificates", x => x.CertificateId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCertificateSkills",
                columns: table => new
                {
                    CertificateId = table.Column<int>(type: "integer", nullable: false),
                    SkillTypeId = table.Column<int>(type: "integer", nullable: false),
                    Basic = table.Column<int>(type: "integer", nullable: false),
                    Standard = table.Column<int>(type: "integer", nullable: false),
                    Improved = table.Column<int>(type: "integer", nullable: false),
                    Advanced = table.Column<int>(type: "integer", nullable: false),
                    Elite = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCertificateSkills", x => new { x.CertificateId, x.SkillTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeCompressibleTypes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    CompressedTypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCompressibleTypes", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeConstellations",
                columns: table => new
                {
                    ConstellationId = table.Column<int>(type: "integer", nullable: false),
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    FactionId = table.Column<int>(type: "integer", nullable: true),
                    IsWormhole = table.Column<bool>(type: "boolean", nullable: false),
                    WormholeClassId = table.Column<int>(type: "integer", nullable: true),
                    X = table.Column<double>(type: "double precision", nullable: false),
                    Y = table.Column<double>(type: "double precision", nullable: false),
                    Z = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeConstellations", x => x.ConstellationId);
                });

            migrationBuilder.CreateTable(
                name: "SdeCorpDivisions",
                columns: table => new
                {
                    DivisionId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeCorpDivisions", x => x.DivisionId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDbuffModifiers",
                columns: table => new
                {
                    DbuffId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    AttributeId = table.Column<int>(type: "integer", nullable: false),
                    GroupId = table.Column<int>(type: "integer", nullable: true),
                    SkillTypeId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDbuffModifiers", x => new { x.DbuffId, x.Ordinal });
                });

            migrationBuilder.CreateTable(
                name: "SdeDbuffs",
                columns: table => new
                {
                    DbuffId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    AggregateMode = table.Column<string>(type: "text", nullable: false),
                    Operation = table.Column<string>(type: "text", nullable: false),
                    ShowInUi = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDbuffs", x => x.DbuffId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaAttributeCategories",
                columns: table => new
                {
                    CategoryId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaAttributeCategories", x => x.CategoryId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaAttributes",
                columns: table => new
                {
                    AttributeId = table.Column<int>(type: "integer", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    MinAttributeId = table.Column<int>(type: "integer", nullable: true),
                    MaxAttributeId = table.Column<int>(type: "integer", nullable: true),
                    TooltipTitle = table.Column<string>(type: "text", nullable: false),
                    TooltipDescription = table.Column<string>(type: "text", nullable: false),
                    DataType = table.Column<int>(type: "integer", nullable: true),
                    DisplayWhenZero = table.Column<bool>(type: "boolean", nullable: false),
                    ChargeRechargeTimeId = table.Column<int>(type: "integer", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: false),
                    DisplayName = table.Column<string>(type: "text", nullable: false),
                    CategoryId = table.Column<int>(type: "integer", nullable: true),
                    DefaultValue = table.Column<double>(type: "double precision", nullable: false),
                    HighIsGood = table.Column<bool>(type: "boolean", nullable: false),
                    Stackable = table.Column<bool>(type: "boolean", nullable: false),
                    UnitId = table.Column<int>(type: "integer", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaAttributes", x => x.AttributeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaEffectModifiers",
                columns: table => new
                {
                    EffectId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Func = table.Column<string>(type: "text", nullable: false),
                    Domain = table.Column<string>(type: "text", nullable: false),
                    Operation = table.Column<int>(type: "integer", nullable: true),
                    ModifiedAttributeId = table.Column<int>(type: "integer", nullable: true),
                    ModifyingAttributeId = table.Column<int>(type: "integer", nullable: true),
                    GroupId = table.Column<int>(type: "integer", nullable: true),
                    SkillTypeId = table.Column<int>(type: "integer", nullable: true),
                    StoppedEffectId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaEffectModifiers", x => new { x.EffectId, x.Ordinal });
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaEffects",
                columns: table => new
                {
                    EffectId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    DisplayName = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    IsOffensive = table.Column<bool>(type: "boolean", nullable: false),
                    IsAssistance = table.Column<bool>(type: "boolean", nullable: false),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    EffectCategory = table.Column<int>(type: "integer", nullable: false),
                    IsWarpSafe = table.Column<bool>(type: "boolean", nullable: false),
                    DisallowAutoRepeat = table.Column<bool>(type: "boolean", nullable: false),
                    DurationAttributeId = table.Column<int>(type: "integer", nullable: true),
                    DischargeAttributeId = table.Column<int>(type: "integer", nullable: true),
                    RangeAttributeId = table.Column<int>(type: "integer", nullable: true),
                    FalloffAttributeId = table.Column<int>(type: "integer", nullable: true),
                    TrackingSpeedAttributeId = table.Column<int>(type: "integer", nullable: true),
                    ResistanceAttributeId = table.Column<int>(type: "integer", nullable: true),
                    FittingUsageChanceAttributeId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaEffects", x => x.EffectId);
                });

            migrationBuilder.CreateTable(
                name: "SdeDogmaUnits",
                columns: table => new
                {
                    UnitId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    DisplayName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeDogmaUnits", x => x.UnitId);
                });

            migrationBuilder.CreateTable(
                name: "SdeFactions",
                columns: table => new
                {
                    FactionId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: true),
                    MilitiaCorporationId = table.Column<int>(type: "integer", nullable: true),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: true),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    ShortDescription = table.Column<string>(type: "text", nullable: false),
                    SizeFactor = table.Column<double>(type: "double precision", nullable: false),
                    UniqueName = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeFactions", x => x.FactionId);
                });

            migrationBuilder.CreateTable(
                name: "SdeFighterAbilities",
                columns: table => new
                {
                    AbilityId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Tooltip = table.Column<string>(type: "text", nullable: false),
                    TargetMode = table.Column<string>(type: "text", nullable: false),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    DisallowInHighSec = table.Column<bool>(type: "boolean", nullable: false),
                    DisallowInLowSec = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeFighterAbilities", x => x.AbilityId);
                });

            migrationBuilder.CreateTable(
                name: "SdeFighterTypeAbilities",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: false),
                    AbilityId = table.Column<int>(type: "integer", nullable: false),
                    CooldownSeconds = table.Column<double>(type: "double precision", nullable: true),
                    ChargeCount = table.Column<int>(type: "integer", nullable: true),
                    RearmSeconds = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeFighterTypeAbilities", x => new { x.TypeId, x.Slot });
                });

            migrationBuilder.CreateTable(
                name: "SdeGraphics",
                columns: table => new
                {
                    GraphicId = table.Column<int>(type: "integer", nullable: false),
                    GraphicFile = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeGraphics", x => x.GraphicId);
                });

            migrationBuilder.CreateTable(
                name: "SdeGroups",
                columns: table => new
                {
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    CategoryId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Published = table.Column<bool>(type: "boolean", nullable: false),
                    Anchorable = table.Column<bool>(type: "boolean", nullable: false),
                    Anchored = table.Column<bool>(type: "boolean", nullable: false),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    FittableNonSingleton = table.Column<bool>(type: "boolean", nullable: false),
                    UseBasePrice = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeGroups", x => x.GroupId);
                });

            migrationBuilder.CreateTable(
                name: "SdeIcons",
                columns: table => new
                {
                    IconId = table.Column<int>(type: "integer", nullable: false),
                    IconFile = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeIcons", x => x.IconId);
                });

            migrationBuilder.CreateTable(
                name: "SdeIndustryModifierSources",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Activity = table.Column<string>(type: "text", nullable: false),
                    BonusKind = table.Column<string>(type: "text", nullable: false),
                    DogmaAttributeId = table.Column<int>(type: "integer", nullable: false),
                    FilterId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeIndustryModifierSources", x => new { x.TypeId, x.Activity, x.BonusKind, x.DogmaAttributeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeMarketGroups",
                columns: table => new
                {
                    MarketGroupId = table.Column<int>(type: "integer", nullable: false),
                    ParentGroupId = table.Column<int>(type: "integer", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    HasTypes = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeMarketGroups", x => x.MarketGroupId);
                });

            migrationBuilder.CreateTable(
                name: "SdeMetaGroups",
                columns: table => new
                {
                    MetaGroupId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    IconSuffix = table.Column<string>(type: "text", nullable: false),
                    ColorHex = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeMetaGroups", x => x.MetaGroupId);
                });

            migrationBuilder.CreateTable(
                name: "SdeNames",
                columns: table => new
                {
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    Lang = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeNames", x => new { x.Kind, x.Id, x.Lang });
                });

            migrationBuilder.CreateTable(
                name: "SdeNpcCorporations",
                columns: table => new
                {
                    CorporationId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    FactionId = table.Column<int>(type: "integer", nullable: true),
                    StationId = table.Column<int>(type: "integer", nullable: true),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: true),
                    Ticker = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    CeoId = table.Column<int>(type: "integer", nullable: true),
                    TaxRate = table.Column<double>(type: "double precision", nullable: false),
                    Size = table.Column<string>(type: "text", nullable: false),
                    Extent = table.Column<string>(type: "text", nullable: false),
                    MemberLimit = table.Column<int>(type: "integer", nullable: true),
                    MinSecurity = table.Column<double>(type: "double precision", nullable: false),
                    MinimumJoinStanding = table.Column<int>(type: "integer", nullable: true),
                    EnemyId = table.Column<int>(type: "integer", nullable: true),
                    FriendId = table.Column<int>(type: "integer", nullable: true),
                    RaceId = table.Column<int>(type: "integer", nullable: true),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    MainActivityId = table.Column<int>(type: "integer", nullable: true),
                    SecondaryActivityId = table.Column<int>(type: "integer", nullable: true),
                    Deleted = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeNpcCorporations", x => x.CorporationId);
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetResources",
                columns: table => new
                {
                    PlanetId = table.Column<long>(type: "bigint", nullable: false),
                    Power = table.Column<int>(type: "integer", nullable: false),
                    Workforce = table.Column<int>(type: "integer", nullable: false),
                    ReagentPerCycle = table.Column<int>(type: "integer", nullable: false),
                    ReagentCycleTime = table.Column<int>(type: "integer", nullable: false),
                    SecuredCapacity = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetResources", x => x.PlanetId);
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetSchematicPins",
                columns: table => new
                {
                    SchematicId = table.Column<int>(type: "integer", nullable: false),
                    PinTypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetSchematicPins", x => new { x.SchematicId, x.PinTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetSchematics",
                columns: table => new
                {
                    SchematicId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    CycleTime = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetSchematics", x => x.SchematicId);
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetSchematicTypes",
                columns: table => new
                {
                    SchematicId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    IsInput = table.Column<bool>(type: "boolean", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetSchematicTypes", x => new { x.SchematicId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdePlanetTypeResources",
                columns: table => new
                {
                    PlanetTypeId = table.Column<int>(type: "integer", nullable: false),
                    ResourceTypeId = table.Column<int>(type: "integer", nullable: false),
                    PlanetType = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdePlanetTypeResources", x => new { x.PlanetTypeId, x.ResourceTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeRaces",
                columns: table => new
                {
                    RaceId = table.Column<int>(type: "integer", nullable: false),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    ShipTypeId = table.Column<int>(type: "integer", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeRaces", x => x.RaceId);
                });

            migrationBuilder.CreateTable(
                name: "SdeRegions",
                columns: table => new
                {
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    FactionId = table.Column<int>(type: "integer", nullable: true),
                    IsWormhole = table.Column<bool>(type: "boolean", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    NebulaId = table.Column<int>(type: "integer", nullable: true),
                    WormholeClassId = table.Column<int>(type: "integer", nullable: true),
                    X = table.Column<double>(type: "double precision", nullable: false),
                    Y = table.Column<double>(type: "double precision", nullable: false),
                    Z = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeRegions", x => x.RegionId);
                });

            migrationBuilder.CreateTable(
                name: "SdeSkinLicenses",
                columns: table => new
                {
                    LicenseTypeId = table.Column<int>(type: "integer", nullable: false),
                    SkinId = table.Column<int>(type: "integer", nullable: false),
                    Duration = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSkinLicenses", x => x.LicenseTypeId);
                });

            migrationBuilder.CreateTable(
                name: "SdeSkins",
                columns: table => new
                {
                    SkinId = table.Column<int>(type: "integer", nullable: false),
                    InternalName = table.Column<string>(type: "text", nullable: false),
                    SkinMaterialId = table.Column<int>(type: "integer", nullable: true),
                    VisibleTranquility = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSkins", x => x.SkinId);
                });

            migrationBuilder.CreateTable(
                name: "SdeSkinTypes",
                columns: table => new
                {
                    SkinId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSkinTypes", x => new { x.SkinId, x.TypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeSolarSystems",
                columns: table => new
                {
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    ConstellationId = table.Column<int>(type: "integer", nullable: false),
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Security = table.Column<double>(type: "double precision", nullable: false),
                    FactionId = table.Column<int>(type: "integer", nullable: true),
                    IsWormhole = table.Column<bool>(type: "boolean", nullable: false),
                    X = table.Column<double>(type: "double precision", nullable: false),
                    Y = table.Column<double>(type: "double precision", nullable: false),
                    Z = table.Column<double>(type: "double precision", nullable: false),
                    X2D = table.Column<double>(type: "double precision", nullable: true),
                    Y2D = table.Column<double>(type: "double precision", nullable: true),
                    SecurityClass = table.Column<string>(type: "text", nullable: false),
                    WormholeClassId = table.Column<int>(type: "integer", nullable: true),
                    Border = table.Column<bool>(type: "boolean", nullable: false),
                    Corridor = table.Column<bool>(type: "boolean", nullable: false),
                    Fringe = table.Column<bool>(type: "boolean", nullable: false),
                    Hub = table.Column<bool>(type: "boolean", nullable: false),
                    International = table.Column<bool>(type: "boolean", nullable: false),
                    Regional = table.Column<bool>(type: "boolean", nullable: false),
                    Luminosity = table.Column<double>(type: "double precision", nullable: false),
                    VisualEffect = table.Column<string>(type: "text", nullable: false),
                    StarId = table.Column<int>(type: "integer", nullable: true),
                    Radius = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeSolarSystems", x => x.SolarSystemId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStargates",
                columns: table => new
                {
                    StargateId = table.Column<int>(type: "integer", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    DestinationStargateId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStargates", x => x.StargateId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStationOperations",
                columns: table => new
                {
                    OperationId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    ActivityId = table.Column<int>(type: "integer", nullable: true),
                    Description = table.Column<string>(type: "text", nullable: false),
                    ManufacturingFactor = table.Column<double>(type: "double precision", nullable: false),
                    ResearchFactor = table.Column<double>(type: "double precision", nullable: false),
                    Ratio = table.Column<double>(type: "double precision", nullable: false),
                    Border = table.Column<double>(type: "double precision", nullable: false),
                    Corridor = table.Column<double>(type: "double precision", nullable: false),
                    Fringe = table.Column<double>(type: "double precision", nullable: false),
                    Hub = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStationOperations", x => x.OperationId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStationOperationServices",
                columns: table => new
                {
                    OperationId = table.Column<int>(type: "integer", nullable: false),
                    ServiceId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStationOperationServices", x => new { x.OperationId, x.ServiceId });
                });

            migrationBuilder.CreateTable(
                name: "SdeStations",
                columns: table => new
                {
                    StationId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    ConstellationId = table.Column<int>(type: "integer", nullable: false),
                    RegionId = table.Column<int>(type: "integer", nullable: false),
                    CorporationId = table.Column<int>(type: "integer", nullable: true),
                    StationTypeId = table.Column<int>(type: "integer", nullable: true),
                    Security = table.Column<double>(type: "double precision", nullable: false),
                    ReprocessingEfficiency = table.Column<double>(type: "double precision", nullable: false),
                    ReprocessingTax = table.Column<double>(type: "double precision", nullable: false),
                    OperationId = table.Column<int>(type: "integer", nullable: true),
                    CelestialIndex = table.Column<int>(type: "integer", nullable: true),
                    OrbitId = table.Column<long>(type: "bigint", nullable: true),
                    OrbitIndex = table.Column<int>(type: "integer", nullable: true),
                    ReprocessingHangarFlag = table.Column<int>(type: "integer", nullable: true),
                    UseOperationName = table.Column<bool>(type: "boolean", nullable: false),
                    X = table.Column<double>(type: "double precision", nullable: false),
                    Y = table.Column<double>(type: "double precision", nullable: false),
                    Z = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStations", x => x.StationId);
                });

            migrationBuilder.CreateTable(
                name: "SdeStationServices",
                columns: table => new
                {
                    ServiceId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeStationServices", x => x.ServiceId);
                });

            migrationBuilder.CreateTable(
                name: "SdeTexts",
                columns: table => new
                {
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    Lang = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTexts", x => new { x.Kind, x.Id, x.Lang });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypeDogmaAttributes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    AttributeId = table.Column<int>(type: "integer", nullable: false),
                    Value = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypeDogmaAttributes", x => new { x.TypeId, x.AttributeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypeDogmaEffects",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    EffectId = table.Column<int>(type: "integer", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypeDogmaEffects", x => new { x.TypeId, x.EffectId });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypeMaterials",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    MaterialTypeId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypeMaterials", x => new { x.TypeId, x.MaterialTypeId });
                });

            migrationBuilder.CreateTable(
                name: "SdeTypes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    Volume = table.Column<double>(type: "double precision", nullable: false),
                    PackagedVolume = table.Column<double>(type: "double precision", nullable: false),
                    MetaLevel = table.Column<int>(type: "integer", nullable: true),
                    TechLevel = table.Column<int>(type: "integer", nullable: true),
                    IsRepackable = table.Column<bool>(type: "boolean", nullable: false),
                    IsDynamicType = table.Column<bool>(type: "boolean", nullable: false),
                    Radius = table.Column<double>(type: "double precision", nullable: false),
                    VariationParentTypeId = table.Column<int>(type: "integer", nullable: true),
                    SoundId = table.Column<int>(type: "integer", nullable: true),
                    ShipTreeGroupId = table.Column<int>(type: "integer", nullable: true),
                    Mass = table.Column<double>(type: "double precision", nullable: false),
                    Capacity = table.Column<double>(type: "double precision", nullable: false),
                    PortionSize = table.Column<int>(type: "integer", nullable: false),
                    BasePrice = table.Column<double>(type: "double precision", nullable: true),
                    MarketGroupId = table.Column<int>(type: "integer", nullable: true),
                    IconId = table.Column<int>(type: "integer", nullable: true),
                    GraphicId = table.Column<int>(type: "integer", nullable: true),
                    FactionId = table.Column<int>(type: "integer", nullable: true),
                    RaceId = table.Column<int>(type: "integer", nullable: true),
                    MetaGroupId = table.Column<int>(type: "integer", nullable: true),
                    Published = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SdeTypes", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "ServiceRates",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    InputPerUnit = table.Column<decimal>(type: "numeric(18,10)", precision: 18, scale: 10, nullable: false),
                    OutputPerUnit = table.Column<decimal>(type: "numeric(18,10)", precision: 18, scale: 10, nullable: false),
                    CacheReadPerUnit = table.Column<decimal>(type: "numeric(18,10)", precision: 18, scale: 10, nullable: false),
                    CacheWritePerUnit = table.Column<decimal>(type: "numeric(18,10)", precision: 18, scale: 10, nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceRates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ServiceUsage",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    InteractionId = table.Column<long>(type: "bigint", nullable: true),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    IsLocal = table.Column<bool>(type: "boolean", nullable: false),
                    UnitKind = table.Column<string>(type: "text", nullable: false),
                    InputUnits = table.Column<long>(type: "bigint", nullable: false),
                    OutputUnits = table.Column<long>(type: "bigint", nullable: false),
                    CacheReadUnits = table.Column<long>(type: "bigint", nullable: false),
                    CacheWriteUnits = table.Column<long>(type: "bigint", nullable: false),
                    UnitsAreEstimated = table.Column<bool>(type: "boolean", nullable: false),
                    DurationMs = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServiceUsage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SlackWebhooks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Url = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SlackWebhooks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StandingBuyOrders",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    TypeName = table.Column<string>(type: "text", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StandingBuyOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreMails",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoreId = table.Column<int>(type: "integer", nullable: false),
                    Direction = table.Column<string>(type: "text", nullable: false),
                    MailId = table.Column<int>(type: "integer", nullable: false),
                    PartyId = table.Column<long>(type: "bigint", nullable: false),
                    PartyName = table.Column<string>(type: "text", nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Command = table.Column<string>(type: "text", nullable: false),
                    Outcome = table.Column<string>(type: "text", nullable: false),
                    Detail = table.Column<string>(type: "text", nullable: false),
                    OrderRef = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreMails", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StorePostings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoreId = table.Column<int>(type: "integer", nullable: false),
                    PostingId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    Side = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    TrackNeed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorePostings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Stores",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false),
                    PostingId = table.Column<int>(type: "integer", nullable: false),
                    Language = table.Column<string>(type: "text", nullable: false),
                    SenderPolicy = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    ListenFrom = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    OrderLabels = table.Column<string>(type: "text", nullable: false),
                    UseCustomUsage = table.Column<bool>(type: "boolean", nullable: false),
                    CustomUsage = table.Column<string>(type: "text", nullable: false),
                    Info = table.Column<string>(type: "text", nullable: false),
                    MessageHeader = table.Column<string>(type: "text", nullable: false),
                    MessageHeaderColor = table.Column<string>(type: "text", nullable: false),
                    MessageFooter = table.Column<string>(type: "text", nullable: false),
                    MessageFooterColor = table.Column<string>(type: "text", nullable: false),
                    AutoEstimateInStock = table.Column<bool>(type: "boolean", nullable: false),
                    AutoEstimateDays = table.Column<int>(type: "integer", nullable: false),
                    LimitEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LimitUnits = table.Column<int>(type: "integer", nullable: false),
                    LimitScope = table.Column<string>(type: "text", nullable: false),
                    LimitPeriod = table.Column<string>(type: "text", nullable: false),
                    LimitPeriodCount = table.Column<int>(type: "integer", nullable: false),
                    WebEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    WebUrl = table.Column<string>(type: "text", nullable: false),
                    WebSecret = table.Column<string>(type: "text", nullable: false),
                    WebTheme = table.Column<string>(type: "text", nullable: false),
                    WebBuyerMaySwitch = table.Column<bool>(type: "boolean", nullable: false),
                    WebThemes = table.Column<string>(type: "text", nullable: false),
                    WebMailUpdates = table.Column<bool>(type: "boolean", nullable: false),
                    WebPollMinutes = table.Column<int>(type: "integer", nullable: false),
                    WebBlurb = table.Column<string>(type: "text", nullable: false),
                    WebCursor = table.Column<long>(type: "bigint", nullable: false),
                    WebGeneration = table.Column<string>(type: "text", nullable: false),
                    WebSiteVersion = table.Column<string>(type: "text", nullable: false),
                    WebLastSyncAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    WebLastError = table.Column<string>(type: "text", nullable: false),
                    WebCloudflareAccountId = table.Column<string>(type: "text", nullable: false),
                    WebWorkerName = table.Column<string>(type: "text", nullable: false),
                    WebCustomHostname = table.Column<string>(type: "text", nullable: false),
                    WebEveClientId = table.Column<string>(type: "text", nullable: false),
                    WebEveClientSecret = table.Column<string>(type: "text", nullable: false),
                    BuyAssigneeId = table.Column<long>(type: "bigint", nullable: false),
                    BuyAssigneeType = table.Column<string>(type: "text", nullable: false),
                    BuyAssigneeName = table.Column<string>(type: "text", nullable: false),
                    BuyLocationId = table.Column<long>(type: "bigint", nullable: false),
                    BuyLocationName = table.Column<string>(type: "text", nullable: false),
                    BuyLocations = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Stores", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreSenders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoreId = table.Column<int>(type: "integer", nullable: false),
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    EntityType = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreSenders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreWebAssets",
                columns: table => new
                {
                    StoreId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: false),
                    Sha256 = table.Column<string>(type: "text", nullable: false),
                    FileName = table.Column<string>(type: "text", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreWebAssets", x => new { x.StoreId, x.Kind });
                });

            migrationBuilder.CreateTable(
                name: "StoreWebEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StoreId = table.Column<int>(type: "integer", nullable: false),
                    Seq = table.Column<long>(type: "bigint", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    WebOrderId = table.Column<string>(type: "text", nullable: false),
                    BuyerId = table.Column<long>(type: "bigint", nullable: false),
                    BuyerName = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Outcome = table.Column<string>(type: "text", nullable: false),
                    Detail = table.Column<string>(type: "text", nullable: false),
                    OrderRef = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreWebEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StoreWebPushes",
                columns: table => new
                {
                    StoreId = table.Column<int>(type: "integer", nullable: false),
                    OrderId = table.Column<int>(type: "integer", nullable: false),
                    Hash = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoreWebPushes", x => new { x.StoreId, x.OrderId });
                });

            migrationBuilder.CreateTable(
                name: "StructureFittings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    Band = table.Column<string>(type: "text", nullable: false),
                    SlotIndex = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StructureFittings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Structures",
                columns: table => new
                {
                    StructureId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    SolarSystemId = table.Column<int>(type: "integer", nullable: false),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    AllianceId = table.Column<long>(type: "bigint", nullable: false),
                    X = table.Column<double>(type: "double precision", nullable: false),
                    Y = table.Column<double>(type: "double precision", nullable: false),
                    Z = table.Column<double>(type: "double precision", nullable: false),
                    NearestCelestialId = table.Column<long>(type: "bigint", nullable: false),
                    NearestCelestial = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: false),
                    FacesTowardId = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedBy = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Structures", x => x.StructureId);
                });

            migrationBuilder.CreateTable(
                name: "TrackedOrders",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Units = table.Column<int>(type: "integer", nullable: false),
                    Buyer = table.Column<string>(type: "text", nullable: false),
                    BuyerId = table.Column<long>(type: "bigint", nullable: false),
                    BuyerType = table.Column<string>(type: "text", nullable: false),
                    EstimatedDate = table.Column<string>(type: "text", nullable: true),
                    PurchasePrice = table.Column<double>(type: "double precision", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    FulfilmentSource = table.Column<string>(type: "text", nullable: false),
                    LinkedJobId = table.Column<int>(type: "integer", nullable: true),
                    LinkedJobIds = table.Column<string>(type: "text", nullable: false),
                    StockOnHand = table.Column<int>(type: "integer", nullable: false),
                    UnitsInBuild = table.Column<int>(type: "integer", nullable: false),
                    LinkedContractId = table.Column<int>(type: "integer", nullable: true),
                    LinkedContracts = table.Column<string>(type: "text", nullable: false),
                    UnitsDelivered = table.Column<int>(type: "integer", nullable: false),
                    UnitsContracted = table.Column<int>(type: "integer", nullable: false),
                    CompletedOn = table.Column<string>(type: "text", nullable: true),
                    IsPriority = table.Column<bool>(type: "boolean", nullable: false),
                    StoreId = table.Column<int>(type: "integer", nullable: false),
                    OrderRef = table.Column<string>(type: "text", nullable: false),
                    WebOrderId = table.Column<string>(type: "text", nullable: false),
                    MailUpdates = table.Column<bool>(type: "boolean", nullable: false),
                    NotifiedState = table.Column<string>(type: "text", nullable: false),
                    ContractToId = table.Column<long>(type: "bigint", nullable: false),
                    ContractToName = table.Column<string>(type: "text", nullable: false),
                    ContractToType = table.Column<string>(type: "text", nullable: false),
                    Side = table.Column<string>(type: "text", nullable: false),
                    PostingId = table.Column<int>(type: "integer", nullable: false),
                    ContractedPrice = table.Column<double>(type: "double precision", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrackedOrders", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TypePriceSnapshots",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<string>(type: "text", nullable: false),
                    MarketValue = table.Column<double>(type: "double precision", nullable: true),
                    BuildCost = table.Column<double>(type: "double precision", nullable: true),
                    ContractPrice = table.Column<double>(type: "double precision", nullable: true),
                    ReprocessValue = table.Column<double>(type: "double precision", nullable: true),
                    AcquisitionCost = table.Column<double>(type: "double precision", nullable: true),
                    ComputedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TypePriceSnapshots", x => new { x.TypeId, x.Date });
                });

            migrationBuilder.CreateTable(
                name: "UniverseNames",
                columns: table => new
                {
                    EntityId = table.Column<long>(type: "bigint", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Category = table.Column<string>(type: "text", nullable: false),
                    PulledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UniverseNames", x => x.EntityId);
                });

            migrationBuilder.CreateTable(
                name: "WalletBackfillState",
                columns: table => new
                {
                    OwnerId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerType = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Division = table.Column<int>(type: "integer", nullable: false),
                    Complete = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletBackfillState", x => new { x.OwnerId, x.OwnerType, x.Kind, x.Division });
                });

            migrationBuilder.CreateTable(
                name: "WorkerActivity",
                columns: table => new
                {
                    Key = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Running = table.Column<bool>(type: "boolean", nullable: false),
                    LastRunUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextRunUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Count = table.Column<int>(type: "integer", nullable: true),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerActivity", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "WorklistCharacterLevels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistCharacterLevels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistCorpAlts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CorporationId = table.Column<long>(type: "bigint", nullable: false),
                    CorporationName = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistCorpAlts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistIndyChars",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false),
                    Manufacturing = table.Column<bool>(type: "boolean", nullable: false),
                    Reactions = table.Column<bool>(type: "boolean", nullable: false),
                    Science = table.Column<bool>(type: "boolean", nullable: false),
                    SkillQueue = table.Column<bool>(type: "boolean", nullable: false),
                    PlanetaryIndustry = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeCorpAssets = table.Column<bool>(type: "boolean", nullable: false),
                    IncludePersonalAssets = table.Column<bool>(type: "boolean", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistIndyChars", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistIndyScopeStations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationName = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistIndyScopeStations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistInvRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    ThresholdPercent = table.Column<double>(type: "double precision", nullable: false),
                    FillTargetPercent = table.Column<double>(type: "double precision", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    IsFinalProduct = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistInvRules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistItemStates",
                columns: table => new
                {
                    Key = table.Column<string>(type: "text", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SnoozedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistItemStates", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "WorklistMarketAlts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    CharacterId = table.Column<long>(type: "bigint", nullable: false),
                    CharacterName = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistMarketAlts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorklistStationLevels",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GroupId = table.Column<int>(type: "integer", nullable: false),
                    LocationId = table.Column<long>(type: "bigint", nullable: false),
                    LocationName = table.Column<string>(type: "text", nullable: false),
                    AcceptsSurplus = table.Column<bool>(type: "boolean", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorklistStationLevels", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ZkbKillFlags",
                columns: table => new
                {
                    KillMailId = table.Column<int>(type: "integer", nullable: false),
                    SeenOnZkbAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PostedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PostResult = table.Column<string>(type: "text", nullable: false)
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

            BaselineTables.Create(migrationBuilder, postgres: true);
        }
    }
}
