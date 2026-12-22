using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV320RelationalAndIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Defensive cleanup before creating unique partial index IX_TrainingCycles_IsClosed ([IsClosed] = 0)
            migrationBuilder.Sql(@"
                UPDATE TrainingCycles
                SET IsClosed = 1,
                    EndDate = COALESCE(EndDate, datetime('now'))
                WHERE IsClosed = 0
                  AND Id NOT IN (SELECT MAX(Id) FROM TrainingCycles WHERE IsClosed = 0);

                UPDATE CatalogItems
                SET NormalizedName = TRIM(Name)
                WHERE NormalizedName IS NULL OR TRIM(NormalizedName) = '';

                UPDATE Invoices
                SET SupplierId = COALESCE(
                    (SELECT Id FROM Suppliers WHERE IsGameya = (CASE WHEN Invoices.SourceType = 1 THEN 1 ELSE 0 END) LIMIT 1),
                    (SELECT Id FROM Suppliers LIMIT 1))
                WHERE SupplierId NOT IN (SELECT Id FROM Suppliers)
                  AND EXISTS (SELECT 1 FROM Suppliers);

                UPDATE Returns
                SET SupplierId = NULL
                WHERE SupplierId IS NOT NULL
                  AND SupplierId NOT IN (SELECT Id FROM Suppliers);

                UPDATE InvoiceLines
                SET CatalogItemId = NULL
                WHERE CatalogItemId IS NOT NULL
                  AND CatalogItemId NOT IN (SELECT Id FROM CatalogItems);

                UPDATE InvoiceLines
                SET CategoryId = NULL
                WHERE CategoryId IS NOT NULL
                  AND CategoryId NOT IN (SELECT Id FROM ItemCategories);
            ");

            migrationBuilder.DropIndex(
                name: "IX_TrainingCycles_IsClosed",
                table: "TrainingCycles");

            migrationBuilder.CreateIndex(
                name: "IX_TrainingCycles_IsClosed",
                table: "TrainingCycles",
                column: "IsClosed",
                unique: true,
                filter: "[IsClosed] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TrainingCycles_IsClosed",
                table: "TrainingCycles");

            migrationBuilder.CreateIndex(
                name: "IX_TrainingCycles_IsClosed",
                table: "TrainingCycles",
                column: "IsClosed");
        }
    }
}
