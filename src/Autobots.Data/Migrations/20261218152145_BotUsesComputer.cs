using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class BotUsesComputer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "uses_computer",
                table: "bots",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "uses_computer",
                table: "bots");
        }
    }
}
