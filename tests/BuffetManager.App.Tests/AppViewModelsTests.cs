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
}
