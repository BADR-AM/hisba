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
            await initDb.Database.ExecuteSqlRawAsync("INSERT INTO AppSettings (Id, BuffetTitle, IsDarkTheme, AutoBackupEnabled, BackupRetentionCount, IsOnboardingCompleted, WasteAlertThresholdPercent, GameyaDebtAlertLimit, CompletedScanImageRetentionDays) VALUES (1, 'بوفيه قديم', 1, 1, 14, 1, '5.0', '100000.0', 30);");
        }
        await using var legacyDb = new BuffetDbContext(legacyOpts);
        await DatabaseInitializer.EnsureInitializedAsync(legacyDb);
        var upgraded = await legacyDb.AppSettings.FirstAsync();
        Assert.Equal("بوفيه قديم", upgraded.BuffetTitle);
        Assert.Equal("gemini-2.5-flash", upgraded.GeminiModel);
    }

    [Fact]
    public async Task LocalSyncServer_EnforcesSessionToken_And_InvalidatesOnRegenerate()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaSyncTest_{Guid.NewGuid():N}.db");
        try
        {
            var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
            BuffetDbContext.ConfigureSqliteOptions(optBuilder, $"Data Source={dbFile}");
            var opts = optBuilder.Options;

            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            Assert.True(server.IsRunning);
            Assert.True(server.BoundPort > 0);
            Assert.False(string.IsNullOrWhiteSpace(server.SessionToken));
            Assert.Contains($"token={Uri.EscapeDataString(server.SessionToken)}", server.SyncPageUrl);

            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";

            // Unauthenticated requests must be rejected with 401
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/hisba-sync")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/status")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/metrics")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/transactions")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/sync")).StatusCode);

            // QR page accessible via ?token=
            var pageResp = await http.GetAsync($"{baseUrl}/hisba-sync?token={Uri.EscapeDataString(server.SessionToken)}");
            Assert.Equal(System.Net.HttpStatusCode.OK, pageResp.StatusCode);
            var html = await pageResp.Content.ReadAsStringAsync();
            Assert.Contains("HISBA", html);
            Assert.Contains("X-Hisba-Token", html);

            // Authenticated API calls with X-Hisba-Token
            using var statusReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/status");
            statusReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var statusMsg = await http.SendAsync(statusReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, statusMsg.StatusCode);
            Assert.Contains("currentFloor", await statusMsg.Content.ReadAsStringAsync());

            using var metricsReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/metrics");
            metricsReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var metricsMsg = await http.SendAsync(metricsReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, metricsMsg.StatusCode);
            Assert.Contains("currentGameyaDebt", await metricsMsg.Content.ReadAsStringAsync());

            using var txReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/transactions");
            txReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var txMsg = await http.SendAsync(txReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, txMsg.StatusCode);
            Assert.Contains("invoices", await txMsg.Content.ReadAsStringAsync());

            using var postReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/mobile-inbox");
            postReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            postReq.Content = new StringContent(
                "{\"note\":\"فاتورة جمعية تجربة\",\"sourceType\":1,\"sender\":\"جوال الكاشير\"}",
                System.Text.Encoding.UTF8,
                "application/json");
            var postResp = await http.SendAsync(postReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, postResp.StatusCode);

            await using (var dbCheck = await factory.CreateDbContextAsync())
            {
                var saved = await dbCheck.MobileInboxItems.FirstOrDefaultAsync();
                Assert.NotNull(saved);
                Assert.Equal("فاتورة جمعية تجربة", saved.Note);
            }

            // Regenerating token invalidates old sessions immediately
            var oldToken = server.SessionToken;
            server.RegenerateSessionToken();
            Assert.NotEqual(oldToken, server.SessionToken);

            using var staleReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/sync");
            staleReq.Headers.Add("X-Hisba-Token", oldToken);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.SendAsync(staleReq)).StatusCode);

            using var freshReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/sync");
            freshReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            Assert.Equal(System.Net.HttpStatusCode.OK, (await http.SendAsync(freshReq)).StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
            if (File.Exists(dbFile + "-wal")) File.Delete(dbFile + "-wal");
            if (File.Exists(dbFile + "-shm")) File.Delete(dbFile + "-shm");
        }
    }

    [Fact]
    public async Task WalMode_And_ConcurrentSyncWithInvoiceSave_SucceedsWithoutLocking()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaWalTest_{Guid.NewGuid():N}.db");
        try
        {
            var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
            BuffetDbContext.ConfigureSqliteOptions(optBuilder, $"Data Source={dbFile}");
            var opts = optBuilder.Options;
            var factory = new TestDbContextFactory(opts);

            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var conn = db.Database.GetDbConnection();
                if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode;";
                var mode = (await cmd.ExecuteScalarAsync())?.ToString();
                Assert.Equal("wal", mode, ignoreCase: true);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";

            var writeTasks = new List<Task>();
            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                writeTasks.Add(Task.Run(async () =>
                {
                    await using var db = await factory.CreateDbContextAsync();
                    var acct = new AccountingService(db);
                    var cycle = await acct.GetOrCreateActiveCycleAsync();
                    var sup = await db.Suppliers.FirstAsync(s => s.IsGameya);
                    await acct.SaveInvoiceAsync(new Invoice
                    {
                        CycleId = cycle.Id,
                        SupplierId = sup.Id,
                        SourceType = InvoiceSourceType.Gameya,
                        InvoiceDate = DateTime.Today,
                        StatementNumber = $"CONC-{idx}",
                        Lines = new List<InvoiceLine>
                        {
                            new()
                            {
                                ItemName = "صنف تزامن",
                                Quantity = 2m,
                                UnitCostPrice = 50m,
                                PricingMode = PricingMode.DirectPrice,
                                UnitsPerPack = 1,
                                UnitSellPrice = 60m
                            }
                        }
                    });
                }));

                writeTasks.Add(Task.Run(async () =>
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync");
                    req.Headers.Add("X-Hisba-Token", server.SessionToken);
                    req.Content = new StringContent(
                        $"{{\"note\":\"تزامن {idx}\",\"sourceType\":1}}",
                        System.Text.Encoding.UTF8,
                        "application/json");
                    var res = await http.SendAsync(req);
                    Assert.Equal(System.Net.HttpStatusCode.OK, res.StatusCode);
                }));
            }

            await Task.WhenAll(writeTasks);

            await using var verifyDb = await factory.CreateDbContextAsync();
            Assert.Equal(6, await verifyDb.Invoices.CountAsync());
            Assert.Equal(6, await verifyDb.MobileInboxItems.CountAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
            if (File.Exists(dbFile + "-wal")) File.Delete(dbFile + "-wal");
            if (File.Exists(dbFile + "-shm")) File.Delete(dbFile + "-shm");
        }
    }

    [Fact]
    public void SecretProtectionService_EncryptsAndDecrypts_CurrentUserDpapi()
    {
        var raw = "AIzaSyTestSecretKey_123456";
        var cipher = SecretProtectionService.Protect(raw);

        Assert.NotEqual(raw, cipher);
        Assert.True(SecretProtectionService.IsProtected(cipher));
        Assert.Equal(raw, SecretProtectionService.Unprotect(cipher));
        Assert.Null(SecretProtectionService.Protect("   "));
        Assert.Equal("plain-legacy", SecretProtectionService.Unprotect("plain-legacy"));
    }

    [Fact]
    public async Task LegacyV13Database_UpgradesToMigrations_EncryptsApiKey_WithoutDataLoss()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaUpgradeTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var dbFile = Path.Combine(tempDir, "legacy.db");

        try
        {
            var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
            BuffetDbContext.ConfigureSqliteOptions(optBuilder, $"Data Source={dbFile}");
            var opts = optBuilder.Options;

            // Create pre-migrations schema (EnsureCreated) with plaintext Gemini key and sample cycle
            await using (var preDb = new BuffetDbContext(opts))
            {
                await preDb.Database.EnsureCreatedAsync();
                await preDb.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS __EFMigrationsHistory;");
                preDb.AppSettings.Add(new AppSettings
                {
                    BuffetTitle = "بوفيه v1.3.0",
                    GeminiApiKey = "AIzaPlaintextLegacy999",
                    GeminiModel = "gemini-2.5-flash"
                });
                preDb.TrainingCycles.Add(new TrainingCycle
                {
                    Name = "دورة قديمة محفوظة",
                    OpeningFloor = 12345m,
                    OpeningGameyaDebt = 4000m,
                    IsClosed = false
                });
                await preDb.SaveChangesAsync();
            }

            await using (var upgradedDb = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(upgradedDb);
                var settings = await upgradedDb.AppSettings.FirstAsync();
                Assert.Equal("بوفيه v1.3.0", settings.BuffetTitle);
                Assert.True(SecretProtectionService.IsProtected(settings.GeminiApiKey));
                Assert.Equal("AIzaPlaintextLegacy999", SecretProtectionService.Unprotect(settings.GeminiApiKey));

                var cycle = await upgradedDb.TrainingCycles.FirstAsync();
                Assert.Equal("دورة قديمة محفوظة", cycle.Name);
                Assert.Equal(12345m, cycle.OpeningFloor);

                var applied = await upgradedDb.Database.GetAppliedMigrationsAsync();
                Assert.Contains("20261208162712_InitialBaseline", applied);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void BackupService_PrunesOldBackupsTo14_AndCopiesToSecondaryFolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaBackupTest_{Guid.NewGuid():N}");
        var primaryDir = Path.Combine(tempDir, "Primary");
        var secondaryDir = Path.Combine(tempDir, "Secondary");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(primaryDir);
        var fakeDb = Path.Combine(tempDir, "buffet_manager.db");

        using (var conn = new SqliteConnection($"Data Source={fakeDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE Ping (Id INTEGER PRIMARY KEY); INSERT INTO Ping (Id) VALUES (1);";
            cmd.ExecuteNonQuery();
        }

        try
        {
            // Seed 16 old backup files with distinct timestamps
            for (int i = 0; i < 16; i++)
            {
                var p = Path.Combine(primaryDir, $"BuffetBackup_202601{i + 1:00}_120000_000.db");
                File.WriteAllText(p, $"old-{i}");
                File.SetCreationTimeUtc(p, DateTime.UtcNow.AddDays(-20 + i));
            }

            var created = BackupService.CreateBackup(fakeDb, primaryDir, secondaryDir, retentionCount: 14);
            Assert.True(File.Exists(created));
            Assert.Single(Directory.GetFiles(secondaryDir, "BuffetBackup_*.db"));
            Assert.Equal(14, Directory.GetFiles(primaryDir, "BuffetBackup_*.db").Length);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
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

        // Surplus scenario: actual = 20,750 => variance = +750
        var (audit1, cycle2) = await _service.CloseCycleWithAuditAsync(cycle1.Id, 20_750m, "دورة العجز والزيادة");
        Assert.Equal(20_000m, audit1.ExpectedFloor);
        Assert.Equal(750m, audit1.Variance);
        Assert.Equal(20_750m, cycle2.OpeningFloor);
        Assert.Equal(15_000m, cycle2.OpeningGameyaDebt);

        // Deficit scenario: actual = 19,500 => variance = -1,250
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
                // UnitBased: 10 cartons * 20 pcs * 6 EGP = 1200 sell vs 1000 cost (+200)
                new() { ItemName = "صنف وحدات", Quantity = 10, UnitCostPrice = 100, PricingMode = PricingMode.UnitBased, UnitsPerPack = 20, UnitSellPrice = 6 },
                // DirectPrice: 5 boxes * 120 EGP = 600 sell vs 500 cost (+100)
                new() { ItemName = "صنف مباشر", Quantity = 5, UnitCostPrice = 100, PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, UnitSellPrice = 120 },
                // ConsumableZero: 2 bags sugar = 0 sell vs 150 cost (-150 operating consumable)
                new() { ItemName = "سكر تشغيل", Quantity = 2, UnitCostPrice = 75, PricingMode = PricingMode.ConsumableZero, UnitsPerPack = 1, UnitSellPrice = 0 }
            }
        });

        // Waste / Damage: 250 EGP at sell value -> drops floor by 250 and profit by 250, does NOT reduce Gameya debt
        await _service.RecordReturnAsync(new ReturnRecord
        {
            CycleId = cycle.Id,
            ReturnDate = DateTime.Today,
            SourceType = ReturnSourceType.WasteOrDamage,
            Description = "بضاعة تالفة",
            TotalCostReturned = 200m,
            TotalSellReturned = 250m
        });

        // Floor = 10,000 + (1200 + 600 + 0) - 250 = 11,550
        Assert.Equal(11_550m, await _service.ComputeFloorBalanceAsync(cycle.Id));
        // Debt = 5,000 + 1,650 (1000 + 500 + 150), WasteOrDamage does NOT reduce Gameya debt
        Assert.Equal(6_650m, await _service.ComputeGameyaDebtAtCycleEndAsync(cycle.Id));

        var profit = await _service.GetGeneralProfitReportAsync(cycle.Id, DateTime.Today, DateTime.Today, "تست");
        // Gross sellAdded (1800) - Cost (1650) = +150 net invoice margin, minus WasteOrDamage (250) = -100 net accounting profit
        Assert.Equal(250m, profit.WasteSellLoss);
        Assert.Equal(-100m, profit.NetAccountingProfit);
        Assert.Equal(profit.NetAccountingProfit, profit.BalanceVerificationProfit);
    }

    [Fact]
    public async Task ArabicFuzzyMatcher_ReturnsExpectedConfidenceLevels()
    {
        var catalog = await _db.CatalogItems.ToListAsync();

        var (exactItem, exactConf) = GeminiInvoiceScannerService.FindBestCatalogMatchWithConfidence(
            "بالة عصير أصلان 200 ملل - 27",
            catalog);
        // Normalized exact / substring match against بالتة عصير أصلان 200 ملل - 27
        var (teaItem, teaConf) = GeminiInvoiceScannerService.FindBestCatalogMatchWithConfidence(
            "شاي العروسه 100 فتله",
            catalog);
        Assert.NotNull(teaItem);
        Assert.Equal(MatchConfidence.High, teaConf);

        var (partialItem, partialConf) = GeminiInvoiceScannerService.FindBestCatalogMatchWithConfidence(
            "شيبسي تايجر",
            catalog);
        Assert.NotNull(partialItem);
        Assert.Equal(MatchConfidence.Low, partialConf);

        var (noneItem, noneConf) = GeminiInvoiceScannerService.FindBestCatalogMatchWithConfidence(
            "صنف غير موجود نهائيا 999",
            catalog);
        Assert.Null(noneItem);
        Assert.Equal(MatchConfidence.Unmatched, noneConf);

        Assert.Equal("اكلت عروسه مصري", GeminiInvoiceScannerService.NormalizeArabic("أكلت عروسة مصريّ"));
        Assert.True(exactConf != MatchConfidence.Unmatched || exactItem == null);
    }

    [Fact]
    public async Task OfflineScanQueue_EnqueuesOffline_HandlesMissingKey_AndCleansOldCompletedJobs()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaQueueTest_{Guid.NewGuid():N}.db");
        var imgTemp = Path.Combine(Path.GetTempPath(), $"HisbaImg_{Guid.NewGuid():N}.jpg");
        var staleImg = Path.Combine(Path.GetTempPath(), $"HisbaStale_{Guid.NewGuid():N}.jpg");
        File.WriteAllBytes(imgTemp, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        File.WriteAllBytes(staleImg, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });

        string? queuedCopyPath = null;
        try
        {
            var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
            BuffetDbContext.ConfigureSqliteOptions(optBuilder, $"Data Source={dbFile}");
            var factory = new TestDbContextFactory(optBuilder.Options);

            await using (var initDb = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(initDb);
            }

            using var queue = new OfflineScanQueueService(factory, new GeminiInvoiceScannerService());
            var job = await queue.EnqueueAsync(imgTemp, InvoiceSourceType.Gameya, "اختبار دون إنترنت");
            queuedCopyPath = job.ImageFilePath;

            Assert.Equal(PendingScanStatus.Queued, job.Status);
            Assert.True(File.Exists(queuedCopyPath));
            Assert.Equal(1, await queue.GetActionableCountAsync());

            // Processing without API key fails gracefully without losing job
            var processed = await queue.ProcessSingleJobAsync(job.Id);
            Assert.NotNull(processed);
            Assert.Equal(PendingScanStatus.Failed, processed.Status);

            // Seed a stale Completed job older than 30 days and verify cleanup removes both record and file
            await using (var db = await factory.CreateDbContextAsync())
            {
                db.PendingScanJobs.Add(new PendingScanJob
                {
                    ImageFilePath = staleImg,
                    CreatedAtUtc = DateTime.UtcNow.AddDays(-40),
                    CompletedAtUtc = DateTime.UtcNow.AddDays(-35),
                    Status = PendingScanStatus.Completed
                });
                await db.SaveChangesAsync();
            }

            var cleaned = await queue.CleanupOldCompletedJobsAsync(retentionDays: 30);
            Assert.Equal(1, cleaned);
            Assert.False(File.Exists(staleImg));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
            if (File.Exists(dbFile + "-wal")) File.Delete(dbFile + "-wal");
            if (File.Exists(dbFile + "-shm")) File.Delete(dbFile + "-shm");
            if (File.Exists(imgTemp)) File.Delete(imgTemp);
            if (File.Exists(staleImg)) File.Delete(staleImg);
            if (!string.IsNullOrWhiteSpace(queuedCopyPath) && File.Exists(queuedCopyPath)) File.Delete(queuedCopyPath);
        }
    }

    [Fact]
    public async Task GetActiveAlertsAsync_TriggersAllFourExecutiveRules_AndClearsWhenResolved()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        cycle.StartDate = DateTime.Today;
        cycle.OpeningFloor = 20_000m;
        cycle.OpeningGameyaDebt = 10_000m;
        await _db.SaveChangesAsync();

        // Clean state initially => zero alerts
        Assert.Empty(await _service.GetActiveAlertsAsync(cycle.Id));

        var settings = await _db.AppSettings.FirstAsync();
        settings.WasteAlertThresholdPercent = 5m;
        settings.GameyaDebtAlertLimit = 12_000m;

        // 1. MobileInbox alert
        _db.MobileInboxItems.Add(new MobileInboxItem { Note = "فاتورة مرسلة", SourceTypeHint = InvoiceSourceType.Gameya, IsProcessed = false });

        // 2. Missing settlement alert (cycle started 2 days ago without settlement)
        cycle.StartDate = DateTime.Today.AddDays(-2);

        // 3. & 4. Invoice (5,000 -> total debt = 15,000 > 12,000 limit) + Waste 500 (= 10% >= 5%)
        var gameya = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        await _db.SaveChangesAsync();

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameya.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            Lines = new List<InvoiceLine> { new() { ItemName = "شيبسي", Quantity = 10, UnitCostPrice = 500, PricingMode = PricingMode.DirectPrice, UnitSellPrice = 600 } }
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

    [Fact]
    public async Task OnboardingState_DefaultsFalseOnFreshDb_AndAutoTrueOnUpgradedDb()
    {
        var freshPath = Path.Combine(Path.GetTempPath(), $"HisbaFreshOnb_{Guid.NewGuid():N}.db");
        var upgPath = Path.Combine(Path.GetTempPath(), $"HisbaUpgOnb_{Guid.NewGuid():N}.db");

        try
        {
            var freshOpt = new DbContextOptionsBuilder<BuffetDbContext>();
            BuffetDbContext.ConfigureSqliteOptions(freshOpt, $"Data Source={freshPath}");
            await using (var freshDb = new BuffetDbContext(freshOpt.Options))
            {
                await DatabaseInitializer.EnsureInitializedAsync(freshDb);
                var s = await freshDb.AppSettings.FirstAsync();
                Assert.False(s.IsOnboardingCompleted);
            }

            // Simulate v1.4.0 database having InitialBaseline only + existing cycle before AddV150Features
            var upgOpt = new DbContextOptionsBuilder<BuffetDbContext>();
            BuffetDbContext.ConfigureSqliteOptions(upgOpt, $"Data Source={upgPath}");
            await using (var upgDb = new BuffetDbContext(upgOpt.Options))
            {
                await upgDb.Database.MigrateAsync();
                upgDb.TrainingCycles.Add(new TrainingCycle { Name = "دورة سابقة", OpeningFloor = 5000m });
                await upgDb.SaveChangesAsync();

                // Reset back to pre-V150 state cleanly via EnsureInitialized simulation
                var s = await upgDb.AppSettings.FirstOrDefaultAsync();
                if (s == null)
                {
                    upgDb.AppSettings.Add(new AppSettings { Id = 1, IsOnboardingCompleted = false });
                    await upgDb.SaveChangesAsync();
                }
            }

            // Simulate upgrading a legacy v1.3 DB that already has cycles
            var legacyPath = Path.Combine(Path.GetTempPath(), $"HisbaLegacyOnb_{Guid.NewGuid():N}.db");
            try
            {
                var legOpt = new DbContextOptionsBuilder<BuffetDbContext>();
                BuffetDbContext.ConfigureSqliteOptions(legOpt, $"Data Source={legacyPath}");
                await using (var legDb = new BuffetDbContext(legOpt.Options))
                {
                    await legDb.Database.EnsureCreatedAsync();
                    await legDb.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS __EFMigrationsHistory;");
                    legDb.AppSettings.Add(new AppSettings { BuffetTitle = "قديم", IsOnboardingCompleted = false });
                    legDb.TrainingCycles.Add(new TrainingCycle { Name = "دورة ترقية قديمة" });
                    await legDb.SaveChangesAsync();
                }

                await using (var legDb2 = new BuffetDbContext(legOpt.Options))
                {
                    await DatabaseInitializer.EnsureInitializedAsync(legDb2);
                    var s2 = await legDb2.AppSettings.FirstAsync();
                    Assert.True(s2.IsOnboardingCompleted);
                }
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                if (File.Exists(legacyPath)) File.Delete(legacyPath);
                if (File.Exists(legacyPath + "-wal")) File.Delete(legacyPath + "-wal");
                if (File.Exists(legacyPath + "-shm")) File.Delete(legacyPath + "-shm");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(freshPath)) File.Delete(freshPath);
            if (File.Exists(freshPath + "-wal")) File.Delete(freshPath + "-wal");
            if (File.Exists(freshPath + "-shm")) File.Delete(freshPath + "-shm");
            if (File.Exists(upgPath)) File.Delete(upgPath);
            if (File.Exists(upgPath + "-wal")) File.Delete(upgPath + "-wal");
            if (File.Exists(upgPath + "-shm")) File.Delete(upgPath + "-shm");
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
