using EveConsole.Localization;
using EveConsole.Services;
using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data.Legacy;

/// <summary>
/// ⛔ FROZEN. How a SQLite database was brought up to date before there were migrations: every
/// CREATE, ALTER and one-off repair that ever ran at startup, up to 0.9.20.
///
/// <para>It runs once more, on a database from before the baseline migration, so that somebody who
/// skips releases still arrives at the schema the baseline describes; <see cref="DatabaseUpgrade"/>
/// then stamps the baseline and never comes back here. Nothing is ever added to this file. A schema
/// change is a migration: see "Schema changes" in CONTRIBUTING.md.</para>
///
/// <para>Every statement is safe to run again, so a start that is killed half way simply runs it
/// all on the next one. The empty catches are part of that: SQLite has no ADD COLUMN IF NOT EXISTS,
/// and the error that swallows is the column being there already. What one of them might hide is
/// found by <see cref="SchemaRepair"/>, which compares the result with the baseline.</para>
/// </summary>
internal static class LegacySqliteSchema
{
    public static void Apply(AppDbContext db, IProgress<(double Pct, string Status)>? progress = null)
    {
        Core(db, progress);
        Sde(db);
        Hobo(db);
        foreach (var sql in TelemetryTables)  db.Database.ExecuteSqlRaw(sql);
        foreach (var sql in TelemetryIndexes) db.Database.ExecuteSqlRaw(sql);

        // EF's own names for indexes this block creates under its own. The model uses
        // those names now (HasDatabaseName), so these exist only where EF built the file
        // before it did, each a copy of an index that stays. Mirrored in LegacyPostgresSchema.
        foreach (var sql in new[]
        {
            """DROP INDEX IF EXISTS "IX_AgentInteractions_ConversationId_StartedAt" """,
            """DROP INDEX IF EXISTS "IX_AgentToolCalls_InteractionId_Sequence" """,
            """DROP INDEX IF EXISTS "IX_AlarmAlerts_Dismissed_CreatedAt" """,
            """DROP INDEX IF EXISTS "IX_AlarmEvents_AlarmId_FiredAt" """,
            """DROP INDEX IF EXISTS "IX_AlarmSeenKeys_AlarmId_FirstSeenAt" """,
            """DROP INDEX IF EXISTS "IX_EsiCorpMemberSessions_CorporationId_CharacterId_LogonDate" """,
            """DROP INDEX IF EXISTS "IX_IntelReports_Obsolete_ReportedAt" """,
            """DROP INDEX IF EXISTS "IX_IntelReports_SystemId_ReportedAt" """,
            """DROP INDEX IF EXISTS "IX_MarketRawOrders_ConfigId_TypeId_IsBuyOrder" """,
            """DROP INDEX IF EXISTS "IX_SdeAgents_LocationId" """,
            """DROP INDEX IF EXISTS "IX_SdeCelestials_SolarSystemId" """,
            """DROP INDEX IF EXISTS "IX_ServiceRates_Kind_Provider_Model" """,
            """DROP INDEX IF EXISTS "IX_StoreWebEvents_StoreId_Seq" """,
            """DROP INDEX IF EXISTS "IX_StructureFittings_StructureId_Band_SlotIndex" """,
        })
            db.Database.ExecuteSqlRaw(sql);
    }

    private static void Core(AppDbContext db, IProgress<(double Pct, string Status)>? progress)
    {
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SdeDogmaAttributeCategories" (
                "CategoryId" INTEGER NOT NULL PRIMARY KEY,
                "Name"       TEXT    NOT NULL
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SdeBuildInfos" (
                "Id"          INTEGER NOT NULL CONSTRAINT "PK_SdeBuildInfos" PRIMARY KEY,
                "BuildNumber" INTEGER NOT NULL,
                "ReleaseDate" TEXT    NOT NULL,
                "ImportedAt"  TEXT    NOT NULL
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "BackgroundWorkerStatus" (
                "Id"            INTEGER NOT NULL CONSTRAINT "PK_BackgroundWorkerStatus" PRIMARY KEY,
                "Version"       TEXT    NOT NULL DEFAULT '',
                "HostName"      TEXT    NOT NULL DEFAULT '',
                "ProcessId"     INTEGER NOT NULL DEFAULT 0,
                "Headless"      INTEGER NOT NULL DEFAULT 0,
                "LeaseTakenUtc" TEXT    NOT NULL DEFAULT '',
                "HeartbeatUtc"  TEXT    NOT NULL DEFAULT ''
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorkerActivity" (
                "Key"        TEXT    NOT NULL CONSTRAINT "PK_WorkerActivity" PRIMARY KEY,
                "Status"     TEXT    NOT NULL DEFAULT '',
                "Running"    INTEGER NOT NULL DEFAULT 0,
                "LastRunUtc" TEXT    NULL,
                "NextRunUtc" TEXT    NULL,
                "Count"      INTEGER NULL,
                "UpdatedUtc" TEXT    NOT NULL DEFAULT ''
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "Corporations" (
                "Id"                   INTEGER NOT NULL CONSTRAINT "PK_Corporations" PRIMARY KEY,
                "Name"                 TEXT    NOT NULL,
                "Ticker"               TEXT    NOT NULL,
                "AuthCharacterId"      INTEGER NOT NULL,
                "RefreshToken"         TEXT    NOT NULL DEFAULT '',
                "GrantedScopes"        TEXT    NOT NULL DEFAULT '',
                "AccessTokenExpiresAt" TEXT,
                "IsPersonal"           INTEGER NOT NULL DEFAULT 0,
                "LastUpdated"          TEXT    NOT NULL
            )
            """);
        // Net worth history — one row per owner per UTC day
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "NetWorthSnapshots" (
                "OwnerId"            INTEGER NOT NULL,
                "OwnerType"          TEXT    NOT NULL,
                "Date"               TEXT    NOT NULL,
                "AssetValue"         REAL    NOT NULL DEFAULT 0,
                "IndustryJobValue"   REAL    NOT NULL DEFAULT 0,
                "WalletBalance"      REAL    NOT NULL DEFAULT 0,
                "SellOrderValue"     REAL    NOT NULL DEFAULT 0,
                "BuyOrderEscrow"     REAL    NOT NULL DEFAULT 0,
                "ContractCollateral" REAL    NOT NULL DEFAULT 0,
                "ContractValue"      REAL    NOT NULL DEFAULT 0,
                "Total"              REAL    NOT NULL DEFAULT 0,
                "ComputedAt"         TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("OwnerId", "OwnerType", "Date")
            )
            """);

        // Per-type price history — one row per TypeId per UTC day (market / build / contract).
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "TypePriceSnapshots" (
                "TypeId"        INTEGER NOT NULL,
                "Date"          TEXT    NOT NULL,
                "MarketValue"   REAL,
                "BuildCost"     REAL,
                "ContractPrice" REAL,
                "ReprocessValue" REAL,
                "ComputedAt"    TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("TypeId", "Date")
            )
            """);
        // The reprocessing value came later; a database from before gets the column here.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TypePriceSnapshots" ADD COLUMN "ReprocessValue" REAL"""); } catch { }
        // …and the acquisition cost after that.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TypePriceSnapshots" ADD COLUMN "AcquisitionCost" REAL"""); } catch { }

        // What our own purchases paid per unit over the acquisition period; rebuilt whole
        // before each daily price snapshot (AcquisitionCosts).
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "AcquisitionCosts" (
                "TypeId"    INTEGER NOT NULL PRIMARY KEY,
                "UnitCost"  REAL    NOT NULL DEFAULT 0,
                "Units"     INTEGER NOT NULL DEFAULT 0,
                "TotalCost" REAL    NOT NULL DEFAULT 0,
                "Purchases" INTEGER NOT NULL DEFAULT 0,
                "Days"      INTEGER NOT NULL DEFAULT 30,
                "UpdatedAt" TEXT    NOT NULL DEFAULT ''
            )
            """);

        // Order Tracker — user-entered outgoing orders.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "TrackedOrders" (
                "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "Units"         INTEGER NOT NULL DEFAULT 1,
                "Buyer"         TEXT    NOT NULL DEFAULT '',
                "EstimatedDate" TEXT,
                "PurchasePrice" REAL    NOT NULL DEFAULT 0,
                "Status"        TEXT    NOT NULL DEFAULT 'pending',
                "CreatedAt"     TEXT    NOT NULL DEFAULT '',
                -- ⚠️ Listed here as well as in the ALTERs below. A fresh install creates the
                -- table complete and never runs an ALTER; omitting a column here is what makes
                -- a new install crash on a NOT NULL insert while the dev machine stays fine.
                "BuyerId"       INTEGER NOT NULL DEFAULT 0,
                "BuyerType"     TEXT    NOT NULL DEFAULT '',
                "FulfilmentSource" TEXT NOT NULL DEFAULT '',
                "LinkedJobId"      INTEGER NULL,
                "LinkedJobIds"     TEXT    NOT NULL DEFAULT '',
                "StockOnHand"      INTEGER NOT NULL DEFAULT 0,
                "UnitsInBuild"     INTEGER NOT NULL DEFAULT 0,
                "LinkedContractId" INTEGER NULL,
                "LinkedContracts"  TEXT    NOT NULL DEFAULT '',
                "UnitsDelivered"   INTEGER NOT NULL DEFAULT 0,
                "UnitsContracted"  INTEGER NOT NULL DEFAULT 0,
                "CompletedOn"      TEXT NULL,
                "StoreId"          INTEGER NOT NULL DEFAULT 0,
                "OrderRef"         TEXT    NOT NULL DEFAULT '',
                "NotifiedState"    TEXT    NOT NULL DEFAULT '',
                "ContractToId"     INTEGER NOT NULL DEFAULT 0,
                "ContractToName"   TEXT    NOT NULL DEFAULT '',
                "ContractToType"   TEXT    NOT NULL DEFAULT ''
            )
            """);

        // Hand-marked to jump the queue, for an order whose urgency the estimated date does
        // not capture. Everything it needs outranks every other order.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "IsPriority" INTEGER NOT NULL DEFAULT 0"""); } catch { }

        // Orders that arrived by EVE mail: which shop took them, and what ties the rows of
        // one multi-item order together. Zero and empty on everything entered by hand.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "StoreId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "OrderRef" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "NotifiedState" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Who the contract is made out to, when that is not the buyer.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractToId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractToName" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractToType" TEXT NOT NULL DEFAULT ''"""); } catch { }

        // The buyer became a picked character or corporation rather than typed text. Existing
        // rows keep their name with a zero id and simply do not link until re-picked.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "BuyerId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "BuyerType" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Where each pending order is expected to come from, and what delivered it. Filled by
        // OrderFulfilmentService; see the CREATE TABLE above for why they are listed twice.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "FulfilmentSource" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedJobId" INTEGER NULL"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedJobIds" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "StockOnHand" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "UnitsInBuild" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedContractId" INTEGER NULL"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "CompletedOn" TEXT NULL"""); } catch { }
        // The web site's id for an order placed there.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "WebOrderId" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "MailUpdates" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        // An order delivered over several contracts: each with the units it carries, and how
        // many of the order have been accepted and how many are waiting on the buyer.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "LinkedContracts" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "UnitsDelivered" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "UnitsContracted" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        // Orders off a store's Buy listing: the side, the listing, and what the
        // contracts ask. Mirrored for PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "Side" TEXT NOT NULL DEFAULT 'sell'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "PostingId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "TrackedOrders" ADD COLUMN "ContractedPrice" REAL NOT NULL DEFAULT 0"""); } catch { }


        // Sale Posting — postings → sections → items (see SalePostingModels.cs)
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "OrderLabels" (
                "OrderId" INTEGER NOT NULL,
                "Label"   TEXT    NOT NULL,
                PRIMARY KEY ("OrderId", "Label")
            )
            """);
        // Filtering is by label, so that is the way the index has to read.
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_OrderLabels_Label" ON "OrderLabels" ("Label")
            """);
        // The same labels, on the sales side. Keyed like SaleExclusions because a sale has no
        // row of its own — it is a wallet transaction or a contract, identified by both.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SaleLabels" (
                "Kind"   TEXT    NOT NULL,
                "SaleId" INTEGER NOT NULL,
                "Label"  TEXT    NOT NULL,
                PRIMARY KEY ("Kind", "SaleId", "Label")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_SaleLabels_Label" ON "SaleLabels" ("Label")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "Stores" (
                "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"          TEXT    NOT NULL DEFAULT '',
                "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                "CharacterName" TEXT    NOT NULL DEFAULT '',
                "PostingId"     INTEGER NOT NULL DEFAULT 0,
                "Language"      TEXT    NOT NULL DEFAULT '',
                -- ⚠️ Both default to the closed position. A shop that served everyone the
                -- moment it was created would start answering strangers before its owner had
                -- decided that was wanted, and a mail cannot be unsent.
                "SenderPolicy"  TEXT    NOT NULL DEFAULT 'List',
                "Enabled"       INTEGER NOT NULL DEFAULT 0,
                "ListenFrom"    TEXT    NOT NULL DEFAULT '',
                "IsDeleted"     INTEGER NOT NULL DEFAULT 0,
                "OrderLabels"        TEXT NOT NULL DEFAULT '',
                "UseCustomUsage"     INTEGER NOT NULL DEFAULT 0,
                "CustomUsage"        TEXT NOT NULL DEFAULT '',
                "Info"               TEXT NOT NULL DEFAULT '',
                "MessageHeader"      TEXT NOT NULL DEFAULT '',
                "MessageHeaderColor" TEXT NOT NULL DEFAULT '',
                "MessageFooter"      TEXT NOT NULL DEFAULT '',
                "MessageFooterColor" TEXT NOT NULL DEFAULT '',
                "AutoEstimateInStock" INTEGER NOT NULL DEFAULT 1,
                "AutoEstimateDays"    INTEGER NOT NULL DEFAULT 1,
                "LimitEnabled"        INTEGER NOT NULL DEFAULT 0,
                "LimitUnits"          INTEGER NOT NULL DEFAULT 1,
                "LimitScope"          TEXT    NOT NULL DEFAULT 'type',
                "LimitPeriod"         TEXT    NOT NULL DEFAULT 'all',
                "LimitPeriodCount"    INTEGER NOT NULL DEFAULT 1,

                "WebEnabled"          INTEGER NOT NULL DEFAULT 0,
                "WebUrl"              TEXT    NOT NULL DEFAULT '',
                "WebSecret"           TEXT    NOT NULL DEFAULT '',
                "WebTheme"            TEXT    NOT NULL DEFAULT 'dark',
                "WebBuyerMaySwitch"   INTEGER NOT NULL DEFAULT 1,
                "WebThemes"           TEXT    NOT NULL DEFAULT '',
                "WebMailUpdates"      INTEGER NOT NULL DEFAULT 1,
                "WebPollMinutes"      INTEGER NOT NULL DEFAULT 5,
                "WebBlurb"            TEXT    NOT NULL DEFAULT '',
                "WebCursor"           INTEGER NOT NULL DEFAULT 0,
                "WebGeneration"       TEXT    NOT NULL DEFAULT '',
                "WebSiteVersion"      TEXT    NOT NULL DEFAULT '',
                "WebLastSyncAt"       TEXT    NULL,
                "WebLastError"        TEXT    NOT NULL DEFAULT '',
                "WebCloudflareAccountId" TEXT NOT NULL DEFAULT '',
                "WebWorkerName"       TEXT    NOT NULL DEFAULT '',
                "WebCustomHostname"   TEXT    NOT NULL DEFAULT '',
                "WebEveClientId"      TEXT    NOT NULL DEFAULT '',
                "WebEveClientSecret"  TEXT    NOT NULL DEFAULT '',


                "CreatedAt"     TEXT    NOT NULL DEFAULT ''
            )
            """);
        // ⚠️ Listed in the CREATE above AND altered in here, like every other column added
        // after a table shipped. The CREATE only runs on an install that has never had the
        // table; anyone who ran the previous build already has Stores without this column,
        // and IF NOT EXISTS silently does nothing for them. That is the whole trap: it works
        // on a fresh machine and fails on every existing one.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "ListenFrom" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Deleting a store hides it rather than removing the row, so orders and messages
        // that point at it still resolve.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "IsDeleted" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        // An expected date for orders filled from stock, which have no job to take one from.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "AutoEstimateInStock" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "AutoEstimateDays" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitEnabled" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitUnits" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitScope" TEXT NOT NULL DEFAULT 'type'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitPeriod" TEXT NOT NULL DEFAULT 'all'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "LimitPeriodCount" INTEGER NOT NULL DEFAULT 1"""); } catch { }

        // Text the shop puts on every mail it sends, with a colour each.
        // Labels put on every order this store takes.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "OrderLabels" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "UseCustomUsage" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "CustomUsage" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "Info" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageHeader" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageHeaderColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageFooter" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "MessageFooterColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // The web channel. Every column has a default, so an older build that never
        // reads them keeps working against an upgraded database.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebEnabled" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebUrl" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebSecret" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebTheme" TEXT NOT NULL DEFAULT 'dark'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebBuyerMaySwitch" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebThemes" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebMailUpdates" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebPollMinutes" INTEGER NOT NULL DEFAULT 5"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebBlurb" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebCursor" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebGeneration" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebSiteVersion" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebLastSyncAt" TEXT NULL"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebLastError" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebCloudflareAccountId" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebWorkerName" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebCustomHostname" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebEveClientId" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "WebEveClientSecret" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // The language the shop speaks to buyers; empty for the app's own.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "Language" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Who a Buy listing's contracts go to, and the store's listings. Mirrored for
        // PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyAssigneeId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyAssigneeType" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyAssigneeName" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Where those contracts are to be made, when the store says.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyLocationId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyLocationName" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Every place, since a store can name several; empty reads as the one above.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Stores" ADD COLUMN "BuyLocations" TEXT NOT NULL DEFAULT ''"""); } catch { }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "StorePostings" (
                "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "StoreId"   INTEGER NOT NULL DEFAULT 0,
                "PostingId" INTEGER NOT NULL DEFAULT 0,
                "Ordinal"   INTEGER NOT NULL DEFAULT 0,
                "Side"      TEXT    NOT NULL DEFAULT 'sell',
                "Title"     TEXT    NOT NULL DEFAULT '',
                "TrackNeed" INTEGER NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_StorePostings_StoreId" ON "StorePostings" ("StoreId")
            """);
        // A Buy listing that takes only what the worklist still needs. In the CREATE too.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "StorePostings" ADD COLUMN "TrackNeed" INTEGER NOT NULL DEFAULT 0"""); } catch { }


        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ScheduledTasks" (
                "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"             TEXT    NOT NULL DEFAULT '',
                "Enabled"          INTEGER NOT NULL DEFAULT 1,
                "Kind"             TEXT    NOT NULL DEFAULT 'weekly',
                "IntervalMinutes"  INTEGER NOT NULL DEFAULT 60,
                "DaysOfWeek"       INTEGER NOT NULL DEFAULT 127,
                "TimeOfDayMinutes" INTEGER NOT NULL DEFAULT 0,
                "DayOfMonth"       INTEGER NOT NULL DEFAULT 1,
                "MonthOfYear"      INTEGER NOT NULL DEFAULT 1,
                "SkipIfMissed"     INTEGER NOT NULL DEFAULT 0,
                "TaskType"         TEXT    NOT NULL DEFAULT 'slack_post',
                "Config"           TEXT    NOT NULL DEFAULT '',
                "LastRunUtc"       TEXT    NULL,
                "LastResult"       TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SlackWebhooks" (
                "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT    NOT NULL DEFAULT '',
                "Url"  TEXT    NOT NULL DEFAULT ''
            )
            """);
        // Discord's named webhooks, the same shape as Slack's. Mirrored in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "DiscordWebhooks" (
                "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT    NOT NULL DEFAULT '',
                "Url"  TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "StoreSenders" (
                "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "StoreId"    INTEGER NOT NULL DEFAULT 0,
                "EntityId"   INTEGER NOT NULL DEFAULT 0,
                "EntityType" TEXT    NOT NULL DEFAULT '',
                "Name"       TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "StoreMails" (
                "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "StoreId"   INTEGER NOT NULL DEFAULT 0,
                "Direction" TEXT    NOT NULL DEFAULT 'in',
                "MailId"    INTEGER NOT NULL DEFAULT 0,
                "PartyId"   INTEGER NOT NULL DEFAULT 0,
                "PartyName" TEXT    NOT NULL DEFAULT '',
                "Subject"   TEXT    NOT NULL DEFAULT '',
                "Body"      TEXT    NOT NULL DEFAULT '',
                "Command"   TEXT    NOT NULL DEFAULT '',
                "Outcome"   TEXT    NOT NULL DEFAULT '',
                "Detail"    TEXT    NOT NULL DEFAULT '',
                "OrderRef"  TEXT    NOT NULL DEFAULT '',
                "At"        TEXT    NOT NULL DEFAULT ''
            )
            """);
        // ⚠️ Deliberately NOT unique any more. It began as a unique index to stop a mail
        // being answered twice, but that put the rule in the wrong place: a reply that fails
        // because ESI refused it should be retried, and a unique row made the first failure
        // permanent. StoreMailService decides what may be retried — only the commands that
        // create nothing — and each attempt is a row, so the history is visible and the
        // attempt count is countable. Dropped first, because existing installs have the
        // unique version.
        db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_StoreMails_In" """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_StoreMails_In"
            ON "StoreMails" ("StoreId", "MailId", "Direction")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_StoreMails_Store_At" ON "StoreMails" ("StoreId", "At")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SalePostings" (
                "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"             TEXT    NOT NULL DEFAULT '',
                "Scope"            TEXT    NOT NULL DEFAULT 'Everywhere',
                "LocationId"       INTEGER,
                "LocationName"     TEXT    NOT NULL DEFAULT '',
                "PricingBasis"      TEXT    NOT NULL DEFAULT 'Build',
                "PricePercent"      REAL    NOT NULL DEFAULT 110,
                "MarketStationId"   INTEGER,
                "MarketStationName" TEXT    NOT NULL DEFAULT '',
                "MarketPriceType"   TEXT    NOT NULL DEFAULT 'Sell',
                "ShowInStock"       INTEGER NOT NULL DEFAULT 1,
                "ShowInBuild"       INTEGER NOT NULL DEFAULT 1,
                "ShowReserved"      INTEGER NOT NULL DEFAULT 1,
                "IncludeCompletionDate" INTEGER NOT NULL DEFAULT 0,
                "OnlyPackaged"      INTEGER NOT NULL DEFAULT 0,
                "ColorByState"      INTEGER NOT NULL DEFAULT 0,
                "ColorInStock"      TEXT    NOT NULL DEFAULT '#4a9a5a',
                "ColorInBuild"      TEXT    NOT NULL DEFAULT '#c8a84b',
                "ColorNone"         TEXT    NOT NULL DEFAULT '#888899',
                "ShowNeed"          INTEGER NOT NULL DEFAULT 1
            )
            """);
        // Existing installs created before the Market-basis reworked to station pricing.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "MarketStationId" INTEGER"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "MarketStationName" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "MarketPriceType" TEXT NOT NULL DEFAULT 'Sell'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "IncludeCompletionDate" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "OnlyPackaged" INTEGER NOT NULL DEFAULT 0"""); } catch { }

        // Colour, which only EVE mail shows. ⚠️ In the CREATEs above as well as here — the
        // CREATE runs only where the table has never existed, and the ALTER only where it has.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorByState" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorInStock" TEXT NOT NULL DEFAULT '#4a9a5a'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorInBuild" TEXT NOT NULL DEFAULT '#c8a84b'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ColorNone" TEXT NOT NULL DEFAULT '#888899'"""); } catch { }
        // Whether a Buy listing that tracks need shows sellers how much is still wanted.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostings" ADD COLUMN "ShowNeed" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingSections" ADD COLUMN "Color" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // One colour became two: the heading and the rows under it. The old single value was
        // the heading's, so it moves there. Guarded on HeaderColor being empty so it runs
        // once and never overwrites anything set since.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingSections" ADD COLUMN "HeaderColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingSections" ADD COLUMN "RowColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""UPDATE "SalePostingSections" SET "HeaderColor" = "Color" WHERE "HeaderColor" = '' AND "Color" <> ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingItems" ADD COLUMN "Color" TEXT NOT NULL DEFAULT ''"""); } catch { }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SalePostingSections" (
                "Id"                INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "PostingId"         INTEGER NOT NULL DEFAULT 0,
                "Name"              TEXT    NOT NULL DEFAULT '',
                "Prefix"            TEXT    NOT NULL DEFAULT '',
                "OverrideScope"     INTEGER NOT NULL DEFAULT 0,
                "Scope"             TEXT    NOT NULL DEFAULT 'Everywhere',
                "LocationId"        INTEGER,
                "LocationName"      TEXT    NOT NULL DEFAULT '',
                "OverridePricing"   INTEGER NOT NULL DEFAULT 0,
                "PricingBasis"      TEXT    NOT NULL DEFAULT 'Build',
                "PricePercent"      REAL    NOT NULL DEFAULT 110,
                "MarketStationId"   INTEGER,
                "MarketStationName" TEXT    NOT NULL DEFAULT '',
                "MarketPriceType"   TEXT    NOT NULL DEFAULT 'Sell',
                "OverrideOnlyPackaged" INTEGER NOT NULL DEFAULT 0,
                "OnlyPackaged"      INTEGER NOT NULL DEFAULT 0,
                "Color"             TEXT    NOT NULL DEFAULT '',
                "HeaderColor"       TEXT    NOT NULL DEFAULT '',
                "RowColor"          TEXT    NOT NULL DEFAULT ''
            )
            """);
        // Existing installs created before section-level overrides.
        foreach (var col in new[] {
            """ALTER TABLE "SalePostingSections" ADD COLUMN "Prefix" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "OverrideScope" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "Scope" TEXT NOT NULL DEFAULT 'Everywhere'""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "LocationId" INTEGER""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "LocationName" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "OverridePricing" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "PricingBasis" TEXT NOT NULL DEFAULT 'Build'""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "PricePercent" REAL NOT NULL DEFAULT 110""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "MarketStationId" INTEGER""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "MarketStationName" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "MarketPriceType" TEXT NOT NULL DEFAULT 'Sell'""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "OverrideOnlyPackaged" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SalePostingSections" ADD COLUMN "OnlyPackaged" INTEGER NOT NULL DEFAULT 0""",
        }) { try { db.Database.ExecuteSqlRaw(col); } catch { } }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SalePostingItems" (
                "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "SectionId"        INTEGER NOT NULL DEFAULT 0,
                "TypeId"           INTEGER NOT NULL DEFAULT 0,
                "NameOverride"     TEXT,
                "NamePrefix"       TEXT,
                "InStockOverride"  INTEGER,
                "InBuildOverride"  INTEGER,
                "ReservedOverride" INTEGER,
                "Color"            TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SalePostingPosts" (
                "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "PostingId"     INTEGER NOT NULL DEFAULT 0,
                "Ordinal"       INTEGER NOT NULL DEFAULT 0,
                "PostType"      TEXT    NOT NULL DEFAULT 'Summary',
                "Name"          TEXT    NOT NULL DEFAULT '',
                "StaticContent" TEXT,
                "Header"        TEXT    NOT NULL DEFAULT '',
                "Footer"        TEXT    NOT NULL DEFAULT '',
                "HeaderColor"   TEXT    NOT NULL DEFAULT '',
                "FooterColor"   TEXT    NOT NULL DEFAULT ''
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "Header" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "Footer" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "HeaderColor" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SalePostingPosts" ADD COLUMN "FooterColor" TEXT NOT NULL DEFAULT ''"""); } catch { }

        // Places a posting lists whatever is found in. Mirrored for PostgreSQL in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SalePostingLocations" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "PostingId"   INTEGER NOT NULL DEFAULT 0,
                "Ordinal"     INTEGER NOT NULL DEFAULT 0,
                "StationId"   INTEGER NOT NULL DEFAULT 0,
                "OwnerType"   TEXT    NOT NULL DEFAULT '',
                "OwnerId"     INTEGER NOT NULL DEFAULT 0,
                "Flag"        TEXT    NOT NULL DEFAULT '',
                "ContainerId" INTEGER NOT NULL DEFAULT 0,
                "Path"        TEXT    NOT NULL DEFAULT '',
                "Title"       TEXT    NOT NULL DEFAULT ''
            )
            """);

        // Market price history — on-demand ESI fetch cache
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketTypeHistories" (
                "RegionId"   INTEGER NOT NULL,
                "TypeId"     INTEGER NOT NULL,
                "Date"       TEXT    NOT NULL,
                "Average"    REAL    NOT NULL,
                "Highest"    REAL    NOT NULL,
                "Lowest"     REAL    NOT NULL,
                "Volume"     INTEGER NOT NULL,
                "OrderCount" INTEGER NOT NULL,
                PRIMARY KEY ("RegionId", "TypeId", "Date")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketHistoryFetches" (
                "RegionId"  INTEGER NOT NULL,
                "TypeId"    INTEGER NOT NULL,
                "FetchedAt" TEXT    NOT NULL,
                "HadData"   INTEGER NOT NULL DEFAULT 1,
                PRIMARY KEY ("RegionId", "TypeId")
            )
            """);
        // HadData added later — backfill on existing DBs.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketHistoryFetches" ADD COLUMN "HadData" INTEGER NOT NULL DEFAULT 1"""); }
        catch { /* column already present */ }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "PriceHistoryRegions" (
                "RegionId"   INTEGER NOT NULL CONSTRAINT "PK_PriceHistoryRegions" PRIMARY KEY,
                "RegionName" TEXT    NOT NULL
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketLevelGroups" (
                "Id"              INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"            TEXT    NOT NULL DEFAULT '',
                "StationId"       INTEGER NOT NULL DEFAULT 0,
                "StationName"     TEXT    NOT NULL DEFAULT '',
                "MarketSourceId"  INTEGER,
                "MaxPriceOverPct" REAL,
                "CollectionId"    INTEGER,
                "Multiplier"      INTEGER NOT NULL DEFAULT 1
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketLevelItems" (
                "Id"             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "GroupId"        INTEGER NOT NULL DEFAULT 0,
                "TypeId"         INTEGER NOT NULL DEFAULT 0,
                "TargetQuantity" INTEGER NOT NULL DEFAULT 1
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "InvLevelGroups" (
                "Id"                     INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"                   TEXT    NOT NULL DEFAULT '',
                "Multiplier"             INTEGER NOT NULL DEFAULT 1,
                "Scope"                  TEXT    NOT NULL DEFAULT 'Everywhere',
                "LocationId"             INTEGER,
                "LocationName"           TEXT    NOT NULL DEFAULT '',
                "IncludeAssets"          INTEGER NOT NULL DEFAULT 1,
                "IncludeIndustryJobs"    INTEGER NOT NULL DEFAULT 0,
                "IncludeMarketBuyOrders" INTEGER NOT NULL DEFAULT 0,
                "IncludeContractsBuying" INTEGER NOT NULL DEFAULT 0,
                "IncludeMarketSellOrders" INTEGER NOT NULL DEFAULT 0,
                "IncludeContractsSelling" INTEGER NOT NULL DEFAULT 0,
                "PackagedOnly"           INTEGER NOT NULL DEFAULT 0,
                "CollectionId"           INTEGER
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "InvLevelItems" (
                "Id"             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "GroupId"        INTEGER NOT NULL DEFAULT 0,
                "TypeId"         INTEGER NOT NULL DEFAULT 0,
                "TargetQuantity" INTEGER NOT NULL DEFAULT 1
            )
            """);

        // Final products are flagged on the RULE, not the item — one rule covers a whole
        // group, which is the grain people set it at. An interim build put the flag on the
        // item and it moved the same day, but any database opened in between kept the column:
        // unmapped, always zero, and indistinguishable from a setting when read straight off
        // the database. Fresh installs never had it, so this only tidies those few.
        //
        // Throws "no such column" everywhere else, which is the success case. Safe to drop:
        // no index, view or trigger refers to it, and every value is zero.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelItems" DROP COLUMN "IsFinalProduct" """); } catch { }

        // Packaged-only arrived after the table did, so an existing database needs it added.
        // Throws "duplicate column" on one that already has it, which is the success case.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelGroups" ADD COLUMN "PackagedOnly" INTEGER NOT NULL DEFAULT 0"""); } catch { }

        // Sell orders and contracts we are selling through, later still. Off for every
        // existing group, so nothing a level already reads changes. Mirrored in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelGroups" ADD COLUMN "IncludeMarketSellOrders" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "InvLevelGroups" ADD COLUMN "IncludeContractsSelling" INTEGER NOT NULL DEFAULT 0"""); } catch { }

        // ── Collections (new tables + alter existing tables) ─────────────
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketLevelCollections" (
                "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT    NOT NULL DEFAULT ''
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "InvLevelCollections" (
                "Id"   INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT    NOT NULL DEFAULT ''
            )
            """);

        progress?.Report((20, ShellText.SplashCharacterTables));
        // ── Polled-data tables — drop old names, create Esi* names ──────────

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCallRecords" (
                "OwnerId"        INTEGER NOT NULL,
                "OwnerType"      TEXT    NOT NULL,
                "Endpoint"       TEXT    NOT NULL,
                "LastCalledAt"   TEXT    NOT NULL,
                "LastStatusCode" INTEGER NOT NULL DEFAULT 200,
                PRIMARY KEY ("OwnerId", "OwnerType", "Endpoint")
            )
            """);

        // When the server said its copy goes stale. Polling shortly after that beats polling
        // on a clock of our own, which drifts against it and can miss by nearly a full cache.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCallRecords" ADD COLUMN "ExpiresAt" TEXT"""); } catch { }
        // Revalidation: the ETag from the last response, sent back as If-None-Match.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCallRecords" ADD COLUMN "ETag" TEXT"""); } catch { }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ApiTimerSettings" (
                "Key"             TEXT    NOT NULL,
                "IntervalSeconds" INTEGER NOT NULL DEFAULT 3600,
                PRIMARY KEY ("Key")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiWalletBalances" (
                "OwnerId"   INTEGER NOT NULL,
                "OwnerType" TEXT    NOT NULL,
                "Division"  INTEGER NOT NULL,
                "Balance"   TEXT    NOT NULL DEFAULT '0',
                "UpdatedAt" TEXT    NOT NULL,
                PRIMARY KEY ("OwnerId", "OwnerType", "Division")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCharacterAttributes" (
                "CharacterId"               INTEGER NOT NULL CONSTRAINT "PK_EsiCharacterAttributes" PRIMARY KEY,
                "Charisma"                  INTEGER NOT NULL DEFAULT 0,
                "Intelligence"              INTEGER NOT NULL DEFAULT 0,
                "Memory"                    INTEGER NOT NULL DEFAULT 0,
                "Perception"                INTEGER NOT NULL DEFAULT 0,
                "Willpower"                 INTEGER NOT NULL DEFAULT 0,
                "BonusRemaps"               INTEGER NOT NULL DEFAULT 0,
                "LastRemapDate"             TEXT,
                "AccruingRemapCooldownDate" TEXT,
                "UpdatedAt"                 TEXT    NOT NULL
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCloneStates" (
                "CharacterId"           INTEGER NOT NULL CONSTRAINT "PK_EsiCloneStates" PRIMARY KEY,
                "HomeLocationId"        INTEGER,
                "HomeLocationType"      TEXT,
                "LastCloneJumpDate"     TEXT,
                "LastStationChangeDate" TEXT,
                "UpdatedAt"             TEXT    NOT NULL
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCharacterFatigues" (
                "CharacterId"           INTEGER NOT NULL CONSTRAINT "PK_EsiCharacterFatigues" PRIMARY KEY,
                "LastJumpDate"          TEXT,
                "JumpFatigueExpireDate" TEXT,
                "LastUpdateDate"        TEXT,
                "UpdatedAt"             TEXT    NOT NULL
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiSkills" (
                "CharacterId"        INTEGER NOT NULL,
                "SkillId"            INTEGER NOT NULL,
                "TrainedSkillLevel"  INTEGER NOT NULL DEFAULT 0,
                "ActiveSkillLevel"   INTEGER NOT NULL DEFAULT 0,
                "SkillpointsInSkill" INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CharacterId", "SkillId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiSkillQueue" (
                "CharacterId"     INTEGER NOT NULL,
                "QueuePosition"   INTEGER NOT NULL,
                "SkillId"         INTEGER NOT NULL DEFAULT 0,
                "FinishedLevel"   INTEGER NOT NULL DEFAULT 0,
                "TrainingStartSp" INTEGER NOT NULL DEFAULT 0,
                "LevelStartSp"    INTEGER NOT NULL DEFAULT 0,
                "LevelEndSp"      INTEGER NOT NULL DEFAULT 0,
                "StartDate"       TEXT,
                "FinishDate"      TEXT,
                PRIMARY KEY ("CharacterId", "QueuePosition")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiJumpClones" (
                "JumpCloneId"  INTEGER NOT NULL CONSTRAINT "PK_EsiJumpClones" PRIMARY KEY,
                "CharacterId"  INTEGER NOT NULL,
                "LocationId"   INTEGER NOT NULL DEFAULT 0,
                "LocationType" TEXT    NOT NULL DEFAULT '',
                "Name"         TEXT
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiJumpCloneImplants" (
                "JumpCloneId" INTEGER NOT NULL,
                "TypeId"      INTEGER NOT NULL,
                PRIMARY KEY ("JumpCloneId", "TypeId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiImplants" (
                "CharacterId" INTEGER NOT NULL,
                "TypeId"      INTEGER NOT NULL,
                PRIMARY KEY ("CharacterId", "TypeId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiWalletJournal" (
                "EsiId"         INTEGER NOT NULL,
                "OwnerId"       INTEGER NOT NULL,
                "OwnerType"     TEXT    NOT NULL,
                "Division"      INTEGER,
                "Date"          TEXT    NOT NULL,
                "RefType"       TEXT    NOT NULL DEFAULT '',
                "FirstPartyId"  INTEGER,
                "SecondPartyId" INTEGER,
                "Amount"        TEXT    NOT NULL DEFAULT '0',
                "Balance"       TEXT    NOT NULL DEFAULT '0',
                "Description"   TEXT,
                "Reason"        TEXT,
                "Tax"           TEXT,
                "TaxReceiverId" INTEGER,
                "ContextId"     INTEGER,
                "ContextIdType" TEXT,
                PRIMARY KEY ("OwnerId", "OwnerType", "EsiId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiWalletTransactions" (
                "TransactionId" INTEGER NOT NULL,
                "OwnerId"       INTEGER NOT NULL,
                "OwnerType"     TEXT    NOT NULL,
                "Division"      INTEGER,
                "Date"          TEXT    NOT NULL,
                "ClientId"      INTEGER NOT NULL DEFAULT 0,
                "LocationId"    INTEGER NOT NULL DEFAULT 0,
                "Quantity"      INTEGER NOT NULL DEFAULT 0,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "UnitPrice"     TEXT    NOT NULL DEFAULT '0',
                "IsBuy"         INTEGER NOT NULL DEFAULT 0,
                "IsPersonal"    INTEGER NOT NULL DEFAULT 0,
                "JournalRefId"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("OwnerId", "OwnerType", "TransactionId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiIndustryJobs" (
                "JobId"                INTEGER NOT NULL,
                "OwnerId"              INTEGER NOT NULL,
                "OwnerType"            TEXT    NOT NULL,
                "InstallerId"          INTEGER NOT NULL DEFAULT 0,
                "FacilityId"           INTEGER NOT NULL DEFAULT 0,
                "StationId"            INTEGER NOT NULL DEFAULT 0,
                "ActivityId"           INTEGER NOT NULL DEFAULT 0,
                "BlueprintId"          INTEGER NOT NULL DEFAULT 0,
                "BlueprintTypeId"      INTEGER NOT NULL DEFAULT 0,
                "BlueprintLocationId"  INTEGER NOT NULL DEFAULT 0,
                "OutputLocationId"     INTEGER NOT NULL DEFAULT 0,
                "Runs"                 INTEGER NOT NULL DEFAULT 0,
                "Cost"                 TEXT    NOT NULL DEFAULT '0',
                "LicensedRuns"         INTEGER,
                "Probability"          REAL,
                "ProductTypeId"        INTEGER,
                "Status"               TEXT    NOT NULL DEFAULT '',
                "Duration"             INTEGER NOT NULL DEFAULT 0,
                "StartDate"            TEXT    NOT NULL,
                "EndDate"              TEXT    NOT NULL,
                "PauseDate"            TEXT,
                "CompletedDate"        TEXT,
                "CompletedCharacterId" INTEGER,
                "SuccessfulRuns"       INTEGER,
                PRIMARY KEY ("OwnerId", "OwnerType", "JobId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMarketOrders" (
                "OrderId"       INTEGER NOT NULL,
                "OwnerId"       INTEGER NOT NULL,
                "OwnerType"     TEXT    NOT NULL,
                "IsHistory"     INTEGER NOT NULL DEFAULT 0,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "LocationId"    INTEGER NOT NULL DEFAULT 0,
                "VolumeTotal"   INTEGER NOT NULL DEFAULT 0,
                "VolumeRemain"  INTEGER NOT NULL DEFAULT 0,
                "MinVolume"     INTEGER NOT NULL DEFAULT 0,
                "Price"         TEXT    NOT NULL DEFAULT '0',
                "IsBuyOrder"    INTEGER NOT NULL DEFAULT 0,
                "Duration"      INTEGER NOT NULL DEFAULT 0,
                "Issued"        TEXT    NOT NULL,
                "Range"         TEXT    NOT NULL DEFAULT '',
                "Escrow"        TEXT,
                "IsCorporation" INTEGER,
                "RegionId"      INTEGER,
                "State"         TEXT,
                PRIMARY KEY ("OwnerId", "OwnerType", "OrderId", "IsHistory")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiContracts" (
                "ContractId"          INTEGER NOT NULL,
                "OwnerId"             INTEGER NOT NULL,
                "OwnerType"           TEXT    NOT NULL,
                "IssuerId"            INTEGER NOT NULL DEFAULT 0,
                "IssuerCorporationId" INTEGER NOT NULL DEFAULT 0,
                "AssigneeId"          INTEGER,
                "AcceptorId"          INTEGER,
                "StartLocationId"     INTEGER,
                "EndLocationId"       INTEGER,
                "Type"                TEXT    NOT NULL DEFAULT '',
                "Status"              TEXT    NOT NULL DEFAULT '',
                "Title"               TEXT,
                "ForCorporation"      INTEGER NOT NULL DEFAULT 0,
                "Availability"        TEXT    NOT NULL DEFAULT '',
                "DateIssued"          TEXT    NOT NULL,
                "DateExpired"         TEXT,
                "DateAccepted"        TEXT,
                "DateCompleted"       TEXT,
                "DaysToComplete"      INTEGER NOT NULL DEFAULT 0,
                "Price"               TEXT    NOT NULL DEFAULT '0',
                "Reward"              TEXT    NOT NULL DEFAULT '0',
                "Collateral"          TEXT    NOT NULL DEFAULT '0',
                "Buyout"              TEXT    NOT NULL DEFAULT '0',
                "Volume"              TEXT    NOT NULL DEFAULT '0',
                "RegionId"            INTEGER NOT NULL DEFAULT 0,
                "ItemsPulled"         INTEGER NOT NULL DEFAULT 0,
                "ItemsStatus"         INTEGER NOT NULL DEFAULT 0,
                "StatusChangedAfter"  TEXT,
                PRIMARY KEY ("OwnerId", "OwnerType", "ContractId")
            )
            """);
        // Columns added for the contracts feature — backfill on existing DBs.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "RegionId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "ItemsPulled" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "ItemsStatus" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        // What dates a deletion, which ESI does not — see ContractLag. Mirrored for
        // PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiContracts" ADD COLUMN "StatusChangedAfter" TEXT"""); } catch { }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiContractItems" (
                "ContractId"         INTEGER NOT NULL,
                "RecordId"           INTEGER NOT NULL,
                "TypeId"             INTEGER NOT NULL DEFAULT 0,
                "Quantity"           INTEGER NOT NULL DEFAULT 0,
                "IsIncluded"         INTEGER NOT NULL DEFAULT 0,
                "IsSingleton"        INTEGER NOT NULL DEFAULT 0,
                "RawQuantity"        INTEGER,
                "IsBlueprintCopy"    INTEGER,
                "MaterialEfficiency" INTEGER,
                "TimeEfficiency"     INTEGER,
                "Runs"               INTEGER,
                PRIMARY KEY ("ContractId", "RecordId")
            )
            """);
        // Corporation contracts issued by another corporation were, in July 2026, marked
        // pulled without a call on the belief that ESI would not serve their items — a
        // belief the data contradicted, so the sweep now asks. The rows that belief marked
        // — pulled, no items, no answer recorded — go back to it here. Once ESI has
        // answered, the status is on the row and it is left alone, so this is safe to run
        // on every start. Mirrored for PostgreSQL in LegacyPostgresSchema.
        try
        {
            db.Database.ExecuteSqlRaw("""
                UPDATE "EsiContracts" SET "ItemsPulled" = 0
                WHERE "OwnerType" = 'corporation' AND "IssuerCorporationId" <> "OwnerId"
                  AND "ItemsPulled" = 1 AND "ItemsStatus" = 0
                  AND "Type" IN ('item_exchange', 'auction', 'courier')
                  AND NOT EXISTS (SELECT 1 FROM "EsiContractItems" i WHERE i."ContractId" = "EsiContracts"."ContractId")
                """);
        }
        catch { }

        // Persistent id→name cache, shared with the Industry Browser (which also creates it
        // on demand). Names are immutable so rows are kept across sessions.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "UniverseNames" (
                "EntityId" INTEGER NOT NULL,
                "Name"     TEXT    NOT NULL DEFAULT '',
                "Category" TEXT    NOT NULL DEFAULT '',
                "PulledAt" TEXT,
                PRIMARY KEY ("EntityId")
            )
            """);
        // Added after the table shipped — existing installs need the column grafted on.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "UniverseNames" ADD COLUMN "PulledAt" TEXT"""); }
        catch { /* already present */ }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WalletBackfillState" (
                "OwnerId"   INTEGER NOT NULL,
                "OwnerType" TEXT    NOT NULL,
                "Kind"      TEXT    NOT NULL,
                "Division"  INTEGER NOT NULL,
                "Complete"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("OwnerId", "OwnerType", "Kind", "Division")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ContractPrices" (
                "TypeId"      INTEGER NOT NULL,
                "BestPrice"   TEXT,
                "Avg30Best"   TEXT,
                "ActiveCount" INTEGER NOT NULL DEFAULT 0,
                "SampleDays"  INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt"   TEXT    NOT NULL DEFAULT '',
                "ContractCount30" INTEGER,
                PRIMARY KEY ("TypeId")
            )
            """);
        // Null on the rows already there; the contract price check lets those through
        // until the next rebuild counts them.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractPrices" ADD COLUMN "ContractCount30" INTEGER"""); } catch { }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ContractBpcPrices" (
                "TypeId"      INTEGER NOT NULL,
                "Me"          INTEGER NOT NULL,
                "BestPerRun"  TEXT,
                "Avg30PerRun" TEXT,
                "LastPerRun"  TEXT,
                "LastSeenAt"  TEXT,
                "ActiveCount" INTEGER NOT NULL DEFAULT 0,
                "SampleDays"  INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt"   TEXT    NOT NULL DEFAULT '',
                "ContractCount30" INTEGER,
                PRIMARY KEY ("TypeId","Me")
            )
            """);
        // Contracts seen in the averaging period, for the minimum; null until the next pass.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractBpcPrices" ADD COLUMN "ContractCount30" INTEGER"""); } catch { }
        // Fallback price for a BPC nobody has listed lately. Both nullable, and the table is
        // rebuilt on the next contract pass, so an existing database needs no backfill.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractBpcPrices" ADD COLUMN "LastPerRun" TEXT"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ContractBpcPrices" ADD COLUMN "LastSeenAt" TEXT"""); } catch { }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "PriceOverrides" (
                "TypeId"        INTEGER NOT NULL,
                "TypeName"      TEXT    NOT NULL DEFAULT '',
                "BuildCost"     TEXT,
                "MarketValue"   TEXT,
                "ContractValue" TEXT,
                "UpdatedAt"     TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("TypeId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiAssets" (
                "OwnerId"         INTEGER NOT NULL,
                "OwnerType"       TEXT    NOT NULL,
                "ItemId"          INTEGER NOT NULL,
                "TypeId"          INTEGER NOT NULL DEFAULT 0,
                "LocationId"      INTEGER NOT NULL DEFAULT 0,
                "LocationType"    TEXT    NOT NULL DEFAULT '',
                "LocationFlag"    TEXT    NOT NULL DEFAULT '',
                "Quantity"        INTEGER NOT NULL DEFAULT 0,
                "IsSingleton"     INTEGER NOT NULL DEFAULT 0,
                "IsBlueprintCopy" INTEGER,
                "RootLocationId"   INTEGER NOT NULL DEFAULT 0,
                "RootLocationType" TEXT    NOT NULL DEFAULT '',
                "SolarSystemId"    INTEGER NULL,
                "RegionId"         INTEGER NULL,
                "Pending"          TEXT    NULL,
                "PendingFrom"      TEXT    NULL,
                PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
            )
            """);

        // The asset poll as ESI gave it, kept so that what has happened since can be
        // written on top of EsiAssets again whenever it changes — see AssetActivity. The
        // same columns as EsiAssets, less the two that mark what was written on top.
        // Not an entity: only AssetActivity reads it, in SQL. Mirrored in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiAssetsPolled" (
                "OwnerId"          INTEGER NOT NULL,
                "OwnerType"        TEXT    NOT NULL,
                "ItemId"           INTEGER NOT NULL,
                "TypeId"           INTEGER NOT NULL DEFAULT 0,
                "LocationId"       INTEGER NOT NULL DEFAULT 0,
                "LocationType"     TEXT    NOT NULL DEFAULT '',
                "LocationFlag"     TEXT    NOT NULL DEFAULT '',
                "Quantity"         INTEGER NOT NULL DEFAULT 0,
                "IsSingleton"      INTEGER NOT NULL DEFAULT 0,
                "IsBlueprintCopy"  INTEGER,
                "RootLocationId"   INTEGER NOT NULL DEFAULT 0,
                "RootLocationType" TEXT    NOT NULL DEFAULT '',
                "SolarSystemId"    INTEGER NULL,
                "RegionId"         INTEGER NULL,
                PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
            )
            """);

        // When each market order was first and last seen open. Mirrored in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketOrderSightings" (
                "OrderId"     INTEGER NOT NULL PRIMARY KEY,
                "FirstSeenAt" TEXT    NOT NULL,
                "LastSeenAt"  TEXT    NOT NULL
            )
            """);

        // When each owner's assets were current. Mirrored in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "AssetSnapshots" (
                "OwnerId"    INTEGER NOT NULL,
                "OwnerType"  TEXT    NOT NULL,
                "Kind"       TEXT    NOT NULL,
                "AsOf"       TEXT    NOT NULL,
                "PolledAt"   TEXT    NOT NULL,
                "AppliedKey" TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("OwnerId", "OwnerType", "Kind")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiBlueprints" (
                "OwnerId"            INTEGER NOT NULL,
                "OwnerType"          TEXT    NOT NULL,
                "ItemId"             INTEGER NOT NULL,
                "TypeId"             INTEGER NOT NULL DEFAULT 0,
                "LocationId"         INTEGER NOT NULL DEFAULT 0,
                "LocationFlag"       TEXT    NOT NULL DEFAULT '',
                "Quantity"           INTEGER NOT NULL DEFAULT 0,
                "TimeEfficiency"     INTEGER NOT NULL DEFAULT 0,
                "MaterialEfficiency" INTEGER NOT NULL DEFAULT 0,
                "Runs"               INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("OwnerId", "OwnerType", "ItemId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMining" (
                "CharacterId"   INTEGER NOT NULL,
                "Date"          TEXT    NOT NULL,
                "SolarSystemId" INTEGER NOT NULL,
                "TypeId"        INTEGER NOT NULL,
                "Quantity"      INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CharacterId", "Date", "SolarSystemId", "TypeId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiNotifications" (
                "CharacterId"    INTEGER NOT NULL,
                "NotificationId" INTEGER NOT NULL,
                "Type"           TEXT    NOT NULL DEFAULT '',
                "SenderId"       INTEGER NOT NULL DEFAULT 0,
                "SenderType"     TEXT    NOT NULL DEFAULT '',
                "Timestamp"      TEXT    NOT NULL,
                "IsRead"         INTEGER NOT NULL DEFAULT 0,
                "Text"           TEXT,
                PRIMARY KEY ("CharacterId", "NotificationId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiContacts" (
                "OwnerId"     INTEGER NOT NULL,
                "OwnerType"   TEXT    NOT NULL,
                "ContactId"   INTEGER NOT NULL,
                "ContactType" TEXT    NOT NULL DEFAULT '',
                "Standing"    REAL    NOT NULL DEFAULT 0,
                "IsWatched"   INTEGER NOT NULL DEFAULT 0,
                "IsBlocked"   INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("OwnerId", "OwnerType", "ContactId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiKillMailRefs" (
                "OwnerId"      INTEGER NOT NULL,
                "OwnerType"    TEXT    NOT NULL,
                "KillMailId"   INTEGER NOT NULL,
                "KillMailHash" TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("OwnerId", "OwnerType", "KillMailId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiPlanetaryColonies" (
                "CharacterId"   INTEGER NOT NULL,
                "PlanetId"      INTEGER NOT NULL,
                "PlanetType"    TEXT    NOT NULL DEFAULT '',
                "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                "LastUpdate"    TEXT    NOT NULL,
                "NumPins"       INTEGER NOT NULL DEFAULT 0,
                "UpgradeLevel"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CharacterId", "PlanetId")
            )
            """);

        // The battles the user defined and kept. Mirrored for PostgreSQL in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SavedBattles" (
                "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"       TEXT    NOT NULL DEFAULT '',
                "Definition" TEXT    NOT NULL DEFAULT '',
                "UpdatedAt"  TEXT    NOT NULL
            )
            """);

        // ── Client layouts ──────────────────────────────────────────────────
        // Mirrored for PostgreSQL in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ClientLayouts" (
                "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"       TEXT    NOT NULL DEFAULT '',
                "Definition" TEXT    NOT NULL DEFAULT '',
                "UpdatedAt"  TEXT    NOT NULL
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ClientLayoutDevices" (
                "Id"             TEXT    NOT NULL PRIMARY KEY,
                "Name"           TEXT    NOT NULL DEFAULT '',
                "PlacementOn"    INTEGER NOT NULL DEFAULT 0,
                "Applied"        TEXT    NOT NULL DEFAULT '',
                "SeenCharacters" TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ClientLayoutProfiles" (
                "Id"       INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "DeviceId" TEXT    NOT NULL DEFAULT '',
                "Name"     TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ClientLayoutMonitors" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "DeviceId"    TEXT    NOT NULL DEFAULT '',
                "ProfileId"   INTEGER NOT NULL DEFAULT 0,
                "HardwareKey" TEXT    NOT NULL DEFAULT '',
                "LayoutId"    INTEGER NULL,
                "FullMonitor" INTEGER NOT NULL DEFAULT 0,
                "PanelStart"  TEXT    NOT NULL DEFAULT 'WithConsole'
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "ClientLayoutMonitors" ADD COLUMN "ProfileId" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_ClientLayoutMonitors_DeviceId_HardwareKey" """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ClientLayoutMonitors_DeviceId_ProfileId_HardwareKey"
                ON "ClientLayoutMonitors" ("DeviceId", "ProfileId", "HardwareKey")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ClientLayoutCharacters" (
                "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "MonitorId"     INTEGER NOT NULL DEFAULT 0,
                "AreaId"        TEXT    NOT NULL DEFAULT '',
                "CharacterName" TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_ClientLayoutCharacters_MonitorId"
                ON "ClientLayoutCharacters" ("MonitorId")
            """);

        // ── Hauls ticked off at a loop's stops ──────────────────────────────
        // Held only until the asset poll catches up. Mirrored for PostgreSQL in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "HaulMarks" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "PilotId"     INTEGER NOT NULL DEFAULT 0,
                "FromId"      INTEGER NOT NULL DEFAULT 0,
                "ToId"        INTEGER NOT NULL DEFAULT 0,
                "TypeId"      INTEGER NOT NULL DEFAULT 0,
                "Units"       INTEGER NOT NULL DEFAULT 0,
                "OwnerType"   TEXT    NOT NULL DEFAULT 'character',
                "OwnerId"     INTEGER NOT NULL DEFAULT 0,
                "PickedAt"    TEXT    NOT NULL,
                "DeliveredAt" TEXT    NULL
            )
            """);

        // ── What is in our courier contracts, entered by hand ───────────────
        // ESI never lists a courier's cargo. Mirrored for PostgreSQL in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "CourierCargo" (
                "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ContractId" INTEGER NOT NULL DEFAULT 0,
                "FromId"     INTEGER NOT NULL DEFAULT 0,
                "ToId"       INTEGER NOT NULL DEFAULT 0,
                "TypeId"     INTEGER NOT NULL DEFAULT 0,
                "Quantity"   INTEGER NOT NULL DEFAULT 0,
                "OwnerType"  TEXT    NOT NULL DEFAULT 'character',
                "OwnerId"    INTEGER NOT NULL DEFAULT 0,
                "AddedAt"    TEXT    NOT NULL
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_CourierCargo_ContractId" ON "CourierCargo" ("ContractId")
            """);

        // ── Planetary Industry: colony layouts ──────────────────────────────
        // One colony replaced whole, in one transaction, whenever the colony list
        // reports a new last_update. Mirrored for PostgreSQL in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiPlanetaryLayouts" (
                "CharacterId" INTEGER NOT NULL,
                "PlanetId"    INTEGER NOT NULL,
                "LastUpdate"  TEXT    NOT NULL,
                "FetchedAt"   TEXT    NOT NULL,
                CONSTRAINT "PK_EsiPlanetaryLayouts" PRIMARY KEY ("CharacterId", "PlanetId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiPlanetaryPins" (
                "CharacterId"            INTEGER NOT NULL,
                "PlanetId"               INTEGER NOT NULL,
                "PinId"                  INTEGER NOT NULL,
                "TypeId"                 INTEGER NOT NULL DEFAULT 0,
                "SchematicId"            INTEGER NULL,
                "InstallTime"            TEXT    NULL,
                "ExpiryTime"             TEXT    NULL,
                "LastCycleStart"         TEXT    NULL,
                "Latitude"               REAL    NOT NULL DEFAULT 0,
                "Longitude"              REAL    NOT NULL DEFAULT 0,
                "ExtractorProductTypeId" INTEGER NULL,
                "ExtractorCycleTime"     INTEGER NULL,
                "ExtractorQtyPerCycle"   INTEGER NULL,
                "ExtractorHeadRadius"    REAL    NULL,
                "ExtractorHeadCount"     INTEGER NOT NULL DEFAULT 0,
                CONSTRAINT "PK_EsiPlanetaryPins" PRIMARY KEY ("CharacterId", "PlanetId", "PinId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiPlanetaryPinContents" (
                "CharacterId" INTEGER NOT NULL,
                "PlanetId"    INTEGER NOT NULL,
                "PinId"       INTEGER NOT NULL,
                "TypeId"      INTEGER NOT NULL,
                "Amount"      INTEGER NOT NULL DEFAULT 0,
                CONSTRAINT "PK_EsiPlanetaryPinContents" PRIMARY KEY ("CharacterId", "PlanetId", "PinId", "TypeId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiPlanetaryRoutes" (
                "CharacterId"      INTEGER NOT NULL,
                "PlanetId"         INTEGER NOT NULL,
                "RouteId"          INTEGER NOT NULL,
                "SourcePinId"      INTEGER NOT NULL DEFAULT 0,
                "DestinationPinId" INTEGER NOT NULL DEFAULT 0,
                "ContentTypeId"    INTEGER NOT NULL DEFAULT 0,
                "Quantity"         REAL    NOT NULL DEFAULT 0,
                "Waypoints"        TEXT    NOT NULL DEFAULT '',
                CONSTRAINT "PK_EsiPlanetaryRoutes" PRIMARY KEY ("CharacterId", "PlanetId", "RouteId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiPlanetaryLinks" (
                "CharacterId"      INTEGER NOT NULL,
                "PlanetId"         INTEGER NOT NULL,
                "SourcePinId"      INTEGER NOT NULL,
                "DestinationPinId" INTEGER NOT NULL,
                "LinkLevel"        INTEGER NOT NULL DEFAULT 0,
                CONSTRAINT "PK_EsiPlanetaryLinks" PRIMARY KEY ("CharacterId", "PlanetId", "SourcePinId", "DestinationPinId")
            )
            """);

        // What left and arrived between two snapshots of a colony, and the tax rate each
        // planet was learned to charge from it. See PiTaxLearning.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "PiColonyMovements" (
                "Id"          INTEGER NOT NULL CONSTRAINT "PK_PiColonyMovements" PRIMARY KEY AUTOINCREMENT,
                "CharacterId" INTEGER NOT NULL DEFAULT 0,
                "PlanetId"    INTEGER NOT NULL DEFAULT 0,
                "FromUpdate"  TEXT    NOT NULL DEFAULT '',
                "ToUpdate"    TEXT    NOT NULL DEFAULT '',
                "TypeId"      INTEGER NOT NULL DEFAULT 0,
                "Removed"     INTEGER NOT NULL DEFAULT 0,
                "Added"       INTEGER NOT NULL DEFAULT 0
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "PiPlanetTaxRates" (
                "PlanetId"    INTEGER NOT NULL CONSTRAINT "PK_PiPlanetTaxRates" PRIMARY KEY,
                "Rate"        REAL    NOT NULL DEFAULT 0,
                "LearnedAt"   TEXT    NOT NULL DEFAULT '',
                "JournalId"   INTEGER NOT NULL DEFAULT 0,
                "CharacterId" INTEGER NOT NULL DEFAULT 0,
                "Source"      TEXT    NOT NULL DEFAULT '',
                "Units"       INTEGER NOT NULL DEFAULT 0
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiAgentResearch" (
                "CharacterId"     INTEGER NOT NULL,
                "AgentId"         INTEGER NOT NULL,
                "SkillTypeId"     INTEGER NOT NULL DEFAULT 0,
                "StartedAt"       TEXT    NOT NULL,
                "PointsPerDay"    REAL    NOT NULL DEFAULT 0,
                "RemainderPoints" REAL    NOT NULL DEFAULT 0,
                PRIMARY KEY ("CharacterId", "AgentId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiLoyaltyPoints" (
                "CharacterId"   INTEGER NOT NULL,
                "CorporationId" INTEGER NOT NULL,
                "Points"        INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CharacterId", "CorporationId")
            )
            """);

        // ── LP store ────────────────────────────────────────────────────────
        // Offers are public and exist nowhere in the SDE, so ESI is the only source.
        //
        // Keyed on (CorporationId, OfferId). Offer ids are NOT unique across
        // corporations — id 3414 is the same offer in Perkone's, Lai Dai's and Federal
        // Navy Academy's stores — and the first cut of these tables keyed on OfferId
        // alone, which aborted the sweep on the second corporation with a UNIQUE
        // violation. SQLite cannot alter a primary key, so the tables are dropped and
        // rebuilt. They hold nothing but a re-fetchable cache, refreshed daily.
        // Guarded so it happens once, on a database still carrying the old key. Written
        // unguarded at first, it wiped the catalogue on every launch and forced a fresh
        // sweep each start — the tab vanished after every restart until the sweep caught
        // up again.
        int legacyLpSchema = 0;
        try
        {
            legacyLpSchema = db.Database.SqlQueryRaw<int>("""
                SELECT CAST(COUNT(*) AS INTEGER) AS "Value" FROM sqlite_master
                WHERE type = 'table'
                  AND name = 'EsiLpStoreOfferItems'
                  AND sql NOT LIKE '%CorporationId%'
                """).AsEnumerable().First();
        }
        catch { /* table absent on a fresh database — nothing to migrate */ }

        if (legacyLpSchema > 0)
        {
            db.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "EsiLpStoreOfferItems" """);
            db.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "EsiLpStoreOffers" """);
            try { db.Database.ExecuteSqlRaw("""DELETE FROM "EsiLpStoreCorps" """); } catch { }
        }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiLpStoreOffers" (
                "CorporationId" INTEGER NOT NULL,
                "OfferId"       INTEGER NOT NULL,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "Quantity"      INTEGER NOT NULL DEFAULT 0,
                "LpCost"        INTEGER NOT NULL DEFAULT 0,
                "IskCost"       INTEGER NOT NULL DEFAULT 0,
                "AkCost"        INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt"     TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("CorporationId", "OfferId")
            )
            """);
        // The Item Browser looks these up by type, not by corporation.
        db.Database.ExecuteSqlRaw(
            """CREATE INDEX IF NOT EXISTS "IX_EsiLpStoreOffers_Type" ON "EsiLpStoreOffers" ("TypeId")""");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiLpStoreOfferItems" (
                "CorporationId" INTEGER NOT NULL,
                "OfferId"       INTEGER NOT NULL,
                "TypeId"        INTEGER NOT NULL,
                "Quantity"      INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CorporationId", "OfferId", "TypeId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "LpCorpValues" (
                "CorporationId" INTEGER NOT NULL PRIMARY KEY,
                "IskPerLp"      REAL    NOT NULL DEFAULT 0,
                "MedianIskPerLp" REAL   NOT NULL DEFAULT 0,
                "ValuedOffers"  INTEGER NOT NULL DEFAULT 0,
                "TotalOffers"   INTEGER NOT NULL DEFAULT 0,
                "BestIskPerLp"  REAL    NOT NULL DEFAULT 0,
                "BestTypeId"    INTEGER NOT NULL DEFAULT 0,
                "ComputedAt"    TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "LpCorpValueSnapshots" (
                "CorporationId" INTEGER NOT NULL,
                "Date"          TEXT    NOT NULL,
                "IskPerLp"      REAL    NOT NULL DEFAULT 0,
                "MedianIskPerLp" REAL   NOT NULL DEFAULT 0,
                "ValuedOffers"  INTEGER NOT NULL DEFAULT 0,
                "ComputedAt"    TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("CorporationId", "Date")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiLpStoreCorps" (
                "CorporationId" INTEGER NOT NULL PRIMARY KEY,
                "HasStore"      INTEGER NOT NULL DEFAULT 0,
                "OfferCount"    INTEGER NOT NULL DEFAULT 0,
                "LastCheckedAt" TEXT    NULL
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMedals" (
                "Id"            INTEGER NOT NULL CONSTRAINT "PK_EsiMedals" PRIMARY KEY AUTOINCREMENT,
                "CharacterId"   INTEGER NOT NULL,
                "MedalId"       INTEGER NOT NULL DEFAULT 0,
                "CorporationId" INTEGER NOT NULL DEFAULT 0,
                "IssuerId"      INTEGER NOT NULL DEFAULT 0,
                "Date"          TEXT    NOT NULL,
                "Reason"        TEXT    NOT NULL DEFAULT '',
                "Status"        TEXT    NOT NULL DEFAULT ''
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiStandings" (
                "OwnerId"   INTEGER NOT NULL,
                "OwnerType" TEXT    NOT NULL,
                "FromId"    INTEGER NOT NULL,
                "FromType"  TEXT    NOT NULL DEFAULT '',
                "Standing"  REAL    NOT NULL DEFAULT 0,
                PRIMARY KEY ("OwnerId", "OwnerType", "FromId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiTitles" (
                "CharacterId" INTEGER NOT NULL,
                "TitleId"     INTEGER NOT NULL,
                "Name"        TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("CharacterId", "TitleId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiRoles" (
                "CharacterId" INTEGER NOT NULL,
                "Role"        TEXT    NOT NULL,
                "RoleType"    TEXT    NOT NULL,
                PRIMARY KEY ("CharacterId", "Role", "RoleType")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiFittings" (
                "CharacterId" INTEGER NOT NULL,
                "FittingId"   INTEGER NOT NULL,
                "Name"        TEXT    NOT NULL DEFAULT '',
                "Description" TEXT    NOT NULL DEFAULT '',
                "ShipTypeId"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CharacterId", "FittingId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiFittingItems" (
                "Id"        INTEGER NOT NULL CONSTRAINT "PK_EsiFittingItems" PRIMARY KEY AUTOINCREMENT,
                "FittingId" INTEGER NOT NULL,
                "TypeId"    INTEGER NOT NULL DEFAULT 0,
                "Flag"      TEXT    NOT NULL DEFAULT '',
                "Quantity"  INTEGER NOT NULL DEFAULT 0
            )
            """);

        progress?.Report((45, ShellText.SplashCorporationTables));
        // ── Corp tables ───────────────────────────────────────────────────────

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpDivisions" (
                "CorporationId" INTEGER NOT NULL,
                "Division"      INTEGER NOT NULL,
                "DivisionType"  TEXT    NOT NULL,
                "Name"          TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("CorporationId", "Division", "DivisionType")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMembers" (
                "CorporationId" INTEGER NOT NULL,
                "CharacterId"   INTEGER NOT NULL,
                PRIMARY KEY ("CorporationId", "CharacterId")
            )
            """);

        // Current member-tracking values, overwritten on each poll.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMemberTracking" (
                "CorporationId" INTEGER NOT NULL,
                "CharacterId"   INTEGER NOT NULL,
                "StartDate"     TEXT,
                "LogonDate"     TEXT,
                "LogoffDate"    TEXT,
                "LocationId"    INTEGER,
                "ShipTypeId"    INTEGER,
                "BaseId"        INTEGER,
                "UpdatedAt"     TEXT NOT NULL DEFAULT '',
                PRIMARY KEY ("CorporationId", "CharacterId")
            )
            """);

        // Accumulated login history — one row per distinct logon we observe. The unique
        // index is what makes repeated polls idempotent: the same logon seen again is
        // rejected rather than duplicated.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMemberSessions" (
                "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "CorporationId" INTEGER NOT NULL,
                "CharacterId"   INTEGER NOT NULL,
                "LogonDate"     TEXT    NOT NULL,
                "LogoffDate"    TEXT,
                "LocationId"    INTEGER,
                "ShipTypeId"    INTEGER,
                "RecordedAt"    TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_EsiCorpMemberSessions_Key"
            ON "EsiCorpMemberSessions" ("CorporationId", "CharacterId", "LogonDate")
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMemberRoles" (
                "CorporationId" INTEGER NOT NULL,
                "CharacterId"   INTEGER NOT NULL,
                "Role"          TEXT    NOT NULL,
                "RoleType"      TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "CharacterId", "Role", "RoleType")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpTitles" (
                "CorporationId" INTEGER NOT NULL,
                "TitleId"       INTEGER NOT NULL,
                "Name"          TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("CorporationId", "TitleId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMedals" (
                "CorporationId" INTEGER NOT NULL,
                "MedalId"       INTEGER NOT NULL,
                "Title"         TEXT    NOT NULL DEFAULT '',
                "Description"   TEXT    NOT NULL DEFAULT '',
                "CreatorId"     INTEGER NOT NULL DEFAULT 0,
                "CreatedAt"     TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "MedalId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpStructures" (
                "CorporationId"      INTEGER NOT NULL,
                "StructureId"        INTEGER NOT NULL,
                "Name"               TEXT    NOT NULL DEFAULT '',
                "TypeId"             INTEGER NOT NULL DEFAULT 0,
                "SystemId"           INTEGER NOT NULL DEFAULT 0,
                "ProfileId"          INTEGER,
                "State"              TEXT    NOT NULL DEFAULT '',
                "StateTimerStart"    TEXT,
                "StateTimerEnd"      TEXT,
                "UnanchorsAt"        TEXT,
                "FuelExpires"        TEXT,
                "NextReinforceApply" TEXT,
                "NextReinforceHour"  INTEGER,
                "ReinforceHour"      INTEGER,
                PRIMARY KEY ("CorporationId", "StructureId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiStructureNames" (
                "StructureId"   INTEGER NOT NULL PRIMARY KEY,
                "Name"          TEXT    NOT NULL DEFAULT '',
                "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                "OwnerId"       INTEGER NOT NULL DEFAULT 0,
                "AllianceId"    INTEGER NOT NULL DEFAULT 0,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "X"             REAL    NOT NULL DEFAULT 0,
                "Y"             REAL    NOT NULL DEFAULT 0,
                "Z"             REAL    NOT NULL DEFAULT 0,
                "NearestCelestialId" INTEGER NOT NULL DEFAULT 0,
                "NearestCelestial"   TEXT    NOT NULL DEFAULT '',
                "Status"        INTEGER NOT NULL DEFAULT 0,
                "PulledAt"      TEXT    NOT NULL DEFAULT '2000-01-01T00:00:00+00:00'
            )
            """);
        foreach (var col in new[] {
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "OwnerId" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "AllianceId" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "TypeId" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "X" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "Y" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "Z" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "NearestCelestialId" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "NearestCelestial" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "EsiStructureNames" ADD COLUMN "Status" INTEGER NOT NULL DEFAULT 0""",
        }) { try { db.Database.ExecuteSqlRaw(col); } catch { } }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiStructureNameFailures" (
                "StructureId" INTEGER NOT NULL PRIMARY KEY,
                "FailedAt"    TEXT    NOT NULL DEFAULT '2000-01-01T00:00:00+00:00',
                "StatusCode"  INTEGER NOT NULL DEFAULT 0
            )
            """);
        // Celestial positions for nearest-structure labelling. Normally created/populated by the
        // SDE import; created here (empty) so queries don't fail before the user re-imports.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SdeCelestials" (
                "ItemId"        INTEGER NOT NULL PRIMARY KEY,
                "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "Kind"          INTEGER NOT NULL DEFAULT 0,
                "X"             REAL    NOT NULL DEFAULT 0,
                "Y"             REAL    NOT NULL DEFAULT 0,
                "Z"             REAL    NOT NULL DEFAULT 0,
                "Name"          TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_SdeCelestials_System" ON "SdeCelestials" ("SolarSystemId")""");

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpStarbases" (
                "CorporationId"   INTEGER NOT NULL,
                "StarbaseId"      INTEGER NOT NULL,
                "TypeId"          INTEGER NOT NULL DEFAULT 0,
                "SystemId"        INTEGER NOT NULL DEFAULT 0,
                "MoonId"          INTEGER NOT NULL DEFAULT 0,
                "State"           TEXT    NOT NULL DEFAULT '',
                "UnanchorAt"      TEXT,
                "ReinforcedUntil" TEXT,
                "OnlinedSince"    TEXT,
                PRIMARY KEY ("CorporationId", "StarbaseId")
            )
            """);

        // Corp Structures: each structure's services, each tower's settings, and the fuel
        // in every bay with the reading its current run started from — see CorpFuelBay.
        // Mirrored for PostgreSQL in LegacyPostgresSchema.Tables.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpStructureServices" (
                "CorporationId" INTEGER NOT NULL,
                "StructureId"   INTEGER NOT NULL,
                "Name"          TEXT    NOT NULL,
                "State"         TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("CorporationId", "StructureId", "Name")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpStarbaseDetails" (
                "CorporationId"            INTEGER NOT NULL,
                "StarbaseId"               INTEGER NOT NULL,
                "AllowAllianceMembers"     INTEGER NOT NULL DEFAULT 0,
                "AllowCorporationMembers"  INTEGER NOT NULL DEFAULT 0,
                "Anchor"                   TEXT    NOT NULL DEFAULT '',
                "Unanchor"                 TEXT    NOT NULL DEFAULT '',
                "Online"                   TEXT    NOT NULL DEFAULT '',
                "Offline"                  TEXT    NOT NULL DEFAULT '',
                "FuelBayTake"              TEXT    NOT NULL DEFAULT '',
                "FuelBayView"              TEXT    NOT NULL DEFAULT '',
                "AttackIfAtWar"            INTEGER NOT NULL DEFAULT 0,
                "AttackIfSecurityDropping" INTEGER NOT NULL DEFAULT 0,
                "AttackSecurityThreshold"  REAL,
                "AttackStandingThreshold"  REAL,
                "UseAllianceStandings"     INTEGER NOT NULL DEFAULT 0,
                "PulledAt"                 TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "StarbaseId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpFuelBays" (
                "CorporationId"    INTEGER NOT NULL,
                "LocationId"       INTEGER NOT NULL,
                "TypeId"           INTEGER NOT NULL,
                "Quantity"         INTEGER NOT NULL DEFAULT 0,
                "SeenAt"           TEXT    NOT NULL,
                "BaselineQuantity" INTEGER NOT NULL DEFAULT 0,
                "BaselineAt"       TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "LocationId", "TypeId")
            )
            """);
        // The fit each structure type should carry, per corporation (Corp Structures →
        // Config). Mirrored in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "CorpStructureFits" (
                "CorporationId"   INTEGER NOT NULL,
                "StructureTypeId" INTEGER NOT NULL,
                "FitSource"       TEXT    NOT NULL DEFAULT '',
                "FitId"           INTEGER NOT NULL DEFAULT 0,
                "FitOwnerId"      INTEGER NOT NULL DEFAULT 0,
                "FitName"         TEXT    NOT NULL DEFAULT '',
                "Items"           TEXT    NOT NULL DEFAULT '',
                "ItemsAt"         TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "StructureTypeId")
            )
            """);
        // Skyhooks (Corp Structures) and mercenary dens (Mercenary Dens). Mirrored in
        // LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpSkyhooks" (
                "CorporationId"      INTEGER NOT NULL,
                "SkyhookId"          INTEGER NOT NULL,
                "PlanetId"           INTEGER NOT NULL DEFAULT 0,
                "State"              TEXT    NOT NULL DEFAULT '',
                "IsActive"           INTEGER NOT NULL DEFAULT 0,
                "EffectiveWorkforce" INTEGER,
                "ReinforcedUntil"    TEXT,
                "TheftStart"         TEXT,
                "TheftEnd"           TEXT,
                "PulledAt"           TEXT,
                PRIMARY KEY ("CorporationId", "SkyhookId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpSkyhookReagents" (
                "CorporationId"  INTEGER NOT NULL,
                "SkyhookId"      INTEGER NOT NULL,
                "TypeId"         INTEGER NOT NULL,
                "SecuredStock"   INTEGER NOT NULL DEFAULT 0,
                "UnsecuredStock" INTEGER NOT NULL DEFAULT 0,
                "LastCycle"      TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "SkyhookId", "TypeId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MumbleServers" (
                "Id"                 INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"               TEXT    NOT NULL DEFAULT '',
                "Host"               TEXT    NOT NULL DEFAULT '',
                "Port"               INTEGER NOT NULL DEFAULT 64738,
                "Username"           TEXT    NOT NULL DEFAULT '',
                "Tokens"             TEXT    NOT NULL DEFAULT '',
                "TrustedCertificate" TEXT    NOT NULL DEFAULT '',
                "AutoConnect"        INTEGER NOT NULL DEFAULT 0,
                "WhisperKey"         INTEGER NOT NULL DEFAULT 0,
                "ShoutKey"           INTEGER NOT NULL DEFAULT 0,
                "SelfMuted"          INTEGER NOT NULL DEFAULT 0,
                "SelfDeafened"       INTEGER NOT NULL DEFAULT 0,
                "LastChannel"        TEXT    NOT NULL DEFAULT '',
                "VoiceActivated"     INTEGER NOT NULL DEFAULT 0,
                "TalkTargets"        TEXT NOT NULL DEFAULT '',
                "MuteKey"            INTEGER NOT NULL DEFAULT 0,
                "DeafenKey"          INTEGER NOT NULL DEFAULT 0,
                "PickKey"            INTEGER NOT NULL DEFAULT 0,
                "PickLinks"          INTEGER NOT NULL DEFAULT 0,
                "PickSubchannels"    INTEGER NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MumbleUserVolumes" (
                "ServerId" INTEGER NOT NULL DEFAULT 0,
                "UserKey"  TEXT    NOT NULL DEFAULT '',
                "Volume"   REAL    NOT NULL DEFAULT 1,
                "LocalMute"  INTEGER NOT NULL DEFAULT 0,
                "IgnoreText" INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("ServerId", "UserKey")
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "VoiceActivated" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "TalkTargets" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "MuteKey" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "DeafenKey" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "PickKey" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "PickLinks" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleServers" ADD COLUMN "PickSubchannels" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleUserVolumes" ADD COLUMN "LocalMute" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleUserVolumes" ADD COLUMN "IgnoreText" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MumbleDirectMessages" (
                "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ServerId"   INTEGER NOT NULL DEFAULT 0,
                "Sender"     TEXT    NOT NULL DEFAULT '',
                "Body"       TEXT    NOT NULL DEFAULT '',
                "SentAt"     TEXT    NOT NULL DEFAULT '',
                "IsOutgoing" INTEGER NOT NULL DEFAULT 0,
                "PeerKey"    TEXT    NOT NULL DEFAULT '',
                "PeerName"   TEXT    NOT NULL DEFAULT '',
                "IsRead"     INTEGER NOT NULL DEFAULT 0,
                "IsAlert"    INTEGER NOT NULL DEFAULT 0
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "PeerKey" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "PeerName" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "IsRead" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MumbleDirectMessages" ADD COLUMN "IsAlert" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_MumbleDirectMessages_Peer" ON "MumbleDirectMessages" ("ServerId", "PeerKey", "Id")""");
        // Which characters are one player's, as a connector last gave them: see LinkedCharacterStore.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "LinkedSources" (
                "Source"      TEXT    NOT NULL PRIMARY KEY,
                "Label"       TEXT    NOT NULL DEFAULT '',
                "GeneratedAt" TEXT    NOT NULL DEFAULT '',
                "ImportedAt"  TEXT    NOT NULL DEFAULT '',
                "Accounts"    INTEGER NOT NULL DEFAULT 0,
                "Characters"  INTEGER NOT NULL DEFAULT 0
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "LinkedSources" ADD COLUMN "Label" TEXT NOT NULL DEFAULT '' """); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "LinkedAccounts" (
                "Source"          TEXT    NOT NULL DEFAULT '',
                "AccountId"       INTEGER NOT NULL DEFAULT 0,
                "Name"            TEXT    NOT NULL DEFAULT '',
                "MainCharacterId" INTEGER NULL,
                PRIMARY KEY ("Source", "AccountId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "LinkedCharacters" (
                "Source"        TEXT    NOT NULL DEFAULT '',
                "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                "AccountId"     INTEGER NOT NULL DEFAULT 0,
                "Name"          TEXT    NOT NULL DEFAULT '',
                "IsMain"        INTEGER NOT NULL DEFAULT 0,
                "CorporationId" INTEGER NOT NULL DEFAULT 0,
                "AllianceId"    INTEGER NULL,
                "TokenValid"    INTEGER NULL,
                PRIMARY KEY ("Source", "CharacterId")
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_LinkedCharacters_Account" ON "LinkedCharacters" ("Source", "AccountId")""");
        // The connectors the user set up, each with its key (hidden from the AI agent): see ConnectorService.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "Connectors" (
                "Id"              INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Url"             TEXT    NOT NULL DEFAULT '',
                "Name"            TEXT    NOT NULL DEFAULT '',
                "Key"             TEXT    NOT NULL DEFAULT '',
                "CharacterId"     INTEGER NOT NULL DEFAULT 0,
                "CharacterName"   TEXT    NOT NULL DEFAULT '',
                "Capabilities"    TEXT    NOT NULL DEFAULT '',
                "Offers"          TEXT    NOT NULL DEFAULT '',
                "Corporations"    TEXT    NOT NULL DEFAULT '',
                "Alliances"       TEXT    NOT NULL DEFAULT '',
                "Functions"       TEXT    NOT NULL DEFAULT '',
                "FunctionsChosen" INTEGER NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IrcServers" (
                "Id"                 INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"               TEXT    NOT NULL DEFAULT '',
                "Host"               TEXT    NOT NULL DEFAULT '',
                "Port"               INTEGER NOT NULL DEFAULT 6697,
                "Tls"                INTEGER NOT NULL DEFAULT 1,
                "Nickname"           TEXT    NOT NULL DEFAULT '',
                "Username"           TEXT    NOT NULL DEFAULT '',
                "RealName"           TEXT    NOT NULL DEFAULT '',
                "LoginKind"          INTEGER NOT NULL DEFAULT 0,
                "Account"            TEXT    NOT NULL DEFAULT '',
                "TrustedCertificate" TEXT    NOT NULL DEFAULT '',
                "AlertWords"         TEXT    NOT NULL DEFAULT '',
                "AwayMessage"        TEXT    NOT NULL DEFAULT '',
                "OnConnect"          TEXT    NOT NULL DEFAULT '',
                "AutoConnect"        INTEGER NOT NULL DEFAULT 0,
                "StsHost"            TEXT    NOT NULL DEFAULT '',
                "StsPort"            INTEGER NOT NULL DEFAULT 0,
                "StsUntil"           TEXT    NOT NULL DEFAULT '',
                "AvatarUrl"          TEXT    NOT NULL DEFAULT ''
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "AutoConnect" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "StsHost" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "StsPort" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "StsUntil" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcServers" ADD COLUMN "AvatarUrl" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IrcChannels" (
                "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ServerId"  INTEGER NOT NULL DEFAULT 0,
                "Name"      TEXT    NOT NULL DEFAULT '',
                "AutoJoin"  INTEGER NOT NULL DEFAULT 1,
                "Left"      INTEGER NOT NULL DEFAULT 0,
                "AlertMode" INTEGER NOT NULL DEFAULT 1,
                "RoomType"  INTEGER NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_IrcChannels_Name" ON "IrcChannels" ("ServerId", "Name")""");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IrcMessages" (
                "Id"           INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ServerId"     INTEGER NOT NULL DEFAULT 0,
                "Conversation" TEXT    NOT NULL DEFAULT '',
                "IsChannel"    INTEGER NOT NULL DEFAULT 0,
                "Sender"       TEXT    NOT NULL DEFAULT '',
                "Body"         TEXT    NOT NULL DEFAULT '',
                "Kind"         INTEGER NOT NULL DEFAULT 0,
                "SentAt"       TEXT    NOT NULL DEFAULT '',
                "IsOutgoing"   INTEGER NOT NULL DEFAULT 0,
                "IsRead"       INTEGER NOT NULL DEFAULT 0,
                "IsAlert"      INTEGER NOT NULL DEFAULT 0,
                "IsMention"    INTEGER NOT NULL DEFAULT 0,
                "DedupeKey"    TEXT    NOT NULL DEFAULT '',
                "MessageId"    TEXT    NOT NULL DEFAULT '',
                "ReplyId"      TEXT    NOT NULL DEFAULT '',
                "PeerName"     TEXT    NOT NULL DEFAULT '',
                "Deleted"      INTEGER NOT NULL DEFAULT 0,
                "DeletedReason" TEXT   NOT NULL DEFAULT ''
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcMessages" ADD COLUMN "Deleted" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IrcMessages" ADD COLUMN "DeletedReason" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_IrcMessages_Dedupe" ON "IrcMessages" ("ServerId", "DedupeKey")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_IrcMessages_Conversation" ON "IrcMessages" ("ServerId", "Conversation", "Id")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_IrcMessages_Unread" ON "IrcMessages" ("IsRead", "IsAlert")""");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IrcReactions" (
                "ServerId"     INTEGER NOT NULL,
                "Conversation" TEXT    NOT NULL,
                "Target"       TEXT    NOT NULL,
                "Sender"       TEXT    NOT NULL,
                "Emojis"       TEXT    NOT NULL DEFAULT '',
                "UpdatedAt"    TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("ServerId", "Conversation", "Target", "Sender")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IrcLiveStates" (
                "ServerId" INTEGER NOT NULL,
                "Part"     TEXT    NOT NULL,
                "Version"  INTEGER NOT NULL DEFAULT 0,
                "Json"     TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("ServerId", "Part")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IrcCommands" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ServerId"    INTEGER NOT NULL DEFAULT 0,
                "Kind"        TEXT    NOT NULL DEFAULT '',
                "Args"        TEXT    NOT NULL DEFAULT '',
                "CreatedUnix" INTEGER NOT NULL DEFAULT 0,
                "State"       INTEGER NOT NULL DEFAULT 0,
                "Result"      TEXT    NOT NULL DEFAULT '',
                "Error"       TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "JabberAccounts" (
                "Id"                 INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"               TEXT    NOT NULL DEFAULT '',
                "Address"            TEXT    NOT NULL DEFAULT '',
                "Host"               TEXT    NOT NULL DEFAULT '',
                "Port"               INTEGER NOT NULL DEFAULT 5222,
                "DirectTls"          INTEGER NOT NULL DEFAULT 0,
                "Resource"           TEXT    NOT NULL DEFAULT '',
                "Nickname"           TEXT    NOT NULL DEFAULT '',
                "TrustedCertificate" TEXT    NOT NULL DEFAULT '',
                "AutoConnect"        INTEGER NOT NULL DEFAULT 0,
                "AlertWords"         TEXT    NOT NULL DEFAULT '',
                "SavedShow"          INTEGER NOT NULL DEFAULT 1,
                "SavedStatus"        TEXT    NOT NULL DEFAULT ''
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberAccounts" ADD COLUMN "SavedShow" INTEGER NOT NULL DEFAULT 1"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberAccounts" ADD COLUMN "SavedStatus" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "JabberRooms" (
                "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "AccountId" INTEGER NOT NULL DEFAULT 0,
                "RoomJid"   TEXT    NOT NULL DEFAULT '',
                "Name"      TEXT    NOT NULL DEFAULT '',
                "Nickname"  TEXT    NOT NULL DEFAULT '',
                "AutoJoin"  INTEGER NOT NULL DEFAULT 1,
                "Left"      INTEGER NOT NULL DEFAULT 0,
                "AlertMode" INTEGER NOT NULL DEFAULT 1,
                "ArchiveResumeFrom" TEXT NOT NULL DEFAULT '',
                "RoomType"  INTEGER NOT NULL DEFAULT 0
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberRooms" ADD COLUMN "ArchiveResumeFrom" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberRooms" ADD COLUMN "RoomType" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_JabberRooms_Room" ON "JabberRooms" ("AccountId", "RoomJid")""");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "JabberLiveStates" (
                "AccountId" INTEGER NOT NULL,
                "Part"      TEXT    NOT NULL,
                "Version"   INTEGER NOT NULL DEFAULT 0,
                "Json"      TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("AccountId", "Part")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "JabberCommands" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "AccountId"   INTEGER NOT NULL DEFAULT 0,
                "Kind"        TEXT    NOT NULL DEFAULT '',
                "Args"        TEXT    NOT NULL DEFAULT '',
                "CreatedUnix" INTEGER NOT NULL DEFAULT 0,
                "State"       INTEGER NOT NULL DEFAULT 0,
                "Result"      TEXT    NOT NULL DEFAULT '',
                "Error"       TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "JabberMessages" (
                "Id"           INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "AccountId"    INTEGER NOT NULL DEFAULT 0,
                "Conversation" TEXT    NOT NULL DEFAULT '',
                "IsRoom"       INTEGER NOT NULL DEFAULT 0,
                "Sender"       TEXT    NOT NULL DEFAULT '',
                "Body"         TEXT    NOT NULL DEFAULT '',
                "SentAt"       TEXT    NOT NULL DEFAULT '',
                "IsOutgoing"   INTEGER NOT NULL DEFAULT 0,
                "IsRead"       INTEGER NOT NULL DEFAULT 0,
                "IsAlert"      INTEGER NOT NULL DEFAULT 0,
                "DedupeKey"    TEXT    NOT NULL DEFAULT '',
                "MessageId"    TEXT    NOT NULL DEFAULT '',
                "IsMention"    INTEGER NOT NULL DEFAULT 0
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "IsMention" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "StanzaId" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "Deleted" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "DeletedReason" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_JabberMessages_Dedupe" ON "JabberMessages" ("AccountId", "DedupeKey")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_JabberMessages_Conversation" ON "JabberMessages" ("AccountId", "Conversation", "Id")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_JabberMessages_Unread" ON "JabberMessages" ("IsRead", "IsAlert")""");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EmotePacks" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"        TEXT    NOT NULL DEFAULT '',
                "Description" TEXT    NOT NULL DEFAULT '',
                "Author"      TEXT    NOT NULL DEFAULT '',
                "IconCode"    TEXT    NOT NULL DEFAULT '',
                "AddedAt"     TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EmoteImages" (
                "Hash"     TEXT    NOT NULL PRIMARY KEY,
                "Bytes"    BLOB    NOT NULL,
                "Width"    INTEGER NOT NULL DEFAULT 0,
                "Height"   INTEGER NOT NULL DEFAULT 0,
                "Animated" INTEGER NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EmoteCodes" (
                "PackId"    INTEGER NOT NULL,
                "Code"      TEXT    NOT NULL,
                "ImageHash" TEXT    NOT NULL DEFAULT '',
                "Position"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("PackId", "Code")
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_EmoteCodes_Image" ON "EmoteCodes" ("ImageHash")""");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "JabberReactions" (
                "AccountId"    INTEGER NOT NULL,
                "Conversation" TEXT    NOT NULL,
                "Target"       TEXT    NOT NULL,
                "Sender"       TEXT    NOT NULL,
                "Emojis"       TEXT    NOT NULL DEFAULT '',
                "UpdatedAt"    TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("AccountId", "Conversation", "Target", "Sender")
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "ReplyId" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "ReplyQuote" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "OccupantId" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "Markable" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberMessages" ADD COLUMN "SeenByThem" INTEGER NOT NULL DEFAULT 0"""); } catch { /* already there */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "JabberReactions" ADD COLUMN "SenderName" TEXT NOT NULL DEFAULT ''"""); } catch { /* already there */ }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ChatAvatars" (
                "Hash"   TEXT    NOT NULL PRIMARY KEY,
                "Bytes"  BLOB    NOT NULL,
                "Width"  INTEGER NOT NULL DEFAULT 0,
                "Height" INTEGER NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ChatAvatarOwners" (
                "Service"   TEXT    NOT NULL,
                "ServerId"  INTEGER NOT NULL,
                "Person"    TEXT    NOT NULL,
                "Hash"      TEXT    NOT NULL DEFAULT '',
                "UpdatedAt" TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("Service", "ServerId", "Person")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "JabberEmotePacks" (
                "AccountId" INTEGER NOT NULL,
                "PackId"    INTEGER NOT NULL,
                "Position"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("AccountId", "PackId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMercenaryDens" (
                "CharacterId"          INTEGER NOT NULL,
                "DenId"                INTEGER NOT NULL,
                "TypeId"               INTEGER NOT NULL DEFAULT 0,
                "PlanetId"             INTEGER NOT NULL DEFAULT 0,
                "SkyhookId"            INTEGER NOT NULL DEFAULT 0,
                "SkyhookCorporationId" INTEGER NOT NULL DEFAULT 0,
                "State"                TEXT    NOT NULL DEFAULT '',
                "Infomorphs"           INTEGER NOT NULL DEFAULT 0,
                "DevelopmentAmount"    INTEGER NOT NULL DEFAULT 0,
                "DevelopmentLevel"     INTEGER NOT NULL DEFAULT -1,
                "AnarchyAmount"        INTEGER NOT NULL DEFAULT 0,
                "AnarchyLevel"         INTEGER NOT NULL DEFAULT -1,
                "ReinforcedUntil"      TEXT,
                "PulledAt"             TEXT,
                "PrevInfomorphs"       INTEGER,
                "PrevPulledAt"         TEXT,
                PRIMARY KEY ("CharacterId", "DenId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMercenaryOperations" (
                "CharacterId"   INTEGER NOT NULL,
                "OperationId"   TEXT    NOT NULL,
                "DenId"         INTEGER NOT NULL DEFAULT 0,
                "DungeonTypeId" INTEGER NOT NULL DEFAULT 0,
                "State"         TEXT    NOT NULL DEFAULT '',
                "Expires"       TEXT    NOT NULL,
                "SeenAt"        TEXT    NOT NULL,
                PRIMARY KEY ("CharacterId", "OperationId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpFacilities" (
                "CorporationId" INTEGER NOT NULL,
                "FacilityId"    INTEGER NOT NULL,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "SystemId"      INTEGER NOT NULL DEFAULT 0,
                "RegionId"      INTEGER,
                "TaxRate"       REAL,
                PRIMARY KEY ("CorporationId", "FacilityId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMiningExtractions" (
                "CorporationId"       INTEGER NOT NULL,
                "MoonId"              INTEGER NOT NULL,
                "StructureId"         INTEGER NOT NULL,
                "ExtractionStartTime" TEXT    NOT NULL,
                "ChunkArrivalTime"    TEXT    NOT NULL,
                "NaturalDecayTime"    TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "MoonId", "StructureId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMiningObservers" (
                "CorporationId" INTEGER NOT NULL,
                "ObserverId"    INTEGER NOT NULL,
                "ObserverType"  TEXT    NOT NULL DEFAULT '',
                "LastUpdated"   TEXT    NOT NULL,
                PRIMARY KEY ("CorporationId", "ObserverId")
            )
            """);

        // One row per character, the corp they were in, ore and DAY — see
        // CorpMiningLedgerEntry. It replaces "EsiCorpMiningLedger", which was keyed without
        // the date and so held only each miner's newest day per ore.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpMiningLedgerDays" (
                "CorporationId"         INTEGER NOT NULL,
                "ObserverId"            INTEGER NOT NULL,
                "LastUpdated"           TEXT    NOT NULL,
                "CharacterId"           INTEGER NOT NULL,
                "RecordedCorporationId" INTEGER NOT NULL DEFAULT 0,
                "TypeId"                INTEGER NOT NULL,
                "Quantity"              INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CorporationId", "ObserverId", "LastUpdated", "CharacterId",
                             "RecordedCorporationId", "TypeId")
            )
            """);

        // Carry the old table's rows over, then drop it. Each date is put back at 00:00
        // UTC by rounding to the NEAREST midnight, as on PostgreSQL: the old reader stored
        // ESI's bare date as midnight in the polling machine's zone — with that offset
        // here, or converted to UTC in a database copied back from a server, where the
        // date's first ten characters can be the day before. SQLite reads the offset.
        try
        {
            db.Database.ExecuteSqlRaw("""
                INSERT OR IGNORE INTO "EsiCorpMiningLedgerDays"
                    ("CorporationId", "ObserverId", "LastUpdated", "CharacterId",
                     "RecordedCorporationId", "TypeId", "Quantity")
                SELECT "CorporationId", "ObserverId",
                       COALESCE(date("LastUpdated", '+12 hours'), substr("LastUpdated", 1, 10))
                           || ' 00:00:00+00:00',
                       "CharacterId", "RecordedCorporationId", "TypeId", "Quantity"
                FROM "EsiCorpMiningLedger"
                """);
            db.Database.ExecuteSqlRaw("""DROP TABLE "EsiCorpMiningLedger" """);
        }
        catch { /* no old table — a fresh install, or already carried over */ }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpProjects" (
                "CorporationId"   INTEGER NOT NULL,
                "ProjectId"       TEXT    NOT NULL,
                "Name"            TEXT    NOT NULL DEFAULT '',
                "State"           TEXT    NOT NULL DEFAULT '',
                "LastModified"    TEXT    NOT NULL DEFAULT '',
                "ProgressCurrent" INTEGER NOT NULL DEFAULT 0,
                "ProgressDesired" INTEGER NOT NULL DEFAULT 0,
                "RewardInitial"   INTEGER NOT NULL DEFAULT 0,
                "RewardRemaining" INTEGER NOT NULL DEFAULT 0,
                "Description"     TEXT    NOT NULL DEFAULT '',
                "Career"          TEXT    NOT NULL DEFAULT '',
                "Created"         TEXT,
                "RewardPerContrib" INTEGER NOT NULL DEFAULT 0,
                "CreatorId"       INTEGER,
                "CreatorName"     TEXT    NOT NULL DEFAULT '',
                "UpdatedAt"       TEXT    NOT NULL DEFAULT '',
                "IsStatic"        INTEGER NOT NULL DEFAULT 0,
                "DetailUnavailable" INTEGER NOT NULL DEFAULT 0,
                "ContributorsPending" INTEGER NOT NULL DEFAULT 0,
                "ConfigType"      TEXT,
                "ConfigurationJson" TEXT,
                PRIMARY KEY ("CorporationId", "ProjectId")
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCorpProjects" ADD COLUMN "DetailUnavailable" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        // Finished projects made static without their contributors. Mirrored in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "EsiCorpProjects" ADD COLUMN "ContributorsPending" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Corporations" ADD COLUMN "DeniedEndpoints" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Why the SSO refused an owner's refresh token; "" while it is good. Mirrored in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Characters" ADD COLUMN "TokenError" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Corporations" ADD COLUMN "TokenError" TEXT NOT NULL DEFAULT ''"""); } catch { }
        // Whether the structure alerts cover a corporation; on for all. Mirrored in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "Corporations" ADD COLUMN "StructureAlerts" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        // Fits saved in the fitting tool, as EFT text. Mirrored in LegacyPostgresSchema.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SavedFits" (
                "Id"         INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"       TEXT    NOT NULL DEFAULT '',
                "ShipTypeId" INTEGER NOT NULL DEFAULT 0,
                "Eft"        TEXT    NOT NULL DEFAULT '',
                "State"      TEXT    NOT NULL DEFAULT '',
                "UpdatedAt"  TEXT    NOT NULL DEFAULT ''
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "SavedFits" ADD COLUMN "State" TEXT NOT NULL DEFAULT ''"""); } catch { }
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_SavedFits_ShipTypeId" ON "SavedFits" ("ShipTypeId")""");
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "CorpTop10Excludes" (
                "EntityId"   INTEGER NOT NULL,
                "EntityType" TEXT    NOT NULL,
                "EntityName" TEXT    NOT NULL DEFAULT '',
                PRIMARY KEY ("EntityId", "EntityType")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiCorpProjectContributors" (
                "CorporationId" INTEGER NOT NULL,
                "ProjectId"     TEXT    NOT NULL,
                "CharacterId"   INTEGER NOT NULL,
                "Name"          TEXT    NOT NULL DEFAULT '',
                "Contributed"   INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CorporationId", "ProjectId", "CharacterId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "CorpStandingProjects" (
                "Id"              INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "CorporationId"   INTEGER NOT NULL,
                "ProjectType"     TEXT    NOT NULL DEFAULT 'destroy_npc',
                "ItemTypeId"      INTEGER,
                "ItemTypeName"    TEXT    NOT NULL DEFAULT '',
                "StationId"       INTEGER,
                "StationName"     TEXT    NOT NULL DEFAULT '',
                "ScopeType"       TEXT    NOT NULL DEFAULT 'system',
                "SolarSystemId"   INTEGER,
                "SolarSystemName" TEXT    NOT NULL DEFAULT '',
                "ScopeEntityId"   INTEGER,
                "ScopeEntityName" TEXT    NOT NULL DEFAULT '',
                "MinAdm"          REAL,
                "CreatedAt"       TEXT    NOT NULL DEFAULT ''
            )
            """);

        progress?.Report((65, ShellText.SplashMarketTables));
        // ── Market pricing ────────────────────────────────────────────────────

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketPricingConfigs" (
                "Id"            INTEGER NOT NULL CONSTRAINT "PK_MarketPricingConfigs" PRIMARY KEY AUTOINCREMENT,
                "Method"        TEXT    NOT NULL DEFAULT 'Fuzzwork',
                "LocationName"  TEXT    NOT NULL DEFAULT '',
                "LocationId"    INTEGER NOT NULL DEFAULT 0,
                "PriceType"     TEXT    NOT NULL DEFAULT 'Midpoint',
                "AuthCharId"    INTEGER,
                "IsEnabled"     INTEGER NOT NULL DEFAULT 1,
                "SortOrder"     INTEGER NOT NULL DEFAULT 0,
                "LastRefreshed" TEXT,
                "LastStatus"    TEXT    NOT NULL DEFAULT '',
                "StationFilter"       INTEGER,
                "UsePercentileFilter" INTEGER NOT NULL DEFAULT 1,
                "PercentilePercent"   REAL    NOT NULL DEFAULT 5.0
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketItemPrices" (
                "ConfigId"   INTEGER NOT NULL,
                "TypeId"     INTEGER NOT NULL,
                "BuyPrice"   REAL    NOT NULL DEFAULT 0,
                "SellPrice"  REAL    NOT NULL DEFAULT 0,
                "Midpoint"   REAL    NOT NULL DEFAULT 0,
                "FetchedAt"  TEXT    NOT NULL,
                "FromMarketData" INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("ConfigId", "TypeId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketRawOrders" (
                "ConfigId"     INTEGER NOT NULL,
                "OrderId"      INTEGER NOT NULL,
                "TypeId"       INTEGER NOT NULL,
                "IsBuyOrder"   INTEGER NOT NULL DEFAULT 0,
                "Price"        REAL    NOT NULL DEFAULT 0,
                "VolumeRemain" INTEGER NOT NULL DEFAULT 0,
                "VolumeTotal"  INTEGER NOT NULL DEFAULT 0,
                "MinVolume"    INTEGER NOT NULL DEFAULT 1,
                "LocationId"   INTEGER NOT NULL DEFAULT 0,
                "SystemId"     INTEGER NOT NULL DEFAULT 0,
                "Range"        TEXT    NOT NULL DEFAULT '',
                "Issued"       TEXT    NOT NULL DEFAULT '2000-01-01T00:00:00+00:00',
                "Duration"     INTEGER NOT NULL DEFAULT 0,
                "FetchedAt"    TEXT    NOT NULL,
                PRIMARY KEY ("ConfigId", "OrderId")
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_MarketRawOrders_TypeId"
            ON "MarketRawOrders" ("ConfigId", "TypeId", "IsBuyOrder")
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "MarketDefaultSettings" (
                "Id"                    INTEGER NOT NULL PRIMARY KEY,
                "AssetValueConfigId"    INTEGER,
                "AssetValuePriceType"   TEXT    NOT NULL DEFAULT 'Midpoint',
                "ManufacturingConfigId" INTEGER,
                "ManufacturingPriceType" TEXT   NOT NULL DEFAULT 'Sell',
                "MissingPriceMarkupPct"      REAL    NOT NULL DEFAULT 15.0,
                "FilterLowballBuyOrders"     INTEGER NOT NULL DEFAULT 1,
                "LowballBuyOrderThresholdPct" REAL   NOT NULL DEFAULT 25.0,
                "PurchaseWhenCheaper"        INTEGER NOT NULL DEFAULT 0,
                "PurchaseThresholdPct"       REAL    NOT NULL DEFAULT 100.0,
                "ContractAverageDays"        INTEGER NOT NULL DEFAULT 30,
                "ContractCheckEnabled"       INTEGER NOT NULL DEFAULT 1,
                "ContractCheckPct"           TEXT    NOT NULL DEFAULT '50.0',
                "ContractMinCountEnabled"    INTEGER NOT NULL DEFAULT 1,
                "ContractMinCount"           INTEGER NOT NULL DEFAULT 3,
                "NetWorthBuildCapEnabled"    INTEGER NOT NULL DEFAULT 1,
                "NetWorthBuildCapPct"        TEXT    NOT NULL DEFAULT '50.0',
                "AcquisitionDays"            INTEGER NOT NULL DEFAULT 30,
                "IgnoreContractPrices"       INTEGER NOT NULL DEFAULT 0
            )
            """);
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "AcquisitionDays" INTEGER NOT NULL DEFAULT 30"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "IgnoreContractPrices" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "PurchaseWhenCheaper" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "PurchaseThresholdPct" REAL NOT NULL DEFAULT 100.0"""); } catch { }
        // The contract price check and the Net Worth build-cost cap: both on for everyone,
        // existing installs included (the user's call, 2026-11-30).
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractCheckEnabled" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractCheckPct" TEXT NOT NULL DEFAULT '50.0'"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractMinCount" INTEGER NOT NULL DEFAULT 3"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractMinCountEnabled" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "ContractAverageDays" INTEGER NOT NULL DEFAULT 30"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "NetWorthBuildCapEnabled" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "MarketDefaultSettings" ADD COLUMN "NetWorthBuildCapPct" TEXT NOT NULL DEFAULT '50.0'"""); } catch { }


        progress?.Report((78, ShellText.SplashIndustryTables));
        // ── Indy Parks ───────────────────────────────────────────────────────
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IndyParks" (
                "Id"        INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "Name"      TEXT    NOT NULL DEFAULT 'New Park',
                "IsDefault" INTEGER NOT NULL DEFAULT 0,
                "DefaultStructureId" INTEGER NULL
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IndyStructures" (
                "Id"               INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ParkId"           INTEGER NOT NULL,
                "DisplayName"      TEXT    NOT NULL DEFAULT '',
                "StructureTypeKey" TEXT    NOT NULL DEFAULT 'raitaru',
                "SystemName"       TEXT    NOT NULL DEFAULT '',
                "SecurityClass"    TEXT    NOT NULL DEFAULT 'nullsec',
                "FacilityTax"      REAL    NOT NULL DEFAULT 1.0,
                "RealStructureId"   INTEGER,
                "RealStructureName" TEXT NOT NULL DEFAULT ''
            )
            """);
        // Existing parks predate the link to a real in-game facility.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IndyStructures" ADD COLUMN "RealStructureId" INTEGER"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IndyStructures" ADD COLUMN "RealStructureName" TEXT NOT NULL DEFAULT ''"""); } catch { }
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IndyStructureRigs" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "StructureId" INTEGER NOT NULL,
                "SlotIndex"   INTEGER NOT NULL,
                "RigTypeId"   INTEGER NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IndyCategoryAssignments" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ParkId"      INTEGER NOT NULL,
                "CategoryKey" TEXT    NOT NULL DEFAULT '',
                "StructureId" INTEGER
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IndyItemExceptions" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "ParkId"      INTEGER NOT NULL,
                "TypeId"      INTEGER NOT NULL DEFAULT 0,
                "TypeName"    TEXT    NOT NULL DEFAULT '',
                "StructureId" INTEGER
            )
            """);


        // ── Build cost tables ─────────────────────────────────────────────────
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiAdjustedPrices" (
                "TypeId"        INTEGER NOT NULL CONSTRAINT "PK_EsiAdjustedPrices" PRIMARY KEY,
                "AdjustedPrice" REAL    NOT NULL DEFAULT 0,
                "AveragePrice"  REAL    NOT NULL DEFAULT 0
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IndustryCostIndices" (
                "SolarSystemId" INTEGER NOT NULL,
                "Activity"      TEXT    NOT NULL,
                "CostIndex"     REAL    NOT NULL DEFAULT 0,
                CONSTRAINT "PK_IndustryCostIndices" PRIMARY KEY ("SolarSystemId", "Activity")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "BuildCosts" (
                "TypeId"       INTEGER NOT NULL CONSTRAINT "PK_BuildCosts" PRIMARY KEY,
                "TypeName"     TEXT    NOT NULL DEFAULT '',
                "TotalCost"    REAL    NOT NULL DEFAULT 0,
                "MaterialCost" REAL    NOT NULL DEFAULT 0,
                "JobCost"      REAL    NOT NULL DEFAULT 0,
                "BuildSeconds" REAL    NOT NULL DEFAULT 0,
                "Bought"       INTEGER NOT NULL DEFAULT 0,
                "UpdatedAt"    TEXT    NOT NULL DEFAULT ''
            )
            """);
        // BuildSeconds added after the schema squash — backfill it on existing DBs.
        // ALTER throws if the column already exists, so swallow that one case.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "BuildCosts" ADD COLUMN "BuildSeconds" REAL NOT NULL DEFAULT 0"""); }
        catch { /* column already present */ }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "BuildCosts" ADD COLUMN "Bought" INTEGER NOT NULL DEFAULT 0"""); }
        catch { /* column already present */ }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ReprocessingValues" (
                "TypeId" INTEGER NOT NULL CONSTRAINT "PK_ReprocessingValues" PRIMARY KEY,
                "Value"  REAL    NOT NULL DEFAULT 0
            )
            """);


        progress?.Report((90, ShellText.SplashFinalizingSchema));
        // ── Application error log ─────────────────────────────────────────────

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "AppErrorLog" (
                "Id"           INTEGER NOT NULL CONSTRAINT "PK_AppErrorLog" PRIMARY KEY AUTOINCREMENT,
                "OccurredAt"   TEXT    NOT NULL,
                "Source"       TEXT    NOT NULL DEFAULT '',
                "Context"      TEXT    NOT NULL DEFAULT '',
                "Message"      TEXT    NOT NULL DEFAULT '',
                "InnerMessage" TEXT,
                "HostName"     TEXT    NOT NULL DEFAULT '',
                "Headless"     INTEGER NOT NULL DEFAULT 0,
                "Severity"     INTEGER NOT NULL DEFAULT 0
            )
            """);

        // And for a file that already has the table. Which client wrote a row stopped being
        // obvious the moment several of them could share one log — and while SQLite has only
        // ever had one writer, a file copied to a server keeps its history.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AppErrorLog" ADD COLUMN "HostName" TEXT NOT NULL DEFAULT ''"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AppErrorLog" ADD COLUMN "Headless" INTEGER NOT NULL DEFAULT 0"""); } catch { }
        // Error, warning or note (LogSeverity); 0, an error, for everything already logged. Mirrored in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AppErrorLog" ADD COLUMN "Severity" INTEGER NOT NULL DEFAULT 0"""); } catch { }

        // ── Standing buy orders ──────────────────────────────────────────
        // User-declared intent; the live counterpart lives in EsiMarketOrders.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "StandingBuyOrders" (
                "Id"           INTEGER NOT NULL CONSTRAINT "PK_StandingBuyOrders" PRIMARY KEY AUTOINCREMENT,
                "TypeId"       INTEGER NOT NULL DEFAULT 0,
                "TypeName"     TEXT    NOT NULL DEFAULT '',
                "LocationId"   INTEGER NOT NULL DEFAULT 0,
                "LocationName" TEXT    NOT NULL DEFAULT '',
                "CreatedAt"    TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_StandingBuyOrders_TypeId_LocationId"
            ON "StandingBuyOrders" ("TypeId", "LocationId")
            """);

        // ── Worklist ─────────────────────────────────────────────────────
        // Only configuration and per-item state are stored. The items themselves are
        // recomputed from live data every refresh, so there is nothing here to keep in
        // step with the game.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistMarketAlts" (
                "Id"            INTEGER NOT NULL CONSTRAINT "PK_WorklistMarketAlts" PRIMARY KEY AUTOINCREMENT,
                "LocationId"    INTEGER NOT NULL DEFAULT 0,
                "LocationName"  TEXT    NOT NULL DEFAULT '',
                "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                "CharacterName" TEXT    NOT NULL DEFAULT '',
                "Note"          TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistMarketAlts_LocationId"
            ON "WorklistMarketAlts" ("LocationId")
            """);

        // Carry over rows from the table's former name. This never shipped, so the only
        // databases holding WorklistDesks are ones used to test the branch — but losing
        // someone's configuration to a rename is a poor trade for deleting four lines.
        try
        {
            db.Database.ExecuteSqlRaw("""
                INSERT OR IGNORE INTO "WorklistMarketAlts"
                    ("LocationId", "LocationName", "CharacterId", "CharacterName", "Note")
                SELECT "LocationId", "LocationName", "CharacterId", "CharacterName", "Note"
                FROM "WorklistDesks"
                """);
            db.Database.ExecuteSqlRaw("""DROP TABLE "WorklistDesks" """);
        }
        catch { /* no old table — the normal case on a fresh install */ }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistInvRules" (
                "Id"                INTEGER NOT NULL CONSTRAINT "PK_WorklistInvRules" PRIMARY KEY AUTOINCREMENT,
                "GroupId"           INTEGER NOT NULL DEFAULT 0,
                "ThresholdPercent"  REAL    NOT NULL DEFAULT 100,
                "FillTargetPercent" REAL    NOT NULL DEFAULT 100,
                "LocationId"        INTEGER NOT NULL DEFAULT 0,
                "LocationName"      TEXT    NOT NULL DEFAULT '',
                "Enabled"           INTEGER NOT NULL DEFAULT 1,
                "IsFinalProduct"    INTEGER NOT NULL DEFAULT 0
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistIndyChars" (
                "Id"                    INTEGER NOT NULL CONSTRAINT "PK_WorklistIndyChars" PRIMARY KEY AUTOINCREMENT,
                "CharacterId"           INTEGER NOT NULL DEFAULT 0,
                "CharacterName"         TEXT    NOT NULL DEFAULT '',
                "Manufacturing"         INTEGER NOT NULL DEFAULT 1,
                "Reactions"             INTEGER NOT NULL DEFAULT 1,
                "Science"               INTEGER NOT NULL DEFAULT 0,
                "IncludeCorpAssets"     INTEGER NOT NULL DEFAULT 1,
                "IncludePersonalAssets" INTEGER NOT NULL DEFAULT 1,
                "Note"                  TEXT    NOT NULL DEFAULT '',
                "SkillQueue"            INTEGER NOT NULL DEFAULT 1,
                "PlanetaryIndustry"     INTEGER NOT NULL DEFAULT 1
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistIndyChars_CharacterId"
            ON "WorklistIndyChars" ("CharacterId")
            """);

        // ⚠️ Default 1, so every row that already exists keeps being checked. Adding this
        // column with no default would silence every character's skill queue on upgrade,
        // which is the opposite of what clearing a box is for.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistIndyChars" ADD COLUMN "SkillQueue" INTEGER NOT NULL DEFAULT 1"""); } catch { }

        // The PI box, on by default for the same reason: every character already listed
        // keeps doing PI until somebody clears it. Mirrored for PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistIndyChars" ADD COLUMN "PlanetaryIndustry" INTEGER NOT NULL DEFAULT 1"""); } catch { }

        // Added after the rules table shipped on this branch, so it needs its own ALTER —
        // CREATE TABLE IF NOT EXISTS will not add a column to a table that already exists.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistInvRules" ADD COLUMN "Action" TEXT NOT NULL DEFAULT 'Buy' """); } catch { }

        // Whether the group is something the operation sells or flies. Ranks work that
        // unblocks it above work that only refills a buffer — see WorklistInvRule.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "WorklistInvRules" ADD COLUMN "IsFinalProduct" INTEGER NOT NULL DEFAULT 0"""); } catch { }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistCorpAlts" (
                "Id"              INTEGER NOT NULL CONSTRAINT "PK_WorklistCorpAlts" PRIMARY KEY AUTOINCREMENT,
                "CorporationId"   INTEGER NOT NULL DEFAULT 0,
                "CorporationName" TEXT    NOT NULL DEFAULT '',
                "CharacterId"     INTEGER NOT NULL DEFAULT 0,
                "CharacterName"   TEXT    NOT NULL DEFAULT '',
                "Note"            TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistCorpAlts_CorporationId"
            ON "WorklistCorpAlts" ("CorporationId")
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistStationLevels" (
                "Id"             INTEGER NOT NULL CONSTRAINT "PK_WorklistStationLevels" PRIMARY KEY AUTOINCREMENT,
                "GroupId"        INTEGER NOT NULL DEFAULT 0,
                "LocationId"     INTEGER NOT NULL DEFAULT 0,
                "LocationName"   TEXT    NOT NULL DEFAULT '',
                "AcceptsSurplus" INTEGER NOT NULL DEFAULT 0,
                "Enabled"        INTEGER NOT NULL DEFAULT 1
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistStationLevels_GroupId_LocationId"
            ON "WorklistStationLevels" ("GroupId", "LocationId")
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistCharacterLevels" (
                "Id"            INTEGER NOT NULL CONSTRAINT "PK_WorklistCharacterLevels" PRIMARY KEY AUTOINCREMENT,
                "GroupId"       INTEGER NOT NULL DEFAULT 0,
                "LocationId"    INTEGER NOT NULL DEFAULT 0,
                "LocationName"  TEXT    NOT NULL DEFAULT '',
                "CharacterId"   INTEGER NOT NULL DEFAULT 0,
                "CharacterName" TEXT    NOT NULL DEFAULT '',
                "Enabled"       INTEGER NOT NULL DEFAULT 1
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistCharacterLevels_Group_Location_Character"
            ON "WorklistCharacterLevels" ("GroupId", "LocationId", "CharacterId")
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistIndyScopeStations" (
                "Id"           INTEGER NOT NULL CONSTRAINT "PK_WorklistIndyScopeStations" PRIMARY KEY AUTOINCREMENT,
                "LocationId"   INTEGER NOT NULL DEFAULT 0,
                "LocationName" TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_WorklistIndyScopeStations_LocationId"
            ON "WorklistIndyScopeStations" ("LocationId")
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "WorklistItemStates" (
                "Key"          TEXT NOT NULL CONSTRAINT "PK_WorklistItemStates" PRIMARY KEY,
                "FirstSeenAt"  TEXT NOT NULL DEFAULT '',
                "SnoozedUntil" TEXT NULL
            )
            """);

        // ── Client activity monitoring ───────────────────────────────────
        // Live session state per character, refreshed by the char.online /
        // char.location / char.ship polling endpoints.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "CharacterStatuses" (
                "CharacterId"       INTEGER NOT NULL CONSTRAINT "PK_CharacterStatuses" PRIMARY KEY,
                "Online"            INTEGER NOT NULL DEFAULT 0,
                "LastLogin"         TEXT,
                "LastLogout"        TEXT,
                "LoginCount"        INTEGER,
                "SolarSystemId"     INTEGER,
                "StationId"         INTEGER,
                "StructureId"       INTEGER,
                "ShipTypeId"        INTEGER,
                "ShipItemId"        INTEGER,
                "ShipName"          TEXT,
                "OnlineCheckedAt"   TEXT,
                "LocationCheckedAt" TEXT,
                "ShipCheckedAt"     TEXT,
                "UndockedAt"        TEXT,
                "UndockedFromId"    INTEGER,
                "UndockedSystemId"  INTEGER,
                "SystemChangedAt"   TEXT,
                "PreviousSystemId"  INTEGER,
                "UndockedShipTypeId" INTEGER,
                "UndockedShipItemId" INTEGER,
                "UndockedShipName"  TEXT
            )
            """);

        // Per-file parse position, so restarts resume rather than re-read or skip.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "GameLogFiles" (
                "Path"           TEXT    NOT NULL CONSTRAINT "PK_GameLogFiles" PRIMARY KEY,
                "CharacterId"    INTEGER,
                "CharacterName"  TEXT,
                "LastOffset"     INTEGER NOT NULL DEFAULT 0,
                "LastLineNumber" INTEGER NOT NULL DEFAULT 0,
                "LastFileLength" INTEGER NOT NULL DEFAULT 0,
                "FirstSeenAt"    TEXT    NOT NULL DEFAULT '',
                "LastParsedAt"   TEXT    NOT NULL DEFAULT ''
            )
            """);

        // Parsed log lines. OccurredAt is an ISO string, not a DateTimeOffset —
        // EF Core + SQLite cannot translate DateTimeOffset comparisons in a Where.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "GameLogEvents" (
                "Id"             INTEGER NOT NULL CONSTRAINT "PK_GameLogEvents" PRIMARY KEY AUTOINCREMENT,
                "OccurredAt"     TEXT    NOT NULL DEFAULT '',
                "Kind"           TEXT    NOT NULL DEFAULT '',
                "CharacterId"    INTEGER,
                "CharacterName"  TEXT,
                "SourceFile"     TEXT    NOT NULL DEFAULT '',
                "LineNumber"     INTEGER NOT NULL DEFAULT 0,
                "Amount"         INTEGER,
                "SecondaryAmount" INTEGER,
                "SourceName"     TEXT,
                "SourceShip"     TEXT,
                "SourceCorp"     TEXT,
                "SourceAlliance" TEXT,
                "TargetName"     TEXT,
                "TargetShip"     TEXT,
                "TargetCorp"     TEXT,
                "TargetAlliance" TEXT,
                "Weapon"         TEXT,
                "Quality"        TEXT,
                "FromSystem"     TEXT,
                "ToSystem"       TEXT,
                "LocationName"   TEXT,
                "RawText"        TEXT
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_GameLogEvents_SourceFile_LineNumber"
            ON "GameLogEvents" ("SourceFile", "LineNumber")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_GameLogEvents_OccurredAt"
            ON "GameLogEvents" ("OccurredAt")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_GameLogEvents_CharacterId_Kind"
            ON "GameLogEvents" ("CharacterId", "Kind")
            """);

        // Chat log import. Off by default and gated on a per-channel allowlist —
        // these rows contain other people's words, including private conversations.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ChatLogFiles" (
                "Path"                TEXT    NOT NULL CONSTRAINT "PK_ChatLogFiles" PRIMARY KEY,
                "ChannelName"         TEXT    NOT NULL DEFAULT '',
                "ChannelId"           TEXT,
                "ListenerCharacterId" INTEGER,
                "ListenerName"        TEXT,
                "LastOffset"          INTEGER NOT NULL DEFAULT 0,
                "LastLineNumber"      INTEGER NOT NULL DEFAULT 0,
                "LastFileLength"      INTEGER NOT NULL DEFAULT 0,
                "FirstSeenAt"         TEXT    NOT NULL DEFAULT '',
                "LastParsedAt"        TEXT    NOT NULL DEFAULT ''
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ChatMessages" (
                "Id"                  INTEGER NOT NULL CONSTRAINT "PK_ChatMessages" PRIMARY KEY AUTOINCREMENT,
                "OccurredAt"          TEXT    NOT NULL DEFAULT '',
                "ChannelName"         TEXT    NOT NULL DEFAULT '',
                "ChannelId"           TEXT,
                "ListenerCharacterId" INTEGER,
                "ListenerName"        TEXT,
                "SenderName"          TEXT    NOT NULL DEFAULT '',
                "Message"             TEXT    NOT NULL DEFAULT '',
                "IsSystemMessage"     INTEGER NOT NULL DEFAULT 0,
                "SystemName"          TEXT,
                "SourceFile"          TEXT    NOT NULL DEFAULT '',
                "LineNumber"          INTEGER NOT NULL DEFAULT 0
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_ChatMessages_SourceFile_LineNumber"
            ON "ChatMessages" ("SourceFile", "LineNumber")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_ChatMessages_OccurredAt"
            ON "ChatMessages" ("OccurredAt")
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE INDEX IF NOT EXISTS "IX_ChatMessages_ChannelName_OccurredAt"
            ON "ChatMessages" ("ChannelName", "OccurredAt")
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "AlertSettings" (
                "Id"                    INTEGER NOT NULL PRIMARY KEY,
                "SkillQueueEmpty"       INTEGER NOT NULL DEFAULT 1,
                "SkillQueuePaused"      INTEGER NOT NULL DEFAULT 1,
                "SkillQueueEmptyInDays" INTEGER NOT NULL DEFAULT 1,
                "SkillQueueEmptyDays"   INTEGER NOT NULL DEFAULT 30,
                "AssetSafety"                INTEGER NOT NULL DEFAULT 1,
                "InactiveStandingProjects"   INTEGER NOT NULL DEFAULT 1,
                "StandingBuyOrdersAttention" INTEGER NOT NULL DEFAULT 1,
                "UnriggedIndustryJobs"       INTEGER NOT NULL DEFAULT 1,
                "IndustryJobsReady"          INTEGER NOT NULL DEFAULT 1,
                "OutstandingContracts"       INTEGER NOT NULL DEFAULT 1,
                "ExpiringContracts"          INTEGER NOT NULL DEFAULT 1,
                "PiExtractors"               INTEGER NOT NULL DEFAULT 1,
                "PiStorage"                  INTEGER NOT NULL DEFAULT 1,
                "PiInputs"                   INTEGER NOT NULL DEFAULT 1,
                "PiFreeSlots"                INTEGER NOT NULL DEFAULT 1,
                "PiStaleData"                INTEGER NOT NULL DEFAULT 1,
                "UnreadMail"                 INTEGER NOT NULL DEFAULT 1,
                "StructureFuel"              INTEGER NOT NULL DEFAULT 1,
                "StructureFuelDays"          INTEGER NOT NULL DEFAULT 3,
                "StructureAttacked"          INTEGER NOT NULL DEFAULT 1,
                "StructureFitMissing"        INTEGER NOT NULL DEFAULT 1,
                "StructureFitWrong"          INTEGER NOT NULL DEFAULT 1,
                "StructureAmmoLow"           INTEGER NOT NULL DEFAULT 1,
                "StructureAmmoPct"           INTEGER NOT NULL DEFAULT 50,
                "StructureFightersLow"       INTEGER NOT NULL DEFAULT 1,
                "StructureFightersPct"       INTEGER NOT NULL DEFAULT 50,
                "DenAnarchy"                 INTEGER NOT NULL DEFAULT 1,
                "DenAnarchyLevel"            INTEGER NOT NULL DEFAULT 3,
                "DenAttacked"                INTEGER NOT NULL DEFAULT 1,
                "DenNewMto"                  INTEGER NOT NULL DEFAULT 1
            )
            """);
        // Existing installs predate these alerts.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StandingBuyOrdersAttention" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "UnriggedIndustryJobs" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "IndustryJobsReady" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "OutstandingContracts" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "ExpiringContracts" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        // Planetary Industry alerts. Mirrored for PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiExtractors" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiStorage" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiInputs" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiFreeSlots" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "PiStaleData" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        // Unread EVE mail. Mirrored for PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "UnreadMail" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        // Structure alerts. Mirrored for PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFuel" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFuelDays" INTEGER NOT NULL DEFAULT 3"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureAttacked" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFitMissing" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFitWrong" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureAmmoLow" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureAmmoPct" INTEGER NOT NULL DEFAULT 50"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFightersLow" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "StructureFightersPct" INTEGER NOT NULL DEFAULT 50"""); } catch { }
        // Mercenary den alerts. Mirrored for PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenAnarchy" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenAnarchyLevel" INTEGER NOT NULL DEFAULT 3"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenAttacked" INTEGER NOT NULL DEFAULT 1"""); } catch { }
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "AlertSettings" ADD COLUMN "DenNewMto" INTEGER NOT NULL DEFAULT 1"""); } catch { }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "TradeOpportunitiesSettings" (
                "Id"                     INTEGER NOT NULL PRIMARY KEY,
                "ExcludedMarketGroupIds" TEXT    NOT NULL DEFAULT ''
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "IndustryOpportunitiesSettings" (
                "Id"                     INTEGER NOT NULL PRIMARY KEY,
                "ExcludedMarketGroupIds" TEXT    NOT NULL DEFAULT ''
            )
            """);
        // Groups an item must be in to be listed; empty for every group. Mirrored for
        // PostgreSQL in LegacyPostgresSchema.
        try { db.Database.ExecuteSqlRaw("""ALTER TABLE "IndustryOpportunitiesSettings" ADD COLUMN "IncludedMarketGroupIds" TEXT NOT NULL DEFAULT ''"""); } catch { }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "DismissedAlerts" (
                "CharacterId"    INTEGER NOT NULL,
                "NotificationId" INTEGER NOT NULL,
                PRIMARY KEY ("CharacterId", "NotificationId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "AppPreferences" (
                "Key"   TEXT NOT NULL PRIMARY KEY,
                "Value" TEXT NOT NULL
            )
            """);
        // ── Eve Mail ─────────────────────────────────────────────────────────
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMailHeaders" (
                "MailId"       INTEGER NOT NULL,
                "CharacterId"  INTEGER NOT NULL,
                "FromId"       INTEGER NOT NULL DEFAULT 0,
                "FromName"     TEXT    NOT NULL DEFAULT '',
                "Subject"      TEXT    NOT NULL DEFAULT '',
                "Timestamp"    TEXT    NOT NULL DEFAULT '',
                "IsRead"       INTEGER NOT NULL DEFAULT 0,
                "Labels"       TEXT    NOT NULL DEFAULT '',
                "BodyFetched"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("MailId", "CharacterId")
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMailBodies" (
                "MailId" INTEGER NOT NULL PRIMARY KEY,
                "Body"   TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMailRecipients" (
                "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "MailId"        INTEGER NOT NULL,
                "RecipientId"   INTEGER NOT NULL DEFAULT 0,
                "RecipientType" TEXT    NOT NULL DEFAULT '',
                "RecipientName" TEXT    NOT NULL DEFAULT ''
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "EsiMailLabels" (
                "CharacterId"  INTEGER NOT NULL,
                "LabelId"      INTEGER NOT NULL,
                "Name"         TEXT    NOT NULL DEFAULT '',
                "Color"        TEXT    NOT NULL DEFAULT '',
                "UnreadCount"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("CharacterId", "LabelId")
            )
            """);
        // One-time migration: copy data from old EveMail* tables then drop them
        foreach (var (oldTbl, newTbl) in new[] {
            ("EveMailHeaders", "EsiMailHeaders"), ("EveMailBodies", "EsiMailBodies"),
            ("EveMailRecipients", "EsiMailRecipients"), ("EveMailLabels", "EsiMailLabels") })
        {
            try
            {
                // oldTbl/newTbl come from the fixed array above, not external input — table
                // identifiers can't be parameterized via ExecuteSql anyway, so ExecuteSqlRaw
                // is the correct tool here despite the analyzer's generic warning.
#pragma warning disable EF1002
                db.Database.ExecuteSqlRaw($"INSERT OR IGNORE INTO \"{newTbl}\" SELECT * FROM \"{oldTbl}\"");   // NOSONAR - both names come from the fixed array above.
                db.Database.ExecuteSqlRaw($"DROP TABLE \"{oldTbl}\"");   // NOSONAR - the name comes from the fixed array above.
#pragma warning restore EF1002
            }
            catch { /* table already gone — migration already ran */ }
        }

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "KillMailDetails" (
                "KillMailId"        INTEGER NOT NULL PRIMARY KEY,
                "KillMailHash"      TEXT    NOT NULL DEFAULT '',
                "KillMailTime"      TEXT    NOT NULL DEFAULT '',
                "SolarSystemId"     INTEGER NOT NULL DEFAULT 0,
                "MoonId"            INTEGER,
                "WarId"             INTEGER,
                "VictimCharId"      INTEGER NOT NULL DEFAULT 0,
                "VictimCorpId"      INTEGER NOT NULL DEFAULT 0,
                "VictimAllianceId"  INTEGER,
                "VictimFactionId"   INTEGER,
                "VictimShipTypeId"  INTEGER NOT NULL DEFAULT 0,
                "VictimDamageTaken" INTEGER NOT NULL DEFAULT 0,
                "VictimPosX"        REAL,
                "VictimPosY"        REAL,
                "VictimPosZ"        REAL
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "KillMailAttackers" (
                "Id"             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "KillMailId"     INTEGER NOT NULL,
                "CharacterId"    INTEGER,
                "CorporationId"  INTEGER,
                "AllianceId"     INTEGER,
                "FactionId"      INTEGER,
                "DamageDone"     INTEGER NOT NULL DEFAULT 0,
                "FinalBlow"      INTEGER NOT NULL DEFAULT 0,
                "SecurityStatus" REAL    NOT NULL DEFAULT 0.0,
                "ShipTypeId"     INTEGER,
                "WeaponTypeId"   INTEGER
            )
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "KillMailItems" (
                "Id"                INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "KillMailId"        INTEGER NOT NULL,
                "Flag"              INTEGER NOT NULL DEFAULT 0,
                "ItemTypeId"        INTEGER NOT NULL DEFAULT 0,
                "QuantityDestroyed" INTEGER,
                "QuantityDropped"   INTEGER,
                "Singleton"         INTEGER NOT NULL DEFAULT 0
            )
            """);

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ZkbKillFlags" (
                "KillMailId"  INTEGER NOT NULL PRIMARY KEY,
                "SeenOnZkbAt" TEXT,
                "PostedAt"    TEXT,
                "PostResult"  TEXT    NOT NULL DEFAULT ''
            )
            """);

        // Added once zKillboard import pushed KillMailDetails/Attackers/Items well past
        // the row counts these tables saw before (100K+ and growing continuously via
        // the firehose) — without these, the Kills browser's "most recent N" query and
        // its per-kill attacker/item lookups were full-table scans.
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailDetails_KillMailTime" ON "KillMailDetails" ("KillMailTime")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_KillMailId" ON "KillMailAttackers" ("KillMailId")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailItems_KillMailId" ON "KillMailItems" ("KillMailId")""");

        // ⚠️ These two are what make the Corporations and Alliances pages of the entity
        // browser usable. Their header runs COUNT(DISTINCT CharacterId) and COUNT(*) over
        // KillMailAttackers filtered on CorporationId / AllianceId — neither of which was
        // indexed, so both were full scans. Measured on a 10,000-member corporation against 8.4M attacker
        // rows: 22 seconds warm for one corp header, against 139 ms for the same figures on
        // a pilot, which filters on the already-indexed CharacterId. That asymmetry was the
        // whole bug — pilots opened instantly while corps looked hung.
        //
        // It only became a problem when the zKillboard import took this table from our own
        // kills to universe-wide. The scan was always there; the table was small enough that
        // nobody could feel it.
        //
        // ⚠️ KillMailId MUST be the second column. These served the header counts on
        // (CorporationId, CharacterId) alone, but that made things far worse elsewhere: the
        // Kills/Losses tab's CTE correlates on BOTH ids —
        //     EXISTS (SELECT 1 FROM KillMailAttackers a
        //             WHERE a.KillMailId = k.KillMailId AND a.CorporationId = @id)
        // — and once a CorporationId index existed SQLite preferred it over
        // IX_KillMailAttackers_KillMailId, then had to visit the table for every row to check
        // KillMailId. That query ran in 1.7s with no CorporationId index at all and did not
        // finish inside 10 minutes with the two-column one. With KillMailId second the EXISTS
        // is a direct seek, and CharacterId/CorporationId trailing still cover the counts.
        //
        // The lesson worth keeping: adding an index changed a plan that was already fine.
        // Measure the queries around the one being fixed, not just the one being fixed.
        db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_KillMailAttackers_CorporationId" """);
        db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_KillMailAttackers_AllianceId" """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_Corp" ON "KillMailAttackers" ("CorporationId", "KillMailId", "CharacterId")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_Alliance" ON "KillMailAttackers" ("AllianceId", "KillMailId", "CorporationId")""");

        // ── Retired: WorklistOrderRules ─────────────────────────────────────
        // The Worklist's per-park order rules were replaced by the source toggles in
        // WorklistSettings (see IsSourceEnabled), which express the same intent without a
        // table to keep in step. Nothing has read this since; dropped so a fresh install and
        // an upgraded one have the same schema.
        db.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "WorklistOrderRules" """);

        // ── Structures — the app's own editable record ──────────────────────
        // Fed from EsiStructureNames by the polling sync, but never written by it: the UI
        // edits this table, so ESI-owned data stays ESI-owned. StructureId is the in-game
        // location id and is the primary key, which is what makes a hand-added row and a
        // polled row the same record.
        foreach (var sql in new[]
        {
            """
            CREATE TABLE IF NOT EXISTS "Structures" (
                "StructureId"        INTEGER NOT NULL PRIMARY KEY,
                "Name"               TEXT    NOT NULL DEFAULT '',
                "SolarSystemId"      INTEGER NOT NULL DEFAULT 0,
                "TypeId"             INTEGER NOT NULL DEFAULT 0,
                "OwnerId"            INTEGER NOT NULL DEFAULT 0,
                "AllianceId"         INTEGER NOT NULL DEFAULT 0,
                "X"                  REAL    NOT NULL DEFAULT 0,
                "Y"                  REAL    NOT NULL DEFAULT 0,
                "Z"                  REAL    NOT NULL DEFAULT 0,
                "NearestCelestialId" INTEGER NOT NULL DEFAULT 0,
                "NearestCelestial"   TEXT    NOT NULL DEFAULT '',
                "Status"             INTEGER NOT NULL DEFAULT 0,
                "Notes"              TEXT    NOT NULL DEFAULT '',
                "FacesTowardId"      INTEGER NOT NULL DEFAULT 0,
                "UpdatedBy"          TEXT    NOT NULL DEFAULT 'esi',
                "UpdatedAt"          TEXT    NOT NULL DEFAULT '2000-01-01 00:00:00+00:00')
            """,
            // Which way a structure faces, added later: 0, not set, for every existing row.
            // Throws "duplicate column" where it is already there, which the loop's catch
            // takes as success. Mirrored in LegacyPostgresSchema.
            """ALTER TABLE "Structures" ADD COLUMN "FacesTowardId" INTEGER NOT NULL DEFAULT 0""",
            """
            CREATE TABLE IF NOT EXISTS "StructureFittings" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "StructureId" INTEGER NOT NULL,
                "Band"        TEXT    NOT NULL DEFAULT '',
                "SlotIndex"   INTEGER NOT NULL DEFAULT 0,
                "TypeId"      INTEGER NOT NULL DEFAULT 0)
            """,
            // Unique so a slot can only hold one module — the constraint, not the UI, is what
            // guarantees it.
            """CREATE UNIQUE INDEX IF NOT EXISTS "IX_StructureFittings_Slot" ON "StructureFittings" ("StructureId","Band","SlotIndex")""",
            """
            CREATE TABLE IF NOT EXISTS "EveRefStructures" (
                "StructureId"   INTEGER NOT NULL PRIMARY KEY,
                "Name"          TEXT    NOT NULL DEFAULT '',
                "OwnerId"       INTEGER NOT NULL DEFAULT 0,
                "SolarSystemId" INTEGER NOT NULL DEFAULT 0,
                "RegionId"      INTEGER NOT NULL DEFAULT 0,
                "TypeId"        INTEGER NOT NULL DEFAULT 0,
                "X"             REAL    NOT NULL DEFAULT 0,
                "Y"             REAL    NOT NULL DEFAULT 0,
                "Z"             REAL    NOT NULL DEFAULT 0,
                "IsPublic"      INTEGER NOT NULL DEFAULT 0,
                "IsMarket"      INTEGER NOT NULL DEFAULT 0,
                "FirstSeen"     TEXT    NOT NULL DEFAULT '',
                "FetchedAt"     TEXT    NOT NULL DEFAULT '2000-01-01 00:00:00+00:00')
            """,
            """
            CREATE TABLE IF NOT EXISTS "IndyStructureServices" (
                "Id"          INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "StructureId" INTEGER NOT NULL,
                "TypeId"      INTEGER NOT NULL DEFAULT 0)
            """,
            """CREATE INDEX IF NOT EXISTS "IX_IndyStructureServices_StructureId" ON "IndyStructureServices" ("StructureId")""",
        })
        {
            try { db.Database.ExecuteSqlRaw(sql); } catch { /* already present */ }
        }

        // "Which killmails was this character an attacker on" — the Overview's kill count,
        // and the one direction the KillMailId index above cannot serve. At 7.8M attacker
        // rows it was a full SCAN taking ~600 ms, repeated on every 60-second Overview
        // refresh. Both columns are in the index so the sub-query is answered from the
        // index alone: measured 599 ms -> under 1 ms, plan SCAN -> SEARCH USING COVERING
        // INDEX. Worth its disk on a table this size.
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_KillMailAttackers_CharacterId" ON "KillMailAttackers" ("CharacterId", "KillMailId")""");

        // ── Map statistics — hourly buckets + daily rollup ──────────────────
        // Keyed by the CCP hour bucket, not by fetch time, so a row from the live ESI
        // poll and the same hour recovered later from the EVE Ref archive collide on the
        // primary key rather than duplicating.
        foreach (var sql in new[]
        {
            """
            CREATE TABLE IF NOT EXISTS "MapSystemJumps" (
                "Bucket"    TEXT    NOT NULL,
                "SystemId"  INTEGER NOT NULL,
                "ShipJumps" INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("Bucket", "SystemId")
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "MapSystemKills" (
                "Bucket"    TEXT    NOT NULL,
                "SystemId"  INTEGER NOT NULL,
                "ShipKills" INTEGER NOT NULL DEFAULT 0,
                "PodKills"  INTEGER NOT NULL DEFAULT 0,
                "NpcKills"  INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("Bucket", "SystemId")
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "MapSystemDailies" (
                "Day"       TEXT    NOT NULL,
                "SystemId"  INTEGER NOT NULL,
                "ShipJumps" INTEGER NOT NULL DEFAULT 0,
                "ShipKills" INTEGER NOT NULL DEFAULT 0,
                "PodKills"  INTEGER NOT NULL DEFAULT 0,
                "NpcKills"  INTEGER NOT NULL DEFAULT 0,
                "Hours"     INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("Day", "SystemId")
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "MapSovereignties" (
                "Bucket"        TEXT    NOT NULL,
                "SystemId"      INTEGER NOT NULL,
                "FactionId"     INTEGER,
                "CorporationId" INTEGER,
                "AllianceId"    INTEGER,
                PRIMARY KEY ("Bucket", "SystemId")
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "MapSovStructures" (
                "Bucket"          TEXT    NOT NULL,
                "StructureId"     INTEGER NOT NULL,
                "SystemId"        INTEGER NOT NULL,
                "AllianceId"      INTEGER,
                "StructureTypeId" INTEGER NOT NULL DEFAULT 0,
                "Adm"             REAL,
                "VulnerableStart" TEXT,
                "VulnerableEnd"   TEXT,
                PRIMARY KEY ("Bucket", "StructureId")
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "MapIndustryIndices" (
                "Bucket"    TEXT    NOT NULL,
                "SystemId"  INTEGER NOT NULL,
                "Activity"  TEXT    NOT NULL,
                "CostIndex" REAL    NOT NULL DEFAULT 0,
                PRIMARY KEY ("Bucket", "SystemId", "Activity")
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "MapFactionWarfares" (
                "Bucket"                 TEXT    NOT NULL,
                "SystemId"               INTEGER NOT NULL,
                "OwnerFactionId"         INTEGER NOT NULL DEFAULT 0,
                "OccupierFactionId"      INTEGER NOT NULL DEFAULT 0,
                "ContestedState"         TEXT    NOT NULL DEFAULT '',
                "VictoryPoints"          INTEGER NOT NULL DEFAULT 0,
                "VictoryPointsThreshold" INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("Bucket", "SystemId")
            )
            """,
            """
            CREATE TABLE IF NOT EXISTS "MapIncursions" (
                "Bucket"          TEXT    NOT NULL,
                "ConstellationId" INTEGER NOT NULL,
                "StagingSystemId" INTEGER NOT NULL DEFAULT 0,
                "FactionId"       INTEGER NOT NULL DEFAULT 0,
                "State"           TEXT    NOT NULL DEFAULT '',
                "Influence"       REAL    NOT NULL DEFAULT 0,
                "HasBoss"         INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("Bucket", "ConstellationId")
            )
            """,
            // Records that a bucket was fetched at all. A quiet hour legitimately produces
            // no stat rows, so without this an empty hour is indistinguishable from one we
            // never had — and every gap-fill pass would re-download it forever.
            """
            CREATE TABLE IF NOT EXISTS "MapStatBuckets" (
                "Dataset"  TEXT    NOT NULL,
                "Bucket"   TEXT    NOT NULL,
                "StoredAt" TEXT    NOT NULL,
                "Source"   TEXT    NOT NULL DEFAULT '',
                "RowCount" INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY ("Dataset", "Bucket")
            )
            """,
            """CREATE INDEX IF NOT EXISTS "IX_MapSystemJumps_Bucket"     ON "MapSystemJumps"    ("Bucket")""",
            """CREATE INDEX IF NOT EXISTS "IX_MapSystemKills_Bucket"     ON "MapSystemKills"    ("Bucket")""",
            """CREATE INDEX IF NOT EXISTS "IX_MapSystemDailies_Day"      ON "MapSystemDailies"  ("Day")""",
            """CREATE INDEX IF NOT EXISTS "IX_MapSovereignties_Bucket"   ON "MapSovereignties"  ("Bucket")""",
            """CREATE INDEX IF NOT EXISTS "IX_MapSovStructures_SystemId" ON "MapSovStructures"  ("SystemId")""",
            // The system view lists recent kills for one system; without this it is a full
            // scan of a table that is well past half a million rows.
            """CREATE INDEX IF NOT EXISTS "IX_KillMailDetails_SolarSystemId" ON "KillMailDetails" ("SolarSystemId")""",
            """CREATE INDEX IF NOT EXISTS "IX_EsiStructureNames_SolarSystemId" ON "EsiStructureNames" ("SolarSystemId")""",

            // ── SDE tables added after this database was last imported ──────────
            // The SDE importer creates its own tables, but only while an import runs. A
            // database imported before one of these was introduced therefore has code
            // querying a table that does not exist yet, which throws rather than returning
            // nothing — the Universe tool died on "no such table: SdePlanetResources".
            // Creating them empty here means the feature is simply blank until the next
            // import instead of breaking the page.
            """CREATE TABLE IF NOT EXISTS "SdePlanetResources" ("PlanetId" INTEGER NOT NULL PRIMARY KEY, "Power" INTEGER NOT NULL DEFAULT 0, "Workforce" INTEGER NOT NULL DEFAULT 0, "ReagentPerCycle" INTEGER NOT NULL DEFAULT 0, "ReagentCycleTime" INTEGER NOT NULL DEFAULT 0, "SecuredCapacity" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "SdeAgents" ("AgentId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '', "CorporationId" INTEGER NOT NULL DEFAULT 0, "LocationId" INTEGER NOT NULL DEFAULT 0, "AgentTypeId" INTEGER NOT NULL DEFAULT 0, "DivisionId" INTEGER NOT NULL DEFAULT 0, "Level" INTEGER NOT NULL DEFAULT 0, "IsLocator" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE INDEX IF NOT EXISTS "IX_SdeAgents_Location" ON "SdeAgents" ("LocationId")""",
            """CREATE TABLE IF NOT EXISTS "SdeAgentTypes" ("AgentTypeId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeCorpDivisions" ("DivisionId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeStationServices" ("ServiceId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeStationOperations" ("OperationId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeStationOperationServices" ("OperationId" INTEGER NOT NULL, "ServiceId" INTEGER NOT NULL, PRIMARY KEY ("OperationId", "ServiceId"))""",

            // ── LP values: median alongside the mean ────────────────────────────
            // Added to the CREATE TABLE after those tables already existed, and
            // CREATE TABLE IF NOT EXISTS does not alter an existing table — so every
            // database that had already run the LP valuation was missing the column
            // and the tool failed with "no such column: l.MedianIskPerLp".
            """ALTER TABLE "LpCorpValues"         ADD COLUMN "MedianIskPerLp" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "LpCorpValueSnapshots" ADD COLUMN "MedianIskPerLp" REAL NOT NULL DEFAULT 0""",

            // ── Indy Parks: catch-all facility ──────────────────────────────────
            // Where jobs go when no category assignment covers the item. Before this
            // existed such an item aborted the whole calculation.
            """ALTER TABLE "IndyParks" ADD COLUMN "DefaultStructureId" INTEGER NULL""",

            // ── Assets: where the root location IS ──────────────────────────────
            // Filled by AssetLocations on every asset poll; null until the first poll
            // after this upgrade, and for the few roots nothing can resolve. Nullable
            // rather than defaulted so that null keeps meaning "unknown".
            """ALTER TABLE "EsiAssets" ADD COLUMN "SolarSystemId" INTEGER NULL""",
            """ALTER TABLE "EsiAssets" ADD COLUMN "RegionId" INTEGER NULL""",

            // ── Assets: what was written on top since the poll ─────────────────
            // Null for a row as the poll gave it. See AssetActivity.
            """ALTER TABLE "EsiAssets" ADD COLUMN "Pending" TEXT NULL""",
            """ALTER TABLE "EsiAssets" ADD COLUMN "PendingFrom" TEXT NULL""",

            // ── Alarms: the hours an alarm is on ────────────────────────────────
            """ALTER TABLE "Alarms" ADD COLUMN "ActiveFrom" TEXT NULL""",
            """ALTER TABLE "Alarms" ADD COLUMN "ActiveThru" TEXT NULL""",

            // ── Character status: the last undock ───────────────────────────────
            // Stamped by the location poll on a docked→space transition; what the
            // Ship Undocks alarm keys on. Null until a character next undocks.
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedAt" TEXT NULL""",
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedFromId" INTEGER NULL""",
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedSystemId" INTEGER NULL""",
            // The ship as it was at the undock, so a later change of ship cannot re-judge it.
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedShipTypeId" INTEGER NULL""",
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedShipItemId" INTEGER NULL""",
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "UndockedShipName" TEXT NULL""",
            // And the last change of system, for the wake-up alarm's arrival mode.
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "SystemChangedAt" TEXT NULL""",
            """ALTER TABLE "CharacterStatuses" ADD COLUMN "PreviousSystemId" INTEGER NULL""",

            // ── SDE columns ─────────────────────────────────────────────────────
            // Deliberately NOT here any more. Twenty of them were mirrored into this
            // list from SdeImportService with an instruction to keep the two in step,
            // and the next four commits to touch the SDE schema did not — which is the
            // whole of why 0.9.13 could not open an existing database. There is now one
            // list, in SdeImportService.EnsureSdeSchema, called below.

            // ── Intel channels ──────────────────────────────────────────────
            // One-time removal of chat already stored twice — the same conversation logged
            // by two of the user's characters, or imported from a second PC's log folder.
            // The unique index on (SourceFile, LineNumber) only ever stopped one file being
            // read twice; it cannot see that two files hold the same messages. Keeps the
            // lowest Id of each group, so provenance points at whichever arrived first.
            """DELETE FROM "ChatMessages" WHERE "Id" IN (SELECT "Id" FROM (SELECT "Id", ROW_NUMBER() OVER (PARTITION BY "ChannelName", "OccurredAt", "SenderName", "Message" ORDER BY "Id") AS rn FROM "ChatMessages") WHERE rn > 1)""",

            """CREATE TABLE IF NOT EXISTS "IntelReports" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "ReportedAt" TEXT NOT NULL DEFAULT '', "ChannelName" TEXT NOT NULL DEFAULT '', "ReporterName" TEXT NOT NULL DEFAULT '', "SystemId" INTEGER NOT NULL DEFAULT 0, "SystemName" TEXT NOT NULL DEFAULT '', "PlayerCount" INTEGER NOT NULL DEFAULT 0, "Note" TEXT NULL, "Obsolete" INTEGER NOT NULL DEFAULT 0, "ObsoleteSetOn" TEXT NULL, "ChatMessageId" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelReports_System_Time" ON "IntelReports" ("SystemId", "ReportedAt")""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelReports_Obsolete_Time" ON "IntelReports" ("Obsolete", "ReportedAt")""",

            // Jump bridges entered by hand (the ones ESI shows are read from corporation
            // structures, never stored). Mirrored for PostgreSQL in LegacyPostgresSchema.
            """CREATE TABLE IF NOT EXISTS "ManualJumpBridges" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "FromSystemId" INTEGER NOT NULL DEFAULT 0, "ToSystemId" INTEGER NOT NULL DEFAULT 0, "Note" TEXT NOT NULL DEFAULT '', "CreatedAt" TEXT NOT NULL DEFAULT '')""",
            """CREATE UNIQUE INDEX IF NOT EXISTS "IX_ManualJumpBridges_Pair" ON "ManualJumpBridges" ("FromSystemId", "ToSystemId")""",
            """CREATE TABLE IF NOT EXISTS "EveScoutConnections" ("Id" TEXT NOT NULL PRIMARY KEY, "HubSystemId" INTEGER NOT NULL DEFAULT 0, "HubSystemName" TEXT NOT NULL DEFAULT '', "HubSignature" TEXT NOT NULL DEFAULT '', "OtherSystemId" INTEGER NOT NULL DEFAULT 0, "OtherSystemName" TEXT NOT NULL DEFAULT '', "OtherSignature" TEXT NOT NULL DEFAULT '', "OtherRegionId" INTEGER NULL, "OtherRegionName" TEXT NOT NULL DEFAULT '', "OtherClass" TEXT NOT NULL DEFAULT '', "WormholeType" TEXT NOT NULL DEFAULT '', "MaxShipSize" TEXT NOT NULL DEFAULT '', "ExpiresAt" TEXT NULL, "ReadAt" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "EveScoutStorms" ("Id" TEXT NOT NULL PRIMARY KEY, "SystemId" INTEGER NOT NULL DEFAULT 0, "SystemName" TEXT NOT NULL DEFAULT '', "RegionId" INTEGER NULL, "RegionName" TEXT NOT NULL DEFAULT '', "StormType" TEXT NOT NULL DEFAULT '', "DisplayName" TEXT NOT NULL DEFAULT '', "HoursInSystem" INTEGER NOT NULL DEFAULT 0, "ReportedAt" TEXT NOT NULL DEFAULT '', "ReadAt" TEXT NOT NULL DEFAULT '')""",

            """CREATE TABLE IF NOT EXISTS "IntelReportCharacters" ("IntelReportId" INTEGER NOT NULL, "CharacterId" INTEGER NOT NULL, "CharacterName" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("IntelReportId", "CharacterId"))""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelReportCharacters_CharacterId" ON "IntelReportCharacters" ("CharacterId")""",
            """ALTER TABLE "IntelReportCharacters" ADD COLUMN "ShipTypeId" INTEGER NULL""",
            """ALTER TABLE "IntelReportCharacters" ADD COLUMN "ShipName" TEXT NULL""",
            """ALTER TABLE "IntelReports" ADD COLUMN "ReporterCharacterId" INTEGER NULL""",
            """ALTER TABLE "IntelReports" ADD COLUMN "NoVisual" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "IntelReports" ADD COLUMN "Message" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "IntelReports" ADD COLUMN "Flags" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "IntelReports" ADD COLUMN "Gate" TEXT NULL""",
            """ALTER TABLE "IntelReports" ADD COLUMN "Ships" TEXT NULL""",
            // Clears, pastes, follow-ups and direction. Mirrored for PostgreSQL in LegacyPostgresSchema.
            """ALTER TABLE "IntelReports" ADD COLUMN "Kind" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "IntelReports" ADD COLUMN "Source" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "IntelReports" ADD COLUMN "ParentReportId" INTEGER NULL""",
            """ALTER TABLE "IntelReports" ADD COLUMN "FromSystemId" INTEGER NULL""",
            """ALTER TABLE "IntelReports" ADD COLUMN "HeadingSystemId" INTEGER NULL""",
            // ⚠️ The chat-message index is unique only above 0: a paste has no chat message
            // and is stored with 0, as often as anyone pastes. The old index, unique over
            // every row, would refuse the second paste ever made.
            """DROP INDEX IF EXISTS "IX_IntelReports_ChatMessageId" """,
            """CREATE UNIQUE INDEX IF NOT EXISTS "IX_IntelReports_ChatMessage" ON "IntelReports" ("ChatMessageId") WHERE "ChatMessageId" > 0""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelReports_Time" ON "IntelReports" ("ReportedAt")""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelReports_Reporter" ON "IntelReports" ("ChannelName", "ReporterName", "ReportedAt")""",
            // Where each pilot was last seen, from reports, pastes and kills. Mirrored for
            // PostgreSQL in LegacyPostgresSchema.
            """CREATE TABLE IF NOT EXISTS "IntelLastSeen" ("CharacterId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NULL, "SeenAt" TEXT NOT NULL DEFAULT '', "SourceRank" INTEGER NOT NULL DEFAULT 0, "Source" INTEGER NOT NULL DEFAULT 0, "SystemId" INTEGER NOT NULL DEFAULT 0, "ReportId" INTEGER NULL, "KillMailId" INTEGER NULL, "ShipTypeId" INTEGER NULL, "ShipName" TEXT NULL, "NoVisual" INTEGER NOT NULL DEFAULT 0, "CorporationId" INTEGER NULL, "AllianceId" INTEGER NULL, "AffiliationAt" TEXT NULL, "AffiliationSource" INTEGER NOT NULL DEFAULT 0, "PrevSystemId" INTEGER NULL, "PrevSeenAt" TEXT NULL, "InSystemSince" TEXT NULL, "WrittenAt" TEXT NOT NULL DEFAULT '')""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_SeenAt" ON "IntelLastSeen" ("SeenAt")""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_System" ON "IntelLastSeen" ("SystemId", "SeenAt")""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_WrittenAt" ON "IntelLastSeen" ("WrittenAt")""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_Name" ON "IntelLastSeen" ("Name")""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_Corporation" ON "IntelLastSeen" ("CorporationId")""",
            """CREATE INDEX IF NOT EXISTS "IX_IntelLastSeen_Alliance" ON "IntelLastSeen" ("AllianceId")""",
            // The intel watch list: pilots, corporations, alliances, hulls and groups always alerted
            // for, or ignored. Mirrored for PostgreSQL in LegacyPostgresSchema.
            """CREATE TABLE IF NOT EXISTS "IntelWatchEntries" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "Kind" TEXT NOT NULL DEFAULT '', "EntityId" INTEGER NOT NULL DEFAULT 0, "Name" TEXT NOT NULL DEFAULT '', "Mode" INTEGER NOT NULL DEFAULT 0, "Note" TEXT NULL, "AddedBy" TEXT NOT NULL DEFAULT '', "AddedAt" TEXT NOT NULL DEFAULT '')""",
            """CREATE UNIQUE INDEX IF NOT EXISTS "IX_IntelWatchEntries_Kind_Entity" ON "IntelWatchEntries" ("Kind", "EntityId")""",
            // The last route the Route Planner sent for each character: what the intel alarms watch
            // ahead of it. Mirrored for PostgreSQL in LegacyPostgresSchema.
            """CREATE TABLE IF NOT EXISTS "CharacterRoutes" ("CharacterId" INTEGER NOT NULL PRIMARY KEY, "DestinationSystemId" INTEGER NOT NULL DEFAULT 0, "SystemIds" TEXT NOT NULL DEFAULT '', "AtIndex" INTEGER NOT NULL DEFAULT 0, "SetAt" TEXT NOT NULL DEFAULT '', "ClearedAt" TEXT NULL)""",
            // Intel whose chat message no longer exists. Two things delete a chat message
            // without a replacement report being written: the dedupe above, and a log file
            // being re-read after its length appeared to go backwards. In both cases the
            // surviving copy has been re-parsed into a fresh report, so the orphan is a
            // duplicate that shows as a repeated sighting in the UI.
            //
            // ⚠️ The guard on MIN(OccurredAt) is what makes this safe now that chat retention
            // exists. An orphan OLDER than the oldest surviving chat message did not lose its
            // message to dedupe — it lost it to a purge, and no replacement was written. This
            // used to be unconditional, on the stated grounds that "nothing purges chat
            // messages on age"; Data Retention makes that false, and without the guard the
            // first startup after a chat purge would silently destroy every intel report
            // derived from the messages it removed.
            //
            // ⚠️ And ChatMessageId > 0. A paste has no chat message at all (it is stored with
            // 0), so without that guard every pasted Local and d-scan would read as an orphan
            // and be deleted on the next start.
            """DELETE FROM "IntelReportCharacters" WHERE "IntelReportId" IN (SELECT "Id" FROM "IntelReports" r WHERE r."ChatMessageId" > 0 AND NOT EXISTS (SELECT 1 FROM "ChatMessages" m WHERE m."Id" = r."ChatMessageId") AND r."ReportedAt" >= COALESCE((SELECT MIN("OccurredAt") FROM "ChatMessages"), ''))""",
            """DELETE FROM "IntelReports" WHERE "ChatMessageId" > 0 AND NOT EXISTS (SELECT 1 FROM "ChatMessages" m WHERE m."Id" = "IntelReports"."ChatMessageId") AND "ReportedAt" >= COALESCE((SELECT MIN("OccurredAt") FROM "ChatMessages"), '')""",

            """CREATE TABLE IF NOT EXISTS "NameLookupMisses" ("Name" TEXT NOT NULL PRIMARY KEY, "CheckedAt" TEXT NULL)""",
            """CREATE TABLE IF NOT EXISTS "CharacterAffiliations" ("CharacterId" INTEGER NOT NULL PRIMARY KEY, "CorporationId" INTEGER NOT NULL DEFAULT 0, "AllianceId" INTEGER NOT NULL DEFAULT 0, "PulledAt" TEXT NULL)""",

            """CREATE TABLE IF NOT EXISTS "SaleExclusions" ("Kind" TEXT NOT NULL, "SaleId" INTEGER NOT NULL, "MarkedAt" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("Kind", "SaleId"))""",

            // ── Alarms ───────────────────────────────────────────────────
            // NB: braces are doubled. ExecuteSqlRaw runs the statement through string.Format,
            // so a literal '{}' default is read as a format placeholder and throws — and
            // since this loop swallows exceptions, the table would simply never be created.
            """CREATE TABLE IF NOT EXISTS "Alarms" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "Name" TEXT NOT NULL DEFAULT '', "Enabled" INTEGER NOT NULL DEFAULT 1, "ConditionType" TEXT NOT NULL DEFAULT '', "ConditionJson" TEXT NOT NULL DEFAULT '{{}}', "Repeat" INTEGER NOT NULL DEFAULT 1, "PollSeconds" INTEGER NOT NULL DEFAULT 60, "CooldownSeconds" INTEGER NOT NULL DEFAULT 0, "Primed" INTEGER NOT NULL DEFAULT 0, "CreatedBy" TEXT NOT NULL DEFAULT 'user', "CreatedAt" TEXT NOT NULL DEFAULT '', "LastCheckedAt" TEXT NULL, "LastFiredAt" TEXT NULL, "FireCount" INTEGER NOT NULL DEFAULT 0, "LastError" TEXT NULL, "ActiveFrom" TEXT NULL, "ActiveThru" TEXT NULL)""",
            """CREATE INDEX IF NOT EXISTS "IX_Alarms_Enabled" ON "Alarms" ("Enabled")""",

            """CREATE TABLE IF NOT EXISTS "AlarmActions" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "AlarmId" INTEGER NOT NULL DEFAULT 0, "Kind" INTEGER NOT NULL DEFAULT 0, "ConfigJson" TEXT NOT NULL DEFAULT '{{}}', "Ordinal" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE INDEX IF NOT EXISTS "IX_AlarmActions_AlarmId" ON "AlarmActions" ("AlarmId")""",

            // The ledger that stops an alarm re-announcing what it has already announced.
            """CREATE TABLE IF NOT EXISTS "AlarmSeenKeys" ("AlarmId" INTEGER NOT NULL, "MatchKey" TEXT NOT NULL, "FirstSeenAt" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("AlarmId", "MatchKey"))""",
            // A staged alarm's acknowledgements: this character's episode is quiet until then.
            """CREATE TABLE IF NOT EXISTS "AlarmSnoozes" ("AlarmId" INTEGER NOT NULL, "ScopeKey" TEXT NOT NULL, "Episode" TEXT NOT NULL DEFAULT '', "Until" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("AlarmId", "ScopeKey"))""",
            """CREATE INDEX IF NOT EXISTS "IX_AlarmSeenKeys_Alarm_Seen" ON "AlarmSeenKeys" ("AlarmId", "FirstSeenAt")""",

            """CREATE TABLE IF NOT EXISTS "AlarmEvents" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "AlarmId" INTEGER NOT NULL DEFAULT 0, "FiredAt" TEXT NOT NULL DEFAULT '', "Summary" TEXT NOT NULL DEFAULT '', "DetailJson" TEXT NULL, "MatchCount" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE INDEX IF NOT EXISTS "IX_AlarmEvents_Alarm_Fired" ON "AlarmEvents" ("AlarmId", "FiredAt")""",

            """CREATE TABLE IF NOT EXISTS "AlarmAlerts" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "AlarmId" INTEGER NOT NULL DEFAULT 0, "AlarmEventId" INTEGER NOT NULL DEFAULT 0, "CreatedAt" TEXT NOT NULL DEFAULT '', "Title" TEXT NOT NULL DEFAULT '', "Body" TEXT NULL, "Dismissed" INTEGER NOT NULL DEFAULT 0, "DismissedAt" TEXT NULL)""",
            """CREATE INDEX IF NOT EXISTS "IX_AlarmAlerts_Dismissed_Created" ON "AlarmAlerts" ("Dismissed", "CreatedAt")""",

            // The web store channel: what the app has told a site about each order, and
            // everything a site has sent back.
            """CREATE TABLE IF NOT EXISTS "StoreWebPushes" ("StoreId" INTEGER NOT NULL, "OrderId" INTEGER NOT NULL, "Hash" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("StoreId", "OrderId"))""",
            """CREATE TABLE IF NOT EXISTS "StoreWebEvents" ("Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, "StoreId" INTEGER NOT NULL DEFAULT 0, "Seq" INTEGER NOT NULL DEFAULT 0, "Kind" TEXT NOT NULL DEFAULT '', "WebOrderId" TEXT NOT NULL DEFAULT '', "BuyerId" INTEGER NOT NULL DEFAULT 0, "BuyerName" TEXT NOT NULL DEFAULT '', "Payload" TEXT NOT NULL DEFAULT '', "ReceivedAt" TEXT NOT NULL DEFAULT '', "Outcome" TEXT NOT NULL DEFAULT '', "Detail" TEXT NOT NULL DEFAULT '', "OrderRef" TEXT NOT NULL DEFAULT '')""",
            """CREATE INDEX IF NOT EXISTS "IX_StoreWebEvents_Store_Seq" ON "StoreWebEvents" ("StoreId", "Seq")""",
            // Pictures the site shows for a store: the banner, bytes and all.
            """CREATE TABLE IF NOT EXISTS "StoreWebAssets" ("StoreId" INTEGER NOT NULL, "Kind" TEXT NOT NULL DEFAULT 'banner', "ContentType" TEXT NOT NULL DEFAULT '', "Sha256" TEXT NOT NULL DEFAULT '', "FileName" TEXT NOT NULL DEFAULT '', "Width" INTEGER NOT NULL DEFAULT 0, "Height" INTEGER NOT NULL DEFAULT 0, "Bytes" BLOB NOT NULL, "UpdatedAt" TEXT NOT NULL DEFAULT '', PRIMARY KEY ("StoreId", "Kind"))""",

            // Intel alarm keys used to be the report's row id, which changes whenever a chat
            // log is re-read — so old sightings kept looking new. They are now content-based
            // and contain a '|'. Re-prime any alarm still holding the old style so the
            // switch banks what is currently visible instead of announcing all of it, then
            // drop those keys. Both statements no-op once there are no old keys left, so
            // this is safe to run on every start.
            """UPDATE "Alarms" SET "Primed" = FALSE WHERE "ConditionType" = 'intel' AND EXISTS (SELECT 1 FROM "AlarmSeenKeys" k WHERE k."AlarmId" = "Alarms"."Id" AND k."MatchKey" LIKE 'intel:%' AND k."MatchKey" NOT LIKE '%|%')""",
            """DELETE FROM "AlarmSeenKeys" WHERE "MatchKey" LIKE 'intel:%' AND "MatchKey" NOT LIKE '%|%'""",

            // A corporation whose token could not read project contributors had the whole
            // corp.projects poll written into its denied list by an earlier build, which
            // stopped its projects updating. Contributors are denied under their own key
            // now; the projects key comes back out. No-op once no list holds it.
            """UPDATE "Corporations" SET "DeniedEndpoints" = trim(replace(',' || "DeniedEndpoints" || ',', ',corp.projects,', ','), ',') WHERE ',' || "DeniedEndpoints" || ',' LIKE '%,corp.projects,%'""",
        }) { try { db.Database.ExecuteSqlRaw(sql); } catch { } }
        // Repairs stations imported before ConstellationId/RegionId/Security were populated
        // from the solar system. The importer now fills them, but an existing install only
        // gets correct values on its next SDE import, which may be months away — and a zero
        // here reads as a legitimate id, so queries grouping on it silently return nothing
        // rather than failing. Restricted to rows that still need it, so it costs nothing
        // once done and is safe to run on every start.
        try
        {
            db.Database.ExecuteSqlRaw("""
                UPDATE "SdeStations"
                SET "ConstellationId" = (SELECT s."ConstellationId" FROM "SdeSolarSystems" s
                                         WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId"),
                    "RegionId"        = (SELECT s."RegionId"        FROM "SdeSolarSystems" s
                                         WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId"),
                    "Security"        = (SELECT s."Security"        FROM "SdeSolarSystems" s
                                         WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId")
                WHERE ("ConstellationId" = 0 OR "RegionId" = 0)
                  AND EXISTS (SELECT 1 FROM "SdeSolarSystems" s
                              WHERE s."SolarSystemId" = "SdeStations"."SolarSystemId")
                """);
        }
        catch { /* nothing to repair on a database that has never had an SDE import */ }
    }

    private static void Sde(AppDbContext db)
    {
        // CREATE TABLE IF NOT EXISTS — idempotent for the full table definition
        var creates = new[]
        {
            """CREATE TABLE IF NOT EXISTS "SdeBuildInfos" ("Id" INTEGER NOT NULL PRIMARY KEY, "BuildNumber" INTEGER NOT NULL, "ReleaseDate" TEXT NOT NULL, "ImportedAt" TEXT NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeCategories" ("CategoryId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "Published" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeGroups" ("GroupId" INTEGER NOT NULL PRIMARY KEY, "CategoryId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "Published" INTEGER NOT NULL, "Anchorable" INTEGER NOT NULL DEFAULT 0, "Anchored" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "SdeMarketGroups" ("MarketGroupId" INTEGER NOT NULL PRIMARY KEY, "ParentGroupId" INTEGER, "Name" TEXT NOT NULL, "Description" TEXT NOT NULL, "IconId" INTEGER, "HasTypes" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeTypes" ("TypeId" INTEGER NOT NULL PRIMARY KEY, "GroupId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "Description" TEXT NOT NULL, "Volume" REAL NOT NULL, "Mass" REAL NOT NULL, "Capacity" REAL NOT NULL, "PortionSize" INTEGER NOT NULL, "BasePrice" REAL, "MarketGroupId" INTEGER, "IconId" INTEGER, "GraphicId" INTEGER, "FactionId" INTEGER, "RaceId" INTEGER, "MetaGroupId" INTEGER, "Published" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeDogmaAttributeCategories" ("CategoryId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeDogmaAttributes" ("AttributeId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "DisplayName" TEXT NOT NULL, "CategoryId" INTEGER, "DefaultValue" REAL NOT NULL, "HighIsGood" INTEGER NOT NULL, "Stackable" INTEGER NOT NULL, "UnitId" INTEGER, "Published" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeDogmaEffects" ("EffectId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "DisplayName" TEXT NOT NULL, "Description" TEXT NOT NULL, "IsOffensive" INTEGER NOT NULL, "IsAssistance" INTEGER NOT NULL, "Published" INTEGER NOT NULL, "EffectCategory" INTEGER NOT NULL DEFAULT 0, "IsWarpSafe" INTEGER NOT NULL DEFAULT 0, "DisallowAutoRepeat" INTEGER NOT NULL DEFAULT 0, "DurationAttributeId" INTEGER, "DischargeAttributeId" INTEGER, "RangeAttributeId" INTEGER, "FalloffAttributeId" INTEGER, "TrackingSpeedAttributeId" INTEGER, "ResistanceAttributeId" INTEGER, "FittingUsageChanceAttributeId" INTEGER)""",
            // The rules the fitting engine runs: one row per modifierInfo entry of each effect.
            // Fighter abilities, and each fighter type's ability slots with their charges and cooldowns.
            """CREATE TABLE IF NOT EXISTS "SdeFighterAbilities" ("AbilityId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '', "Tooltip" TEXT NOT NULL DEFAULT '', "TargetMode" TEXT NOT NULL DEFAULT '', "IconId" INTEGER, "DisallowInHighSec" INTEGER NOT NULL DEFAULT 0, "DisallowInLowSec" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "SdeFighterTypeAbilities" ("TypeId" INTEGER NOT NULL, "Slot" INTEGER NOT NULL, "AbilityId" INTEGER NOT NULL, "CooldownSeconds" REAL, "ChargeCount" INTEGER, "RearmSeconds" REAL, CONSTRAINT "PK_SdeFighterTypeAbilities" PRIMARY KEY ("TypeId", "Slot"))""",
            // Fleet buffs (command bursts and the like): what each buff id changes, and how values combine.
            """CREATE TABLE IF NOT EXISTS "SdeDbuffs" ("DbuffId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '', "AggregateMode" TEXT NOT NULL DEFAULT '', "Operation" TEXT NOT NULL DEFAULT '', "ShowInUi" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeDbuffModifiers" ("DbuffId" INTEGER NOT NULL, "Ordinal" INTEGER NOT NULL, "Kind" TEXT NOT NULL DEFAULT '', "AttributeId" INTEGER NOT NULL, "GroupId" INTEGER, "SkillTypeId" INTEGER, CONSTRAINT "PK_SdeDbuffModifiers" PRIMARY KEY ("DbuffId", "Ordinal"))""",
            """CREATE TABLE IF NOT EXISTS "SdeDogmaEffectModifiers" ("EffectId" INTEGER NOT NULL, "Ordinal" INTEGER NOT NULL, "Func" TEXT NOT NULL, "Domain" TEXT NOT NULL, "Operation" INTEGER, "ModifiedAttributeId" INTEGER, "ModifyingAttributeId" INTEGER, "GroupId" INTEGER, "SkillTypeId" INTEGER, "StoppedEffectId" INTEGER, CONSTRAINT "PK_SdeDogmaEffectModifiers" PRIMARY KEY ("EffectId", "Ordinal"))""",
            """CREATE TABLE IF NOT EXISTS "SdeTypeDogmaAttributes" ("TypeId" INTEGER NOT NULL, "AttributeId" INTEGER NOT NULL, "Value" REAL NOT NULL, PRIMARY KEY ("TypeId", "AttributeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeTypeDogmaEffects" ("TypeId" INTEGER NOT NULL, "EffectId" INTEGER NOT NULL, "IsDefault" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "EffectId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeBlueprints" ("TypeId" INTEGER NOT NULL PRIMARY KEY, "MaxProductionLimit" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeBlueprintMaterials" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "MaterialTypeId" INTEGER NOT NULL, "Quantity" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "Activity", "MaterialTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeBlueprintProducts" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "ProductTypeId" INTEGER NOT NULL, "Quantity" INTEGER NOT NULL, "Probability" REAL NOT NULL, PRIMARY KEY ("TypeId", "Activity", "ProductTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeBlueprintSkills" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "SkillTypeId" INTEGER NOT NULL, "Level" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "Activity", "SkillTypeId"))""",
            // Map geometry: X/Y/Z are galactic metres in CCP's left-handed frame (+X east,
            // +Y up, +Z north). X2D/Y2D is CCP's own published 2D map layout and is NULL
            // outside New Eden — only systems 30000000-30999999 carry it, which is exactly
            // the set the in-game map draws.
            """CREATE TABLE IF NOT EXISTS "SdeRegions" ("RegionId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "FactionId" INTEGER, "IsWormhole" INTEGER NOT NULL, "X" REAL NOT NULL DEFAULT 0, "Y" REAL NOT NULL DEFAULT 0, "Z" REAL NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "SdeConstellations" ("ConstellationId" INTEGER NOT NULL PRIMARY KEY, "RegionId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "IsWormhole" INTEGER NOT NULL, "X" REAL NOT NULL DEFAULT 0, "Y" REAL NOT NULL DEFAULT 0, "Z" REAL NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "SdeSolarSystems" ("SolarSystemId" INTEGER NOT NULL PRIMARY KEY, "ConstellationId" INTEGER NOT NULL, "RegionId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "Security" REAL NOT NULL, "FactionId" INTEGER, "IsWormhole" INTEGER NOT NULL, "X" REAL NOT NULL DEFAULT 0, "Y" REAL NOT NULL DEFAULT 0, "Z" REAL NOT NULL DEFAULT 0, "X2D" REAL, "Y2D" REAL, "SecurityClass" TEXT NOT NULL DEFAULT '', "Radius" REAL NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "SdeStargates" ("StargateId" INTEGER NOT NULL PRIMARY KEY, "SolarSystemId" INTEGER NOT NULL, "DestinationStargateId" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeCelestials" ("ItemId" INTEGER NOT NULL PRIMARY KEY, "SolarSystemId" INTEGER NOT NULL, "TypeId" INTEGER NOT NULL, "Kind" INTEGER NOT NULL, "X" REAL NOT NULL, "Y" REAL NOT NULL, "Z" REAL NOT NULL, "Name" TEXT NOT NULL)""",
            """CREATE INDEX IF NOT EXISTS "IX_SdeCelestials_System" ON "SdeCelestials" ("SolarSystemId")""",
            """CREATE TABLE IF NOT EXISTS "SdeAgents" ("AgentId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '', "CorporationId" INTEGER NOT NULL DEFAULT 0, "LocationId" INTEGER NOT NULL DEFAULT 0, "AgentTypeId" INTEGER NOT NULL DEFAULT 0, "DivisionId" INTEGER NOT NULL DEFAULT 0, "Level" INTEGER NOT NULL DEFAULT 0, "IsLocator" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE INDEX IF NOT EXISTS "IX_SdeAgents_Location" ON "SdeAgents" ("LocationId")""",
            """CREATE TABLE IF NOT EXISTS "SdeAgentTypes" ("AgentTypeId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeCorpDivisions" ("DivisionId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdePlanetResources" ("PlanetId" INTEGER NOT NULL PRIMARY KEY, "Power" INTEGER NOT NULL DEFAULT 0, "Workforce" INTEGER NOT NULL DEFAULT 0, "ReagentPerCycle" INTEGER NOT NULL DEFAULT 0, "ReagentCycleTime" INTEGER NOT NULL DEFAULT 0, "SecuredCapacity" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "SdeStations" ("StationId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "SolarSystemId" INTEGER NOT NULL, "ConstellationId" INTEGER NOT NULL, "RegionId" INTEGER NOT NULL, "CorporationId" INTEGER, "StationTypeId" INTEGER, "Security" REAL NOT NULL, "ReprocessingEfficiency" REAL NOT NULL, "ReprocessingTax" REAL NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeStationServices" ("ServiceId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeStationOperations" ("OperationId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL DEFAULT '')""",
            """CREATE TABLE IF NOT EXISTS "SdeStationOperationServices" ("OperationId" INTEGER NOT NULL, "ServiceId" INTEGER NOT NULL, PRIMARY KEY ("OperationId", "ServiceId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeFactions" ("FactionId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "Description" TEXT NOT NULL, "CorporationId" INTEGER, "MilitiaCorporationId" INTEGER, "SolarSystemId" INTEGER)""",
            """CREATE TABLE IF NOT EXISTS "SdeNpcCorporations" ("CorporationId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "FactionId" INTEGER)""",
            """CREATE TABLE IF NOT EXISTS "SdeRaces" ("RaceId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "Description" TEXT NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeMetaGroups" ("MetaGroupId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeCertificates" ("CertificateId" INTEGER NOT NULL PRIMARY KEY, "GroupId" INTEGER NOT NULL, "Name" TEXT NOT NULL, "Description" TEXT NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeTypeMaterials" ("TypeId" INTEGER NOT NULL, "MaterialTypeId" INTEGER NOT NULL, "Quantity" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "MaterialTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdePlanetSchematics" ("SchematicId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "CycleTime" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdePlanetSchematicTypes" ("SchematicId" INTEGER NOT NULL, "TypeId" INTEGER NOT NULL, "IsInput" INTEGER NOT NULL, "Quantity" INTEGER NOT NULL, PRIMARY KEY ("SchematicId", "TypeId"))""",
            // New tables added in 2026 SDE
            """CREATE TABLE IF NOT EXISTS "SdeDogmaUnits" ("UnitId" INTEGER NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "DisplayName" TEXT NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeIcons" ("IconId" INTEGER NOT NULL PRIMARY KEY, "IconFile" TEXT NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeGraphics" ("GraphicId" INTEGER NOT NULL PRIMARY KEY, "GraphicFile" TEXT)""",
            """CREATE TABLE IF NOT EXISTS "SdeSkins" ("SkinId" INTEGER NOT NULL PRIMARY KEY, "InternalName" TEXT NOT NULL, "SkinMaterialId" INTEGER, "VisibleTranquility" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "SdeSkinTypes" ("SkinId" INTEGER NOT NULL, "TypeId" INTEGER NOT NULL, PRIMARY KEY ("SkinId", "TypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeSkinLicenses" ("LicenseTypeId" INTEGER NOT NULL PRIMARY KEY, "SkinId" INTEGER NOT NULL, "Duration" INTEGER NOT NULL)""",

            // ── Tables added in 0.9.13 ──────────────────────────────────────────
            // The import writes SdeIndustryModifierSources at stage 0.93, and on any database
            // that predates it the import died there — after the wipe, so the rollback fired and
            // the SDE could never move forward. EsiNpcCorpProfiles is filled from ESI rather than
            // the SDE and is here only because it shares the fault: added to the model, and to
            // LegacyPostgresSchema, and to no list SQLite reads.
            """CREATE TABLE IF NOT EXISTS "SdeIndustryModifierSources" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "BonusKind" TEXT NOT NULL, "DogmaAttributeId" INTEGER NOT NULL, "FilterId" INTEGER NULL, CONSTRAINT "PK_SdeIndustryModifierSources" PRIMARY KEY ("TypeId", "Activity", "BonusKind", "DogmaAttributeId"))""",
            """CREATE TABLE IF NOT EXISTS "EsiNpcCorpProfiles" ("CorporationId" INTEGER NOT NULL CONSTRAINT "PK_EsiNpcCorpProfiles" PRIMARY KEY, "Ticker" TEXT NOT NULL, "Description" TEXT NOT NULL, "Url" TEXT NOT NULL, "CeoId" INTEGER NOT NULL, "HomeStationId" INTEGER NOT NULL, "MemberCount" INTEGER NOT NULL, "TaxRate" REAL NOT NULL, "FetchedUtc" TEXT NOT NULL)""",

            // ── Names in the client's other languages ───────────────────────────
            // Display only: the English stays in every Name column. See SdeName. A new table, so
            // on an existing database the fingerprint grows and the import that fills it starts on
            // its own after the upgrade.
            """CREATE TABLE IF NOT EXISTS "SdeNames" ("Kind" INTEGER NOT NULL, "Id" INTEGER NOT NULL, "Lang" TEXT NOT NULL, "Name" TEXT NOT NULL DEFAULT '', CONSTRAINT "PK_SdeNames" PRIMARY KEY ("Kind", "Id", "Lang"))""",
            // And the descriptions, which are read a row at a time rather than loaded: see SdeText.
            // A new table too, with the same consequence.
            """CREATE TABLE IF NOT EXISTS "SdeTexts" ("Kind" INTEGER NOT NULL, "Id" INTEGER NOT NULL, "Lang" TEXT NOT NULL, "Text" TEXT NOT NULL DEFAULT '', CONSTRAINT "PK_SdeTexts" PRIMARY KEY ("Kind", "Id", "Lang"))""",

            // ── Planetary Industry ──────────────────────────────────────────────
            // Which processors run each schematic (planetSchematics.yaml's pins, which the import
            // used to drop), and the raw resources each planet type yields (derived — the SDE has
            // no such table; see DerivePlanetTypeResources). New tables, so on an existing
            // database the fingerprint grows and the import that fills them starts on its own.
            // Mirrored for PostgreSQL in LegacyPostgresSchema.
            """CREATE TABLE IF NOT EXISTS "SdePlanetSchematicPins" ("SchematicId" INTEGER NOT NULL, "PinTypeId" INTEGER NOT NULL, CONSTRAINT "PK_SdePlanetSchematicPins" PRIMARY KEY ("SchematicId", "PinTypeId"))""",
            // Certificates' skills and recommended ships, compression, and the journal's entry
            // types: SDE content that used to be left in the file. New tables, so the fingerprint
            // grows and the import that fills them starts on its own. Mirrored for PostgreSQL in
            // LegacyPostgresSchema.
            """CREATE TABLE IF NOT EXISTS "SdeCertificateSkills" ("CertificateId" INTEGER NOT NULL, "SkillTypeId" INTEGER NOT NULL, "Basic" INTEGER NOT NULL DEFAULT 0, "Standard" INTEGER NOT NULL DEFAULT 0, "Improved" INTEGER NOT NULL DEFAULT 0, "Advanced" INTEGER NOT NULL DEFAULT 0, "Elite" INTEGER NOT NULL DEFAULT 0, CONSTRAINT "PK_SdeCertificateSkills" PRIMARY KEY ("CertificateId", "SkillTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeCertificateRecommendations" ("CertificateId" INTEGER NOT NULL, "ShipTypeId" INTEGER NOT NULL, CONSTRAINT "PK_SdeCertificateRecommendations" PRIMARY KEY ("CertificateId", "ShipTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeCompressibleTypes" ("TypeId" INTEGER NOT NULL, "CompressedTypeId" INTEGER NOT NULL, CONSTRAINT "PK_SdeCompressibleTypes" PRIMARY KEY ("TypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdeAccountingEntryTypes" ("EntryTypeId" INTEGER NOT NULL, "InternalName" TEXT NOT NULL DEFAULT '', "Name" TEXT NOT NULL DEFAULT '', "Description" TEXT NOT NULL DEFAULT '', "JournalMessage" TEXT NOT NULL DEFAULT '', CONSTRAINT "PK_SdeAccountingEntryTypes" PRIMARY KEY ("EntryTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "SdePlanetTypeResources" ("PlanetTypeId" INTEGER NOT NULL, "ResourceTypeId" INTEGER NOT NULL, "PlanetType" TEXT NOT NULL DEFAULT '', CONSTRAINT "PK_SdePlanetTypeResources" PRIMARY KEY ("PlanetTypeId", "ResourceTypeId"))""",
        };
        foreach (var sql in creates)
            SqliteBusy.Retry(() => db.Database.ExecuteSqlRaw(sql), null);

        // ALTER TABLE ADD COLUMN for tables that existed before these columns were added.
        // SQLite ALTER TABLE does not support IF NOT EXISTS, so we catch the duplicate-column error.
        var alters = new[]
        {
            """ALTER TABLE "SdeStations" ADD COLUMN "OperationId" INTEGER""",
            """ALTER TABLE "SdeGroups" ADD COLUMN "Anchorable" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeGroups" ADD COLUMN "Anchored"   INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeTypes"  ADD COLUMN "GraphicId"  INTEGER""",
            """ALTER TABLE "SdeTypes"  ADD COLUMN "FactionId"  INTEGER""",
            """ALTER TABLE "SdeTypes"  ADD COLUMN "RaceId"     INTEGER""",
            """ALTER TABLE "SdeTypes"  ADD COLUMN "MetaGroupId" INTEGER""",
            // Planets, moons, belts and stars: the rest of what the SDE says about each.
            """ALTER TABLE "SdeCelestials" ADD COLUMN "OrbitId" INTEGER""",
            """ALTER TABLE "SdeCelestials" ADD COLUMN "Radius" REAL""",
            """ALTER TABLE "SdeCelestials" ADD COLUMN "Attributes" TEXT""",
            """ALTER TABLE "SdeCelestials" ADD COLUMN "Statistics" TEXT""",
            """ALTER TABLE "SdeCelestials" ADD COLUMN "MoonIds" TEXT""",
            """ALTER TABLE "SdeCelestials" ADD COLUMN "AsteroidBeltIds" TEXT""",
            """ALTER TABLE "SdeCelestials" ADD COLUMN "NpcStationIds" TEXT""",
            // Map geometry, added for the Universe tool.
            """ALTER TABLE "SdeRegions"        ADD COLUMN "X" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeRegions"        ADD COLUMN "Y" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeRegions"        ADD COLUMN "Z" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeConstellations" ADD COLUMN "X" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeConstellations" ADD COLUMN "Y" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeConstellations" ADD COLUMN "Z" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems"   ADD COLUMN "X" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems"   ADD COLUMN "Y" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems"   ADD COLUMN "Z" REAL NOT NULL DEFAULT 0""",
            // Nullable on purpose: CCP publishes a 2D layout only for New Eden, so a NULL
            // here means "not on the in-game map" (wormhole, abyssal, Zarzakh) rather than
            // "at the origin".
            """ALTER TABLE "SdeSolarSystems"   ADD COLUMN "X2D" REAL""",
            """ALTER TABLE "SdeSolarSystems"   ADD COLUMN "Y2D" REAL""",
            """ALTER TABLE "SdeSolarSystems"   ADD COLUMN "SecurityClass" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeSolarSystems"   ADD COLUMN "Radius" REAL NOT NULL DEFAULT 0""",

            // ── Columns added in 0.9.13 ─────────────────────────────────────────
            // Generated from the entity model rather than transcribed: a type written by
            // hand that differs from the one EnsureCreated emits gives upgraded installs a
            // different column type from fresh ones, and nothing throws to say so.
            // -- SdeCategories (1)
            """ALTER TABLE "SdeCategories" ADD COLUMN "IconId" INTEGER""",
            // -- SdeConstellations (1)
            """ALTER TABLE "SdeConstellations" ADD COLUMN "WormholeClassId" INTEGER""",
            """ALTER TABLE "SdeConstellations" ADD COLUMN "FactionId" INTEGER""",
            // -- SdeDogmaAttributes (9)
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "Description" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "IconId" INTEGER""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "MinAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "MaxAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "TooltipTitle" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "TooltipDescription" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "DataType" INTEGER""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "DisplayWhenZero" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeDogmaAttributes" ADD COLUMN "ChargeRechargeTimeId" INTEGER""",
            // -- SdeDogmaEffects: what the fitting engine runs on (10)
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "EffectCategory" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "IsWarpSafe" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "DisallowAutoRepeat" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "DurationAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "DischargeAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "RangeAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "FalloffAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "TrackingSpeedAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "ResistanceAttributeId" INTEGER""",
            """ALTER TABLE "SdeDogmaEffects" ADD COLUMN "FittingUsageChanceAttributeId" INTEGER""",
            // -- SdeFactions (4)
            """ALTER TABLE "SdeFactions" ADD COLUMN "IconId" INTEGER""",
            """ALTER TABLE "SdeFactions" ADD COLUMN "ShortDescription" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeFactions" ADD COLUMN "SizeFactor" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeFactions" ADD COLUMN "UniqueName" INTEGER NOT NULL DEFAULT 0""",
            // -- SdeGroups (3)
            """ALTER TABLE "SdeGroups" ADD COLUMN "IconId" INTEGER""",
            """ALTER TABLE "SdeGroups" ADD COLUMN "FittableNonSingleton" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeGroups" ADD COLUMN "UseBasePrice" INTEGER NOT NULL DEFAULT 0""",
            // -- SdeMetaGroups (4)
            """ALTER TABLE "SdeMetaGroups" ADD COLUMN "Description" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeMetaGroups" ADD COLUMN "IconId" INTEGER""",
            """ALTER TABLE "SdeMetaGroups" ADD COLUMN "IconSuffix" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeMetaGroups" ADD COLUMN "ColorHex" TEXT NOT NULL DEFAULT ''""",
            // -- SdeNpcCorporations (18)
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "StationId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "SolarSystemId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "Ticker" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "Description" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "CeoId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "TaxRate" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "Size" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "Extent" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "MemberLimit" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "MinSecurity" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "MinimumJoinStanding" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "EnemyId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "FriendId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "RaceId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "IconId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "MainActivityId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "SecondaryActivityId" INTEGER""",
            """ALTER TABLE "SdeNpcCorporations" ADD COLUMN "Deleted" INTEGER NOT NULL DEFAULT 0""",
            // -- SdeRaces (2)
            """ALTER TABLE "SdeRaces" ADD COLUMN "IconId" INTEGER""",
            """ALTER TABLE "SdeRaces" ADD COLUMN "ShipTypeId" INTEGER""",
            // -- SdeRegions (3)
            """ALTER TABLE "SdeRegions" ADD COLUMN "Description" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeRegions" ADD COLUMN "NebulaId" INTEGER""",
            """ALTER TABLE "SdeRegions" ADD COLUMN "WormholeClassId" INTEGER""",
            // -- SdeSolarSystems (10)
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "WormholeClassId" INTEGER""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "Border" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "Corridor" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "Fringe" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "Hub" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "International" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "Regional" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "Luminosity" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "VisualEffect" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeSolarSystems" ADD COLUMN "StarId" INTEGER""",
            // -- SdeStationOperations (9)
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "ActivityId" INTEGER""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "Description" TEXT NOT NULL DEFAULT ''""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "ManufacturingFactor" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "ResearchFactor" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "Ratio" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "Border" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "Corridor" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "Fringe" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStationOperations" ADD COLUMN "Hub" REAL NOT NULL DEFAULT 0""",
            // -- SdeStations (8)
            """ALTER TABLE "SdeStations" ADD COLUMN "CelestialIndex" INTEGER""",
            """ALTER TABLE "SdeStations" ADD COLUMN "OrbitId" INTEGER""",
            """ALTER TABLE "SdeStations" ADD COLUMN "OrbitIndex" INTEGER""",
            """ALTER TABLE "SdeStations" ADD COLUMN "ReprocessingHangarFlag" INTEGER""",
            """ALTER TABLE "SdeStations" ADD COLUMN "UseOperationName" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStations" ADD COLUMN "X" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStations" ADD COLUMN "Y" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeStations" ADD COLUMN "Z" REAL NOT NULL DEFAULT 0""",
            // -- SdeTypes (9)
            """ALTER TABLE "SdeTypes" ADD COLUMN "PackagedVolume" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "MetaLevel" INTEGER""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "TechLevel" INTEGER""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "IsRepackable" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "IsDynamicType" INTEGER NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "Radius" REAL NOT NULL DEFAULT 0""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "VariationParentTypeId" INTEGER""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "SoundId" INTEGER""",
            """ALTER TABLE "SdeTypes" ADD COLUMN "ShipTreeGroupId" INTEGER""",
        };
        // ⚠️ Only the duplicate column is "already done". A locked database swallowed here would
        // skip the column and fail the import later, on a write that names it.
        foreach (var sql in alters)
        {
            try { SqliteBusy.Retry(() => db.Database.ExecuteSqlRaw(sql), null); }
            catch (Exception ex) when (!SqliteBusy.IsBusy(ex)) { /* column already exists — idempotent */ }
        }
    }

    private static void Hobo(AppDbContext db)
    {
        var ddl = new[]
        {
            """CREATE TABLE IF NOT EXISTS "HoboBuildInfos" ("Id" INTEGER NOT NULL PRIMARY KEY, "ImportedAt" TEXT NOT NULL, "Revision" INTEGER NOT NULL DEFAULT 0)""",
            """CREATE TABLE IF NOT EXISTS "HoboBlueprints" ("TypeId" INTEGER NOT NULL PRIMARY KEY, "MaxProductionLimit" INTEGER NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "HoboBlueprintActivities" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "Time" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "Activity"))""",
            """CREATE TABLE IF NOT EXISTS "HoboBlueprintMaterials" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "MaterialTypeId" INTEGER NOT NULL, "Quantity" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "Activity", "MaterialTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "HoboBlueprintProducts" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "ProductTypeId" INTEGER NOT NULL, "Quantity" INTEGER NOT NULL, "Probability" REAL NOT NULL, PRIMARY KEY ("TypeId", "Activity", "ProductTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "HoboBlueprintSkills" ("TypeId" INTEGER NOT NULL, "Activity" TEXT NOT NULL, "SkillTypeId" INTEGER NOT NULL, "Level" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "Activity", "SkillTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "HoboTypeMaterials" ("TypeId" INTEGER NOT NULL, "MaterialTypeId" INTEGER NOT NULL, "Quantity" INTEGER NOT NULL, PRIMARY KEY ("TypeId", "MaterialTypeId"))""",
            """CREATE TABLE IF NOT EXISTS "HoboRepackagedVolumes" ("TypeId" INTEGER NOT NULL PRIMARY KEY, "Volume" REAL NOT NULL)""",
            """CREATE TABLE IF NOT EXISTS "HoboCompressibleTypes" ("SourceTypeId" INTEGER NOT NULL PRIMARY KEY, "CompressedTypeId" INTEGER NOT NULL)""",
        };
        foreach (var sql in ddl)
            SqliteBusy.Retry(() => db.Database.ExecuteSqlRaw(sql), null);

        // ALTER TABLE ADD COLUMN for databases that predate the column.
        // SQLite ALTER TABLE does not support IF NOT EXISTS, so the duplicate-column error is
        // caught, exactly as EnsureSdeSchemaAsync does it.
        var alters = new[]
        {
            """ALTER TABLE "HoboBuildInfos" ADD COLUMN "Revision" INTEGER NOT NULL DEFAULT 0""",
        };
        // Only the duplicate column is "already done"; a locked database is waited out (SqliteBusy).
        foreach (var sql in alters)
        {
            try { SqliteBusy.Retry(() => db.Database.ExecuteSqlRaw(sql), null); }
            catch (Exception ex) when (!SqliteBusy.IsBusy(ex)) { /* column already exists - idempotent */ }
        }
    }

    private static readonly string[] TelemetryTables =
    [
        """
        CREATE TABLE IF NOT EXISTS "AgentInteractions" (
            "Id"             INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "ConversationId" TEXT    NOT NULL DEFAULT '',
            "StartedAt"      TEXT    NOT NULL DEFAULT '',
            "DurationMs"     INTEGER NOT NULL DEFAULT 0,
            "Provider"       TEXT    NOT NULL DEFAULT '',
            "Model"          TEXT    NOT NULL DEFAULT '',
            "RoundTrips"     INTEGER NOT NULL DEFAULT 0,
            "ToolCallCount"  INTEGER NOT NULL DEFAULT 0,
            "QueryCount"     INTEGER NOT NULL DEFAULT 0,
            "ToolsUsed"      TEXT    NOT NULL DEFAULT '',
            "StopReason"     TEXT    NOT NULL DEFAULT '',
            "Error"          TEXT    NOT NULL DEFAULT '',
            "UserChars"      INTEGER NOT NULL DEFAULT 0,
            "ResponseChars"  INTEGER NOT NULL DEFAULT 0
        )
        """,
        """
        CREATE TABLE IF NOT EXISTS "AgentToolCalls" (
            "Id"            INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "InteractionId" INTEGER NOT NULL DEFAULT 0,
            "Sequence"      INTEGER NOT NULL DEFAULT 0,
            "OccurredAt"    TEXT    NOT NULL DEFAULT '',
            "ToolName"      TEXT    NOT NULL DEFAULT '',
            "DurationMs"    INTEGER NOT NULL DEFAULT 0,
            "InputJson"     TEXT    NOT NULL DEFAULT '',
            "ResultChars"   INTEGER NOT NULL DEFAULT 0,
            "RowCount"      INTEGER NOT NULL DEFAULT -1,
            "Error"         TEXT    NOT NULL DEFAULT ''
        )
        """,
        """
        CREATE TABLE IF NOT EXISTS "ServiceUsage" (
            "Id"                INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "OccurredAt"        TEXT    NOT NULL DEFAULT '',
            "InteractionId"     INTEGER NULL,
            "Kind"              TEXT    NOT NULL DEFAULT '',
            "Provider"          TEXT    NOT NULL DEFAULT '',
            "Model"             TEXT    NOT NULL DEFAULT '',
            "IsLocal"           INTEGER NOT NULL DEFAULT 0,
            "UnitKind"          TEXT    NOT NULL DEFAULT '',
            "InputUnits"        INTEGER NOT NULL DEFAULT 0,
            "OutputUnits"       INTEGER NOT NULL DEFAULT 0,
            "CacheReadUnits"    INTEGER NOT NULL DEFAULT 0,
            "CacheWriteUnits"   INTEGER NOT NULL DEFAULT 0,
            "UnitsAreEstimated" INTEGER NOT NULL DEFAULT 0,
            "DurationMs"        INTEGER NOT NULL DEFAULT 0,
            "Error"             TEXT    NOT NULL DEFAULT ''
        )
        """,
        """
        CREATE TABLE IF NOT EXISTS "ServiceRates" (
            "Id"                INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            "Kind"              TEXT    NOT NULL DEFAULT '',
            "Provider"          TEXT    NOT NULL DEFAULT '',
            "Model"             TEXT    NOT NULL DEFAULT '',
            "InputPerUnit"      TEXT    NOT NULL DEFAULT '0',
            "OutputPerUnit"     TEXT    NOT NULL DEFAULT '0',
            "CacheReadPerUnit"  TEXT    NOT NULL DEFAULT '0',
            "CacheWritePerUnit" TEXT    NOT NULL DEFAULT '0',
            "Notes"             TEXT    NOT NULL DEFAULT '',
            "UpdatedAt"         TEXT    NOT NULL DEFAULT ''
        )
        """,
    ];

    private static readonly string[] TelemetryIndexes =
    [
        """CREATE INDEX IF NOT EXISTS "IX_AgentInteractions_StartedAt" ON "AgentInteractions" ("StartedAt")""",
        """CREATE INDEX IF NOT EXISTS "IX_AgentInteractions_Conversation" ON "AgentInteractions" ("ConversationId", "StartedAt")""",
        """CREATE INDEX IF NOT EXISTS "IX_AgentToolCalls_Interaction" ON "AgentToolCalls" ("InteractionId", "Sequence")""",
        """CREATE INDEX IF NOT EXISTS "IX_AgentToolCalls_OccurredAt" ON "AgentToolCalls" ("OccurredAt")""",
        """CREATE INDEX IF NOT EXISTS "IX_ServiceUsage_OccurredAt" ON "ServiceUsage" ("OccurredAt")""",
        """CREATE INDEX IF NOT EXISTS "IX_ServiceUsage_Kind_OccurredAt" ON "ServiceUsage" ("Kind", "OccurredAt")""",
        """CREATE UNIQUE INDEX IF NOT EXISTS "IX_ServiceRates_Key" ON "ServiceRates" ("Kind", "Provider", "Model")""",
    ];
}
