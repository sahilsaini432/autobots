using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class RoutineOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "account_id",
                table: "routines",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "thread_id",
                table: "routines",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_routines_account_id",
                table: "routines",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_routines_thread_id",
                table: "routines",
                column: "thread_id");

            migrationBuilder.AddForeignKey(
                name: "fk_routines_accounts_account_id",
                table: "routines",
                column: "account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_routines_threads_thread_id",
                table: "routines",
                column: "thread_id",
                principalTable: "threads",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_routines_accounts_account_id",
                table: "routines");

            migrationBuilder.DropForeignKey(
                name: "fk_routines_threads_thread_id",
                table: "routines");

            migrationBuilder.DropIndex(
                name: "ix_routines_account_id",
                table: "routines");

            migrationBuilder.DropIndex(
                name: "ix_routines_thread_id",
                table: "routines");

            migrationBuilder.DropColumn(
                name: "account_id",
                table: "routines");

            migrationBuilder.DropColumn(
                name: "thread_id",
                table: "routines");
        }
    }
}
