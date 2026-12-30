using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class DemandForecastTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly BuffetDbContext _db;
    private readonly AccountingService _acct;
    private readonly DemandForecastService _forecast;

    public DemandForecastTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
        BuffetDbContext.ConfigureSqliteOptions(optBuilder, _connection);
        _db = new BuffetDbContext(optBuilder.Options);
        DatabaseInitializer.EnsureInitializedAsync(_db).GetAwaiter().GetResult();
        _acct = new AccountingService(_db);
        _forecast = new DemandForecastService(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task DemandForecast_ComputesOrder_FlagsHighWaste_ExcludesDisabledAndInsufficientData_AndExports()
    {
        var chips = await _db.CatalogItems.FirstAsync(c => c.Name.Contains("تايجر 5"));
        var juice = await _db.CatalogItems.FirstAsync(c => c.Name.Contains("أصلان"));
        var unused = await _db.CatalogItems.FirstAsync(c => c.Name.Contains("مناديل"));
        var disabledItem = await _db.CatalogItems.FirstAsync(c => c.Name.Contains("كوكاكولا"));
        disabledItem.IsActive = false;

        // 2 closed cycles of 10 days each (total 20 days)
        var c1 = await _acct.GetOrCreateActiveCycleAsync();
        c1.StartDate = new DateTime(2026, 10, 1);
        c1.EndDate = new DateTime(2026, 10, 10);
        c1.IsClosed = false;
        await _db.SaveChangesAsync();

        var gameya = await _db.Suppliers.FirstAsync(s => s.IsGameya);

        // Chips: 100 qty in c1 + 100 qty in c2 = 200 over 20 days => 10/day avg (low waste)
        await _acct.SaveInvoiceAsync(new Invoice
        {
            CycleId = c1.Id, SupplierId = gameya.Id, SourceType = InvoiceSourceType.Gameya, InvoiceDate = c1.StartDate,
            Lines = new List<InvoiceLine>
            {
                new() { CatalogItemId = chips.Id, ItemName = chips.Name, Quantity = 100m, UnitCostPrice = 107m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 24, UnitSellPrice = 5m },
                new() { CatalogItemId = juice.Id, ItemName = juice.Name, Quantity = 20m, UnitCostPrice = 180m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 27, UnitSellPrice = 10m }
            }
        }, false);

        c1.IsClosed = true;
        await _db.SaveChangesAsync();

        var c2 = new TrainingCycle
        {
            Name = "دورة مغلقة 2",
            StartDate = new DateTime(2026, 10, 11),
            EndDate = new DateTime(2026, 10, 20),
            IsClosed = false
        };
        _db.TrainingCycles.Add(c2);
        await _db.SaveChangesAsync();

        await _acct.SaveInvoiceAsync(new Invoice
        {
            CycleId = c2.Id, SupplierId = gameya.Id, SourceType = InvoiceSourceType.Gameya, InvoiceDate = c2.StartDate,
            Lines = new List<InvoiceLine>
            {
                new() { CatalogItemId = chips.Id, ItemName = chips.Name, Quantity = 100m, UnitCostPrice = 107m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 24, UnitSellPrice = 5m },
                new() { CatalogItemId = juice.Id, ItemName = juice.Name, Quantity = 20m, UnitCostPrice = 180m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 27, UnitSellPrice = 10m }
            }
        }, false);

        // Juice has high waste: 10 out of 40 = 25% >= 10% threshold
        await _acct.RecordReturnAsync(new ReturnRecord
        {
            CycleId = c2.Id, ReturnDate = c2.EndDate ?? DateTime.Today, SourceType = ReturnSourceType.WasteOrDamage,
            Description = juice.Name, TotalCostReturned = 10m * 180m, TotalSellReturned = 10m * 270m,
            Lines = new List<ReturnLine>
            {
                new() { CatalogItemId = juice.Id, ItemName = juice.Name, Quantity = 10m, UnitCostPrice = 180m, TotalCost = 1800m, UnitSellPrice = 270m, TotalSellValue = 2700m }
            }
        });

        c2.IsClosed = true;
        await _db.SaveChangesAsync();

        var active = new TrainingCycle
        {
            Name = "الدورة النشطة",
            StartDate = DateTime.Today,
            IsClosed = false
        };
        _db.TrainingCycles.Add(active);
        await _db.SaveChangesAsync();

        var list = await _forecast.GenerateReorderSuggestionsAsync(targetCycleDays: 10, lookbackClosedCycles: 3);

        // Disabled item must not appear
        Assert.DoesNotContain(list, s => s.CatalogItemId == disabledItem.Id);

        // Chips: 10/day * 10 days * 1.10 = 110 suggested
        var chipsSuggestion = list.First(s => s.CatalogItemId == chips.Id);
        Assert.False(chipsSuggestion.IsHighWasteWarning);
        Assert.Equal(10m, chipsSuggestion.AverageDailyConsumption);
        Assert.Equal(110, chipsSuggestion.SuggestedOrderQuantity);

        // Juice: high waste warning (25% >= 10%), conservative safety factor 0.90
        var juiceSuggestion = list.First(s => s.CatalogItemId == juice.Id);
        Assert.True(juiceSuggestion.IsHighWasteWarning);
        Assert.True(juiceSuggestion.WastePercent >= 10m);
        Assert.Equal(18, juiceSuggestion.SuggestedOrderQuantity);

        // Unused item marked "بيانات غير كافية" with 0 suggestion
        var unusedSuggestion = list.First(s => s.CatalogItemId == unused.Id);
        Assert.True(unusedSuggestion.HasInsufficientData);
        Assert.Equal("بيانات غير كافية", unusedSuggestion.StatusNote);
        Assert.Equal(0, unusedSuggestion.SuggestedOrderQuantity);

        // Export PDF & Excel
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaOrderExp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var pdf = Path.Combine(tempDir, "order.pdf");
            var xlsx = Path.Combine(tempDir, "order.xlsx");
            ReportExportService.ExportGameyaOrderPdf(list, "بوفيه", 10, pdf);
            ReportExportService.ExportGameyaOrderExcel(list, 10, xlsx);
            Assert.True(new FileInfo(pdf).Length > 1000);
            Assert.True(new FileInfo(xlsx).Length > 1000);

            using var wb = new XLWorkbook(xlsx);
            Assert.NotEmpty(wb.Worksheets);
            var ws = wb.Worksheets.First();
            Assert.True(ws.RightToLeft);
            var cellsText = string.Join(" ", ws.CellsUsed().Select(c => c.GetString()));
            Assert.Contains("طلبية", cellsText);
            Assert.Contains(ws.CellsUsed(), c => c.DataType == XLDataType.Number && c.GetDouble() > 0);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task DemandForecast_ColdStartActiveCycleAfterSevenDays_ProvidesInitialEstimate()
    {
        var chips = await _db.CatalogItems.FirstAsync(c => c.Name.Contains("تايجر 5"));
        var unused = await _db.CatalogItems.FirstAsync(c => c.Name.Contains("مناديل"));
        var cycle = await _acct.GetOrCreateActiveCycleAsync();
        cycle.StartDate = DateTime.Today.AddDays(-9); // 10 active days, 0 closed cycles
        await _db.SaveChangesAsync();

        var gameya = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        await _acct.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameya.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = cycle.StartDate,
            Lines = new List<InvoiceLine>
            {
                new() { CatalogItemId = chips.Id, ItemName = chips.Name, Quantity = 50m, UnitCostPrice = 107m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 24, UnitSellPrice = 5m }
            }
        }, false);

        var list = await _forecast.GenerateReorderSuggestionsAsync(targetCycleDays: 10);
        var chipsSug = list.First(s => s.CatalogItemId == chips.Id);
        Assert.False(chipsSug.HasInsufficientData);
        Assert.Contains("الدورة الأولى", chipsSug.StatusNote);
        Assert.True(chipsSug.AverageDailyConsumption > 0m);

        var unusedSug = list.First(s => s.CatalogItemId == unused.Id);
        Assert.True(unusedSug.HasInsufficientData);
    }
}
