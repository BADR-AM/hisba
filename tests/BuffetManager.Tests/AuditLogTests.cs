using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class AuditLogTests
{
    [Fact]
    public async Task AuditLog_RecordsFinancialOperations_RedactsSecrets_AndPreventsEfTampering()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaAudit_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);

            int cycleId;
            await using (var db = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var ledger = new CoreLedgerService(db);
                var cycle = await ledger.GetOrCreateActiveCycleAsync();
                cycleId = cycle.Id;

                var gameya = await db.Suppliers.FirstAsync(s => s.IsGameya);
                var inv = new Invoice
                {
                    CycleId = cycle.Id,
                    SupplierId = gameya.Id,
                    SourceType = InvoiceSourceType.Gameya,
                    InvoiceDate = DateTime.Today,
                    Lines =
                    {
                        new InvoiceLine
                        {
                            ItemName = "بيبسي",
                            Quantity = 2,
                            UnitCostPrice = 100m,
                            PricingMode = PricingMode.DirectPrice,
                            UnitSellPrice = 120m
                        }
                    }
                };
                await ledger.SaveInvoiceAsync(inv, updateCatalogDefaults: false);

                // Secret updates must redact PasswordHash / GeminiApiKey
                var settings = await db.AppSettings.FirstAsync();
                settings.GeminiApiKey = "SECRET_TEST_KEY_VALUE";
                await db.SaveChangesAsync();

                // RecalculateDailySettlementsAsync must not emit noisy settlement update logs when only settlement exists once
                await ledger.RecordDailySettlementAsync(cycle.Id, DateTime.Today, 50m, "يومي");
                await ledger.SaveInvoiceAsync(new Invoice
                {
                    CycleId = cycle.Id,
                    SupplierId = gameya.Id,
                    SourceType = InvoiceSourceType.Gameya,
                    InvoiceDate = DateTime.Today,
                    Lines =
                    {
                        new InvoiceLine
                        {
                            ItemName = "شاي",
                            Quantity = 1,
                            UnitCostPrice = 50m,
                            PricingMode = PricingMode.DirectPrice,
                            UnitSellPrice = 60m
                        }
                    }
                }, updateCatalogDefaults: false);

                var auditSvc = new AuditLogService(db);
                var allLogs = await auditSvc.QueryAsync(new AuditLogFilterDto { MaxRows = 100 });
                Assert.Contains(allLogs, a => a.EntityType == nameof(Invoice) && a.ActionType == AuditActionType.Create);
                Assert.Single(allLogs.Where(a => a.EntityType == nameof(DailySettlement)));

                var settingsLog = allLogs.First(a => a.EntityType == nameof(AppSettings) && a.ActionType == AuditActionType.Update);
                Assert.DoesNotContain("SECRET_TEST_KEY_VALUE", settingsLog.NewValuesJson ?? string.Empty);
                Assert.Contains("***", settingsLog.NewValuesJson ?? string.Empty);

                // EF Core immutability check: modifying or deleting AuditLog must throw
                var trackedLog = await db.AuditLogs.FirstAsync();
                trackedLog.Summary = "تم التلاعب";
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());

                db.Entry(trackedLog).State = EntityState.Deleted;
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
                await db.Entry(trackedLog).ReloadAsync();

                // Raw SQL SQLite trigger immutability check
                await Assert.ThrowsAsync<SqliteException>(async () =>
                {
                    await db.Database.ExecuteSqlRawAsync("UPDATE AuditLogs SET Summary = 'hacked' WHERE Id = {0}", trackedLog.Id);
                });
                await Assert.ThrowsAsync<SqliteException>(async () =>
                {
                    await db.Database.ExecuteSqlRawAsync("DELETE FROM AuditLogs WHERE Id = {0}", trackedLog.Id);
                });

                // Close cycle logs AuditActionType.CloseCycle
                var (_, nextCycle) = await ledger.CloseCycleWithAuditAsync(cycleId, 250m, "دورة تالية");
                Assert.NotNull(nextCycle);

                var closeLogs = await auditSvc.QueryAsync(new AuditLogFilterDto
                {
                    ActionType = AuditActionType.CloseCycle,
                    CycleId = cycleId
                });
                Assert.Single(closeLogs);
            }
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }
}
