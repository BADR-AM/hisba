using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV300RelationalIntelligence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ResultingInvoiceId",
                table: "PendingScanJobs",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CycleId",
                table: "MobileInboxItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProcessedInvoiceId",
                table: "MobileInboxItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "MinStockQuantity",
                table: "CatalogItems",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "SupplierId",
                table: "CatalogItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CatalogItemAliases",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CatalogItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    AliasName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    NormalizedAlias = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    UsageCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastUsedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogItemAliases", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CatalogItemAliases_CatalogItems_CatalogItemId",
                        column: x => x.CatalogItemId,
                        principalTable: "CatalogItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CatalogPriceHistories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CatalogItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    InvoiceId = table.Column<int>(type: "INTEGER", nullable: true),
                    SupplierId = table.Column<int>(type: "INTEGER", nullable: true),
                    RecordedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CostPrice = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    UnitSellPrice = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    PackSellPrice = table.Column<decimal>(type: "decimal(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogPriceHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CatalogPriceHistories_CatalogItems_CatalogItemId",
                        column: x => x.CatalogItemId,
                        principalTable: "CatalogItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CatalogPriceHistories_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CatalogPriceHistories_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "InventoryAuditLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InventoryAuditId = table.Column<int>(type: "INTEGER", nullable: false),
                    CatalogItemId = table.Column<int>(type: "INTEGER", nullable: true),
                    ItemName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ExpectedQty = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    ActualQty = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    UnitCostValue = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    UnitSellValue = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    VarianceAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryAuditLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryAuditLines_CatalogItems_CatalogItemId",
                        column: x => x.CatalogItemId,
                        principalTable: "CatalogItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_InventoryAuditLines_InventoryAudits_InventoryAuditId",
                        column: x => x.InventoryAuditId,
                        principalTable: "InventoryAudits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Returns_OriginalInvoiceId",
                table: "Returns",
                column: "OriginalInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnLines_CatalogItemId",
                table: "ReturnLines",
                column: "CatalogItemId");

            migrationBuilder.CreateIndex(
                name: "IX_PendingScanJobs_MobileInboxItemId",
                table: "PendingScanJobs",
                column: "MobileInboxItemId");

            migrationBuilder.CreateIndex(
                name: "IX_PendingScanJobs_ResultingInvoiceId",
                table: "PendingScanJobs",
                column: "ResultingInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_MobileInboxItems_CycleId",
                table: "MobileInboxItems",
                column: "CycleId");

            migrationBuilder.CreateIndex(
                name: "IX_MobileInboxItems_IsProcessed",
                table: "MobileInboxItems",
                column: "IsProcessed");

            migrationBuilder.CreateIndex(
                name: "IX_MobileInboxItems_ProcessedInvoiceId",
                table: "MobileInboxItems",
                column: "ProcessedInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_ReceiptNumber",
                table: "Invoices",
                column: "ReceiptNumber");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_StatementNumber",
                table: "Invoices",
                column: "StatementNumber");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogItems_NormalizedName",
                table: "CatalogItems",
                column: "NormalizedName");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogItems_SupplierId",
                table: "CatalogItems",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_EntityType_EntityId",
                table: "AuditLogs",
                columns: new[] { "EntityType", "EntityId" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogItemAliases_CatalogItemId_NormalizedAlias",
                table: "CatalogItemAliases",
                columns: new[] { "CatalogItemId", "NormalizedAlias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogItemAliases_NormalizedAlias",
                table: "CatalogItemAliases",
                column: "NormalizedAlias");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogPriceHistories_CatalogItemId_RecordedAt",
                table: "CatalogPriceHistories",
                columns: new[] { "CatalogItemId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogPriceHistories_InvoiceId",
                table: "CatalogPriceHistories",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_CatalogPriceHistories_SupplierId",
                table: "CatalogPriceHistories",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryAuditLines_CatalogItemId",
                table: "InventoryAuditLines",
                column: "CatalogItemId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryAuditLines_InventoryAuditId",
                table: "InventoryAuditLines",
                column: "InventoryAuditId");

            migrationBuilder.AddForeignKey(
                name: "FK_CatalogItems_Suppliers_SupplierId",
                table: "CatalogItems",
                column: "SupplierId",
                principalTable: "Suppliers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_MobileInboxItems_Invoices_ProcessedInvoiceId",
                table: "MobileInboxItems",
                column: "ProcessedInvoiceId",
                principalTable: "Invoices",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_MobileInboxItems_TrainingCycles_CycleId",
                table: "MobileInboxItems",
                column: "CycleId",
                principalTable: "TrainingCycles",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_PendingScanJobs_Invoices_ResultingInvoiceId",
                table: "PendingScanJobs",
                column: "ResultingInvoiceId",
                principalTable: "Invoices",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_PendingScanJobs_MobileInboxItems_MobileInboxItemId",
                table: "PendingScanJobs",
                column: "MobileInboxItemId",
                principalTable: "MobileInboxItems",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ReturnLines_CatalogItems_CatalogItemId",
                table: "ReturnLines",
                column: "CatalogItemId",
                principalTable: "CatalogItems",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_Returns_Invoices_OriginalInvoiceId",
                table: "Returns",
                column: "OriginalInvoiceId",
                principalTable: "Invoices",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CatalogItems_Suppliers_SupplierId",
                table: "CatalogItems");

            migrationBuilder.DropForeignKey(
                name: "FK_MobileInboxItems_Invoices_ProcessedInvoiceId",
                table: "MobileInboxItems");

            migrationBuilder.DropForeignKey(
                name: "FK_MobileInboxItems_TrainingCycles_CycleId",
                table: "MobileInboxItems");

            migrationBuilder.DropForeignKey(
                name: "FK_PendingScanJobs_Invoices_ResultingInvoiceId",
                table: "PendingScanJobs");

            migrationBuilder.DropForeignKey(
                name: "FK_PendingScanJobs_MobileInboxItems_MobileInboxItemId",
                table: "PendingScanJobs");

            migrationBuilder.DropForeignKey(
                name: "FK_ReturnLines_CatalogItems_CatalogItemId",
                table: "ReturnLines");

            migrationBuilder.DropForeignKey(
                name: "FK_Returns_Invoices_OriginalInvoiceId",
                table: "Returns");

            migrationBuilder.DropTable(
                name: "CatalogItemAliases");

            migrationBuilder.DropTable(
                name: "CatalogPriceHistories");

            migrationBuilder.DropTable(
                name: "InventoryAuditLines");

            migrationBuilder.DropIndex(
                name: "IX_Returns_OriginalInvoiceId",
                table: "Returns");

            migrationBuilder.DropIndex(
                name: "IX_ReturnLines_CatalogItemId",
                table: "ReturnLines");

            migrationBuilder.DropIndex(
                name: "IX_PendingScanJobs_MobileInboxItemId",
                table: "PendingScanJobs");

            migrationBuilder.DropIndex(
                name: "IX_PendingScanJobs_ResultingInvoiceId",
                table: "PendingScanJobs");

            migrationBuilder.DropIndex(
                name: "IX_MobileInboxItems_CycleId",
                table: "MobileInboxItems");

            migrationBuilder.DropIndex(
                name: "IX_MobileInboxItems_IsProcessed",
                table: "MobileInboxItems");

            migrationBuilder.DropIndex(
                name: "IX_MobileInboxItems_ProcessedInvoiceId",
                table: "MobileInboxItems");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_ReceiptNumber",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_StatementNumber",
                table: "Invoices");

            migrationBuilder.DropIndex(
                name: "IX_CatalogItems_NormalizedName",
                table: "CatalogItems");

            migrationBuilder.DropIndex(
                name: "IX_CatalogItems_SupplierId",
                table: "CatalogItems");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_EntityType_EntityId",
                table: "AuditLogs");

            migrationBuilder.DropColumn(
                name: "ResultingInvoiceId",
                table: "PendingScanJobs");

            migrationBuilder.DropColumn(
                name: "CycleId",
                table: "MobileInboxItems");

            migrationBuilder.DropColumn(
                name: "ProcessedInvoiceId",
                table: "MobileInboxItems");

            migrationBuilder.DropColumn(
                name: "MinStockQuantity",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "NormalizedName",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "SupplierId",
                table: "CatalogItems");
        }
    }
}
