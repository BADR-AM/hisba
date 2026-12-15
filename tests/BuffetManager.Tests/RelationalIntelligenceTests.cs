using System.Text;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
        var activeCycle = new TrainingCycle
        {
            Name = "دورة حالية",
            StartDate = DateTime.Today.AddDays(-3),
            IsClosed = false
        };
        _db.TrainingCycles.AddRange(closedCycle, activeCycle);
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
}
