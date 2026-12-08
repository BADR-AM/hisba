using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV160Features : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DraftDetailsJson",
                table: "InventoryAudits",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDraft",
                table: "InventoryAudits",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "CatalogItems",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "HighWasteItemThresholdPercent",
                table: "AppSettings",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DraftDetailsJson",
                table: "InventoryAudits");

            migrationBuilder.DropColumn(
                name: "IsDraft",
                table: "InventoryAudits");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "HighWasteItemThresholdPercent",
                table: "AppSettings");
        }
    }
}
