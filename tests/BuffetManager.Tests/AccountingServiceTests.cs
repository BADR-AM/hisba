using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class AccountingServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly BuffetDbContext _db;
    private readonly AccountingService _service;

    public AccountingServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
        BuffetDbContext.ConfigureSqliteOptions(optBuilder, _connection);
        var options = optBuilder.Options;

        _db = new BuffetDbContext(options);
        DatabaseInitializer.EnsureInitializedAsync(_db).GetAwaiter().GetResult();
        _service = new AccountingService(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task RealWorldInvoice2_And_DailySettlement_10000Minus1000Equals9000_BalancesExactly()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        cycle.OpeningFloor = 50_000m;
        cycle.OpeningGameyaDebt = 105_419.15m;
        await _db.SaveChangesAsync();

        var gameyaSupplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var extSupplier = await _db.Suppliers.FirstAsync(s => !s.IsGameya);
        var teaCat = await _db.ItemCategories.FirstAsync(c => c.Name.Contains("الشاي"));

        var day = new DateTime(2026, 12, 7);
        var gameyaInvoice = new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameyaSupplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            StatementNumber = "2",
            ReceiptNumber = "2436",
            InvoiceDate = day,
            Lines = new List<InvoiceLine>
            {
                new() { ItemName = "كرتونة شيبسي تايجر 5ج - 24ك", Quantity = 15, UnitCostPrice = 107m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 24, UnitSellPrice = 5m },
                new() { ItemName = "بالتة عصير أصلان 200 ملل - 27", Quantity = 4, UnitCostPrice = 180m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 27, UnitSellPrice = 10m },
                new() { ItemName = "بالتة ستينج 250 ملل - 12", Quantity = 3, UnitCostPrice = 129m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 12, UnitSellPrice = 13m },
                new() { ItemName = "كوكاكولا أكشن 300 ملل - 12", Quantity = 2, UnitCostPrice = 130m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 12, UnitSellPrice = 13m },
                new() { ItemName = "بسكويت ويفر 8 علبة", Quantity = 1, UnitCostPrice = 240m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 576m },
                new() { ItemName = "بسكويت سايلو سادة وملح", Quantity = 1, UnitCostPrice = 420m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 600m },
                new() { ItemName = "سجائر LM", Quantity = 50, UnitCostPrice = 28m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 40m },
                new() { ItemName = "أعشاب وسط الدلتا", Quantity = 1, UnitCostPrice = 20m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 240m, CategoryId = teaCat.Id },
                new() { ItemName = "شاي العروسة 100 فتلة", Quantity = 1, UnitCostPrice = 68m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 100, UnitSellPrice = 5m, CategoryId = teaCat.Id },
                new() { ItemName = "كوب شاي", Quantity = 5, UnitCostPrice = 29.5m, PricingMode = PricingMode.ConsumableZero, CategoryId = teaCat.Id },
                new() { ItemName = "سكر أبيض", Quantity = 10, UnitCostPrice = 35m, PricingMode = PricingMode.ConsumableZero, CategoryId = teaCat.Id },
                new() { ItemName = "إندومي 44 كيس", Quantity = 1, UnitCostPrice = 310m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 44, UnitSellPrice = 11m },
                new() { ItemName = "كوب للإندومي", Quantity = 1, UnitCostPrice = 49m, PricingMode = PricingMode.ConsumableZero },
                new() { ItemName = "ملعقة - شوكة للإندومي", Quantity = 1, UnitCostPrice = 16m, PricingMode = PricingMode.ConsumableZero },
                new() { ItemName = "عمود مناديل زينة - 12", Quantity = 12, UnitCostPrice = 20m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 30m }
            }
        };

        await _service.SaveInvoiceAsync(gameyaInvoice, updateCatalogDefaults: false);

        Assert.Equal(6_232.50m, gameyaInvoice.TotalCost);
        Assert.Equal(8_420.00m, gameyaInvoice.TotalSellValue);
        Assert.Equal(2_187.50m, gameyaInvoice.ProfitMargin);

        var debtAfterInvoice = await _service.ComputeGameyaDebtAtCycleEndAsync(cycle.Id);
        Assert.Equal(111_651.65m, debtAfterInvoice);

        var extInvoice = new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = extSupplier.Id,
            SourceType = InvoiceSourceType.ExternalGoods,
            InvoiceDate = day,
            Lines = new List<InvoiceLine>
            {
                new() { ItemName = "مخبوزات خارجية", Quantity = 10, UnitCostPrice = 100m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 130m }
            }
        };
        await _service.SaveInvoiceAsync(extInvoice, updateCatalogDefaults: false);

        var settlement = await _service.RecordDailySettlementAsync(cycle.Id, day, 10_000m);

        Assert.Equal(1_000m, settlement.ExternalImmediateCost);
        Assert.Equal(9_000m, settlement.NetCashCollected);

        var floorAfter = await _service.ComputeFloorBalanceAsync(cycle.Id);
        Assert.Equal(49_720m, floorAfter);

        var profitReport = await _service.GetGeneralProfitReportAsync(cycle.Id, day, day, "تست");
        Assert.Equal(2_487.50m, profitReport.NetAccountingProfit);
        Assert.Equal(profitReport.NetAccountingProfit, profitReport.BalanceVerificationProfit);
    }

    [Fact]
    public async Task Returns_OperatingExpenses_GameyaPayment_And_CycleClose_PreserveExactBalanceIdentity()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        cycle.OpeningFloor = 40_000m;
        cycle.OpeningGameyaDebt = 10_000m;
        await _db.SaveChangesAsync();

        var gameyaSupplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var extSupplier = await _db.Suppliers.FirstAsync(s => !s.IsGameya);
        var day1 = new DateTime(2026, 12, 1);
        var day2 = new DateTime(2026, 12, 2);

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameyaSupplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = day1,
            Lines = new List<InvoiceLine> { new() { ItemName = "شيبسي", Quantity = 10, UnitCostPrice = 500m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 650m } }
        }, false);

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = extSupplier.Id,
            SourceType = InvoiceSourceType.ExternalExpense,
            InvoiceDate = day1,
            Lines = new List<InvoiceLine> { new() { ItemName = "أنبوبة غاز", Quantity = 1, UnitCostPrice = 200m, PricingMode = PricingMode.ConsumableZero } }
        }, false);

        await _service.RecordDailySettlementAsync(cycle.Id, day1, 7_000m);

        await _service.RecordReturnAsync(new ReturnRecord
        {
            CycleId = cycle.Id,
            ReturnDate = day2,
            SourceType = ReturnSourceType.Gameya,
            SupplierId = gameyaSupplier.Id,
            Description = "مرتجع كرتونة شيبسي",
            TotalCostReturned = 500m,
            TotalSellReturned = 650m
        });

        await _service.RecordReturnAsync(new ReturnRecord
        {
            CycleId = cycle.Id,
            ReturnDate = day2,
            SourceType = ReturnSourceType.WasteOrDamage,
            Description = "عصير تالف",
            TotalCostReturned = 100m,
            TotalSellReturned = 150m
        });

        await _service.RecordGameyaPaymentAsync(new GameyaPayment
        {
            CycleId = cycle.Id,
            PaymentDate = day2,
            Amount = 4_000m,
            ReceiptRef = "إيصال 101"
        });

        Assert.Equal(10_500m, await _service.ComputeGameyaDebtAtCycleEndAsync(cycle.Id));
        Assert.Equal(38_700m, await _service.ComputeFloorBalanceAsync(cycle.Id));

        var (audit, nextCycle) = await _service.CloseCycleWithAuditAsync(cycle.Id, 38_500m, "الدورة الجديدة");
        Assert.Equal(-200m, audit.Variance);
        Assert.Equal(38_500m, nextCycle.OpeningFloor);
        Assert.Equal(10_500m, nextCycle.OpeningGameyaDebt);

        var profit = await _service.GetGeneralProfitReportAsync(cycle.Id, day1, DateTime.Today, "الدورة");
        Assert.Equal(800m, profit.NetAccountingProfit);
        Assert.Equal(profit.NetAccountingProfit, profit.BalanceVerificationProfit);
    }

    [Fact]
    public async Task ReportExports_PdfAndExcel_GenerateNonEmptyFiles()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        var gameyaSupplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var day = new DateTime(2026, 12, 5);

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameyaSupplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            StatementNumber = "1",
            InvoiceDate = day,
            Lines = new List<InvoiceLine> { new() { ItemName = "صنف تجربة", Quantity = 2, UnitCostPrice = 100m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 130m } }
        }, false);
        await _service.RecordDailySettlementAsync(cycle.Id, day, 200m);

        var monthly = await _service.GetMonthlyDailyRevenueReportAsync(cycle.Id, 2026, 12);
        var profit = await _service.GetGeneralProfitReportAsync(cycle.Id, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), "2026-12");
        var stmt = await _service.GetGameyaStatementAsync(cycle.Id);

        var tempDir = Path.Combine(Path.GetTempPath(), "BuffetManagerTests_" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(tempDir);

        try
        {
            var pdf1 = Path.Combine(tempDir, "monthly.pdf");
            var pdf2 = Path.Combine(tempDir, "profit.pdf");
            var pdf3 = Path.Combine(tempDir, "stmt.pdf");
            var xlsx1 = Path.Combine(tempDir, "monthly.xlsx");

            ReportExportService.ExportMonthlyDailyRevenuePdf(monthly, "بوفيه مركز التدريب", pdf1);
            ReportExportService.ExportGeneralProfitPdf(profit, "بوفيه مركز التدريب", pdf2);
            ReportExportService.ExportGameyaStatementPdf(stmt, "بوفيه مركز التدريب", pdf3);
            ReportExportService.ExportMonthlyDailyRevenueExcel(monthly, xlsx1);

            Assert.True(new FileInfo(pdf1).Length > 1000);
            Assert.True(new FileInfo(pdf2).Length > 1000);
            Assert.True(new FileInfo(pdf3).Length > 1000);
            Assert.True(new FileInfo(xlsx1).Length > 1000);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task CloseCycleWithAudit_SurplusAndDeficit_CarryForwardCorrectly()
    {
        var cycle1 = await _service.GetOrCreateActiveCycleAsync();
        cycle1.OpeningFloor = 20_000m;
        cycle1.OpeningGameyaDebt = 15_000m;
        await _db.SaveChangesAsync();

        var (audit1, cycle2) = await _service.CloseCycleWithAuditAsync(cycle1.Id, 20_750m, "دورة العجز والزيادة");
        Assert.Equal(20_000m, audit1.ExpectedFloor);
        Assert.Equal(750m, audit1.Variance);
        Assert.Equal(20_750m, cycle2.OpeningFloor);
        Assert.Equal(15_000m, cycle2.OpeningGameyaDebt);

        var (audit2, cycle3) = await _service.CloseCycleWithAuditAsync(cycle2.Id, 19_500m, "دورة ثالثة");
        Assert.Equal(20_750m, audit2.ExpectedFloor);
        Assert.Equal(-1_250m, audit2.Variance);
        Assert.Equal(19_500m, cycle3.OpeningFloor);
    }

    [Fact]
    public async Task Accounting_AllThreePricingModes_And_WasteOrDamage_UpdateProfitAndDebt()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        cycle.OpeningFloor = 10_000m;
        cycle.OpeningGameyaDebt = 5_000m;
        await _db.SaveChangesAsync();

        var gameya = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameya.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            StatementNumber = "MODES-1",
            Lines = new List<InvoiceLine>
            {
                new() { ItemName = "صنف وحدات", Quantity = 10, UnitCostPrice = 100, PricingMode = PricingMode.UnitBased, UnitsPerPack = 20, UnitSellPrice = 6 },
                new() { ItemName = "صنف مباشر", Quantity = 5, UnitCostPrice = 100, PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, UnitSellPrice = 120 },
                new() { ItemName = "سكر تشغيل", Quantity = 2, UnitCostPrice = 75, PricingMode = PricingMode.ConsumableZero, UnitsPerPack = 1, UnitSellPrice = 0 }
            }
        });

        await _service.RecordReturnAsync(new ReturnRecord
        {
            CycleId = cycle.Id,
            ReturnDate = DateTime.Today,
            SourceType = ReturnSourceType.WasteOrDamage,
            Description = "بضاعة تالفة",
            TotalCostReturned = 200m,
            TotalSellReturned = 250m
        });

        Assert.Equal(11_550m, await _service.ComputeFloorBalanceAsync(cycle.Id));
        Assert.Equal(6_650m, await _service.ComputeGameyaDebtAtCycleEndAsync(cycle.Id));

        var profit = await _service.GetGeneralProfitReportAsync(cycle.Id, DateTime.Today, DateTime.Today, "تست");
        Assert.Equal(250m, profit.WasteSellLoss);
        Assert.Equal(-100m, profit.NetAccountingProfit);
        Assert.Equal(profit.NetAccountingProfit, profit.BalanceVerificationProfit);
    }
}
