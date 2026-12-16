using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Autobots.Data.Migrations
{
    /// <inheritdoc />
    public partial class PageOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "account_id",
                table: "pages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "thread_id",
                table: "pages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_pages_account_id",
                table: "pages",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_pages_thread_id",
                table: "pages",
                column: "thread_id");

            migrationBuilder.AddForeignKey(
                name: "fk_pages_accounts_account_id",
                table: "pages",
                column: "account_id",
                principalTable: "accounts",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_pages_threads_thread_id",
                table: "pages",
                column: "thread_id",
                principalTable: "threads",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pages_accounts_account_id",
                table: "pages");

            migrationBuilder.DropForeignKey(
                name: "fk_pages_threads_thread_id",
                table: "pages");

            migrationBuilder.DropIndex(
                name: "ix_pages_account_id",
                table: "pages");

            migrationBuilder.DropIndex(
                name: "ix_pages_thread_id",
                table: "pages");

            migrationBuilder.DropColumn(
                name: "account_id",
                table: "pages");

            migrationBuilder.DropColumn(
                name: "thread_id",
                table: "pages");
        }
    }
}
