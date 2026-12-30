namespace BuffetManager.Core.Intelligence;

/// <summary>
/// المحرك الخامس: محاكي «ماذا لو؟» الفوري لتقدير أثر تعديل الهامش وخفض الهالك وتقليل شراء الأسبوع الأخير.
/// </summary>
public static class WhatIfSimulatorService
{
    public static WhatIfScenarioResult Simulate(
        CyclePacingProjection projection,
        decimal totalWasteToDate,
        decimal currentAvailableCash,
        WhatIfScenarioInput input,
        decimal? actualTotalCyclePurchasesToDate = null)
    {
        decimal marginShift = Math.Clamp(input.MarginAdjustmentPercent, -10m, 15m) / 100m;
        decimal wasteReduction = Math.Clamp(input.WasteReductionPercent, 0m, 90m) / 100m;
        decimal finalWeekCut = Math.Clamp(input.FinalWeekPurchaseAdjustmentPercent, -80m, 40m) / 100m;

        int totalDays = Math.Max(7, projection.EstimatedTotalDays);
        decimal estCycleSales = projection.SalesToDate > 0m && projection.ElapsedDays > 0
            ? Math.Max(projection.SalesToDate, (projection.SalesToDate / projection.ElapsedDays) * totalDays)
            : 15_000m;

        decimal baseProfit = projection.ProjectedRealisticProfit;
        decimal baseWasteProjected = projection.ElapsedDays > 0
            ? (totalWasteToDate / projection.ElapsedDays) * totalDays
            : 0m;

        decimal marginGain = Math.Round(estCycleSales * marginShift, 2);
        decimal wasteSaved = Math.Round(baseWasteProjected * wasteReduction, 2);

        // خفض شراء الأسبوع الأخير بنسبة سالبة يقلل تجميد الكاش والهالك النهائي؛ الزيادة ترفع المخزون المحتجز
        decimal finalWeekPurchaseVolume = actualTotalCyclePurchasesToDate is > 0m && projection.ElapsedDays > 0
            ? Math.Round((actualTotalCyclePurchasesToDate.Value / projection.ElapsedDays) * 7m, 2)
            : estCycleSales * 0.20m;
        decimal finalWeekCashImpact = Math.Round(-finalWeekPurchaseVolume * finalWeekCut, 2);
        decimal finalWeekWasteImpact = finalWeekCut < 0m
            ? Math.Round(Math.Abs(finalWeekCashImpact) * 0.12m, 2)
            : Math.Round(-finalWeekPurchaseVolume * finalWeekCut * 0.08m, 2);

        decimal simulatedProfit = Math.Round(baseProfit + marginGain + wasteSaved + finalWeekWasteImpact, 2);
        decimal profitDelta = Math.Round(simulatedProfit - baseProfit, 2);

        decimal remainingDaysRatio = totalDays > 0 ? Math.Max(0m, projection.RemainingDays / (decimal)totalDays) : 0m;
        decimal baseEndingCash = Math.Round(currentAvailableCash + (baseProfit * remainingDaysRatio), 2);
        decimal simulatedEndingCash = Math.Round(baseEndingCash + profitDelta + finalWeekCashImpact, 2);
        decimal cashDelta = Math.Round(simulatedEndingCash - baseEndingCash, 2);

        var dayIndices = new List<int>(totalDays);
        var baselineSeries = new List<double>(totalDays);
        var simulatedSeries = new List<double>(totalDays);

        for (int d = 1; d <= totalDays; d++)
        {
            dayIndices.Add(d);
            decimal progress = d / (decimal)totalDays;
            decimal baseAtDay = Math.Round(baseProfit * progress, 2);
            decimal futureShare = d <= projection.ElapsedDays
                ? 0m
                : Math.Max(0m, (d - projection.ElapsedDays) / (decimal)Math.Max(1, totalDays - projection.ElapsedDays));
            decimal simAtDay = baseAtDay + Math.Round(profitDelta * futureShare, 2);
            baselineSeries.Add((double)baseAtDay);
            simulatedSeries.Add((double)simAtDay);
        }

        return new WhatIfScenarioResult(
            BaselineProjectedProfit: baseProfit,
            SimulatedProjectedProfit: simulatedProfit,
            ProfitDelta: profitDelta,
            BaselineEndingCash: baseEndingCash,
            SimulatedEndingCash: simulatedEndingCash,
            CashDelta: cashDelta,
            DayIndices: dayIndices,
            BaselineCumulativeProfit: baselineSeries,
            SimulatedCumulativeProfit: simulatedSeries);
    }
}
