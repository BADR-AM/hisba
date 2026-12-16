using System.Text;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SkiaSharp;

namespace BuffetManager.Tests;

public class RelationalIntelligenceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly BuffetDbContext _db;
    private readonly AccountingService _service;

    public RelationalIntelligenceTests()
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
    public async Task ClosedCycle_MutationGuard_ThrowsInvalidOperationException()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        cycle.IsClosed = true;
        cycle.EndDate = DateTime.Today;
        await _db.SaveChangesAsync();

        var supplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);

        var exInv = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.SaveInvoiceAsync(new Invoice
            {
                CycleId = cycle.Id,
                SupplierId = supplier.Id,
                SourceType = InvoiceSourceType.Gameya,
                InvoiceDate = DateTime.Today,
                Lines =
                {
                    new InvoiceLine
                    {
                        ItemName = "صنف اختباري",
                        Quantity = 1m,
                        UnitCostPrice = 100m,
                        PricingMode = PricingMode.DirectPrice,
                        UnitsPerPack = 1,
                        UnitSellPrice = 120m
                    }
                }
            }));
        Assert.Contains("مغلقة", exInv.Message);

        var exSettle = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.RecordDailySettlementAsync(cycle.Id, DateTime.Today, 500m));
        Assert.Contains("مغلقة", exSettle.Message);
    }

    [Fact]
    public async Task CatalogPriceHistory_RecordsPriceChanges_AndTriggersMarginErosionAlert()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        var supplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var category = await _db.ItemCategories.FirstAsync();

        var item = new CatalogItem
        {
            Name = "عصير مانجو 24",
            NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("عصير مانجو 24"),
            CategoryId = category.Id,
            PricingMode = PricingMode.UnitBased,
            UnitsPerPack = 24,
            DefaultCostPrice = 200m,
            DefaultUnitSellPrice = 10m,
            DefaultSellPrice = 240m
        };
        _db.CatalogItems.Add(item);
        await _db.SaveChangesAsync();

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today.AddDays(-2),
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryId = category.Id,
                    Quantity = 2m,
                    UnitCostPrice = 200m,
                    PricingMode = PricingMode.UnitBased,
                    UnitsPerPack = 24,
                    UnitSellPrice = 10m
                }
            }
        });

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryId = category.Id,
                    Quantity = 2m,
                    UnitCostPrice = 236m, // +18% jump without raising PackSellPrice (240)
                    PricingMode = PricingMode.UnitBased,
                    UnitsPerPack = 24,
                    UnitSellPrice = 10m
                }
            }
        });

        var histories = await _db.CatalogPriceHistories
            .Where(h => h.CatalogItemId == item.Id)
            .OrderBy(h => h.Id)
            .ToListAsync();

        Assert.Equal(2, histories.Count);
        Assert.Equal(200m, histories[0].CostPrice);
        Assert.Equal(236m, histories[1].CostPrice);

        var alerts = await _service.GetActiveAlertsAsync(cycle.Id);
        Assert.Contains(alerts, a => a.TargetViewKey == "Catalog" && a.Title.Contains("عصير مانجو"));
    }

    [Fact]
    public async Task CatalogItemAlias_SelfLearning_EnablesHighConfidenceMatch()
    {
        var item = new CatalogItem
        {
            Name = "شاي ليبتون فتلة 100",
            NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("شاي ليبتون فتلة 100"),
            PricingMode = PricingMode.UnitBased,
            UnitsPerPack = 100,
            DefaultCostPrice = 180m,
            DefaultUnitSellPrice = 2.5m,
            DefaultSellPrice = 250m
        };
        _db.CatalogItems.Add(item);
        await _db.SaveChangesAsync();

        await _service.LearnCatalogAliasAsync(item.Id, "ليبتون خيط ١٠٠ فتله", "TestLink");
        // Duplicate normalized alias should not create a second row
        await _service.LearnCatalogAliasAsync(item.Id, "ليبتون خيط 100 فتله", "TestLink");

        var aliases = await _db.CatalogItemAliases.Where(a => a.CatalogItemId == item.Id).ToListAsync();
        Assert.Single(aliases);

        var (matched, conf) = GeminiInvoiceScannerService.FindBestCatalogMatchWithConfidence(
            "ليبتون خيط ١٠٠ فتله",
            new[] { item },
            aliases);

        Assert.NotNull(matched);
        Assert.Equal(item.Id, matched!.Id);
        Assert.Equal(MatchConfidence.High, conf);
    }

    [Fact]
    public async Task InventoryAuditLines_AnchorDemandForecastRemainingStock()
    {
        var supplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var category = await _db.ItemCategories.FirstAsync();
        var item = new CatalogItem
        {
            Name = "مياه معدنية كرتونة",
            NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("مياه معدنية كرتونة"),
            CategoryId = category.Id,
            PricingMode = PricingMode.UnitBased,
            UnitsPerPack = 20,
            DefaultCostPrice = 65m,
            DefaultUnitSellPrice = 5m,
            DefaultSellPrice = 100m,
            MinStockQuantity = 10m
        };
        _db.CatalogItems.Add(item);

        // Remove seed active cycle and build 1 closed cycle + 1 active cycle cleanly
        var existingCycles = await _db.TrainingCycles.ToListAsync();
        _db.TrainingCycles.RemoveRange(existingCycles);
        await _db.SaveChangesAsync();

        var closedCycle = new TrainingCycle
        {
            Name = "دورة ماضية",
            StartDate = DateTime.Today.AddDays(-30),
            EndDate = DateTime.Today.AddDays(-1),
            IsClosed = false
        };
        _db.TrainingCycles.Add(closedCycle);
        await _db.SaveChangesAsync();

        // 30 packs across 30 days = 1.0/day average daily consumption
        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = closedCycle.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = closedCycle.StartDate,
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryId = category.Id,
                    Quantity = 30m,
                    UnitCostPrice = 65m,
                    PricingMode = PricingMode.UnitBased,
                    UnitsPerPack = 20,
                    UnitSellPrice = 5m
                }
            }
        });
        closedCycle.IsClosed = true;
        await _db.SaveChangesAsync();

        var activeCycle = new TrainingCycle
        {
            Name = "دورة حالية",
            StartDate = DateTime.Today.AddDays(-3),
            IsClosed = false
        };
        _db.TrainingCycles.Add(activeCycle);
        await _db.SaveChangesAsync();

        // Physical audit yesterday recorded 18 packs remaining; today we bought 4 more packs
        var audit = new InventoryAudit
        {
            CycleId = activeCycle.Id,
            AuditDate = DateTime.Today.AddDays(-1),
            ExpectedFloor = 2000m,
            ActualFloor = 1800m,
            Variance = -200m,
            IsDraft = false,
            Lines =
            {
                new InventoryAuditLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    ActualQty = 18m
                }
            }
        };
        _db.InventoryAudits.Add(audit);
        await _db.SaveChangesAsync();

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = activeCycle.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryId = category.Id,
                    Quantity = 4m,
                    UnitCostPrice = 65m,
                    PricingMode = PricingMode.UnitBased,
                    UnitsPerPack = 20,
                    UnitSellPrice = 5m
                }
            }
        });

        var forecast = new DemandForecastService(_db);
        var suggestions = await forecast.GenerateReorderSuggestionsAsync(targetCycleDays: 30, lookbackClosedCycles: 2);
        var waterSuggestion = Assert.Single(suggestions, s => s.CatalogItemId == item.Id);

        Assert.False(waterSuggestion.HasInsufficientData);
        // 18 (audit yesterday) + 4 (today) - (1 day * avgDaily~1) ~= 21 remaining
        Assert.True(waterSuggestion.EstimatedCurrentRemainingQty >= 20m && waterSuggestion.EstimatedCurrentRemainingQty <= 22m);
        Assert.NotNull(waterSuggestion.DaysOfSupplyRemaining);
        Assert.Equal(10m, waterSuggestion.MinStockQuantity);
    }

    [Fact]
    public async Task FindPotentialDuplicateInvoiceAsync_DetectsAndExcludesSelf()
    {
        var cycle = await _service.GetOrCreateActiveCycleAsync();
        var supplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);

        var saved = await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = new DateTime(2026, 12, 10),
            StatementNumber = "ST-9001",
            ReceiptNumber = "RC-55",
            Lines =
            {
                new InvoiceLine
                {
                    ItemName = "نسكافيه",
                    Quantity = 2m,
                    UnitCostPrice = 500m,
                    PricingMode = PricingMode.DirectPrice,
                    UnitsPerPack = 1,
                    UnitSellPrice = 600m
                }
            }
        });

        var found = await _service.FindPotentialDuplicateInvoiceAsync(
            cycle.Id,
            new DateTime(2026, 12, 10),
            1000m,
            "ST-9001",
            null);

        Assert.NotNull(found);
        Assert.Equal(saved.Id, found!.Id);

        var selfExcluded = await _service.FindPotentialDuplicateInvoiceAsync(
            cycle.Id,
            new DateTime(2026, 12, 10),
            1000m,
            "ST-9001",
            null,
            excludeInvoiceId: saved.Id);

        Assert.Null(selfExcluded);
    }

    [Fact]
    public void SkiaSharp_PrepareImageForAi_ResizesOversizedBitmapAndKeepsPdfUntouched()
    {
        using var bmp = new SKBitmap(2400, 1800);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.DarkSlateBlue);
        }
        using var image = SKImage.FromBitmap(bmp);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var rawPng = encoded.ToArray();

        var (b64, mime, wasCompressed) = GeminiInvoiceScannerService.PrepareImageForAi(rawPng, "image/png");
        Assert.True(wasCompressed);
        Assert.Equal("image/jpeg", mime);

        var outBytes = Convert.FromBase64String(b64);
        using var decoded = SKBitmap.Decode(outBytes);
        Assert.NotNull(decoded);
        Assert.True(Math.Max(decoded!.Width, decoded.Height) <= 1600);

        var fakePdf = Encoding.ASCII.GetBytes("%PDF-1.4 test");
        var (pdfB64, pdfMime, pdfCompressed) = GeminiInvoiceScannerService.PrepareImageForAi(fakePdf, "application/pdf");
        Assert.False(pdfCompressed);
        Assert.Equal("application/pdf", pdfMime);
        Assert.Equal(Convert.ToBase64String(fakePdf), pdfB64);
    }

    [Fact]
    public void ReportExportService_GeneratesPdfWithReadexProAndBrandSvg()
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"hisba_test_{Guid.NewGuid():N}.pdf");
        try
        {
            var report = new GeneralProfitReport
            {
                PeriodLabel = "دورة اختبار",
                CycleName = "دورة ديسمبر",
                GameyaCost = 10000m,
                GameyaSell = 13500m,
                ExternalGoodsCost = 2000m,
                ExternalGoodsSell = 2500m,
                TotalNetCashCollected = 18000m,
                CategoryBreakdown = new List<CategoryProfitRow>
                {
                    new() { CategoryName = "المشروبات", GoodsCost = 4000m, TotalSellValue = 5200m }
                }
            };

            ReportExportService.ExportGeneralProfitPdf(report, "بوفيه حسبة الاختباري", tempPdf);

            Assert.True(File.Exists(tempPdf));
            var bytes = File.ReadAllBytes(tempPdf);
            Assert.True(bytes.Length > 5000);
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        }
        finally
        {
            if (File.Exists(tempPdf))
                File.Delete(tempPdf);
        }
    }

    [Fact]
    public async Task AddV310DataRepairAndIntegrity_RepairsBrokenUpgradedDefaultsAndOrphans()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaV31Repair_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using (var db1 = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(db1);
                var catId = await db1.ItemCategories.Select(c => c.Id).FirstAsync();
                db1.CatalogItems.Add(new CatalogItem
                {
                    Name = "صنف ترقية قديم",
                    NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("صنف ترقية قديم"),
                    CategoryId = catId,
                    PricingMode = PricingMode.DirectPrice,
                    UnitsPerPack = 1,
                    DefaultCostPrice = 50m,
                    DefaultUnitSellPrice = 65m,
                    DefaultSellPrice = 65m,
                    IsActive = false
                });
                await db1.SaveChangesAsync();

                // Simulate pre-v3.1.0 broken upgrade state: all IsActive = 0, zero alert limits, unapplied v3.1.0 migration, orphaned FK
                await db1.Database.ExecuteSqlRawAsync("""
                    PRAGMA foreign_keys = OFF;
                    UPDATE CatalogItems SET IsActive = 0;
                    UPDATE AppSettings SET WasteAlertThresholdPercent = 0, GameyaDebtAlertLimit = 0, CompletedScanImageRetentionDays = 0, HighWasteItemThresholdPercent = 0;
                    INSERT INTO PendingScanJobs (ImageFilePath, SourceTypeHint, Status, CreatedAtUtc, RetryCount, MobileInboxItemId)
                    VALUES ('orphan_test.jpg', 1, 0, '2026-12-01T00:00:00Z', 0, 999999);
                    DELETE FROM __EFMigrationsHistory WHERE MigrationId = '20261216141053_AddV310DataRepairAndIntegrity';
                    PRAGMA foreign_keys = ON;
                    """);
            }

            await using (var db2 = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(db2);

                Assert.True(await db2.CatalogItems.AllAsync(c => c.IsActive));

                var settings = await db2.AppSettings.FirstAsync();
                Assert.Equal(5m, settings.WasteAlertThresholdPercent);
                Assert.Equal(100_000m, settings.GameyaDebtAlertLimit);
                Assert.Equal(30, settings.CompletedScanImageRetentionDays);
                Assert.Equal(10m, settings.HighWasteItemThresholdPercent);

                var job = await db2.PendingScanJobs.FirstAsync(j => j.ImageFilePath == "orphan_test.jpg");
                Assert.Null(job.MobileInboxItemId);
            }
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task DatabaseInitializer_HandlesLegacyPartialSchemaWithoutHistoryTable()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaLegacyInit_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using (var db1 = new BuffetDbContext(opts))
            {
                await db1.GetService<IMigrator>().MigrateAsync("20261208162712_InitialBaseline");
                await db1.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS __EFMigrationsHistory;");
            }

            await using (var db2 = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(db2);

                Assert.Equal(0, await db2.CatalogItemAliases.CountAsync());
                var settings = await db2.AppSettings.FirstAsync();
                Assert.True(settings.GameyaDebtAlertLimit > 0m);
                var applied = await db2.Database.GetAppliedMigrationsAsync();
                Assert.Contains("20261216141053_AddV310DataRepairAndIntegrity", applied);
            }
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task SaveInvoiceAsync_EditIsIdempotentForPriceHistory_AndRejectsClosedCycleSpoofing()
    {
        var cycle1 = await _service.GetOrCreateActiveCycleAsync();
        var supplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var category = await _db.ItemCategories.FirstAsync();

        var item = new CatalogItem
        {
            Name = "نسكافيه جولد",
            NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("نسكافيه جولد"),
            CategoryId = category.Id,
            PricingMode = PricingMode.DirectPrice,
            UnitsPerPack = 1,
            DefaultCostPrice = 100m,
            DefaultUnitSellPrice = 120m,
            DefaultSellPrice = 120m
        };
        _db.CatalogItems.Add(item);
        await _db.SaveChangesAsync();

        var saved = await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = cycle1.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryId = category.Id,
                    Quantity = 2m,
                    UnitCostPrice = 100m,
                    PricingMode = PricingMode.DirectPrice,
                    UnitsPerPack = 1,
                    UnitSellPrice = 120m
                }
            }
        });

        // Edit the same invoice with a revised price -> old price history for this invoice is replaced cleanly
        await _service.SaveInvoiceAsync(new Invoice
        {
            Id = saved.Id,
            CycleId = cycle1.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = DateTime.Today,
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryId = category.Id,
                    Quantity = 2m,
                    UnitCostPrice = 105m,
                    PricingMode = PricingMode.DirectPrice,
                    UnitsPerPack = 1,
                    UnitSellPrice = 130m
                }
            }
        });

        var priceRows = await _db.CatalogPriceHistories.Where(h => h.InvoiceId == saved.Id).ToListAsync();
        Assert.Single(priceRows);
        Assert.Equal(105m, priceRows[0].CostPrice);

        // Close cycle1 and open cycle2, then attempt spoofing CycleId = cycle2.Id on existing closed invoice
        await _service.CloseCycleWithAuditAsync(cycle1.Id, 200m, "دورة ثانية جديدة");
        var cycle2 = await _service.GetOrCreateActiveCycleAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.SaveInvoiceAsync(new Invoice
            {
                Id = saved.Id,
                CycleId = cycle2.Id,
                SupplierId = supplier.Id,
                SourceType = InvoiceSourceType.Gameya,
                InvoiceDate = DateTime.Today,
                Lines =
                {
                    new InvoiceLine
                    {
                        CatalogItemId = item.Id,
                        ItemName = item.Name,
                        CategoryId = category.Id,
                        Quantity = 2m,
                        UnitCostPrice = 110m,
                        PricingMode = PricingMode.DirectPrice,
                        UnitsPerPack = 1,
                        UnitSellPrice = 135m
                    }
                }
            }));
        Assert.Contains("مغلقة", ex.Message);
    }

    [Fact]
    public async Task DemandForecastService_UsesItemActiveCycleDays_AndExactTokenWasteMatch()
    {
        var supplier = await _db.Suppliers.FirstAsync(s => s.IsGameya);
        var category = await _db.ItemCategories.FirstAsync();
        var item = new CatalogItem
        {
            Name = "شاي",
            NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("شاي"),
            CategoryId = category.Id,
            PricingMode = PricingMode.DirectPrice,
            UnitsPerPack = 1,
            DefaultCostPrice = 50m,
            DefaultUnitSellPrice = 60m,
            DefaultSellPrice = 60m
        };
        _db.CatalogItems.Add(item);

        var oldCycles = await _db.TrainingCycles.ToListAsync();
        _db.TrainingCycles.RemoveRange(oldCycles);
        await _db.SaveChangesAsync();

        // Cycle 1: 20 days, item did NOT participate
        var c1 = new TrainingCycle
        {
            Name = "دورة قديمة",
            StartDate = DateTime.Today.AddDays(-40),
            EndDate = DateTime.Today.AddDays(-21),
            IsClosed = true
        };
        // Cycle 2: 10 days, item sold 20 packs => 2.0/day (NOT 20/30 = 0.667)
        var c2 = new TrainingCycle
        {
            Name = "دورة سابقة",
            StartDate = DateTime.Today.AddDays(-19),
            EndDate = DateTime.Today.AddDays(-10),
            IsClosed = false
        };
        _db.TrainingCycles.AddRange(c1, c2);
        await _db.SaveChangesAsync();

        await _service.SaveInvoiceAsync(new Invoice
        {
            CycleId = c2.Id,
            SupplierId = supplier.Id,
            SourceType = InvoiceSourceType.Gameya,
            InvoiceDate = c2.StartDate,
            Lines =
            {
                new InvoiceLine
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryId = category.Id,
                    Quantity = 20m,
                    UnitCostPrice = 50m,
                    PricingMode = PricingMode.DirectPrice,
                    UnitsPerPack = 1,
                    UnitSellPrice = 60m
                }
            }
        });

        // Substring trap: "شايين" must NOT match token "شاي"
        await _service.RecordReturnAsync(new ReturnRecord
        {
            CycleId = c2.Id,
            ReturnDate = c2.StartDate.AddDays(1),
            SourceType = ReturnSourceType.WasteOrDamage,
            Description = "هالك شايين خاص",
            TotalCostReturned = 100m,
            TotalSellReturned = 120m
        });

        c2.IsClosed = true;
        await _db.SaveChangesAsync();

        var active = new TrainingCycle
        {
            Name = "دورة حالية",
            StartDate = DateTime.Today.AddDays(-2),
            IsClosed = false
        };
        _db.TrainingCycles.Add(active);
        await _db.SaveChangesAsync();

        var forecast = new DemandForecastService(_db);
        var suggestions = await forecast.GenerateReorderSuggestionsAsync(targetCycleDays: 10, lookbackClosedCycles: 3);
        var tea = Assert.Single(suggestions, s => s.CatalogItemId == item.Id);

        Assert.Equal(2.0m, tea.AverageDailyConsumption);
        Assert.Equal(0m, tea.WastePercent);
    }

    [Fact]
    public void SkiaSharp_PrepareImageForAi_AppliesExifOrientationRotation()
    {
        using var bmp = new SKBitmap(200, 100);
        using (var canvas = new SKCanvas(bmp))
            canvas.Clear(SKColors.Teal);
        using var image = SKImage.FromBitmap(bmp);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        var rawJpeg = encoded.ToArray();

        // Inject minimal APP1 EXIF segment with Orientation = 6 (RightTop => rotate 90° CW => 100x200) right after SOI (FF D8)
        byte[] exifApp1 =
        {
            0xFF, 0xE1, 0x00, 0x1E,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
            (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x01, 0x00,
            0x12, 0x01, // Orientation tag (0x0112)
            0x03, 0x00, // SHORT
            0x01, 0x00, 0x00, 0x00, // count = 1
            0x06, 0x00, 0x00, 0x00  // value = 6 (Rotate 90 CW)
        };
        var jpegWithExif = new byte[rawJpeg.Length + exifApp1.Length];
        Buffer.BlockCopy(rawJpeg, 0, jpegWithExif, 0, 2);
        Buffer.BlockCopy(exifApp1, 0, jpegWithExif, 2, exifApp1.Length);
        Buffer.BlockCopy(rawJpeg, 2, jpegWithExif, 2 + exifApp1.Length, rawJpeg.Length - 2);

        var (b64, mime, wasCompressed) = GeminiInvoiceScannerService.PrepareImageForAi(jpegWithExif, "image/jpeg");
        Assert.True(wasCompressed);
        Assert.Equal("image/jpeg", mime);

        using var decoded = SKBitmap.Decode(Convert.FromBase64String(b64));
        Assert.NotNull(decoded);
        Assert.Equal(100, decoded!.Width);
        Assert.Equal(200, decoded.Height);
    }
}
