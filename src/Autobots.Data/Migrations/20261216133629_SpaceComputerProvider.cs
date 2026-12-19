using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class SpaceComputerProvider : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "computer_provider",
                table: "spaces",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "computer_provider",
                table: "spaces");
        }
    }
}
