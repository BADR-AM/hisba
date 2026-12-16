using BuffetManager.Core.Models;
using MathNet.Numerics.Statistics;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Transforms.TimeSeries;

namespace BuffetManager.Core.Intelligence;

/// <summary>
/// المحرك الثالث: كشف الزحف الصامت للأسعار، شذوذ الكاش اليومي (Z-Score + ML.NET)، بصمة الهالك المتكرر، وتحسين سداد الجمعية.
/// </summary>
public static class PatternAndAnomalyDetector
{
    private sealed class CashRatioInput
    {
        public float Value { get; set; }
    }

    private sealed class SpikePrediction
    {
        [VectorType(3)]
        public double[] Prediction { get; set; } = Array.Empty<double>();
    }

    /// <summary>
    /// 1. كشف الزحف الصامت للأسعار: ارتفاع تدريجي للتكلفة >= 5% يقلص الهامش عن الحد المستهدف (15%).
    /// </summary>
    public static List<PriceCreepFinding> DetectPriceCreep(
        IReadOnlyList<CatalogItem> activeCatalog,
        IReadOnlyList<CatalogPriceHistory> priceHistories,
        decimal minClimbPercent = 5m,
        decimal targetMarginFloorPercent = 15m)
    {
        var findings = new List<PriceCreepFinding>();
        var grouped = priceHistories
            .GroupBy(h => h.CatalogItemId)
            .ToDictionary(g => g.Key, g => g.OrderBy(h => h.RecordedAt).ThenBy(h => h.Id).TakeLast(5).ToList());

        foreach (var item in activeCatalog)
        {
            if (item.PricingMode == PricingMode.ConsumableZero)
                continue;
            if (!grouped.TryGetValue(item.Id, out var window) || window.Count < 3)
                continue;

            decimal firstCost = window[0].CostPrice;
            decimal latestCost = window[^1].CostPrice;
            if (firstCost <= 0m || latestCost <= firstCost)
                continue;

            decimal climbPct = Math.Round(((latestCost - firstCost) / firstCost) * 100m, 2);
            if (climbPct < minClimbPercent)
                continue;

            decimal sell = item.DefaultSellPrice;
            decimal currentMarginPct = sell > 0m && latestCost > 0m
                ? Math.Round(((sell - latestCost) / sell) * 100m, 1)
                : 0m;

            if (currentMarginPct >= targetMarginFloorPercent && climbPct < 10m)
                continue;

            decimal suggestedPackSell = Math.Ceiling(latestCost / (1m - (targetMarginFloorPercent / 100m)));
            if (item.PricingMode == PricingMode.UnitBased && item.UnitsPerPack > 1)
            {
                decimal unitSuggested = Math.Ceiling((suggestedPackSell / item.UnitsPerPack) * 2m) / 2m;
                suggestedPackSell = Math.Round(unitSuggested * item.UnitsPerPack, 2);
            }

            findings.Add(new PriceCreepFinding(
                CatalogItemId: item.Id,
                ItemName: item.Name,
                FirstCostInWindow: firstCost,
                LatestCostInWindow: latestCost,
                CostClimbPercent: climbPct,
                CurrentSellPrice: sell,
                CurrentMarginPercent: currentMarginPct,
                SuggestedNewSellPrice: Math.Max(sell, suggestedPackSell)));
        }

        return findings
            .OrderByDescending(f => f.CostClimbPercent)
            .Take(8)
            .ToList();
    }

    /// <summary>
    /// 2. كشف شذوذ الكاش والمبيعات عبر نسبة (صافي الكاش ÷ مبيعات اليوم) باستخدام Z-Score و ML.NET DetectIidSpike.
    /// </summary>
    public static List<CashAnomalyFinding> DetectCashAnomalies(
        TrainingCycle activeCycle,
        IReadOnlyList<DailySettlement> activeSettlements)
    {
        var rows = activeSettlements
            .Where(s => s.FloorSalesDeducted > 0m)
            .OrderBy(s => s.Date)
            .ToList();

        if (rows.Count < 5)
            return new List<CashAnomalyFinding>();

        var ratios = rows
            .Select(s => (double)(s.NetCashCollected / s.FloorSalesDeducted))
            .ToList();

        var (mean, stdDev) = ratios.MeanStandardDeviation();
        if (double.IsNaN(stdDev) || stdDev < 0.01d)
            stdDev = 0.01d;

        // كشف الشذوذ عبر ML.NET DetectIidSpike (على قيمة الانخفاض عن المتوسط حتى يلتقط الهبوط الحاد)
        var mlFlags = new bool[rows.Count];
        try
        {
            var mlContext = new MLContext(seed: 42);
            var data = ratios.Select(r => new CashRatioInput { Value = (float)(mean - r) }).ToList();
            var dataView = mlContext.Data.LoadFromEnumerable(data);
            int historyLen = Math.Clamp(rows.Count / 2, 3, 12);
            var estimator = mlContext.Transforms.DetectIidSpike(
                outputColumnName: nameof(SpikePrediction.Prediction),
                inputColumnName: nameof(CashRatioInput.Value),
                confidence: 95.0,
                pvalueHistoryLength: historyLen,
                side: AnomalySide.Positive);

            var transformed = estimator.Fit(dataView).Transform(dataView);
            var predictions = mlContext.Data.CreateEnumerable<SpikePrediction>(transformed, reuseRowObject: false).ToList();
            for (int i = 0; i < Math.Min(mlFlags.Length, predictions.Count); i++)
            {
                mlFlags[i] = predictions[i].Prediction.Length > 0 && predictions[i].Prediction[0] > 0.5d;
            }
        }
        catch
        {
            // Fallback gracefully to pure MathNet Z-Score if native ML runtime is unavailable
        }

        var anomalies = new List<CashAnomalyFinding>();
        for (int i = 0; i < rows.Count; i++)
        {
            double zScore = (ratios[i] - mean) / stdDev;
            if (zScore < -1.80d || (mlFlags[i] && zScore < -1.10d))
            {
                int dayIndex = Math.Max(1, (rows[i].Date.Date - activeCycle.StartDate.Date).Days + 1);
                decimal expectedCash = Math.Round(rows[i].FloorSalesDeducted * (decimal)mean, 2);
                decimal diff = Math.Max(0m, expectedCash - rows[i].NetCashCollected);

                anomalies.Add(new CashAnomalyFinding(
                    Date: rows[i].Date.Date,
                    DayIndex: dayIndex,
                    FloorSalesDeducted: rows[i].FloorSalesDeducted,
                    NetCashCollected: rows[i].NetCashCollected,
                    CashRatioPercent: Math.Round((decimal)(ratios[i] * 100d), 1),
                    ZScore: Math.Round(zScore, 2),
                    MlSpikeDetected: mlFlags[i],
                    Explanation: $"يوم {rows[i].Date:yyyy-MM-dd}: نسبة الكاش ({ratios[i] * 100d:N0}%) أقل من المعتاد بـ {diff:N0} ج.م (راجع المصروفات الفورية)."));
            }
        }

        return anomalies
            .OrderBy(a => a.ZScore)
            .Take(5)
            .ToList();
    }

    /// <summary>
    /// 3. كشف بصمة الهالك المتكرر عبر الدورات من بنود التالف/الهالك وفروقات الجرد السالبة.
    /// </summary>
    public static List<WastagePatternFinding> DetectWastagePatterns(
        IReadOnlyList<ReturnLine> returnLines,
        IReadOnlyList<InventoryAuditLine> auditLines)
    {
        var entries = new List<(string Name, int? CatId, int CycleId, decimal CostLoss)>();

        foreach (var rl in returnLines.Where(l => l.ReturnRecord?.SourceType == ReturnSourceType.WasteOrDamage))
        {
            var loss = rl.TotalCost > 0m ? rl.TotalCost : Math.Round(rl.Quantity * rl.UnitCostPrice, 2);
            if (loss > 0m)
                entries.Add((rl.ItemName, rl.CatalogItemId, rl.ReturnRecord!.CycleId, loss));
        }

        foreach (var al in auditLines.Where(l => l.VarianceAmount < 0m && l.InventoryAudit is { IsDraft: false }))
        {
            var loss = Math.Abs(al.VarianceAmount);
            if (loss > 0m)
                entries.Add((al.ItemName, al.CatalogItemId, al.InventoryAudit!.CycleId, loss));
        }

        decimal totalWaste = entries.Sum(e => e.CostLoss);
        if (totalWaste <= 0m)
            return new List<WastagePatternFinding>();

        return entries
            .GroupBy(e => e.CatId.HasValue ? $"ID:{e.CatId}" : $"NAME:{e.Name.Trim()}")
            .Select(g =>
            {
                decimal itemLoss = g.Sum(x => x.CostLoss);
                int cyclesCount = g.Select(x => x.CycleId).Distinct().Count();
                decimal share = Math.Round((itemLoss / totalWaste) * 100m, 1);
                var first = g.First();
                string rec = cyclesCount >= 2 && share >= 20m
                    ? $"يمثّل {share:N1}% من الهالك عبر {cyclesCount} دورات — يُنصح بتخفيض كمية طلبية الشراء 25%."
                    : $"سجّل خسائر هالك بقيمة {itemLoss:N2} ج.م ({share:N1}%).";
                return new WastagePatternFinding(first.Name, first.CatId, cyclesCount, itemLoss, share, rec);
            })
            .Where(w => w.ShareOfTotalWastePercent >= 12m || w.CyclesAffected >= 2)
            .OrderByDescending(w => w.TotalWasteCost)
            .Take(5)
            .ToList();
    }

    /// <summary>
    /// 4. مُحسّن سداد الجمعية: اقتراح أفضل مبلغ سداد آمن دون تعريض السيولة اليومية للعجز.
    /// </summary>
    public static GameyaCashSuggestion ComputeSafeGameyaPayment(
        decimal availableCashNow,
        decimal currentGameyaDebt,
        IReadOnlyList<Invoice> recentActiveInvoices,
        DateTime referenceDate)
    {
        var windowStart = referenceDate.Date.AddDays(-6);
        var recentImmediate = recentActiveInvoices
            .Where(i => i.InvoiceDate.Date >= windowStart &&
                        (i.SourceType == InvoiceSourceType.ExternalGoods || i.SourceType == InvoiceSourceType.ExternalExpense))
            .ToList();

        int distinctDays = Math.Max(1, Math.Min(7, recentImmediate.Select(i => i.InvoiceDate.Date).Distinct().Count()));
        if (recentImmediate.Count == 0) distinctDays = 3;

        decimal avgDailyImmediate = Math.Round(recentImmediate.Sum(i => i.TotalCost) / distinctDays, 2);
        decimal reserve = Math.Max(300m, Math.Round(avgDailyImmediate * 2m, 2));
        decimal safePayable = Math.Max(0m, Math.Min(currentGameyaDebt, Math.Floor((availableCashNow - reserve) / 50m) * 50m));

        string explanation = currentGameyaDebt <= 0m
            ? "لا يوجد دين مستحق للجمعية حالياً."
            : (safePayable > 0m
                ? $"يمكنك سداد {safePayable:N0} ج.م اليوم بأمان مع الإبقاء على احتياطي سيولة {reserve:N0} ج.م للمشتريات الفورية."
                : $"احتفظ بالسيولة المتاحة ({availableCashNow:N0} ج.م) لتغطية المصروفات الفورية المتوقعة ({reserve:N0} ج.م).");

        return new GameyaCashSuggestion(
            AvailableCashNow: availableCashNow,
            AvgDailyImmediateSpend: avgDailyImmediate,
            ReservedLiquidityBuffer: reserve,
            SuggestedSafePayment: safePayable,
            CurrentGameyaDebt: currentGameyaDebt,
            Explanation: explanation);
    }
}
