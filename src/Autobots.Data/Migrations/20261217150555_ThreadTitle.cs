using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class ThreadTitle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "title",
                table: "threads",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "title",
                table: "threads");
        }
    }
}
