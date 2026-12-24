using Microsoft.EntityFrameworkCore.Migrations;

namespace EveConsole.Data.Migrations;

/// <summary>
/// The tables of the baseline that have no entity and are only ever read with SQL, so
/// <c>dotnet ef migrations add</c> does not know them. ⚠️ Never edited again, as the baseline itself.
/// </summary>
internal static class BaselineTables
{
    public static void Create(MigrationBuilder migration, bool postgres)
    {
        var bigint = postgres ? "bigint" : "INTEGER";
        var number = postgres ? "integer" : "INTEGER";
        var flag   = postgres ? "boolean" : "INTEGER";
        var text   = postgres ? "text" : "TEXT";

        // Each owner's assets exactly as ESI last gave them, beside EsiAssets, which has since been
        // changed by what the app saw happen. The same columns; see AssetActivity.
        migration.CreateTable("EsiAssetsPolled", t => new
        {
            OwnerId          = t.Column<long>(bigint),
            OwnerType        = t.Column<string>(text),
            ItemId           = t.Column<long>(bigint),
            TypeId           = t.Column<int>(number, defaultValue: 0),
            LocationId       = t.Column<long>(bigint, defaultValue: 0L),
            LocationType     = t.Column<string>(text, defaultValue: ""),
            LocationFlag     = t.Column<string>(text, defaultValue: ""),
            Quantity         = t.Column<int>(number, defaultValue: 0),
            IsSingleton      = t.Column<bool>(flag, defaultValue: false),
            IsBlueprintCopy  = t.Column<bool>(flag, nullable: true),
            RootLocationId   = t.Column<long>(bigint, defaultValue: 0L),
            RootLocationType = t.Column<string>(text, defaultValue: ""),
            SolarSystemId    = t.Column<int>(number, nullable: true),
            RegionId         = t.Column<int>(number, nullable: true),
        }, constraints: t => t.PrimaryKey("PK_EsiAssetsPolled", x => new { x.OwnerId, x.OwnerType, x.ItemId }));

        // The market groups the two opportunity screens leave out, one row each.
        migration.CreateTable("TradeOpportunitiesSettings", t => new
        {
            Id                     = t.Column<int>(number),
            ExcludedMarketGroupIds = t.Column<string>(text, defaultValue: ""),
        }, constraints: t => t.PrimaryKey("PK_TradeOpportunitiesSettings", x => x.Id));

        migration.CreateTable("IndustryOpportunitiesSettings", t => new
        {
            Id                     = t.Column<int>(number),
            ExcludedMarketGroupIds = t.Column<string>(text, defaultValue: ""),
            IncludedMarketGroupIds = t.Column<string>(text, defaultValue: ""),
        }, constraints: t => t.PrimaryKey("PK_IndustryOpportunitiesSettings", x => x.Id));

        // The logins several clients share (SharedLogins). A SQLite database has one client, which
        // keeps them in its own files.
        if (postgres)
            migration.CreateTable("ServiceSecrets", t => new
            {
                Reference = t.Column<string>(text),
                Value     = t.Column<string>(text),
            }, constraints: t => t.PrimaryKey("PK_ServiceSecrets", x => x.Reference));
    }
}
