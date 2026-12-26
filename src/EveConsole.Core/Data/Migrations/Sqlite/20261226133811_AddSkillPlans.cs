using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EveConsole.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddSkillPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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

            migrationBuilder.CreateIndex(
                name: "IX_SkillPlans_CharacterId",
                table: "SkillPlans",
                column: "CharacterId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SkillPlanLevels");

            migrationBuilder.DropTable(
                name: "SkillPlans");
        }
    }
}
