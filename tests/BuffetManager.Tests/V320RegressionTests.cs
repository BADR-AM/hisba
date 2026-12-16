using System.Net;
using System.Text;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class V320RegressionTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly BuffetDbContext _db;

    public V320RegressionTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var optBuilder = new DbContextOptionsBuilder<BuffetDbContext>();
        BuffetDbContext.ConfigureSqliteOptions(optBuilder, _connection);
        _db = new BuffetDbContext(optBuilder.Options);
        DatabaseInitializer.EnsureInitializedAsync(_db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task BackdatedInvoice_DoesNotOverwriteNewerCatalogPrices_And_RejectsEmptyLines()
    {
        var acct = new AccountingService(_db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();
        var gameya = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var catItem = await _db.CatalogItems.FirstAsync(c => c.IsActive);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            acct.SaveInvoiceAsync(new Invoice
            {
                CycleId = cycle.Id,
                SupplierId = gameya.Id,
                SourceType = InvoiceSourceType.Gameya,
                InvoiceDate = DateTime.Today,
                Lines = new List<InvoiceLine>()
            }));

        // Newer invoice sets cost = 150
        await acct.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameya.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = catItem.Id,
                    ItemName = catItem.Name,
                    CategoryId = catItem.CategoryId,
                    Quantity = 2m,
                    UnitCostPrice = 150m,
                    PricingMode = PricingMode.DirectPrice,
                    UnitsPerPack = 1,
                    UnitSellPrice = 180m
                }
            }
        }, updateCatalogDefaults: true);

        // Backdated older invoice with cost = 90 must NOT overwrite newer catalog default (150)
        await acct.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = gameya.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today.AddDays(-5),
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = catItem.Id,
                    ItemName = catItem.Name,
                    CategoryId = catItem.CategoryId,
                    Quantity = 2m,
                    UnitCostPrice = 90m,
                    PricingMode = PricingMode.DirectPrice,
                    UnitsPerPack = 1,
                    UnitSellPrice = 110m
                }
            }
        }, updateCatalogDefaults: true);

        var refreshed = await _db.CatalogItems.AsNoTracking().FirstAsync(c => c.Id == catItem.Id);
        Assert.Equal(150m, refreshed.DefaultCostPrice);
    }

    [Fact]
    public async Task GeminiParser_IgnoresInactiveCatalog_ParsesArabicIndicDate_AndClampsNegatives()
    {
        var category = await _db.ItemCategories.FirstAsync();
        var inactive = new CatalogItem
        {
            Name = "صنف حصري معطل 998",
            NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("صنف حصري معطل 998"),
            CategoryId = category.Id,
            PricingMode = PricingMode.DirectPrice,
            UnitsPerPack = 1,
            DefaultCostPrice = 50m,
            DefaultUnitSellPrice = 60m,
            DefaultSellPrice = 60m,
            IsActive = false
        };
        _db.CatalogItems.Add(inactive);
        await _db.SaveChangesAsync();

        var allCatalog = await _db.CatalogItems.AsNoTracking().ToListAsync();
        var json = $$"""
        {
          "statementNumber": "99",
          "invoiceDate": "٢٠٢٦-١٢-٠٩",
          "lines": [
            {
              "itemName": "{{inactive.Name}}",
              "quantity": 3,
              "unitCostPrice": -40,
              "totalCost": -120,
              "handwrittenTotalSellValue": 100,
              "detectedUnitsPerPack": 1,
              "isLikelyConsumable": false
            }
          ]
        }
        """;

        var parsed = GeminiInvoiceScannerService.ParseAndMatchResponse(json, allCatalog);
        Assert.Equal(new DateTime(2026, 12, 9), parsed.InvoiceDate);
        Assert.Single(parsed.Lines);
        Assert.Null(parsed.Lines[0].MatchedCatalogItemId);
        Assert.Equal(0m, parsed.Lines[0].UnitCostPrice);
        Assert.Equal(0m, parsed.Lines[0].TotalCost);
    }

    [Fact]
    public async Task ExecutiveAlerts_ZeroThreshold_MutesDebtAlert_And_AuditActorScope_PreservesActor()
    {
        var acct = new AccountingService(_db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();
        cycle.OpeningGameyaDebt = 200_000m;

        var settings = await _db.AppSettings.FirstAsync();
        settings.GameyaDebtAlertLimit = 0m;
        settings.WasteAlertThresholdPercent = 0m;
        await _db.SaveChangesAsync();

        var alerts = await acct.GetActiveAlertsAsync(cycle.Id);
        Assert.DoesNotContain(alerts, a => a.NavigationParameter == "GameyaSettlement" || a.Title.Contains("الجمعية"));

        using (_db.BeginAuditActorScope("جوال الكاشير"))
        {
            await acct.RecordGameyaPaymentAsync(new GameyaPayment
            {
                CycleId = cycle.Id,
                PaymentDate = DateTime.Today,
                Amount = 1000m,
                ReceiptRef = "M-1"
            });
        }

        var log = await _db.AuditLogs.OrderByDescending(l => l.Id).FirstAsync(l => l.EntityType == nameof(GameyaPayment));
        Assert.Equal("جوال الكاشير", log.Actor);
    }

    [Fact]
    public async Task LocalSync_RejectsInvalidImageMagicBytes_And_RecordsMobileActorInAuditLog()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaV320Sync_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var initDb = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(initDb);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";

            var badPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes("NOT_AN_IMAGE_PAYLOAD"));
            using var badReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync/invoice-photo");
            badReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            badReq.Content = new StringContent(
                $$"""{"note":"ملف تالف","imageBase64":"{{badPayload}}"}""",
                Encoding.UTF8,
                "application/json");
            var badResp = await http.SendAsync(badReq);
            Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

            using var draftReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync/audit-draft");
            draftReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            draftReq.Content = new StringContent(
                """{"actualFloor":12500,"notes":"جرد اختباري","countedBy":"ميداني 1"}""",
                Encoding.UTF8,
                "application/json");
            var draftResp = await http.SendAsync(draftReq);
            Assert.Equal(HttpStatusCode.OK, draftResp.StatusCode);

            await using var checkDb = await factory.CreateDbContextAsync();
            var auditLog = await checkDb.AuditLogs
                .OrderByDescending(l => l.Id)
                .FirstOrDefaultAsync(l => l.EntityType == nameof(InventoryAudit));
            Assert.NotNull(auditLog);
            Assert.Equal("ميداني 1", auditLog!.Actor);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task LocalSync_CandidateLanIps_ExcludesLinkLocal_And_SetLocalIpUpdatesQrUrl()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaV320Ip_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var initDb = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(initDb);
            }

            var candidates = LocalSyncServerService.DetectCandidateLanIps();
            Assert.NotEmpty(candidates);
            Assert.DoesNotContain(candidates, ip => ip.StartsWith("169.254.", StringComparison.Ordinal));

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            server.SetLocalIpAddress("192.168.8.126");
            Assert.StartsWith("http://192.168.8.126:", server.SyncPageUrl, StringComparison.Ordinal);

            server.SetLocalIpAddress("invalid-ip");
            Assert.Equal("192.168.8.126", server.LocalIpAddress);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }
}
