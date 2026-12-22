using BuffetManager.Core.Models;
using MathNet.Numerics.Statistics;

namespace BuffetManager.Core.Intelligence;

/// <summary>
/// المحرك الأول: تحليل إيقاع الدورات التاريخية ومعاملات أيام الأسبوع باستخدام MathNet.Numerics.
/// </summary>
public static class CycleRhythmProfiler
{
    private const int BucketCount = 10;

    public static CycleRhythmProfile BuildProfile(
        IReadOnlyList<TrainingCycle> closedCycles,
        IReadOnlyList<DailySettlement> allSettlements,
        IReadOnlyList<Invoice> allInvoices,
        IReadOnlyList<ReturnRecord> allReturns)
    {
        bool isColdStart = closedCycles.Count == 0;

        // حساب معاملات أيام الأسبوع من كل التسويات المتاحة (>= 3 عينات)
        var settlementsByDay = allSettlements
            .Where(s => s.FloorSalesDeducted > 0m)
            .ToList();

        double overallMeanSales = settlementsByDay.Count > 0
            ? settlementsByDay.Average(s => (double)s.FloorSalesDeducted)
            : 0d;

        var dayFactors = new List<DayOfWeekDemandFactor>(7);
        foreach (DayOfWeek dow in Enum.GetValues<DayOfWeek>())
        {
            var dowRows = settlementsByDay
                .Where(s => s.Date.DayOfWeek == dow)
                .Select(s => (double)s.FloorSalesDeducted)
                .ToList();

            decimal factor = 1.00m;
            if (overallMeanSales > 0d && dowRows.Count >= 3)
            {
                var ratio = (decimal)(dowRows.Mean() / overallMeanSales);
                factor = Math.Clamp(Math.Round(ratio, 2), 0.65m, 1.60m);
            }

            dayFactors.Add(new DayOfWeekDemandFactor(dow, GetArabicDayName(dow), factor, dowRows.Count));
        }

        if (isColdStart)
        {
            var defaultCurve = Enumerable.Range(1, BucketCount)
                .Select(i => new CycleProgressBucket(i, i * 10, Math.Round(i / (decimal)BucketCount, 3), 0.08m))
                .ToList();

            return new CycleRhythmProfile(
                ClosedCycleCount: 0,
                IsColdStart: true,
                HistoricalAverageCycleDays: 30,
                HistoricalMeanSales: 0m,
                HistoricalMeanNetProfit: 0m,
                LifecycleCurve: defaultCurve,
                DayOfWeekFactors: dayFactors);
        }

        var bucketSamples = Enumerable.Range(0, BucketCount).Select(_ => new List<double>()).ToArray();
        var cycleDaysList = new List<double>(closedCycles.Count);
        var cycleSalesList = new List<double>(closedCycles.Count);
        var cycleNetProfitList = new List<double>(closedCycles.Count);

        foreach (var cycle in closedCycles)
        {
            var end = (cycle.EndDate ?? cycle.StartDate.AddDays(29)).Date;
            int totalDays = Math.Max(1, (end - cycle.StartDate.Date).Days + 1);
            cycleDaysList.Add(totalDays);

            var settlements = allSettlements
                .Where(s => s.CycleId == cycle.Id)
                .OrderBy(s => s.Date)
                .ToList();

            decimal totalSales = settlements.Sum(s => s.FloorSalesDeducted);
            cycleSalesList.Add((double)totalSales);

            var cycleInvs = allInvoices.Where(i => i.CycleId == cycle.Id).ToList();
            decimal goodsProfit = cycleInvs
                .Where(i => i.SourceType != InvoiceSourceType.ExternalExpense)
                .Sum(i => i.ProfitMargin);
            decimal opExp = cycleInvs
                .Where(i => i.SourceType == InvoiceSourceType.ExternalExpense)
                .Sum(i => i.TotalCost);
            var cycleReturns = allReturns.Where(r => r.CycleId == cycle.Id).ToList();
            decimal wasteLoss = cycleReturns
                .Where(r => r.SourceType == ReturnSourceType.WasteOrDamage)
                .Sum(r => r.TotalSellReturned);
            decimal gameyaReturnsMarginImpact = cycleReturns
                .Where(r => r.SourceType == ReturnSourceType.Gameya)
                .Sum(r => r.TotalSellReturned - r.TotalCostReturned);
            decimal extReturnsMarginImpact = cycleReturns
                .Where(r => r.SourceType == ReturnSourceType.External)
                .Sum(r => r.TotalSellReturned - r.CashRefunded);
            decimal netProfit = goodsProfit - opExp - wasteLoss - gameyaReturnsMarginImpact - extReturnsMarginImpact + (cycle.InventoryVariance ?? 0m);
            cycleNetProfitList.Add((double)netProfit);

            for (int b = 0; b < BucketCount; b++)
            {
                decimal cutoffRatio = (b + 1) / (decimal)BucketCount;
                var cutoffDate = cycle.StartDate.Date.AddDays((int)Math.Ceiling((double)(totalDays * cutoffRatio)) - 1);
                decimal cumSales = settlements
                    .Where(s => s.Date.Date <= cutoffDate)
                    .Sum(s => s.FloorSalesDeducted);

                double normalized = totalSales > 0m
                    ? (double)(cumSales / totalSales)
                    : (double)cutoffRatio;
                bucketSamples[b].Add(normalized);
            }
        }

        var curve = new List<CycleProgressBucket>(BucketCount);
        for (int b = 0; b < BucketCount; b++)
        {
            var samples = bucketSamples[b];
            var (mean, stdDev) = samples.Count >= 2
                ? samples.MeanStandardDeviation()
                : (samples.FirstOrDefault((b + 1) / (double)BucketCount), 0.08d);

            if (double.IsNaN(stdDev) || double.IsInfinity(stdDev)) stdDev = 0.08d;
            curve.Add(new CycleProgressBucket(
                BucketIndex: b + 1,
                ProgressPercent: (b + 1) * 10,
                AverageCumulativeSalesRatio: Math.Clamp(Math.Round((decimal)mean, 3), 0.05m, 1.00m),
                StdDevRatio: Math.Clamp(Math.Round((decimal)stdDev, 3), 0.02m, 0.35m)));
        }

        return new CycleRhythmProfile(
            ClosedCycleCount: closedCycles.Count,
            IsColdStart: false,
            HistoricalAverageCycleDays: Math.Max(7, (int)Math.Round(cycleDaysList.Mean())),
            HistoricalMeanSales: Math.Round((decimal)cycleSalesList.Mean(), 2),
            HistoricalMeanNetProfit: Math.Round((decimal)cycleNetProfitList.Mean(), 2),
            LifecycleCurve: curve,
            DayOfWeekFactors: dayFactors);
    }

    public static string GetArabicDayName(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Saturday => "السبت",
        DayOfWeek.Sunday => "الأحد",
        DayOfWeek.Monday => "الاثنين",
        DayOfWeek.Tuesday => "الثلاثاء",
        DayOfWeek.Wednesday => "الأربعاء",
        DayOfWeek.Thursday => "الخميس",
        DayOfWeek.Friday => "الجمعة",
        _ => dow.ToString()
    };
}
