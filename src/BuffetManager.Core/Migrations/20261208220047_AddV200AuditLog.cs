using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BuffetManager.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddV200AuditLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActionType = table.Column<int>(type: "INTEGER", nullable: false),
                    EntityType = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    EntityId = table.Column<int>(type: "INTEGER", nullable: true),
                    CycleId = table.Column<int>(type: "INTEGER", nullable: true),
                    Actor = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Summary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    OldValuesJson = table.Column<string>(type: "TEXT", nullable: true),
                    NewValuesJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditLogs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_CycleId",
                table: "AuditLogs",
                column: "CycleId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_EntityType",
                table: "AuditLogs",
                column: "EntityType");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_TimestampUtc",
                table: "AuditLogs",
                column: "TimestampUtc");

            migrationBuilder.Sql(@"
                CREATE TRIGGER IF NOT EXISTS trg_AuditLogs_PreventUpdate
                BEFORE UPDATE ON AuditLogs
                BEGIN
                    SELECT RAISE(ABORT, 'AuditLogs table is append-only and cannot be modified.');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_AuditLogs_PreventDelete
                BEFORE DELETE ON AuditLogs
                BEGIN
                    SELECT RAISE(ABORT, 'AuditLogs table is append-only and cannot be deleted.');
                END;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                DROP TRIGGER IF EXISTS trg_AuditLogs_PreventUpdate;
                DROP TRIGGER IF EXISTS trg_AuditLogs_PreventDelete;
            ");

            migrationBuilder.DropTable(
                name: "AuditLogs");
        }
    }
}
