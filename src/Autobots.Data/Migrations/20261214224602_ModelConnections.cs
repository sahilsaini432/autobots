using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class ModelConnections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "space_id",
                table: "model_connections",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "account_id",
                table: "model_connections",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "data_protection_keys",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    friendly_name = table.Column<string>(type: "text", nullable: true),
                    xml = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_data_protection_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "model_role_assignments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    space_id = table.Column<Guid>(type: "uuid", nullable: true),
                    role = table.Column<string>(type: "text", nullable: false),
                    model_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_id = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_role_assignments", x => x.id);
                    table.CheckConstraint("ck_model_role_assignments_one_owner", "(account_id IS NULL) <> (space_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_model_role_assignments_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_model_role_assignments_model_connections_model_connection_id",
                        column: x => x.model_connection_id,
                        principalTable: "model_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_model_role_assignments_spaces_space_id",
                        column: x => x.space_id,
                        principalTable: "spaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_model_connections_account_id",
                table: "model_connections",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_model_role_assignments_account_id_role",
                table: "model_role_assignments",
                columns: new[] { "account_id", "role" },
                unique: true,
                filter: "space_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_model_role_assignments_model_connection_id",
                table: "model_role_assignments",
                column: "model_connection_id");

            migrationBuilder.CreateIndex(
                name: "ix_model_role_assignments_space_id_role",
                table: "model_role_assignments",
                columns: new[] { "space_id", "role" },
                unique: true,
                filter: "account_id IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_model_connections_accounts_account_id",
                table: "model_connections",
                column: "account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_model_connections_accounts_account_id",
                table: "model_connections");

            migrationBuilder.DropTable(
                name: "data_protection_keys");

            migrationBuilder.DropTable(
                name: "model_role_assignments");

            migrationBuilder.DropIndex(
                name: "ix_model_connections_account_id",
                table: "model_connections");

            migrationBuilder.DropColumn(
                name: "account_id",
                table: "model_connections");

            migrationBuilder.AlterColumn<Guid>(
                name: "space_id",
                table: "model_connections",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
