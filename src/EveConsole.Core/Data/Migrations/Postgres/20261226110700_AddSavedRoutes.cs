using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EveConsole.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddSavedRoutes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SavedRoutes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Stops = table.Column<string>(type: "text", nullable: false),
                    ReturnsToStart = table.Column<bool>(type: "boolean", nullable: false),
                    Preference = table.Column<string>(type: "text", nullable: false),
                    UseBridges = table.Column<bool>(type: "boolean", nullable: false),
                    UseWormholes = table.Column<bool>(type: "boolean", nullable: false),
                    ShipSize = table.Column<string>(type: "text", nullable: false),
                    Jumps = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedRoutes", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SavedRoutes");
        }
    }
}
