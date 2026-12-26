using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EveConsole.Data.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddOrderIssuer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "IssuedByCharacterId",
                table: "EsiMarketOrders",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IssuedByCharacterId",
                table: "EsiMarketOrders");
        }
    }
}
