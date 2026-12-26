using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EveConsole.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class ToolEnhancements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MentionId",
                table: "SlackWebhooks",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "SellEstimated",
                table: "MarketItemPrices",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "IssuedByCharacterId",
                table: "EsiMarketOrders",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MentionId",
                table: "DiscordWebhooks",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "Incomplete",
                table: "BuildCosts",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SendError",
                table: "Alarms",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NtfyTopics",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Server = table.Column<string>(type: "TEXT", nullable: false),
                    Topic = table.Column<string>(type: "TEXT", nullable: false),
                    Token = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NtfyTopics", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedFilters",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Tool = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Rows = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedFilters", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedProductionPlans",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Content = table.Column<string>(type: "TEXT", nullable: false),
                    NetCost = table.Column<decimal>(type: "TEXT", nullable: false),
                    MarketValue = table.Column<decimal>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedProductionPlans", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SavedRoutes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Stops = table.Column<string>(type: "TEXT", nullable: false),
                    ReturnsToStart = table.Column<bool>(type: "INTEGER", nullable: false),
                    Preference = table.Column<string>(type: "TEXT", nullable: false),
                    UseBridges = table.Column<bool>(type: "INTEGER", nullable: false),
                    UseWormholes = table.Column<bool>(type: "INTEGER", nullable: false),
                    ShipSize = table.Column<string>(type: "TEXT", nullable: false),
                    Jumps = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedRoutes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SkillPlanLevels",
                columns: table => new
                {
                    PlanId = table.Column<long>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    SkillId = table.Column<int>(type: "INTEGER", nullable: false),
                    Level = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkillPlanLevels", x => new { x.PlanId, x.Position });
                });

            migrationBuilder.CreateTable(
                name: "SkillPlans",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CharacterId = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Revision = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkillPlans", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SystemSignatures",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SystemId = table.Column<int>(type: "INTEGER", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    Group = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    IsWormhole = table.Column<bool>(type: "INTEGER", nullable: false),
                    WormholeType = table.Column<string>(type: "TEXT", nullable: false),
                    LeadsTo = table.Column<string>(type: "TEXT", nullable: false),
                    FirstSeen = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    LastSeen = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    GoneAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SystemSignatures", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SavedFilters_Tool",
                table: "SavedFilters",
                column: "Tool");

            migrationBuilder.CreateIndex(
                name: "IX_SkillPlans_CharacterId",
                table: "SkillPlans",
                column: "CharacterId");

            migrationBuilder.CreateIndex(
                name: "IX_SystemSignatures_SystemId_Code",
                table: "SystemSignatures",
                columns: new[] { "SystemId", "Code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NtfyTopics");

            migrationBuilder.DropTable(
                name: "SavedFilters");

            migrationBuilder.DropTable(
                name: "SavedProductionPlans");

            migrationBuilder.DropTable(
                name: "SavedRoutes");

            migrationBuilder.DropTable(
                name: "SkillPlanLevels");

            migrationBuilder.DropTable(
                name: "SkillPlans");

            migrationBuilder.DropTable(
                name: "SystemSignatures");

            migrationBuilder.DropColumn(
                name: "MentionId",
                table: "SlackWebhooks");

            migrationBuilder.DropColumn(
                name: "SellEstimated",
                table: "MarketItemPrices");

            migrationBuilder.DropColumn(
                name: "IssuedByCharacterId",
                table: "EsiMarketOrders");

            migrationBuilder.DropColumn(
                name: "MentionId",
                table: "DiscordWebhooks");

            migrationBuilder.DropColumn(
                name: "Incomplete",
                table: "BuildCosts");

            migrationBuilder.DropColumn(
                name: "SendError",
                table: "Alarms");
        }
    }
}
