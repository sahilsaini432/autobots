using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class ToolsAndApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_approvals_run_id",
                table: "approvals");

            migrationBuilder.AddColumn<string>(
                name: "checkpoint",
                table: "runs",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "call_id",
                table: "approvals",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "decided_by",
                table: "approvals",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bot_tool_settings",
                columns: table => new
                {
                    bot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tool_name = table.Column<string>(type: "text", nullable: false),
                    ask_first = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_tool_settings", x => new { x.bot_id, x.tool_name });
                    table.ForeignKey(
                        name: "fk_bot_tool_settings_bots_bot_id",
                        column: x => x.bot_id,
                        principalTable: "bots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_approvals_run_id_call_id",
                table: "approvals",
                columns: new[] { "run_id", "call_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bot_tool_settings");

            migrationBuilder.DropIndex(
                name: "ix_approvals_run_id_call_id",
                table: "approvals");

            migrationBuilder.DropColumn(
                name: "checkpoint",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "call_id",
                table: "approvals");

            migrationBuilder.DropColumn(
                name: "decided_by",
                table: "approvals");

            migrationBuilder.CreateIndex(
                name: "ix_approvals_run_id",
                table: "approvals",
                column: "run_id");
        }
    }
}
