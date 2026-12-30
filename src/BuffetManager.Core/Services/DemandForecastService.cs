using BuffetManager.Core.Data;
using BuffetManager.Core.Intelligence;
using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Services;

/// <summary>
/// خدمة التنبؤ بالطلب ومقترح الشراء الذكي لطلبية الجمعية بناءً على استهلاك الدورات السابقة والهالك
/// </summary>
public class DemandForecastService
{
    private readonly BuffetDbContext _db;

    public DemandForecastService(BuffetDbContext db)
    {
        _db = db;
    }

    public async Task<List<ReorderSuggestionDto>> GenerateReorderSuggestionsAsync(
        int targetCycleDays = 30,
        int lookbackClosedCycles = 3,
        bool? forceSafeLandingMode = null)
    {
        if (targetCycleDays <= 0) targetCycleDays = 30;
        lookbackClosedCycles = Math.Clamp(lookbackClosedCycles, 1, 6);

        var settings = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync();
        var highWasteThreshold = settings?.HighWasteItemThresholdPercent > 0m
            ? settings.HighWasteItemThresholdPercent
            : 10m;

        var activeItems = await _db.CatalogItems
            .Include(c => c.Category)
            .Where(c => c.IsActive)
            .OrderBy(c => c.Name)
            .ToListAsync();

        if (activeItems.Count == 0)
            return new List<ReorderSuggestionDto>();

        var closedCycles = await _db.TrainingCycles
            .Where(c => c.IsClosed)
            .OrderByDescending(c => c.StartDate)
            .ThenByDescending(c => c.Id)
            .Take(lookbackClosedCycles)
            .ToListAsync();

        var activeCycle = await _db.TrainingCycles
            .Where(c => !c.IsClosed)
            .OrderByDescending(c => c.Id)
            .FirstOrDefaultAsync();

        var recentTwoClosedIds = closedCycles.Take(2).Select(c => c.Id).ToHashSet();
        var lookbackCycleIds = closedCycles.Select(c => c.Id).ToList();

        // Fallback if fewer than 2 closed cycles exist yet: include active cycle in recency check if closedCycles is empty
        var totalLookbackDays = closedCycles.Sum(c =>
        {
            var end = (c.EndDate ?? DateTime.Today).Date;
            return Math.Max(1, (end - c.StartDate.Date).Days + 1);
        });

        var lookbackInvoiceLines = lookbackCycleIds.Count > 0
            ? await _db.InvoiceLines
                .Include(l => l.Invoice)
                .Where(l => l.Invoice != null &&
                            lookbackCycleIds.Contains(l.Invoice.CycleId) &&
                            l.Invoice.SourceType != InvoiceSourceType.ExternalExpense)
                .ToListAsync()
            : new List<InvoiceLine>();

        var lookbackReturnLines = lookbackCycleIds.Count > 0
            ? await _db.ReturnLines
                .Include(rl => rl.ReturnRecord)
                .Where(rl => rl.ReturnRecord != null &&
                             lookbackCycleIds.Contains(rl.ReturnRecord.CycleId))
                .ToListAsync()
            : new List<ReturnLine>();

        var lookbackWasteRecords = lookbackCycleIds.Count > 0
            ? await _db.Returns
                .Where(r => lookbackCycleIds.Contains(r.CycleId) && r.SourceType == ReturnSourceType.WasteOrDamage)
                .ToListAsync()
            : new List<ReturnRecord>();

        // Incorporate latest InventoryAudit closing adjustment factor on stock velocity
        var lookbackAudits = lookbackCycleIds.Count > 0
            ? await _db.InventoryAudits
                .Where(a => lookbackCycleIds.Contains(a.CycleId) && !a.IsDraft)
                .ToListAsync()
            : new List<InventoryAudit>();
        var totalAuditVariance = lookbackAudits.Sum(a => a.Variance);

        // Current active cycle purchases and latest physical audit lines to estimate remaining stock
        var activeInvoiceLines = activeCycle != null
            ? await _db.InvoiceLines
                .Include(l => l.Invoice)
                .Where(l => l.Invoice != null &&
                            l.Invoice.CycleId == activeCycle.Id &&
                            l.Invoice.SourceType != InvoiceSourceType.ExternalExpense)
                .ToListAsync()
            : new List<InvoiceLine>();

        var activeReturnLines = activeCycle != null
            ? await _db.ReturnLines
                .Include(rl => rl.ReturnRecord)
                .Where(rl => rl.ReturnRecord != null && rl.ReturnRecord.CycleId == activeCycle.Id)
                .ToListAsync()
            : new List<ReturnLine>();

        var latestActiveAudit = activeCycle != null
            ? await _db.InventoryAudits
                .Include(a => a.Lines)
                .Where(a => a.CycleId == activeCycle.Id && !a.IsDraft && a.Lines.Any())
                .OrderByDescending(a => a.AuditDate)
                .ThenByDescending(a => a.Id)
                .FirstOrDefaultAsync()
            : null;

        int activeElapsedDays = activeCycle != null
            ? Math.Max(1, (DateTime.Today - activeCycle.StartDate.Date).Days + 1)
            : 0;
        int avgClosedCycleDays = closedCycles.Count > 0
            ? Math.Max(7, (int)Math.Round(closedCycles.Average(c => Math.Max(1, ((c.EndDate ?? DateTime.Today).Date - c.StartDate.Date).Days + 1))))
            : 30;
        int remainingCycleDays = Math.Max(1, avgClosedCycleDays - activeElapsedDays);
        decimal activeProgressRatio = avgClosedCycleDays > 0 ? activeElapsedDays / (decimal)avgClosedCycleDays : 0m;
        bool isSafeLandingActive = forceSafeLandingMode
            ?? (activeCycle != null && activeProgressRatio >= 0.75m && (avgClosedCycleDays - activeElapsedDays) <= CyclePacingService.SafeLandingDaysThreshold);

        var suggestions = new List<ReorderSuggestionDto>();

        foreach (var item in activeItems)
        {
            var normItemName = GeminiInvoiceScannerService.NormalizeArabic(item.Name);

            bool MatchesLine(int? catId, string lineName) =>
                catId.HasValue
                    ? catId.Value == item.Id
                    : (!string.IsNullOrEmpty(normItemName) &&
                       GeminiInvoiceScannerService.NormalizeArabic(lineName) == normItemName);

            var itemInvLines = lookbackInvoiceLines
                .Where(l => MatchesLine(l.CatalogItemId, l.ItemName))
                .ToList();

            var appearancesInLastTwo = itemInvLines
                .Where(l => l.Invoice != null && recentTwoClosedIds.Contains(l.Invoice.CycleId))
                .Select(l => l.Invoice!.CycleId)
                .Distinct()
                .Count();

            bool isColdStartActiveEstimate = false;
            if (recentTwoClosedIds.Count == 0 && activeCycle != null && activeElapsedDays >= 7)
            {
                var activeItemInvLines = activeInvoiceLines
                    .Where(l => MatchesLine(l.CatalogItemId, l.ItemName))
                    .ToList();
                if (activeItemInvLines.Count > 0)
                {
                    isColdStartActiveEstimate = true;
                    itemInvLines = activeItemInvLines;
                    appearancesInLastTwo = 1;
                }
            }

            if (appearancesInLastTwo == 0)
            {
                suggestions.Add(new ReorderSuggestionDto
                {
                    CatalogItemId = item.Id,
                    ItemName = item.Name,
                    CategoryName = item.Category?.Name ?? "عام",
                    MinStockQuantity = item.MinStockQuantity,
                    HasInsufficientData = true,
                    StatusNote = "بيانات غير كافية",
                    UnitCostPrice = item.DefaultCostPrice,
                    SuggestedOrderQuantity = item.MinStockQuantity > 0m ? (int)Math.Ceiling(item.MinStockQuantity) : 0
                });
                continue;
            }

            var totalPurchasedQty = itemInvLines.Sum(l => l.Quantity);
            var activeReturnSource = isColdStartActiveEstimate ? activeReturnLines : lookbackReturnLines;
            var supplierReturnedQty = activeReturnSource
                .Where(rl => rl.ReturnRecord!.SourceType != ReturnSourceType.WasteOrDamage && MatchesLine(rl.CatalogItemId, rl.ItemName))
                .Sum(rl => rl.Quantity);

            var wasteLinesQty = activeReturnSource
                .Where(rl => rl.ReturnRecord!.SourceType == ReturnSourceType.WasteOrDamage && MatchesLine(rl.CatalogItemId, rl.ItemName))
                .Sum(rl => rl.Quantity);

            var wasteRecordFallbackQty = wasteLinesQty > 0m || isColdStartActiveEstimate
                ? 0m
                : lookbackWasteRecords
                    .Where(w => ContainsExactPhrase(GeminiInvoiceScannerService.NormalizeArabic(w.Description), normItemName))
                    .Sum(w => item.DefaultCostPrice > 0m ? Math.Round(w.TotalCostReturned / item.DefaultCostPrice, 2) : 0m);

            var totalWasteQty = wasteLinesQty + wasteRecordFallbackQty;
            var netConsumedQty = Math.Max(0m, totalPurchasedQty - supplierReturnedQty);

            int itemLookbackDays;
            if (isColdStartActiveEstimate)
            {
                itemLookbackDays = Math.Max(7, activeElapsedDays);
            }
            else
            {
                // Divide by the closed cycles where this item actually participated so newly added items aren't underestimated
                var itemCycleIds = itemInvLines
                    .Where(l => l.Invoice != null)
                    .Select(l => l.Invoice!.CycleId)
                    .ToHashSet();
                itemLookbackDays = closedCycles
                    .Where(c => itemCycleIds.Contains(c.Id))
                    .Sum(c =>
                    {
                        var end = (c.EndDate ?? DateTime.Today).Date;
                        return Math.Max(1, (end - c.StartDate.Date).Days + 1);
                    });
                if (itemLookbackDays <= 0)
                    itemLookbackDays = totalLookbackDays;
            }

            // Slight conservation adjustment when historical audits showed net floor deficit or during Cycle 1 cold-start
            decimal auditVelocityScale = isColdStartActiveEstimate ? 0.85m : (totalAuditVariance < 0m ? 0.98m : 1.00m);
            decimal avgDaily = itemLookbackDays > 0
                ? Math.Round((netConsumedQty / itemLookbackDays) * auditVelocityScale, 3)
                : 0m;

            decimal wastePercent = totalPurchasedQty > 0m
                ? Math.Round((totalWasteQty / totalPurchasedQty) * 100m, 2)
                : 0m;
            bool isHighWaste = wastePercent >= highWasteThreshold;

            decimal estimatedRemaining;
            var matchingAuditLine = latestActiveAudit?.Lines.FirstOrDefault(al => al.CatalogItemId == item.Id);
            if (matchingAuditLine != null)
            {
                var auditDate = latestActiveAudit!.AuditDate.Date;
                var purchasedSinceAudit = activeInvoiceLines
                    .Where(l => l.Invoice != null && l.Invoice.InvoiceDate.Date > auditDate && MatchesLine(l.CatalogItemId, l.ItemName))
                    .Sum(l => l.Quantity);
                var returnedSinceAudit = activeReturnLines
                    .Where(rl => rl.ReturnRecord != null &&
                                 rl.ReturnRecord.ReturnDate.Date > auditDate &&
                                 rl.ReturnRecord.SourceType != ReturnSourceType.WasteOrDamage &&
                                 MatchesLine(rl.CatalogItemId, rl.ItemName))
                    .Sum(rl => rl.Quantity);
                var daysSinceAudit = Math.Max(0, (DateTime.Today - auditDate).Days);
                estimatedRemaining = Math.Max(0m, Math.Round((matchingAuditLine.ActualQty + purchasedSinceAudit - returnedSinceAudit) - (avgDaily * daysSinceAudit), 2));
            }
            else
            {
                var activePurchasedQty = activeInvoiceLines
                    .Where(l => MatchesLine(l.CatalogItemId, l.ItemName))
                    .Sum(l => l.Quantity);
                var activeReturnedQty = activeReturnLines
                    .Where(rl => rl.ReturnRecord?.SourceType != ReturnSourceType.WasteOrDamage && MatchesLine(rl.CatalogItemId, rl.ItemName))
                    .Sum(rl => rl.Quantity);
                estimatedRemaining = Math.Max(0m, Math.Round((activePurchasedQty - activeReturnedQty) - (avgDaily * activeElapsedDays), 2));
            }

            decimal? daysOfSupply = avgDaily > 0m ? Math.Round(estimatedRemaining / avgDaily, 1) : null;
            bool isBelowMinStock = item.MinStockQuantity > 0 && estimatedRemaining < item.MinStockQuantity;

            decimal safetyMultiplier = isHighWaste ? 0.90m : 1.10m;
            bool isSafeLandingStopBuy = false;
            decimal rawNeed;
            if (isSafeLandingActive)
            {
                decimal safeLandingNeed = (avgDaily * remainingCycleDays * CyclePacingService.SafeLandingSlowdownFactor) - estimatedRemaining;
                rawNeed = Math.Max(0m, safeLandingNeed);
                isSafeLandingStopBuy = avgDaily > 0m && rawNeed <= 0m;
            }
            else
            {
                rawNeed = (avgDaily * targetCycleDays * safetyMultiplier) - estimatedRemaining;
                if (isBelowMinStock)
                {
                    var minReplenish = item.MinStockQuantity - estimatedRemaining;
                    rawNeed = Math.Max(rawNeed, minReplenish);
                }
            }
            int suggestedQty = rawNeed > 0m ? (int)Math.Ceiling(rawNeed) : 0;

            string statusNote = isSafeLandingStopBuy
                ? "لا تشتري (الهبوط الآمن) — الرصيد يكفي حتى نهاية الدورة"
                : isHighWaste
                    ? $"هالك مرتفع ({wastePercent:N1}%) — يُنصح بتقليل الكمية"
                    : (isBelowMinStock
                        ? $"أقل من حد الأمان ({item.MinStockQuantity})"
                        : (isColdStartActiveEstimate ? "تقدير مبدئي (الدورة الأولى)" : "طلب متوازن"));

            suggestions.Add(new ReorderSuggestionDto
            {
                CatalogItemId = item.Id,
                ItemName = item.Name,
                CategoryName = item.Category?.Name ?? "عام",
                AverageDailyConsumption = avgDaily,
                EstimatedCurrentRemainingQty = estimatedRemaining,
                DaysOfSupplyRemaining = daysOfSupply,
                MinStockQuantity = item.MinStockQuantity,
                TotalPurchasedInLookback = totalPurchasedQty,
                TotalWasteInLookback = totalWasteQty,
                WastePercent = wastePercent,
                IsHighWasteWarning = isHighWaste,
                IsSafeLandingStopBuy = isSafeLandingStopBuy,
                HasInsufficientData = false,
                StatusNote = statusNote,
                UnitCostPrice = item.DefaultCostPrice,
                SuggestedOrderQuantity = suggestedQty
            });
        }

        return suggestions
            .OrderBy(s => s.HasInsufficientData)
            .ThenByDescending(s => s.IsHighWasteWarning)
            .ThenByDescending(s => s.SuggestedOrderQuantity)
            .ToList();
    }

    private static bool ContainsExactPhrase(string normalizedText, string normalizedPhrase)
    {
        if (string.IsNullOrEmpty(normalizedText) || string.IsNullOrEmpty(normalizedPhrase))
            return false;
        if (normalizedText == normalizedPhrase)
            return true;

        var textTokens = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var phraseTokens = normalizedPhrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (phraseTokens.Length == 0 || phraseTokens.Length > textTokens.Length)
            return false;

        for (int i = 0; i <= textTokens.Length - phraseTokens.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < phraseTokens.Length; j++)
            {
                if (!string.Equals(textTokens[i + j], phraseTokens[j], StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }
            if (match) return true;
        }
        return false;
    }
}
