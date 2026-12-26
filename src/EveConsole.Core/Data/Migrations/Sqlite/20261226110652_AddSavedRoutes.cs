using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EveConsole.Data.Migrations.Sqlite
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SavedRoutes");
        }
    }
}
