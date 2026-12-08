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

        var options = new DbContextOptionsBuilder<BuffetDbContext>()
            .UseSqlite(_connection)
            .Options;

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

        // الفاتورة الفعلية الثانية من الصورة المرفقة: 6,232.50 تكلفة -> 8,420.00 متربحة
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
                new() { ItemName = "كرتونة شيبسي تايجر 5ج - 24ك", Quantity = 15, UnitCostPrice = 107m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 24, UnitSellPrice = 5m }, // 1605 -> 1800
                new() { ItemName = "بالتة عصير أصلان 200 ملل - 27", Quantity = 4, UnitCostPrice = 180m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 27, UnitSellPrice = 10m }, // 720 -> 1080
                new() { ItemName = "بالتة ستينج 250 ملل - 12", Quantity = 3, UnitCostPrice = 129m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 12, UnitSellPrice = 13m }, // 387 -> 468
                new() { ItemName = "كوكاكولا أكشن 300 ملل - 12", Quantity = 2, UnitCostPrice = 130m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 12, UnitSellPrice = 13m }, // 260 -> 312
                new() { ItemName = "بسكويت ويفر 8 علبة", Quantity = 1, UnitCostPrice = 240m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 576m },
                new() { ItemName = "بسكويت سايلو سادة وملح", Quantity = 1, UnitCostPrice = 420m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 600m },
                new() { ItemName = "سجائر LM", Quantity = 50, UnitCostPrice = 28m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 40m }, // 1400 -> 2000
                new() { ItemName = "أعشاب وسط الدلتا", Quantity = 1, UnitCostPrice = 20m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 240m, CategoryId = teaCat.Id },
                new() { ItemName = "شاي العروسة 100 فتلة", Quantity = 1, UnitCostPrice = 68m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 100, UnitSellPrice = 5m, CategoryId = teaCat.Id },
                new() { ItemName = "كوب شاي", Quantity = 5, UnitCostPrice = 29.5m, PricingMode = PricingMode.ConsumableZero, CategoryId = teaCat.Id },
                new() { ItemName = "سكر أبيض", Quantity = 10, UnitCostPrice = 35m, PricingMode = PricingMode.ConsumableZero, CategoryId = teaCat.Id },
                new() { ItemName = "إندومي 44 كيس", Quantity = 1, UnitCostPrice = 310m, PricingMode = PricingMode.UnitBased, UnitsPerPack = 44, UnitSellPrice = 11m },
                new() { ItemName = "كوب للإندومي", Quantity = 1, UnitCostPrice = 49m, PricingMode = PricingMode.ConsumableZero },
                new() { ItemName = "ملعقة - شوكة للإندومي", Quantity = 1, UnitCostPrice = 16m, PricingMode = PricingMode.ConsumableZero },
                new() { ItemName = "عمود مناديل زينة - 12", Quantity = 12, UnitCostPrice = 20m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 30m } // 240 -> 360
            }
        };

        await _service.SaveInvoiceAsync(gameyaInvoice, updateCatalogDefaults: false);

        Assert.Equal(6_232.50m, gameyaInvoice.TotalCost);
        Assert.Equal(8_420.00m, gameyaInvoice.TotalSellValue);
        Assert.Equal(2_187.50m, gameyaInvoice.ProfitMargin);

        // دين الجمعية يطابق الرصيد بعد المطبوع في الصورة: 105,419.15 + 6,232.50 = 111,651.65
        var debtAfterInvoice = await _service.ComputeGameyaDebtAtCycleEndAsync(cycle.Id);
        Assert.Equal(111_651.65m, debtAfterInvoice);

        // فاتورة خارجية بضاعة: تكلفة 1,000 -> متربحة 1,300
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

        // التقفيل الليلي: المبيعات المخصومة من الأرضية = 10,000 ج
        var settlement = await _service.RecordDailySettlementAsync(cycle.Id, day, 10_000m);

        // صافي الكاش المستلم في يد الضابط = 10,000 - 1,000 = 9,000 ج
        Assert.Equal(1_000m, settlement.ExternalImmediateCost);
        Assert.Equal(9_000m, settlement.NetCashCollected);

        // الأرضية الجديدة = 50,000 + 8,420 + 1,300 - 10,000 = 49,720
        var floorAfter = await _service.ComputeFloorBalanceAsync(cycle.Id);
        Assert.Equal(49_720m, floorAfter);

        // تقرير الربح العام الحقيقي يتطابق مع معادلة التحقق الشاملة!
        var profitReport = await _service.GetGeneralProfitReportAsync(cycle.Id, day, day, "تست");
        Assert.Equal(2_487.50m, profitReport.NetAccountingProfit); // 2,187.50 + 300.00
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

        // 1. فاتورة جمعية: 5,000 -> 6,500 (ربح 1,500)
        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameyaSupplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = day1,
            Lines = new List<InvoiceLine> { new() { ItemName = "شيبسي", Quantity = 10, UnitCostPrice = 500m, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 650m } }
        }, false);

        // 2. مصروف تشغيلي بدون بضاعة: 200 ج (غاز)
        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = extSupplier.Id,
            SourceType = InvoiceSourceType.ExternalExpense,
            InvoiceDate = day1,
            Lines = new List<InvoiceLine> { new() { ItemName = "أنبوبة غاز", Quantity = 1, UnitCostPrice = 200m, PricingMode = PricingMode.ConsumableZero } }
        }, false);

        // 3. تقفيل يوم 1: مبيعات مخصومة = 7,000 -> صافي كاش = 6,800
        await _service.RecordDailySettlementAsync(cycle.Id, day1, 7_000m);

        // 4. يوم 2: مرتجع للجمعية تكلفة 500 -> متربح 650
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

        // 5. يوم 2: تالف / هالك قيمته المتربحة 150 ج
        await _service.RecordReturnAsync(new ReturnRecord
        {
            CycleId = cycle.Id,
            ReturnDate = day2,
            SourceType = ReturnSourceType.WasteOrDamage,
            Description = "عصير تالف",
            TotalCostReturned = 100m,
            TotalSellReturned = 150m
        });

        // 6. سداد 4,000 ج للجمعية
        await _service.RecordGameyaPaymentAsync(new GameyaPayment
        {
            CycleId = cycle.Id,
            PaymentDate = day2,
            Amount = 4_000m,
            ReceiptRef = "إيصال 101"
        });

        // دين الجمعية المتوقع = 10,000 + 5,000 - 500 - 4,000 = 10,500
        Assert.Equal(10_500m, await _service.ComputeGameyaDebtAtCycleEndAsync(cycle.Id));

        // الأرضية المتوقعة = 40,000 + 6,500 - 7,000 - 650 - 150 = 38,700
        Assert.Equal(38_700m, await _service.ComputeFloorBalanceAsync(cycle.Id));

        // جرد فعلي وتقفيل الدورة بأرضية فعلية 38,500 (عجز -200)
        var (audit, nextCycle) = await _service.CloseCycleWithAuditAsync(cycle.Id, 38_500m, "الدورة الجديدة");
        Assert.Equal(-200m, audit.Variance);
        Assert.Equal(38_500m, nextCycle.OpeningFloor);
        Assert.Equal(10_500m, nextCycle.OpeningGameyaDebt);

        // صافي الربح العام: 1,500 - 150 (ربح مرتجع الجمعية) - 150 (هالك) - 200 (مصروف) - 200 (عجز) = 800
        var profit = await _service.GetGeneralProfitReportAsync(cycle.Id, day1, DateTime.Today, "الدورة");
        Assert.Equal(800m, profit.NetAccountingProfit);
        Assert.Equal(profit.NetAccountingProfit, profit.BalanceVerificationProfit);
    }

    [Fact]
    public void AuthService_HashAndVerify_WorksCorrectly()
    {
        var (hash, salt) = AuthService.HashPassword("Officer@2026");
        Assert.True(AuthService.VerifyPassword("Officer@2026", hash, salt));
        Assert.False(AuthService.VerifyPassword("WrongPass", hash, salt));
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
    public async Task GeminiScanner_ParseAndMatchCatalog_And_SchemaMigration_WorkCorrectly()
    {
        var catalog = await _db.CatalogItems.ToListAsync();
        var json = """
        {
          "statementNumber": "2",
          "receiptNumber": "2436",
          "invoiceDate": "2026-12-07",
          "printedTotal": 6232.50,
          "handwrittenGrandTotal": 8420,
          "lines": [
            { "itemName": "كرتونه شيبسى تايجر 5ج - 24ك", "quantity": 15, "unitCostPrice": 107, "totalCost": 1605, "handwrittenTotalSellValue": 1800, "detectedUnitsPerPack": 24, "isLikelyConsumable": false },
            { "itemName": "سكر ابيض", "quantity": 10, "unitCostPrice": 35, "totalCost": 350, "handwrittenTotalSellValue": null, "detectedUnitsPerPack": 1, "isLikelyConsumable": true }
          ]
        }
        """;

        var parsed = GeminiInvoiceScannerService.ParseAndMatchResponse(json, catalog);
        Assert.Equal("2", parsed.StatementNumber);
        Assert.Equal("2436", parsed.ReceiptNumber);
        Assert.Equal(new DateTime(2026, 12, 7), parsed.InvoiceDate);
        Assert.Equal(2, parsed.Lines.Count);
        Assert.NotNull(parsed.Lines[0].MatchedCatalogItemId);
        Assert.Equal(1800m, parsed.Lines[0].HandwrittenTotalSellValue);
        Assert.True(parsed.Lines[1].IsLikelyConsumable);

        // Simulate v0.1 database missing GeminiApiKey & GeminiModel columns
        using var legacyConn = new SqliteConnection("DataSource=:memory:");
        legacyConn.Open();
        var legacyOpts = new DbContextOptionsBuilder<BuffetDbContext>().UseSqlite(legacyConn).Options;
        await using (var initDb = new BuffetDbContext(legacyOpts))
        {
            await initDb.Database.EnsureCreatedAsync();
            await initDb.Database.ExecuteSqlRawAsync("ALTER TABLE AppSettings DROP COLUMN GeminiModel;");
            await initDb.Database.ExecuteSqlRawAsync("ALTER TABLE AppSettings DROP COLUMN GeminiApiKey;");
            await initDb.Database.ExecuteSqlRawAsync("INSERT INTO AppSettings (Id, BuffetTitle, IsDarkTheme, AutoBackupEnabled) VALUES (1, 'بوفيه قديم', 1, 1);");
        }
        await using var legacyDb = new BuffetDbContext(legacyOpts);
        await DatabaseInitializer.EnsureInitializedAsync(legacyDb);
        var upgraded = await legacyDb.AppSettings.FirstAsync();
        Assert.Equal("بوفيه قديم", upgraded.BuffetTitle);
        Assert.Equal("gemini-2.5-flash", upgraded.GeminiModel);
    }

    [Fact]
    public async Task LocalSyncServer_ServesMobilePage_Status_And_ReceivesInbox()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaSyncTest_{Guid.NewGuid():N}.db");
        try
        {
            var opts = new DbContextOptionsBuilder<BuffetDbContext>()
                .UseSqlite($"Data Source={dbFile}")
                .Options;

            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            Assert.True(server.IsRunning);
            Assert.True(server.BoundPort > 0);

            using var http = new HttpClient();
            var pageResp = await http.GetAsync($"http://127.0.0.1:{server.BoundPort}/hisba-sync");
            Assert.Equal(System.Net.HttpStatusCode.OK, pageResp.StatusCode);
            var html = await pageResp.Content.ReadAsStringAsync();
            Assert.Contains("HISBA", html);

            var statusResp = await http.GetStringAsync($"http://127.0.0.1:{server.BoundPort}/api/status");
            Assert.Contains("currentFloor", statusResp);

            var metricsResp = await http.GetStringAsync($"http://127.0.0.1:{server.BoundPort}/api/metrics");
            Assert.Contains("currentGameyaDebt", metricsResp);

            var txResp = await http.GetStringAsync($"http://127.0.0.1:{server.BoundPort}/api/transactions");
            Assert.Contains("invoices", txResp);

            var inboxPayload = new StringContent(
                "{\"note\":\"فاتورة جمعية تجربة\",\"sourceType\":1,\"sender\":\"جوال الكاشير\"}",
                System.Text.Encoding.UTF8,
                "application/json");
            var postResp = await http.PostAsync($"http://127.0.0.1:{server.BoundPort}/api/mobile-inbox", inboxPayload);
            Assert.Equal(System.Net.HttpStatusCode.OK, postResp.StatusCode);

            await using (var dbCheck = await factory.CreateDbContextAsync())
            {
                var saved = await dbCheck.MobileInboxItems.FirstOrDefaultAsync();
                Assert.NotNull(saved);
                Assert.Equal("فاتورة جمعية تجربة", saved.Note);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    private sealed class TestDbContextFactory : IDbContextFactory<BuffetDbContext>
    {
        private readonly DbContextOptions<BuffetDbContext> _options;
        public TestDbContextFactory(DbContextOptions<BuffetDbContext> options) => _options = options;
        public BuffetDbContext CreateDbContext() => new(_options);
        public Task<BuffetDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
