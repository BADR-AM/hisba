using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV330BarcodeSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Barcode",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogItems_Barcode",
                table: "CatalogItems",
                column: "Barcode",
                unique: true,
                filter: "[Barcode] IS NOT NULL AND [Barcode] <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CatalogItems_Barcode",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "Barcode",
                table: "CatalogItems");
        }
    }
}
