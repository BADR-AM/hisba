using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV430Resilience : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ArchivedAttachmentsRetentionDays",
                table: "AppSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 180);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSecondaryBackupAt",
                table: "AppSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSecondaryBackupError",
                table: "AppSettings",
                type: "TEXT",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LastSecondaryBackupOk",
                table: "AppSettings",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ArchivedAttachmentsRetentionDays",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "LastSecondaryBackupAt",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "LastSecondaryBackupError",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "LastSecondaryBackupOk",
                table: "AppSettings");
        }
    }
}
