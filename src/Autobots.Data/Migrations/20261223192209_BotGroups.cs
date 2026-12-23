using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class BotGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "group_id",
                table: "threads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "asked_by",
                table: "runs",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<bool>(
                name: "nudged",
                table: "runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "bot_groups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    space_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    lead_bot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_groups", x => x.id);
                    table.ForeignKey(
                        name: "fk_bot_groups_bots_lead_bot_id",
                        column: x => x.lead_bot_id,
                        principalTable: "bots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_bot_groups_spaces_space_id",
                        column: x => x.space_id,
                        principalTable: "spaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "bot_group_members",
                columns: table => new
                {
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bot_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_group_members", x => new { x.group_id, x.bot_id });
                    table.ForeignKey(
                        name: "fk_bot_group_members_bot_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "bot_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bot_group_members_bots_bot_id",
                        column: x => x.bot_id,
                        principalTable: "bots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_threads_group_id",
                table: "threads",
                column: "group_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_group_members_bot_id",
                table: "bot_group_members",
                column: "bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_groups_lead_bot_id",
                table: "bot_groups",
                column: "lead_bot_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_groups_space_id_name",
                table: "bot_groups",
                columns: new[] { "space_id", "name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_threads_bot_groups_group_id",
                table: "threads",
                column: "group_id",
                principalTable: "bot_groups",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_threads_bot_groups_group_id",
                table: "threads");

            migrationBuilder.DropTable(
                name: "bot_group_members");

            migrationBuilder.DropTable(
                name: "bot_groups");

            migrationBuilder.DropIndex(
                name: "ix_threads_group_id",
                table: "threads");

            migrationBuilder.DropColumn(
                name: "group_id",
                table: "threads");

            migrationBuilder.DropColumn(
                name: "asked_by",
                table: "runs");

            migrationBuilder.DropColumn(
                name: "nudged",
                table: "runs");
        }
    }
}
