using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV310DataRepairAndIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Repair pre-v1.6.0 upgrades where AddV160Features defaulted IsActive = false on all CatalogItems
            migrationBuilder.Sql("""
                UPDATE CatalogItems
                SET IsActive = 1
                WHERE NOT EXISTS (SELECT 1 FROM CatalogItems WHERE IsActive = 1)
                  AND EXISTS (SELECT 1 FROM CatalogItems);
                """);

            // Repair pre-v1.5.0 upgrades where AddV150Features defaulted alert thresholds/retention to 0
            migrationBuilder.Sql("""
                UPDATE AppSettings SET WasteAlertThresholdPercent = 5.0 WHERE WasteAlertThresholdPercent <= 0;
                UPDATE AppSettings SET GameyaDebtAlertLimit = 100000.0 WHERE GameyaDebtAlertLimit <= 0;
                UPDATE AppSettings SET CompletedScanImageRetentionDays = 30 WHERE CompletedScanImageRetentionDays <= 0;
                UPDATE AppSettings SET HighWasteItemThresholdPercent = 10.0 WHERE HighWasteItemThresholdPercent <= 0;
                """);

            // Clean any legacy orphaned nullable FK values
            migrationBuilder.Sql("""
                UPDATE ReturnLines SET CatalogItemId = NULL
                WHERE CatalogItemId IS NOT NULL AND CatalogItemId NOT IN (SELECT Id FROM CatalogItems);

                UPDATE Returns SET OriginalInvoiceId = NULL
                WHERE OriginalInvoiceId IS NOT NULL AND OriginalInvoiceId NOT IN (SELECT Id FROM Invoices);

                UPDATE PendingScanJobs SET MobileInboxItemId = NULL
                WHERE MobileInboxItemId IS NOT NULL AND MobileInboxItemId NOT IN (SELECT Id FROM MobileInboxItems);

                UPDATE PendingScanJobs SET ResultingInvoiceId = NULL
                WHERE ResultingInvoiceId IS NOT NULL AND ResultingInvoiceId NOT IN (SELECT Id FROM Invoices);

                UPDATE MobileInboxItems SET ProcessedInvoiceId = NULL
                WHERE ProcessedInvoiceId IS NOT NULL AND ProcessedInvoiceId NOT IN (SELECT Id FROM Invoices);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
