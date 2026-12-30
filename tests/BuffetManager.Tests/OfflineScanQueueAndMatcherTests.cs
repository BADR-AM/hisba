using System.Net;
using System.Text;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class OfflineScanQueueAndMatcherTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly BuffetDbContext _db;

    public OfflineScanQueueAndMatcherTests()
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

        using var legacyConn = new SqliteConnection("DataSource=:memory:");
        legacyConn.Open();
        var legacyOpts = new DbContextOptionsBuilder<BuffetDbContext>().UseSqlite(legacyConn).Options;
        await using (var initDb = new BuffetDbContext(legacyOpts))
        {
            await initDb.Database.EnsureCreatedAsync();
            await initDb.Database.ExecuteSqlRawAsync("ALTER TABLE AppSettings DROP COLUMN GeminiModel;");
            await initDb.Database.ExecuteSqlRawAsync("ALTER TABLE AppSettings DROP COLUMN GeminiApiKey;");
            await initDb.Database.ExecuteSqlRawAsync("INSERT INTO AppSettings (Id, BuffetTitle, IsDarkTheme, AutoBackupEnabled, BackupRetentionCount, IsOnboardingCompleted, WasteAlertThresholdPercent, GameyaDebtAlertLimit, CompletedScanImageRetentionDays, HighWasteItemThresholdPercent) VALUES (1, 'بوفيه قديم', 1, 1, 14, 1, '5.0', '100000.0', 30, '10.0');");
        }
        await using var legacyDb = new BuffetDbContext(legacyOpts);
        await DatabaseInitializer.EnsureInitializedAsync(legacyDb);
        var upgraded = await legacyDb.AppSettings.FirstAsync();
        Assert.Equal("بوفيه قديم", upgraded.BuffetTitle);
        Assert.Equal(GeminiInvoiceScannerService.DefaultModel, upgraded.GeminiModel);
    }

    [Fact]
    public async Task ArabicFuzzyMatcher_ReturnsExpectedConfidenceLevels()
    {
        var catalog = await _db.CatalogItems.ToListAsync();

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
    }

    [Fact]
    public async Task OfflineScanQueue_EnqueuesOffline_HandlesMissingKey_AndCleansOldCompletedJobs()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaQueueTest_{Guid.NewGuid():N}.db");
        var imgTemp = Path.Combine(Path.GetTempPath(), $"HisbaImg_{Guid.NewGuid():N}.jpg");
        var staleImg = Path.Combine(Path.GetTempPath(), $"HisbaStale_{Guid.NewGuid():N}.jpg");
        using (var bmp = new SkiaSharp.SKBitmap(4, 4, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
        using (var img = SkiaSharp.SKImage.FromBitmap(bmp))
        using (var encoded = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80))
        {
            File.WriteAllBytes(imgTemp, encoded.ToArray());
        }
        File.WriteAllBytes(staleImg, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });

        string? queuedCopyPath = null;
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);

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

            var processed = await queue.ProcessSingleJobAsync(job.Id);
            Assert.NotNull(processed);
            Assert.Equal(PendingScanStatus.Failed, processed.Status);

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
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
            if (File.Exists(imgTemp)) File.Delete(imgTemp);
            if (File.Exists(staleImg)) File.Delete(staleImg);
            if (!string.IsNullOrWhiteSpace(queuedCopyPath) && File.Exists(queuedCopyPath)) File.Delete(queuedCopyPath);
        }
    }

    [Fact]
    public void GeminiModelNormalization_DiscoveryParsing_AndErrorExtraction_WorkCorrectly()
    {
        Assert.Equal(GeminiInvoiceScannerService.DefaultModel, GeminiInvoiceScannerService.NormalizeModelName(null));
        Assert.Equal("gemini-3.8-flash", GeminiInvoiceScannerService.NormalizeModelName("  models/gemini-3.8-flash "));

        Assert.True(GeminiInvoiceScannerService.IsRetiredModel("gemini-2.0-flash"));
        Assert.True(GeminiInvoiceScannerService.IsRetiredModel("gemini-2.5-flash"));
        Assert.False(GeminiInvoiceScannerService.IsRetiredModel("gemini-3.8-flash"));

        Assert.Equal(GeminiInvoiceScannerService.DefaultModel, GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel("gemini-2.0-flash"));
        Assert.Equal("gemini-4-hydrogen", GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel("models/gemini-4-hydrogen"));

        const string modelsJson = """
        {
          "models": [
            { "name": "models/gemini-2.0-flash", "supportedGenerationMethods": ["generateContent"] },
            { "name": "models/gemini-embedding-001", "supportedGenerationMethods": ["embedContent"] },
            { "name": "models/gemini-3.5-flash-lite", "supportedGenerationMethods": ["generateContent"] },
            { "name": "models/gemini-4-hydrogen", "supportedGenerationMethods": ["generateContent", "countTokens"] },
            { "name": "models/gemini-3.8-flash", "supportedGenerationMethods": ["generateContent"] },
            { "name": "models/gemma-3-4b-it", "supportedGenerationMethods": ["generateContent"] }
          ]
        }
        """;

        var discovered = GeminiInvoiceScannerService.ParseAvailableModelsJson(modelsJson);
        Assert.Equal(new[] { "gemini-3.8-flash", "gemini-4-hydrogen", "gemini-3.5-flash-lite" }, discovered);

        const string errorJson = """
        {
          "error": {
            "code": 404,
            "message": "models/gemini-2.5-flash is not found for API version v1beta.",
            "status": "NOT_FOUND"
          }
        }
        """;
        Assert.Equal("models/gemini-2.5-flash is not found for API version v1beta.", GeminiInvoiceScannerService.ExtractApiErrorMessage(errorJson));

        Assert.True(GeminiInvoiceScannerService.ShouldFallbackOnStatus(System.Net.HttpStatusCode.ServiceUnavailable));
        Assert.True(GeminiInvoiceScannerService.ShouldFallbackOnStatus(System.Net.HttpStatusCode.TooManyRequests));
        Assert.True(GeminiInvoiceScannerService.ShouldFallbackOnStatus(System.Net.HttpStatusCode.NotFound));
        Assert.False(GeminiInvoiceScannerService.ShouldFallbackOnStatus(System.Net.HttpStatusCode.Unauthorized));
    }

    private sealed class StubGeminiHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _responses = new();
        public int CallCount { get; private set; }

        public void Enqueue(HttpStatusCode status, string body) => _responses.Enqueue((status, body));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var (status, body) = _responses.Count > 0
                ? _responses.Dequeue()
                : (HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"stub exhausted\"}}");
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task OfflineScanQueue_RecoversStaleProcessingJobs_AndHandlesMissingDeletedJobSafely()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaConcTest_{Guid.NewGuid():N}.db");
        var imgTemp = Path.Combine(Path.GetTempPath(), $"HisbaConcImg_{Guid.NewGuid():N}.jpg");
        using (var bmp = new SkiaSharp.SKBitmap(4, 4, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
        using (var img = SkiaSharp.SKImage.FromBitmap(bmp))
        using (var encoded = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80))
        {
            File.WriteAllBytes(imgTemp, encoded.ToArray());
        }

        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);

            await using (var initDb = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(initDb);
                var settings = await initDb.AppSettings.FirstAsync();
                settings.GeminiApiKey = SecretProtectionService.Protect("TEST_OFFLINE_KEY");
                initDb.PendingScanJobs.Add(new PendingScanJob
                {
                    ImageFilePath = imgTemp,
                    Status = PendingScanStatus.Processing,
                    CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5)
                });
                await initDb.SaveChangesAsync();
            }

            var stubHandler = new StubGeminiHandler();
            // Retryable 503 then 429 then permanent 401 -> scanner fails cleanly without live internet call
            stubHandler.Enqueue(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"overloaded\"}}");
            stubHandler.Enqueue(HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"rate limited\"}}");
            stubHandler.Enqueue(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key\"}}");

            using var fakeHttp = new HttpClient(stubHandler);
            using var queue = new OfflineScanQueueService(factory, new GeminiInvoiceScannerService(fakeHttp));

            // Processing a non-existent/deleted job ID must return null without DbUpdateConcurrencyException
            var missing = await queue.ProcessSingleJobAsync(999999);
            Assert.Null(missing);

            await queue.DeleteJobAsync(999999);
            await queue.MarkJobCompletedAsync(999999);

            // Stale Processing job must be recovered and fail on HTTP 401 without network calls
            await queue.ProcessPendingJobsAsync();
            Assert.True(stubHandler.CallCount >= 1);
            await using (var verifyDb = await factory.CreateDbContextAsync())
            {
                var recovered = await verifyDb.PendingScanJobs.FirstAsync();
                Assert.Equal(PendingScanStatus.Failed, recovered.Status);
            }

            // Now enqueue valid 200 Gemini JSON response and verify job transitions to NeedsReview
            stubHandler.Enqueue(HttpStatusCode.OK, """
            {
              "candidates": [
                {
                  "content": {
                    "parts": [
                      { "text": "{\"statementNumber\":\"ST-99\",\"lines\":[{\"itemName\":\"شاي العروسة\",\"quantity\":2,\"unitCostPrice\":68,\"totalCost\":136}]}" }
                    ]
                  }
                }
              ]
            }
            """);
            var job2 = await queue.EnqueueAsync(imgTemp, InvoiceSourceType.Gameya, "اختبار 200");
            var processed2 = await queue.ProcessSingleJobAsync(job2.Id);
            Assert.NotNull(processed2);
            Assert.Equal(PendingScanStatus.NeedsReview, processed2!.Status);
            Assert.Contains("ST-99", processed2.RawJsonResult);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
            if (File.Exists(imgTemp)) File.Delete(imgTemp);
        }
    }

    [Fact]
    public async Task ImportCatalogItemsAsync_AddsNew_DeduplicatesArabic_AndRespectsUpdateFlag()
    {
        var acct = new AccountingService(_db);
        var teaCat = await _db.ItemCategories.FirstAsync(c => c.Name.Contains("الشاي"));

        var batch1 = new[]
        {
            // Existing item in seeded DB (with slightly different Arabic spelling: ه / ي) -> should skip when updateExistingPrices=false
            new CatalogImportLineInput("شاى العروسه 100 فتله", PricingMode.UnitBased, 100, 72m, 5m, teaCat.Id),
            // Brand new item -> should be added
            new CatalogImportLineInput("بسكويت شوكولاتة جديد", PricingMode.UnitBased, 12, 48m, 5m, teaCat.Id),
            // Duplicate new item within the same batch -> should NOT duplicate
            new CatalogImportLineInput("بسكويت شوكولاته جديد", PricingMode.UnitBased, 12, 48m, 5m, teaCat.Id),
            // New consumable item -> SellPrice forced to 0
            new CatalogImportLineInput("مناديل سفرة أبيض", PricingMode.ConsumableZero, 1, 25m, 10m, teaCat.Id)
        };

        var res1 = await acct.ImportCatalogItemsAsync(batch1, teaCat.Id, updateExistingPrices: false);
        Assert.Equal(2, res1.AddedCount);
        Assert.Equal(0, res1.UpdatedCount);
        Assert.Equal(2, res1.SkippedCount);

        var addedBiscuit = await _db.CatalogItems.FirstOrDefaultAsync(c => c.Name == "بسكويت شوكولاتة جديد");
        Assert.NotNull(addedBiscuit);
        Assert.Equal(60m, addedBiscuit.DefaultSellPrice);
        Assert.Equal(48m, addedBiscuit.DefaultCostPrice);

        var addedTissue = await _db.CatalogItems.FirstOrDefaultAsync(c => c.Name == "مناديل سفرة أبيض");
        Assert.NotNull(addedTissue);
        Assert.Equal(0m, addedTissue.DefaultSellPrice);

        // Now run with updateExistingPrices=true on the same Arabic variant -> updates price instead of skipping/duplicating
        var res2 = await acct.ImportCatalogItemsAsync(
            new[] { new CatalogImportLineInput("بسكويت شوكولاته جديد", PricingMode.UnitBased, 12, 52m, 6m, teaCat.Id) },
            teaCat.Id,
            updateExistingPrices: true);

        Assert.Equal(0, res2.AddedCount);
        Assert.Equal(1, res2.UpdatedCount);
        var updatedBiscuit = await _db.CatalogItems.FindAsync(addedBiscuit.Id);
        Assert.Equal(72m, updatedBiscuit!.DefaultSellPrice);
        Assert.Equal(52m, updatedBiscuit.DefaultCostPrice);
    }

    [Fact]
    public async Task OfflineScanQueue_ResetFailedRetries_RecoversPermanentAuthFailuresWithExistingFiles()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaResetRetry_{Guid.NewGuid():N}.db");
        var imgTemp = Path.Combine(Path.GetTempPath(), $"HisbaRetryImg_{Guid.NewGuid():N}.jpg");
        File.WriteAllBytes(imgTemp, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });

        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);

            await using (var initDb = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(initDb);
                initDb.PendingScanJobs.Add(new PendingScanJob
                {
                    ImageFilePath = imgTemp,
                    Status = PendingScanStatus.Failed,
                    RetryCount = 15,
                    ErrorMessage = "401 Unauthorized"
                });
                await initDb.SaveChangesAsync();
            }

            using var queue = new OfflineScanQueueService(factory, new GeminiInvoiceScannerService());
            int recovered = await queue.ResetFailedRetriesAsync(includePermanentFailures: true);
            Assert.Equal(1, recovered);

            await using var verifyDb = await factory.CreateDbContextAsync();
            var job = await verifyDb.PendingScanJobs.FirstAsync();
            Assert.Equal(PendingScanStatus.Queued, job.Status);
            Assert.Equal(0, job.RetryCount);
            Assert.Null(job.ErrorMessage);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
            if (File.Exists(imgTemp)) File.Delete(imgTemp);
        }
    }
}
