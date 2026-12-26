using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace EveConsole.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddAlarmSends : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MentionId",
                table: "SlackWebhooks",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "MentionId",
                table: "DiscordWebhooks",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SendError",
                table: "Alarms",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NtfyTopics",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Server = table.Column<string>(type: "text", nullable: false),
                    Topic = table.Column<string>(type: "text", nullable: false),
                    Token = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NtfyTopics", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NtfyTopics");

            migrationBuilder.DropColumn(
                name: "MentionId",
                table: "SlackWebhooks");

            migrationBuilder.DropColumn(
                name: "MentionId",
                table: "DiscordWebhooks");

            migrationBuilder.DropColumn(
                name: "SendError",
                table: "Alarms");
        }
    }
}
