using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.Tests;

public class AppViewModelsTests : IDisposable
{
    private sealed class FileDbFactory(DbContextOptions<BuffetDbContext> opts) : IDbContextFactory<BuffetDbContext>
    {
        public BuffetDbContext CreateDbContext() => new(opts);
        public Task<BuffetDbContext> CreateDbContextAsync(CancellationToken ct = default) => Task.FromResult(new BuffetDbContext(opts));
    }

    private readonly string _dbFile;
    private readonly FileDbFactory _factory;

    public AppViewModelsTests()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"HisbaAppVmTest_{Guid.NewGuid():N}.db");
        var builder = new DbContextOptionsBuilder<BuffetDbContext>();
        BuffetDbContext.ConfigureSqliteOptions(builder, $"Data Source={_dbFile}");
        _factory = new FileDbFactory(builder.Options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.EnsureInitializedAsync(db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = _dbFile + suffix;
            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { }
            }
        }
    }

    [Fact]
    public async Task DailySettlementAndCatalogAndReportsViewModels_OperateCleanlyAgainstDatabase()
    {
        var appState = new AppStateService(_factory);
        await appState.RefreshStateAsync();

        using var settlementVm = new DailySettlementViewModel(_factory, appState);
        await settlementVm.LoadAsync();
        settlementVm.FloorSalesDeducted = 1500m;
        await settlementVm.SaveSettlementCommand.ExecuteAsync(null);
        Assert.False(settlementVm.IsStatusError);
        Assert.Single(settlementVm.SettlementHistory);

        using var catalogVm = new CatalogViewModel(_factory, appState, new GeminiInvoiceScannerService());
        await catalogVm.LoadAsync();
        Assert.NotEmpty(catalogVm.Items);

        catalogVm.ItemName = "عصير اختبار فيو موديل";
        catalogVm.ItemBarcode = "6220001119991";
        catalogVm.PricingMode = PricingMode.UnitBased;
        catalogVm.UnitsPerPack = 10;
        catalogVm.DefaultCostPrice = 70m;
        catalogVm.DefaultUnitSellPrice = 9m;
        bool saved = await catalogVm.SaveItemCoreAsync();
        Assert.True(saved);
        Assert.Contains(catalogVm.Items, c => c.Barcode == "6220001119991");

        var reportsVm = new ReportsViewModel(_factory, appState);
        await reportsVm.LoadAsync();
        Assert.NotNull(reportsVm.SelectedCycle);
        Assert.NotNull(reportsVm.IntelligenceSnapshot);
    }

    [Fact]
    public async Task DailySettlementViewModel_UpdatesPreviewLive_WhenFloorSalesDeductedChanges()
    {
        var appState = new AppStateService(_factory);
        await appState.RefreshStateAsync();

        await using (var db = await _factory.CreateDbContextAsync())
        {
            var cycle = await new AccountingService(db).GetOrCreateActiveCycleAsync();
            cycle.OpeningFloor = 2000m;
            await db.SaveChangesAsync();
        }

        using var vm = new DailySettlementViewModel(_factory, appState);
        await vm.LoadAsync();

        Assert.Equal(2000m, vm.CurrentFloorBeforeTodaySales);
        Assert.Equal(0m, vm.PreviewNetCashCollected);

        vm.FloorSalesDeducted = 750m;
        Assert.Equal(750m, vm.PreviewNetCashCollected);
        Assert.Equal(1250m, vm.PreviewFloorAfter);
    }

    [Fact]
    public async Task AppStateService_DoesNotDoubleCountLinkedMobileInboxAndScanJob()
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var cycle = await new AccountingService(db).GetOrCreateActiveCycleAsync();
            var inbox = new MobileInboxItem
            {
                CycleId = cycle.Id,
                Note = "فاتورة موبايل",
                IsProcessed = false
            };
            db.MobileInboxItems.Add(inbox);
            await db.SaveChangesAsync();

            db.PendingScanJobs.Add(new PendingScanJob
            {
                ImageFilePath = "dummy.jpg",
                Status = PendingScanStatus.Queued,
                MobileInboxItemId = inbox.Id
            });
            // Unlinked inbox item should still count as 1
            db.MobileInboxItems.Add(new MobileInboxItem
            {
                CycleId = cycle.Id,
                Note = "صورة دون ذكاء اصطناعي",
                IsProcessed = false
            });
            await db.SaveChangesAsync();
        }

        var appState = new AppStateService(_factory);
        await appState.RefreshStateAsync();
        Assert.Equal(2, appState.PendingInvoicesBadgeCount);
    }

    [Fact]
    public async Task InvoicesAndReturnsAndReportsAndCyclesViewModels_EnforceV441StateSync()
    {
        var appState = new AppStateService(_factory);
        await appState.RefreshStateAsync();

        // 1) InvoicesViewModel ResetQuickInputs resets QuickPricingMode & QuickCategory
        var scanner = new GeminiInvoiceScannerService();
        using var queue = new OfflineScanQueueService(_factory, scanner);
        using var invVm = new InvoicesViewModel(_factory, appState, scanner, queue);
        await invVm.LoadAsync();
        invVm.QuickItemName = "شاي اختبار";
        invVm.QuickQty = 2m;
        invVm.QuickUnitCost = 50m;
        invVm.QuickPricingMode = PricingMode.DirectPrice;
        invVm.QuickCategory = invVm.Categories.FirstOrDefault();
        invVm.AddQuickLineCommand.Execute(null);
        Assert.Single(invVm.Lines);
        Assert.Equal(PricingMode.UnitBased, invVm.QuickPricingMode);
        Assert.Null(invVm.QuickCategory);

        // 2) ReturnsAndPaymentsViewModel preserves multi-line ReturnLines totals when catalog selection changes
        var retVm = new ReturnsAndPaymentsViewModel(_factory, appState);
        await retVm.LoadAsync();
        var firstItem = retVm.CatalogItems.First();
        retVm.SelectedReturnCatalogItem = firstItem;
        retVm.ReturnQuantity = 2m;
        retVm.AddReturnLineCommand.Execute(null);
        decimal expectedCost = retVm.ReturnCost;
        string expectedDesc = retVm.ReturnDescription;
        retVm.SelectedReturnCatalogItem = retVm.CatalogItems.Last();
        retVm.ReturnQuantity = 5m;
        Assert.Equal(expectedCost, retVm.ReturnCost);
        Assert.Equal(expectedDesc, retVm.ReturnDescription);

        // 3) ReportsViewModel aligns period filters when SelectedCycle changes to historical closed cycle
        TrainingCycle historicalCycle;
        await using (var db = await _factory.CreateDbContextAsync())
        {
            historicalCycle = new TrainingCycle
            {
                Name = "دورة تاريخية",
                StartDate = new DateTime(2025, 4, 1),
                EndDate = new DateTime(2025, 4, 28),
                IsClosed = true
            };
            db.TrainingCycles.Add(historicalCycle);
            await db.SaveChangesAsync();
        }
        var reportsVm = new ReportsViewModel(_factory, appState);
        await reportsVm.LoadAsync();
        reportsVm.SelectedCycle = reportsVm.Cycles.First(c => c.Id == historicalCycle.Id);
        Assert.Equal(2025, reportsVm.SelectedYear);
        Assert.Equal(4, reportsVm.SelectedMonth);
        Assert.Equal(new DateTime(2025, 4, 1), reportsVm.ProfitFromDate);
        Assert.Equal(new DateTime(2025, 4, 28), reportsVm.ProfitToDate);

        // 4) CyclesViewModel live ClosingAuditLineVm recalculates VarianceAmount & ActualClosingFloorInput
        var cyclesVm = new CyclesViewModel(_factory, appState);
        await cyclesVm.LoadAsync();
        await cyclesVm.PopulateDesktopAuditSheetCommand.ExecuteAsync(null);
        Assert.NotEmpty(cyclesVm.PendingClosingAuditLines);
        var auditLine = cyclesVm.PendingClosingAuditLines[0];
        auditLine.ActualQty = 3m;
        Assert.Equal(Math.Round(3m * auditLine.UnitSellValue, 2), auditLine.VarianceAmount);
        Assert.Equal(auditLine.VarianceAmount, cyclesVm.ActualClosingFloorInput);
    }
}
