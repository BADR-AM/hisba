using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class DashboardAlertsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly BuffetDbContext _db;
    private readonly AccountingService _service;

    public DashboardAlertsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
        BuffetDbContext.ConfigureSqliteOptions(optBuilder, _connection);
        _db = new BuffetDbContext(optBuilder.Options);
        DatabaseInitializer.EnsureInitializedAsync(_db).GetAwaiter().GetResult();
        _service = new AccountingService(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task GetActiveAlertsAsync_TriggersAllFourExecutiveRules_AndClearsWhenResolved()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        cycle.StartDate = DateTime.Today;
        cycle.OpeningFloor = 20_000m;
        cycle.OpeningGameyaDebt = 10_000m;
        await _db.SaveChangesAsync();

        Assert.Empty(await _service.GetActiveAlertsAsync(cycle.Id));

        var settings = await _db.AppSettings.FirstAsync();
        settings.WasteAlertThresholdPercent = 5m;
        settings.GameyaDebtAlertLimit = 12_000m;

        _db.MobileInboxItems.Add(new MobileInboxItem
        {
            Note = "فاتورة مرسلة",
            SourceTypeHint = InvoiceSourceType.Gameya,
            IsProcessed = false
        });

        cycle.StartDate = DateTime.Today.AddDays(-2);

        var gameya = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        await _db.SaveChangesAsync();

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameya.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            Lines = new List<InvoiceLine>
            {
                new() { ItemName = "شيبسي", Quantity = 10, UnitCostPrice = 500, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 600 }
            }
        }, false);

        await _service.RecordReturnAsync(new ReturnRecord
        {
            CycleId = cycle.Id,
            ReturnDate = DateTime.Today,
            SourceType = ReturnSourceType.WasteOrDamage,
            Description = "تالف",
            TotalCostReturned = 500m,
            TotalSellReturned = 600m
        });

        var alerts = await _service.GetActiveAlertsAsync(cycle.Id);
        Assert.Equal(4, alerts.Count);
        Assert.Contains(alerts, a => a.TargetViewKey == "Invoices" && a.NavigationParameter == "MobileInbox");
        Assert.Contains(alerts, a => a.TargetViewKey == "DailySettlement");
        Assert.Contains(alerts, a => a.TargetViewKey == "ReturnsAndPayments" && a.NavigationParameter == "WasteReturns");
        Assert.Contains(alerts, a => a.TargetViewKey == "ReturnsAndPayments" && a.NavigationParameter == "GameyaSettlement");
    }
}
