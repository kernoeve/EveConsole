using Microsoft.EntityFrameworkCore;

namespace EveConsole.Data;

/// <summary>
/// The rows the app cannot work without: a market to price against, the settings row every
/// preferences screen reads, the two opportunity filters.
///
/// <para>Run on every start by the client that owns the schema, after the migrations, and not part
/// of one: each writes only what is absent, so a table emptied by a restore or a wipe gets its
/// defaults back, and copying a database to a server can leave them out — they have fixed keys,
/// and the copied rows bring the same ones.</para>
///
/// <para>⚠️ One spelling for both engines: TRUE and FALSE, ON CONFLICT DO NOTHING, and a typed NULL —
/// in an INSERT … SELECT … UNION ALL PostgreSQL settles an untyped one as text.</para>
///
/// <para>⚠️ EVERY NOT NULL COLUMN IS NAMED, and must stay that way. A fresh database is built from the
/// model, where a C# initialiser is not a default the database knows, so a column left out here has
/// no value at all for a new user while everybody else has one. That stopped 0.9.10 starting for
/// every new install. tools/FreshInstallCheck runs these on a new database of each engine.</para>
/// </summary>
public static class DatabaseSeeds
{
    public static void Apply(DbContext db)
    {
        foreach (var sql in Statements) db.Database.ExecuteSqlRaw(sql);
    }

    private static readonly string[] Statements =
    [
        // The regions price history is kept for: The Forge and Domain.
        """
        INSERT INTO "PriceHistoryRegions" ("RegionId", "RegionName")
        SELECT 10000002, 'The Forge' WHERE NOT EXISTS (SELECT 1 FROM "PriceHistoryRegions")
        UNION ALL
        SELECT 10000043, 'Domain'    WHERE NOT EXISTS (SELECT 1 FROM "PriceHistoryRegions")
        """,
        // Region price sources: The Forge and Domain, all stations, high and low orders filtered at
        // 1%. Both rows look at the table as it was before the insert, so they come together, and
        // never to a database that has any.
        """
        INSERT INTO "MarketPricingConfigs"
            ("Method", "LocationName", "LocationId", "PriceType", "IsEnabled", "SortOrder", "LastStatus", "StationFilter", "UsePercentileFilter", "PercentilePercent")
        SELECT 'Region', 'The Forge', 10000002, 'Midpoint', TRUE, 0, '', CAST(NULL AS BIGINT), TRUE, 1.0
        WHERE NOT EXISTS (SELECT 1 FROM "MarketPricingConfigs")
        UNION ALL
        SELECT 'Region', 'Domain',    10000043, 'Midpoint', TRUE, 1, '', CAST(NULL AS BIGINT), TRUE, 1.0
        WHERE NOT EXISTS (SELECT 1 FROM "MarketPricingConfigs")
        """,
        // Assets and manufacturing valued at The Forge's sell prices, 15% on top of build cost for
        // items nobody sells, and buy orders below 10% of build cost ignored. The Forge's source is
        // looked up by its region, whatever key it was given.
        """
        INSERT INTO "MarketDefaultSettings"
            ("Id", "AssetValueConfigId", "AssetValuePriceType", "ManufacturingConfigId", "ManufacturingPriceType",
             "MissingPriceMarkupPct", "FilterLowballBuyOrders", "LowballBuyOrderThresholdPct",
             "PurchaseWhenCheaper", "PurchaseThresholdPct",
             "ContractAverageDays", "ContractCheckEnabled", "ContractCheckPct",
             "ContractMinCountEnabled", "ContractMinCount",
             "NetWorthBuildCapEnabled", "NetWorthBuildCapPct", "AcquisitionDays",
             "IgnoreContractPrices")
        SELECT 1,
               (SELECT "Id" FROM "MarketPricingConfigs" WHERE "LocationId" = 10000002 LIMIT 1), 'Sell',
               (SELECT "Id" FROM "MarketPricingConfigs" WHERE "LocationId" = 10000002 LIMIT 1), 'Sell',
               15.0, TRUE, 10.0,
               FALSE, 100.0,
               30, TRUE, 50.0,
               TRUE, 3,
               TRUE, 50.0, 30,
               FALSE
        WHERE NOT EXISTS (SELECT 1 FROM "MarketDefaultSettings")
        """,
        // Every alert on.
        """
        INSERT INTO "AlertSettings"
            ("Id", "SkillQueueEmpty", "SkillQueuePaused", "SkillQueueEmptyInDays", "SkillQueueEmptyDays",
             "AssetSafety", "InactiveStandingProjects", "StandingBuyOrdersAttention", "UnriggedIndustryJobs", "IndustryJobsReady",
             "OutstandingContracts", "ExpiringContracts",
             "PiExtractors", "PiStorage", "PiInputs", "PiFreeSlots", "PiStaleData", "UnreadMail",
             "StructureFuel", "StructureFuelDays", "StructureAttacked", "StructureFitMissing", "StructureFitWrong",
             "StructureAmmoLow", "StructureAmmoPct", "StructureFightersLow", "StructureFightersPct",
             "DenAnarchy", "DenAnarchyLevel", "DenAttacked", "DenNewMto")
        VALUES (1, TRUE, TRUE, TRUE, 30, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE, TRUE,
                TRUE, 3, TRUE, TRUE, TRUE, TRUE, 50, TRUE, 50,
                TRUE, 3, TRUE, TRUE)
        ON CONFLICT DO NOTHING
        """,
        // Left out of Trade Opportunities: Blueprints & Reactions (2), Ship SKINs (1954), Special
        // Edition Assets (1659), Apparel (1396), Skills (150), Trade Goods (19).
        """
        INSERT INTO "TradeOpportunitiesSettings" ("Id", "ExcludedMarketGroupIds")
        VALUES (1, '2,1954,1659,1396,150,19')
        ON CONFLICT DO NOTHING
        """,
        // Industry Opportunities leaves nothing out.
        """
        INSERT INTO "IndustryOpportunitiesSettings" ("Id", "ExcludedMarketGroupIds", "IncludedMarketGroupIds")
        VALUES (1, '', '')
        ON CONFLICT DO NOTHING
        """,
    ];
}
