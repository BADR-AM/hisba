using System.Net;
using System.Text;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class FieldResilienceV430Tests
{
    private sealed class StubGeminiHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public StubGeminiHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_handler(request));
    }

    [Fact]
    public async Task CreateBackupDetailed_WhenSecondaryFails_ReportsErrorInsteadOfSilentSuccess()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaV430SecFail_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var dbFile = Path.Combine(tempDir, "buffet_manager.db");
        var primaryDir = Path.Combine(tempDir, "Primary");
        // Point secondary folder to an existing regular file so Directory.CreateDirectory fails deterministically
        var blockingFile = Path.Combine(tempDir, "not_a_directory.txt");
        await File.WriteAllTextAsync(blockingFile, "lock");

        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using (var db = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            var res = BackupService.CreateBackupDetailed(dbFile, primaryDir, blockingFile, retentionCount: 5);
            Assert.True(File.Exists(res.PrimaryBackupPath));
            Assert.True(res.SecondaryAttempted);
            Assert.False(res.SecondarySucceeded);
            Assert.False(string.IsNullOrWhiteSpace(res.SecondaryErrorMessage));
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task FullPortableArchive_RoundTripsDbAndAttachments_AndFlagsUndecryptableDpapiKey()
    {
        var srcDir = Path.Combine(Path.GetTempPath(), $"HisbaArchiveSrc_{Guid.NewGuid():N}");
        var dstDir = Path.Combine(Path.GetTempPath(), $"HisbaArchiveDst_{Guid.NewGuid():N}");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(dstDir);

        var srcDb = Path.Combine(srcDir, "buffet_manager.db");
        var srcAttach = Path.Combine(srcDir, "Attachments");
        var dstDb = Path.Combine(dstDir, "buffet_manager.db");
        var dstAttach = Path.Combine(dstDir, "Attachments");
        var zipPath = Path.Combine(srcDir, "full_backup.zip");
        Directory.CreateDirectory(srcAttach);

        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(srcDb);
            await using (var db = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var settings = await db.AppSettings.FirstAsync();
                settings.BuffetTitle = "بوفيه الاختبار المحمول";
                // Simulate encrypted key created on another Windows user/machine
                settings.GeminiApiKey = "dpapi:v1:invalid_cross_machine_cipher_blob==";
                db.TrainingCycles.Add(new TrainingCycle
                {
                    Name = "دورة أرشيف",
                    OpeningFloor = 2500m,
                    IsClosed = true,
                    EndDate = DateTime.Today.AddDays(-5)
                });
                await db.SaveChangesAsync();
            }

            var sampleAttachment = Path.Combine(srcAttach, "inv_sample_01.jpg");
            await File.WriteAllBytesAsync(sampleAttachment, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 });

            await BackupService.CreateFullPortableArchiveAsync(srcDb, srcAttach, zipPath);
            Assert.True(File.Exists(zipPath));

            var restoreRes = await BackupService.RestoreFullArchiveOrDbAsync(zipPath, dstDb, dstAttach);
            Assert.Equal(1, restoreRes.RestoredAttachmentCount);
            Assert.True(restoreRes.NeedsApiKeyReentry);
            Assert.True(File.Exists(Path.Combine(dstAttach, "inv_sample_01.jpg")));

            var dstOpts = SqliteTestCleanup.CreateFileOptions(dstDb);
            await using (var restoredDb = new BuffetDbContext(dstOpts))
            {
                var settings = await restoredDb.AppSettings.FirstAsync();
                Assert.Equal("بوفيه الاختبار المحمول", settings.BuffetTitle);
                Assert.Null(settings.GeminiApiKey);
                Assert.True(await restoredDb.TrainingCycles.AnyAsync(c => c.Name == "دورة أرشيف"));
            }
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(srcDb);
            SqliteTestCleanup.DeleteSqliteDatabase(dstDb);
            if (Directory.Exists(srcDir)) Directory.Delete(srcDir, true);
            if (Directory.Exists(dstDir)) Directory.Delete(dstDir, true);
        }
    }

    [Fact]
    public async Task PruneOrphanedAndAgedAttachments_PreservesActiveRefs_DeletesOrphans_AndArchivesClosed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaPrune_{Guid.NewGuid():N}");
        var attachDir = Path.Combine(tempDir, "Attachments");
        Directory.CreateDirectory(attachDir);
        var dbFile = Path.Combine(tempDir, "buffet.db");
        var archiveZip = Path.Combine(tempDir, "aged_archive.zip");

        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var activeFile = Path.Combine(attachDir, "active.jpg");
            var inboxFile = Path.Combine(attachDir, "inbox.jpg");
            var orphanOldFile = Path.Combine(attachDir, "orphan_old.jpg");
            var agedClosedFile = Path.Combine(attachDir, "closed_old.jpg");

            foreach (var f in new[] { activeFile, inboxFile, orphanOldFile, agedClosedFile })
                await File.WriteAllBytesAsync(f, new byte[1024]);

            File.SetLastWriteTimeUtc(orphanOldFile, DateTime.UtcNow.AddDays(-20));

            await using (var db = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var supplier = new Supplier { Name = "مورد اختبار", IsGameya = true };
                db.Suppliers.Add(supplier);

                var closedCycle = new TrainingCycle
                {
                    Name = "دورة قديمة جداً",
                    StartDate = DateTime.Today.AddDays(-250),
                    EndDate = DateTime.Today.AddDays(-220),
                    IsClosed = true
                };
                var activeCycle = await db.TrainingCycles.FirstAsync(c => !c.IsClosed);
                db.TrainingCycles.Add(closedCycle);
                await db.SaveChangesAsync();

                db.Invoices.AddRange(
                    new Invoice { CycleId = activeCycle.Id, SupplierId = supplier.Id, ImagePath = activeFile, InvoiceDate = DateTime.Today },
                    new Invoice { CycleId = closedCycle.Id, SupplierId = supplier.Id, ImagePath = agedClosedFile, InvoiceDate = DateTime.Today.AddDays(-230) });
                db.MobileInboxItems.Add(new MobileInboxItem { ImagePath = inboxFile, IsProcessed = false });
                await db.SaveChangesAsync();

                var result = await BackupService.PruneOrphanedAndAgedAttachmentsAsync(
                    db,
                    attachDir,
                    orphanMinAgeDays: 7,
                    agedClosedCycleDays: 180,
                    archiveZipBeforeDeletePath: archiveZip);

                Assert.Equal(1, result.OrphansDeleted);
                Assert.Equal(1, result.AgedArchivedDeleted);
                Assert.True(File.Exists(activeFile));
                Assert.True(File.Exists(inboxFile));
                Assert.False(File.Exists(orphanOldFile));
                Assert.False(File.Exists(agedClosedFile));
                Assert.True(File.Exists(archiveZip));
            }
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task ExecutiveAlerts_SurfacesSecondaryBackupFailure_AndStaleBackup()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaAlerts_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var activeCycle = await db.TrainingCycles.FirstAsync(c => !c.IsClosed);
            var settings = await db.AppSettings.FirstAsync();
            settings.SecondaryBackupFolderPath = @"E:\USB_Drive\Hisba";
            settings.LastSecondaryBackupOk = false;
            settings.LastSecondaryBackupError = "Device not ready";
            settings.AutoBackupEnabled = true;
            settings.LastBackupAt = DateTime.Now.AddDays(-10);
            await db.SaveChangesAsync();

            var alerts = await new ExecutiveAlertService(db).GetActiveAlertsAsync(activeCycle.Id);
            Assert.Contains(alerts, a => a.Title.Contains("النسخ الاحتياطي الثانوي", StringComparison.Ordinal));
            Assert.Contains(alerts, a => a.Title.Contains("7 أيام", StringComparison.Ordinal));
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task AuditLogService_QueryPagedAsync_FindsOldEntriesAcrossFullTableViaSqlLike()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaAuditPage_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var svc = new AuditLogService(db);
            await svc.RecordAsync(AuditActionType.Create, nameof(Invoice), 1, null, "عملية تاريخية قديمة: كلمة_بحث_نادرة");
            for (int i = 0; i < 65; i++)
            {
                await svc.RecordAsync(AuditActionType.Update, nameof(Invoice), i + 2, null, $"عملية أحدث رقم {i}");
            }

            var paged = await svc.QueryPagedAsync(new AuditLogFilterDto
            {
                SearchText = "كلمة_بحث_نادرة",
                PageIndex = 0,
                PageSize = 10
            });

            Assert.Equal(1, paged.TotalCount);
            Assert.Single(paged.Items);
            Assert.Contains("كلمة_بحث_نادرة", paged.Items[0].Summary);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task GeminiScanner_SwitchesFromRetiredModel_On404_AndReportsEffectiveModel()
    {
        var tempImg = Path.Combine(Path.GetTempPath(), $"HisbaMockScan_{Guid.NewGuid():N}.jpg");
        using (var bmp = new SkiaSharp.SKBitmap(8, 8))
        {
            bmp.Erase(SkiaSharp.SKColors.White);
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var encoded = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            await File.WriteAllBytesAsync(tempImg, encoded.ToArray());
        }

        try
        {
            var handler = new StubGeminiHandler(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (req.Method == HttpMethod.Get && uri.Contains("/v1beta/models", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"models":[{"name":"models/gemini-4-hydrogen","supportedGenerationMethods":["generateContent"]}]}""", Encoding.UTF8, "application/json")
                    };
                }

                if (uri.Contains("gemini-3.8-flash:generateContent", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent("""{"error":{"message":"Model retired"}}""", Encoding.UTF8, "application/json")
                    };
                }

                if (uri.Contains("gemini-4-hydrogen:generateContent", StringComparison.Ordinal))
                {
                    var okBody = """{"candidates":[{"content":{"parts":[{"text":"{\"lines\":[{\"itemName\":\"شاي\",\"quantity\":1,\"unitCostPrice\":10,\"totalCost\":10}]}"}]}}]}""";
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(okBody, Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            });

            using var http = new HttpClient(handler);
            var scanner = new GeminiInvoiceScannerService(http);

            var exec = await scanner.ScanInvoiceToRawJsonWithModelInfoAsync(
                tempImg,
                "AIzaFakeTestKey123",
                Array.Empty<CatalogItem>(),
                "gemini-3.8-flash");

            Assert.True(exec.SwitchedFromRetiredModel);
            Assert.Equal("gemini-4-hydrogen", exec.EffectiveModel);
            Assert.Contains("شاي", exec.RawJson);
        }
        finally
        {
            if (File.Exists(tempImg)) File.Delete(tempImg);
        }
    }

    [Fact]
    public async Task CoreLedgerService_LearnCatalogAlias_IgnoresTrivialAndPureNumericStrings()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaAliasGuard_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var cat = new ItemCategory { Name = "مشروبات" };
            db.ItemCategories.Add(cat);
            await db.SaveChangesAsync();

            var item = new CatalogItem
            {
                Name = "نسكافيه كلاسيك",
                NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("نسكافيه كلاسيك"),
                CategoryId = cat.Id
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();

            var ledger = new CoreLedgerService(db);
            await ledger.LearnCatalogAliasAsync(item.Id, "أ", "ManualLink");
            await ledger.LearnCatalogAliasAsync(item.Id, "1234567890", "ManualLink");
            await ledger.LearnCatalogAliasAsync(item.Id, "نسكافيه جولد", "ManualLink");

            var aliases = await db.CatalogItemAliases.Where(a => a.CatalogItemId == item.Id).ToListAsync();
            Assert.Single(aliases);
            Assert.Equal("نسكافيه جولد", aliases[0].AliasName);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task LocalSyncServerService_RefreshLanIpIfChanged_RecoversFromStaleIp()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaLanRefresh_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            server.SetLocalIpAddress("192.0.2.99"); // TEST-NET-1 stale IP not present on local NICs

            bool statusFired = false;
            server.StatusChanged += () => statusFired = true;

            bool refreshed = server.RefreshLanIpIfChanged();
            Assert.True(refreshed);
            Assert.True(statusFired);
            Assert.NotEqual("192.0.2.99", server.LocalIpAddress);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task LocalSyncServer_ApiCatalog_ReturnsMoreThan100Items_UpTo500()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaCatalogLimit_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var cat = new ItemCategory { Name = "تصنيف عام" };
                db.ItemCategories.Add(cat);
                await db.SaveChangesAsync();

                for (int i = 1; i <= 140; i++)
                {
                    db.CatalogItems.Add(new CatalogItem
                    {
                        Name = $"صنف اختبار {i:000}",
                        NormalizedName = GeminiInvoiceScannerService.NormalizeArabic($"صنف اختبار {i:000}"),
                        CategoryId = cat.Id,
                        IsActive = true
                    });
                }
                await db.SaveChangesAsync();
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            using var http = new HttpClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{server.BoundPort}/api/catalog");
            req.Headers.Add("X-Hisba-Token", server.SessionToken);
            var resp = await http.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Assert.True(doc.RootElement.GetArrayLength() >= 140);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }
}
