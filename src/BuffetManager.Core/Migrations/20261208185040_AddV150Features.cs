using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV150Features : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CompletedScanImageRetentionDays",
                table: "AppSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<decimal>(
                name: "GameyaDebtAlertLimit",
                table: "AppSettings",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 100000m);

            migrationBuilder.AddColumn<bool>(
                name: "IsOnboardingCompleted",
                table: "AppSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "WasteAlertThresholdPercent",
                table: "AppSettings",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 5m);

            migrationBuilder.CreateTable(
                name: "PendingScanJobs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ImageFilePath = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    RawJsonResult = table.Column<string>(type: "TEXT", nullable: true),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    RetryCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceTypeHint = table.Column<int>(type: "INTEGER", nullable: false),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    MobileInboxItemId = table.Column<int>(type: "INTEGER", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingScanJobs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PendingScanJobs_CreatedAtUtc",
                table: "PendingScanJobs",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_PendingScanJobs_Status",
                table: "PendingScanJobs",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PendingScanJobs");

            migrationBuilder.DropColumn(
                name: "CompletedScanImageRetentionDays",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "GameyaDebtAlertLimit",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "IsOnboardingCompleted",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "WasteAlertThresholdPercent",
                table: "AppSettings");
        }
    }
}
