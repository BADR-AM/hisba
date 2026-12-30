using BuffetManager.Core.Data;
using BuffetManager.Core.Intelligence;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BuffetManager.Tests;

public class CycleIntelligenceTests
{
    [Fact]
    public async Task CycleIntelligence_ColdStart_Cycle1_HandlesGracefully()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_intel_cs_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var intel = new CycleIntelligenceService(db);
            var snap = await intel.AnalyzeActiveCycleAsync(DateTime.Today);

            Assert.True(snap.Rhythm.IsColdStart);
            Assert.True(snap.Projection.IsColdStartLearning);
            Assert.InRange(snap.DecisionBriefs.Count, 1, 3);
            Assert.Equal(10, snap.Rhythm.LifecycleCurve.Count);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task CycleIntelligence_DetectsPriceCreep_CashAnomaly_Wastage_SafeLanding_AndWhatIf()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_intel_full_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var today = new DateTime(2026, 12, 16);
            // أغلق الدورة التلقائية التي تم إنشاؤها افتراضياً واجعل التاريخ منظماً لدورتين مغلقتين + دورة نشطة باليوم 23
            var seedActive = await db.TrainingCycles.FirstAsync(c => !c.IsClosed);
            seedActive.Name = "دورة مغلقة 1";
            seedActive.StartDate = today.AddDays(-75);
            seedActive.EndDate = today.AddDays(-46);
            seedActive.IsClosed = true;

            var c2 = new TrainingCycle
            {
                Name = "دورة مغلقة 2",
                StartDate = today.AddDays(-45),
                EndDate = today.AddDays(-23),
                IsClosed = true
            };
            var active = new TrainingCycle
            {
                Name = "دورة نشطة حالية",
                StartDate = today.AddDays(-22), // 23 يوم تشغيل من أصل ~26 -> وضع الهبوط الآمن
                IsClosed = false,
                OpeningFloor = 20_000m,
                OpeningGameyaDebt = 12_000m
            };
            db.TrainingCycles.AddRange(c2, active);
            await db.SaveChangesAsync();

            var supplier = await db.Suppliers.FirstAsync();
            var cat = await db.ItemCategories.FirstAsync();

            var colaItem = new CatalogItem
            {
                Name = "كانز كولا تجربة ذكاء",
                NormalizedName = "كانز كولا تجربة ذكاء",
                PricingMode = PricingMode.UnitBased,
                UnitsPerPack = 24,
                DefaultCostPrice = 112m,
                DefaultUnitSellPrice = 5m,
                DefaultSellPrice = 120m,
                CategoryId = cat.Id,
                IsActive = true
            };
            var pastryItem = new CatalogItem
            {
                Name = "شوكولاتة سريعة التلف",
                NormalizedName = "شوكولاتة سريعة التلف",
                PricingMode = PricingMode.UnitBased,
                UnitsPerPack = 10,
                DefaultCostPrice = 80m,
                DefaultUnitSellPrice = 10m,
                DefaultSellPrice = 100m,
                CategoryId = cat.Id,
                IsActive = true
            };
            db.CatalogItems.AddRange(colaItem, pastryItem);
            await db.SaveChangesAsync();

            // 1. زحف سعري صامت على كانز كولا (100 -> 104 -> 108 -> 112 والبيع ما زال 120 = هامش 6.7%)
            db.CatalogPriceHistories.AddRange(
                new CatalogPriceHistory { CatalogItemId = colaItem.Id, RecordedAt = today.AddDays(-20), CostPrice = 100m, UnitSellPrice = 5m, PackSellPrice = 120m },
                new CatalogPriceHistory { CatalogItemId = colaItem.Id, RecordedAt = today.AddDays(-12), CostPrice = 104m, UnitSellPrice = 5m, PackSellPrice = 120m },
                new CatalogPriceHistory { CatalogItemId = colaItem.Id, RecordedAt = today.AddDays(-6), CostPrice = 108m, UnitSellPrice = 5m, PackSellPrice = 120m },
                new CatalogPriceHistory { CatalogItemId = colaItem.Id, RecordedAt = today.AddDays(-1), CostPrice = 112m, UnitSellPrice = 5m, PackSellPrice = 120m });

            // 2. بيانات مبيعات الدورات السابقة + الدورة الحالية مع يوم شذوذ كاش واضح
            for (int d = 0; d < 25; d++)
            {
                db.DailySettlements.Add(new DailySettlement
                {
                    CycleId = seedActive.Id,
                    Date = seedActive.StartDate.AddDays(d),
                    FloorSalesDeducted = 1500m,
                    NetCashCollected = 1350m
                });
            }
            for (int d = 0; d < 22; d++)
            {
                db.DailySettlements.Add(new DailySettlement
                {
                    CycleId = c2.Id,
                    Date = c2.StartDate.AddDays(d),
                    FloorSalesDeducted = 1800m,
                    NetCashCollected = 1600m
                });
            }
            for (int d = 0; d < 12; d++)
            {
                bool isAnomalyDay = d == 8;
                db.DailySettlements.Add(new DailySettlement
                {
                    CycleId = active.Id,
                    Date = active.StartDate.AddDays(d),
                    FloorSalesDeducted = 2000m,
                    NetCashCollected = isAnomalyDay ? 250m : 1750m
                });
            }

            // 3. هالك متكرر عبر دورتين لنفس الصنف + مشتريات لتفعيل SafeLanding في التنبؤ
            var r1 = new ReturnRecord { CycleId = seedActive.Id, ReturnDate = seedActive.StartDate.AddDays(5), SourceType = ReturnSourceType.WasteOrDamage, SupplierId = supplier.Id, TotalCostReturned = 400m, TotalSellReturned = 500m };
            var r2 = new ReturnRecord { CycleId = c2.Id, ReturnDate = c2.StartDate.AddDays(6), SourceType = ReturnSourceType.WasteOrDamage, SupplierId = supplier.Id, TotalCostReturned = 480m, TotalSellReturned = 600m };
            db.Returns.AddRange(r1, r2);
            await db.SaveChangesAsync();

            db.ReturnLines.AddRange(
                new ReturnLine { ReturnRecordId = r1.Id, CatalogItemId = pastryItem.Id, ItemName = pastryItem.Name, Quantity = 5, UnitCostPrice = 80m, UnitSellPrice = 100m, TotalCost = 400m, TotalSellValue = 500m },
                new ReturnLine { ReturnRecordId = r2.Id, CatalogItemId = pastryItem.Id, ItemName = pastryItem.Name, Quantity = 6, UnitCostPrice = 80m, UnitSellPrice = 100m, TotalCost = 480m, TotalSellValue = 600m });

            var invC1 = new Invoice { CycleId = seedActive.Id, SupplierId = supplier.Id, InvoiceDate = seedActive.StartDate.AddDays(1), SourceType = InvoiceSourceType.Gameya, TotalCost = 1000m, TotalSellValue = 1200m };
            var invC2 = new Invoice { CycleId = c2.Id, SupplierId = supplier.Id, InvoiceDate = c2.StartDate.AddDays(1), SourceType = InvoiceSourceType.Gameya, TotalCost = 1000m, TotalSellValue = 1200m };
            var invActive = new Invoice { CycleId = active.Id, SupplierId = supplier.Id, InvoiceDate = today.AddDays(-2), SourceType = InvoiceSourceType.Gameya, TotalCost = 4000m, TotalSellValue = 4800m };
            db.Invoices.AddRange(invC1, invC2, invActive);
            await db.SaveChangesAsync();

            db.InvoiceLines.AddRange(
                new InvoiceLine { InvoiceId = invC1.Id, CatalogItemId = pastryItem.Id, ItemName = pastryItem.Name, Quantity = 12, UnitCostPrice = 80m, UnitSellPrice = 10m, UnitsPerPack = 10, SellPricePerPack = 100m, TotalCost = 960m, TotalSellValue = 1200m },
                new InvoiceLine { InvoiceId = invC2.Id, CatalogItemId = pastryItem.Id, ItemName = pastryItem.Name, Quantity = 12, UnitCostPrice = 80m, UnitSellPrice = 10m, UnitsPerPack = 10, SellPricePerPack = 100m, TotalCost = 960m, TotalSellValue = 1200m },
                new InvoiceLine { InvoiceId = invActive.Id, CatalogItemId = pastryItem.Id, ItemName = pastryItem.Name, Quantity = 50, UnitCostPrice = 80m, UnitSellPrice = 10m, UnitsPerPack = 10, SellPricePerPack = 100m, TotalCost = 4000m, TotalSellValue = 5000m });
            await db.SaveChangesAsync();

            var intel = new CycleIntelligenceService(db);
            var snap = await intel.AnalyzeActiveCycleAsync(today);

            Assert.False(snap.Rhythm.IsColdStart);
            Assert.Equal(CyclePhase.SafeLanding, snap.Projection.Phase);
            Assert.True(snap.Projection.SafeLandingCutoffActive);

            Assert.Contains(snap.PriceCreeps, p => p.CatalogItemId == colaItem.Id && p.CostClimbPercent >= 12m && p.SuggestedNewSellPrice > 120m);
            Assert.NotEmpty(snap.CashAnomalies);
            Assert.Contains(snap.CashAnomalies, a => a.Date == active.StartDate.AddDays(8));
            Assert.Contains(snap.WastagePatterns, w => w.CatalogItemId == pastryItem.Id && w.CyclesAffected == 2);
            Assert.InRange(snap.DecisionBriefs.Count, 1, 3);
            Assert.Equal(snap.DecisionBriefs.OrderByDescending(b => b.Priority).Select(b => b.Priority),
                snap.DecisionBriefs.Select(b => b.Priority));
            Assert.All(snap.DecisionBriefs, b =>
            {
                Assert.False(string.IsNullOrWhiteSpace(b.Title));
                Assert.False(string.IsNullOrWhiteSpace(b.Description));
            });

            // التحقق من WhatIfSimulator وحدود الحساب الدقيقة
            var whatIf = await intel.SimulateWhatIfAsync(
                new WhatIfScenarioInput(MarginAdjustmentPercent: 3m, WasteReductionPercent: 40m, FinalWeekPurchaseAdjustmentPercent: -25m),
                today);
            Assert.Equal(whatIf.SimulatedProjectedProfit - whatIf.BaselineProjectedProfit, whatIf.ProfitDelta);
            Assert.True(whatIf.ProfitDelta > 0m);
            Assert.True(whatIf.CashDelta > 0m);
            Assert.Equal(whatIf.DayIndices.Count, whatIf.SimulatedCumulativeProfit.Count);
            Assert.True(snap.Projection.ProjectedOptimisticProfit >= snap.Projection.ProjectedConservativeProfit);

            // التحقق من الهبوط الآمن داخل DemandForecastService
            var forecastSvc = new DemandForecastService(db);
            var reorder = await forecastSvc.GenerateReorderSuggestionsAsync(targetCycleDays: 30, lookbackClosedCycles: 3, forceSafeLandingMode: true);
            var pastrySuggestion = reorder.First(r => r.CatalogItemId == pastryItem.Id);
            Assert.True(pastrySuggestion.IsSafeLandingStopBuy);
            Assert.Equal(0, pastrySuggestion.SuggestedOrderQuantity);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task CatalogSearchService_Fts5AndFuzzy_ResolvesAliasesBarcodesAndTypos()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_fts5_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var chips = new CatalogItem
            {
                Name = "كرتونة شيبسي عائلي 12 كيس",
                NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("كرتونة شيبسي عائلي 12 كيس"),
                Barcode = "6229998887776",
                IsActive = true
            };
            db.CatalogItems.Add(chips);
            await db.SaveChangesAsync();

            db.CatalogItemAliases.Add(new CatalogItemAlias
            {
                CatalogItemId = chips.Id,
                AliasName = "شيبس تايجر كبير",
                NormalizedAlias = GeminiInvoiceScannerService.NormalizeArabic("شيبس تايجر كبير"),
                UsageCount = 3
            });
            await db.SaveChangesAsync();

            await CatalogSearchService.RebuildIndexAsync(db);

            var byAlias = await CatalogSearchService.SearchAsync(db, "تايجر");
            Assert.Contains(byAlias, h => h.Item.Id == chips.Id && h.MatchSource == "FTS5");

            var byBarcode = await CatalogSearchService.SearchAsync(db, "6229998887776");
            Assert.Single(byBarcode);
            Assert.Equal("Barcode", byBarcode[0].MatchSource);

            var byArabicNormalized = await CatalogSearchService.SearchAsync(db, "شيبسى عائلى");
            Assert.Contains(byArabicNormalized, h => h.Item.Id == chips.Id);

            // استعلام برموز خاصة يجب ألا يكسر محرك FTS5
            var specialCharsHits = await CatalogSearchService.SearchAsync(db, "\"شيبسي\" - (اختبار)*:");
            Assert.NotNull(specialCharsHits);

            // استعلام يشمل الأصناف المعطلة
            var disabled = new CatalogItem
            {
                Name = "صنف متوقف فريد اختباري",
                NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("صنف متوقف فريد اختباري"),
                IsActive = false
            };
            db.CatalogItems.Add(disabled);
            await db.SaveChangesAsync();
            await CatalogSearchService.RebuildIndexAsync(db);

            var activeOnlyHits = await CatalogSearchService.SearchAsync(db, "متوقف فريد", includeInactive: false);
            Assert.DoesNotContain(activeOnlyHits, h => h.Item.Id == disabled.Id);
            var allHits = await CatalogSearchService.SearchAsync(db, "متوقف فريد", includeInactive: true);
            Assert.Contains(allHits, h => h.Item.Id == disabled.Id);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public void WhatIfSimulator_UsesActualCyclePurchases_WhenProvided()
    {
        var proj = new CyclePacingProjection(
            ActiveCycleId: 1,
            ActiveCycleName: "دورة اختبار",
            Phase: CyclePhase.PeakWeeklyRhythm,
            ElapsedDays: 14,
            EstimatedTotalDays: 28,
            RemainingDays: 14,
            ProgressPercent: 50m,
            SalesToDate: 10_000m,
            NetProfitToDate: 2_000m,
            ProjectedOptimisticProfit: 4_400m,
            ProjectedRealisticProfit: 4_000m,
            ProjectedConservativeProfit: 3_600m,
            ProjectedClosingDate: DateTime.Today.AddDays(14),
            EstimatedDebtPayoffDate: null,
            SafeLandingCutoffActive: false,
            SafeLandingSummary: string.Empty,
            IsColdStartLearning: false,
            CurvePoints: Array.Empty<CycleCurvePoint>());

        var defaultRes = WhatIfSimulatorService.Simulate(
            proj, totalWasteToDate: 0m, currentAvailableCash: 1000m,
            new WhatIfScenarioInput(FinalWeekPurchaseAdjustmentPercent: -50m));
        var actualRes = WhatIfSimulatorService.Simulate(
            proj, totalWasteToDate: 0m, currentAvailableCash: 1000m,
            new WhatIfScenarioInput(FinalWeekPurchaseAdjustmentPercent: -50m),
            actualTotalCyclePurchasesToDate: 20_000m); // 10,000/week vs default 4,000/week

        Assert.True(actualRes.CashDelta > defaultRes.CashDelta);
    }
}
