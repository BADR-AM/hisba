using BuffetManager.Core.Models;

namespace BuffetManager.Core.Intelligence;

/// <summary>
/// المحرك الثاني: توقّع نهاية الدورة النشطة وتاريخ سداد الجمعية ورادار الهبوط الآمن (Safe Landing Mode).
/// </summary>
public static class CyclePacingService
{
    public const int SafeLandingDaysThreshold = 10;
    public const decimal SafeLandingSlowdownFactor = 0.78m;

    public static CyclePacingProjection ProjectActiveCycle(
        TrainingCycle activeCycle,
        CycleRhythmProfile profile,
        IReadOnlyList<DailySettlement> activeSettlements,
        IReadOnlyList<Invoice> activeInvoices,
        IReadOnlyList<ReturnRecord> activeReturns,
        IReadOnlyList<GameyaPayment> activePayments,
        decimal currentGameyaDebt,
        DateTime referenceDate,
        decimal? activeInventoryVarianceOverride = null)
    {
        var today = referenceDate.Date;
        var startDate = activeCycle.StartDate.Date;
        int estimatedTotalDays = Math.Max(7, profile.HistoricalAverageCycleDays);
        int elapsedDays = Math.Max(1, (today - startDate).Days + 1);
        int remainingDays = Math.Max(0, estimatedTotalDays - elapsedDays);
        decimal progressPercent = Math.Clamp(Math.Round((elapsedDays / (decimal)estimatedTotalDays) * 100m, 1), 1m, 100m);

        var sortedSettlements = activeSettlements.OrderBy(s => s.Date).ToList();
        decimal salesToDate = sortedSettlements.Sum(s => s.FloorSalesDeducted);
        decimal netCashToDate = sortedSettlements.Sum(s => s.NetCashCollected);

        decimal goodsProfit = activeInvoices
            .Where(i => i.SourceType != InvoiceSourceType.ExternalExpense)
            .Sum(i => i.ProfitMargin);
        decimal opExp = activeInvoices
            .Where(i => i.SourceType == InvoiceSourceType.ExternalExpense)
            .Sum(i => i.TotalCost);
        decimal wasteLoss = activeReturns
            .Where(r => r.SourceType == ReturnSourceType.WasteOrDamage)
            .Sum(r => r.TotalSellReturned);
        decimal gameyaReturnsMarginImpact = activeReturns
            .Where(r => r.SourceType == ReturnSourceType.Gameya)
            .Sum(r => r.TotalSellReturned - r.TotalCostReturned);
        decimal extReturnsMarginImpact = activeReturns
            .Where(r => r.SourceType == ReturnSourceType.External)
            .Sum(r => r.TotalSellReturned - r.CashRefunded);
        decimal invVariance = activeInventoryVarianceOverride ?? activeCycle.InventoryVariance ?? 0m;
        decimal netProfitToDate = goodsProfit - opExp - wasteLoss - gameyaReturnsMarginImpact - extReturnsMarginImpact + invVariance;

        CyclePhase phase = progressPercent < 20m
            ? CyclePhase.SetupFoundation
            : (progressPercent >= 75m && remainingDays <= SafeLandingDaysThreshold
                ? CyclePhase.SafeLanding
                : CyclePhase.PeakWeeklyRhythm);

        decimal baselineRatio = InterpolateLifecycleRatio(profile.LifecycleCurve, progressPercent);
        decimal realisticProfit;
        decimal spreadFactor;

        if (profile.IsColdStart || elapsedDays < 5)
        {
            // تشغيل مبكر أو دورة أولى: استيفاء خطي محافظ مع تمييز Cold-Start
            decimal dailyRate = netProfitToDate / elapsedDays;
            realisticProfit = Math.Round(dailyRate * estimatedTotalDays, 2);
            spreadFactor = 0.20m;
        }
        else
        {
            decimal paceMultiplier = baselineRatio > 0.05m ? (1m / baselineRatio) : (estimatedTotalDays / (decimal)elapsedDays);
            decimal curveProjectedSales = salesToDate * paceMultiplier;
            decimal effectiveMarginRatio = salesToDate > 0m
                ? Math.Clamp(netProfitToDate / salesToDate, 0.02m, 0.55m)
                : (profile.HistoricalMeanSales > 0m
                    ? Math.Clamp(profile.HistoricalMeanNetProfit / profile.HistoricalMeanSales, 0.05m, 0.45m)
                    : 0.18m);
            decimal profitByCurve = curveProjectedSales * effectiveMarginRatio;
            decimal linearProfit = (netProfitToDate / elapsedDays) * estimatedTotalDays;

            // مزج تدريجي يزداد ثقلاً بالوتيرة الفعلية مع تقدم الدورة
            decimal actualWeight = Math.Clamp(progressPercent / 100m, 0.25m, 0.85m);
            realisticProfit = Math.Round((profitByCurve * (1m - actualWeight * 0.4m)) + (linearProfit * (actualWeight * 0.4m)), 2);

            var nearestBucket = profile.LifecycleCurve
                .OrderBy(b => Math.Abs(b.ProgressPercent - progressPercent))
                .FirstOrDefault();
            spreadFactor = Math.Clamp(nearestBucket?.StdDevRatio ?? 0.10m, 0.06m, 0.25m);
        }

        decimal spread = Math.Abs(realisticProfit) * spreadFactor;
        decimal optimisticProfit = Math.Round(realisticProfit + spread, 2);
        decimal conservativeProfit = Math.Round(realisticProfit - spread, 2);

        DateTime projectedClosing = startDate.AddDays(estimatedTotalDays - 1);

        // تقدير تاريخ سداد دين الجمعية من متوسط الكاش الصافي اليومي
        DateTime? debtPayoffDate = null;
        if (currentGameyaDebt <= 0m)
        {
            debtPayoffDate = today;
        }
        else
        {
            decimal totalPaid = activePayments.Where(p => p.PaidFromBuffetCash).Sum(p => p.Amount);
            decimal dailyCashCapacity = elapsedDays > 0
                ? Math.Max(0m, (netCashToDate + totalPaid) / elapsedDays)
                : 0m;
            if (dailyCashCapacity > 10m)
            {
                int daysNeeded = (int)Math.Ceiling(currentGameyaDebt / dailyCashCapacity);
                if (daysNeeded <= 180)
                    debtPayoffDate = today.AddDays(daysNeeded);
            }
        }

        bool safeLandingActive = phase == CyclePhase.SafeLanding;
        string safeLandingSummary = safeLandingActive
            ? $"وضع الهبوط الآمن مفعّل (متبقي {remainingDays} يوم فقط): خفّض المشتريات وتجنب الأصناف المغطاة لتقليل الهالك عند تقفيل الدورة."
            : (phase == CyclePhase.SetupFoundation
                ? "مرحلة التأسيس (0%–20%): بناء رصيد الأرضية ومتابعة انطلاق السحب المبكر."
                : "مرحلة الذروة والانتظام: الإيقاع الأسبوعي مستقر — راقب ذروة الأيام القادمة.");

        var curvePoints = new List<CycleCurvePoint>(elapsedDays);
        decimal runningActual = 0m;
        for (int dayIdx = 1; dayIdx <= elapsedDays; dayIdx++)
        {
            var dt = startDate.AddDays(dayIdx - 1);
            runningActual += sortedSettlements.Where(s => s.Date.Date == dt).Sum(s => s.FloorSalesDeducted);
            decimal pPct = Math.Clamp((dayIdx / (decimal)estimatedTotalDays) * 100m, 1m, 100m);
            decimal ratio = InterpolateLifecycleRatio(profile.LifecycleCurve, pPct);
            decimal baseline = profile.IsColdStart ? runningActual : Math.Round(profile.HistoricalMeanSales * ratio, 2);
            curvePoints.Add(new CycleCurvePoint(dayIdx, runningActual, baseline));
        }

        return new CyclePacingProjection(
            ActiveCycleId: activeCycle.Id,
            ActiveCycleName: activeCycle.Name,
            Phase: phase,
            ElapsedDays: elapsedDays,
            EstimatedTotalDays: estimatedTotalDays,
            RemainingDays: remainingDays,
            ProgressPercent: progressPercent,
            SalesToDate: salesToDate,
            NetProfitToDate: netProfitToDate,
            ProjectedOptimisticProfit: optimisticProfit,
            ProjectedRealisticProfit: realisticProfit,
            ProjectedConservativeProfit: conservativeProfit,
            ProjectedClosingDate: projectedClosing,
            EstimatedDebtPayoffDate: debtPayoffDate,
            SafeLandingCutoffActive: safeLandingActive,
            SafeLandingSummary: safeLandingSummary,
            IsColdStartLearning: profile.IsColdStart,
            CurvePoints: curvePoints);
    }

    public static decimal InterpolateLifecycleRatio(IReadOnlyList<CycleProgressBucket> curve, decimal progressPercent)
    {
        if (curve.Count == 0)
            return Math.Clamp(progressPercent / 100m, 0.05m, 1m);

        decimal clamped = Math.Clamp(progressPercent, 0m, 100m);
        for (int i = 0; i < curve.Count; i++)
        {
            if (clamped <= curve[i].ProgressPercent)
            {
                decimal prevPct = i == 0 ? 0m : curve[i - 1].ProgressPercent;
                decimal prevRatio = i == 0 ? 0m : curve[i - 1].AverageCumulativeSalesRatio;
                decimal span = Math.Max(1m, curve[i].ProgressPercent - prevPct);
                decimal t = (clamped - prevPct) / span;
                return Math.Clamp(prevRatio + ((curve[i].AverageCumulativeSalesRatio - prevRatio) * t), 0.05m, 1m);
            }
        }

        return curve[^1].AverageCumulativeSalesRatio;
    }
}
