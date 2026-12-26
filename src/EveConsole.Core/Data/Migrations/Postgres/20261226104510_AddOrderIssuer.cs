using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EveConsole.Data.Migrations.Postgres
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
                type: "bigint",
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
