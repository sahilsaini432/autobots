using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class GitHubMessaging : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "direct_name",
                table: "messaging_conversations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_direct",
                table: "messaging_conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "notifications_enabled",
                table: "messaging_conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "reply_address",
                table: "messages",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "direct_name",
                table: "messaging_conversations");

            migrationBuilder.DropColumn(
                name: "is_direct",
                table: "messaging_conversations");

            migrationBuilder.DropColumn(
                name: "notifications_enabled",
                table: "messaging_conversations");

            migrationBuilder.DropColumn(
                name: "reply_address",
                table: "messages");
        }
    }
}
