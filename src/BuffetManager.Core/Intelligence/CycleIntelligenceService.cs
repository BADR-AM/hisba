using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Intelligence;

/// <summary>
/// الواجهة الموحدة لمحرك «عقل حِسبة» (CycleIntelligenceEngine): تنسق المحركات الخمسة وتبني موجز القرارات اليومي.
/// </summary>
public sealed class CycleIntelligenceService : ICycleIntelligenceService
{
    private readonly BuffetDbContext _db;

    public CycleIntelligenceService(BuffetDbContext db)
    {
        _db = db;
    }

    public async Task<CycleIntelligenceSnapshot> AnalyzeActiveCycleAsync(
        DateTime? referenceDate = null,
        CancellationToken ct = default)
    {
        var today = (referenceDate ?? DateTime.Today).Date;
        var ledger = new CoreLedgerService(_db);
        var activeCycle = await ledger.GetOrCreateActiveCycleAsync();

        var allCycles = await _db.TrainingCycles
            .AsNoTracking()
            .OrderBy(c => c.StartDate)
            .ToListAsync(ct);
        var closedCycles = allCycles.Where(c => c.IsClosed && c.Id != activeCycle.Id).ToList();

        var allSettlements = await _db.DailySettlements.AsNoTracking().ToListAsync(ct);
        var allInvoices = await _db.Invoices.AsNoTracking().ToListAsync(ct);
        var allReturns = await _db.Returns.AsNoTracking().ToListAsync(ct);

        var activeSettlements = allSettlements.Where(s => s.CycleId == activeCycle.Id).ToList();
        var activeInvoices = allInvoices.Where(i => i.CycleId == activeCycle.Id).ToList();
        var activeReturns = allReturns.Where(r => r.CycleId == activeCycle.Id).ToList();
        var activePayments = await _db.GameyaPayments
            .AsNoTracking()
            .Where(p => p.CycleId == activeCycle.Id)
            .ToListAsync(ct);

        var activeAuditsVariance = (await _db.InventoryAudits
            .AsNoTracking()
            .Where(a => a.CycleId == activeCycle.Id && !a.IsDraft)
            .Select(a => a.Variance)
            .ToListAsync(ct)).Sum();

        decimal currentDebt = await ledger.ComputeGameyaDebtAtCycleEndAsync(activeCycle.Id);

        var rhythm = CycleRhythmProfiler.BuildProfile(closedCycles, allSettlements, allInvoices, allReturns);
        var projection = CyclePacingService.ProjectActiveCycle(
            activeCycle, rhythm, activeSettlements, activeInvoices, activeReturns, activePayments, currentDebt, today, activeAuditsVariance);

        var activeCatalog = await _db.CatalogItems
            .AsNoTracking()
            .Where(c => c.IsActive)
            .ToListAsync(ct);
        var priceHistories = await _db.CatalogPriceHistories
            .AsNoTracking()
            .Where(h => h.RecordedAt >= today.AddDays(-120))
            .ToListAsync(ct);
        var priceCreeps = PatternAndAnomalyDetector.DetectPriceCreep(activeCatalog, priceHistories);

        var cashAnomalies = PatternAndAnomalyDetector.DetectCashAnomalies(activeCycle, activeSettlements);

        var returnLines = await _db.ReturnLines
            .Include(l => l.ReturnRecord)
            .AsNoTracking()
            .ToListAsync(ct);
        var auditLines = await _db.InventoryAuditLines
            .Include(l => l.InventoryAudit)
            .AsNoTracking()
            .ToListAsync(ct);
        var wastagePatterns = PatternAndAnomalyDetector.DetectWastagePatterns(returnLines, auditLines);

        decimal totalSalesDeducted = activeSettlements.Sum(s => s.FloorSalesDeducted);
        decimal totalExtImmediatePaid = activeInvoices
            .Where(i => i.SourceType == InvoiceSourceType.ExternalGoods || i.SourceType == InvoiceSourceType.ExternalExpense)
            .Sum(i => i.TotalCost);
        decimal extCashRefunds = activeReturns
            .Where(r => r.SourceType == ReturnSourceType.External)
            .Sum(r => r.CashRefunded);
        decimal totalPaidFromCash = activePayments.Where(p => p.PaidFromBuffetCash).Sum(p => p.Amount);
        decimal availableCash = Math.Max(0m, totalSalesDeducted - totalExtImmediatePaid + extCashRefunds - totalPaidFromCash);
        var gameyaCash = PatternAndAnomalyDetector.ComputeSafeGameyaPayment(
            availableCash, currentDebt, activeInvoices, today);

        var briefs = BuildDailyDecisionBriefs(rhythm, projection, priceCreeps, cashAnomalies, wastagePatterns, gameyaCash, today);

        return new CycleIntelligenceSnapshot(
            Rhythm: rhythm,
            Projection: projection,
            PriceCreeps: priceCreeps,
            CashAnomalies: cashAnomalies,
            WastagePatterns: wastagePatterns,
            GameyaCash: gameyaCash,
            DecisionBriefs: briefs);
    }

    public async Task<WhatIfScenarioResult> SimulateWhatIfAsync(
        WhatIfScenarioInput input,
        DateTime? referenceDate = null,
        CancellationToken ct = default)
    {
        var today = (referenceDate ?? DateTime.Today).Date;
        var snap = await AnalyzeActiveCycleAsync(today, ct);
        var wasteToDate = (await _db.Returns
            .Where(r => r.CycleId == snap.Projection.ActiveCycleId && r.SourceType == ReturnSourceType.WasteOrDamage)
            .Select(r => new { r.TotalSellReturned, r.TotalCostReturned })
            .ToListAsync(ct))
            .Sum(r => r.TotalSellReturned > 0m ? r.TotalSellReturned : r.TotalCostReturned);
        var purchasesToDate = (await _db.Invoices
            .Where(i => i.CycleId == snap.Projection.ActiveCycleId && i.SourceType != InvoiceSourceType.ExternalExpense)
            .Select(i => i.TotalCost)
            .ToListAsync(ct))
            .Sum();

        return WhatIfSimulatorService.Simulate(
            snap.Projection,
            wasteToDate,
            snap.GameyaCash.AvailableCashNow,
            input,
            purchasesToDate);
    }

    private static List<DecisionBriefCard> BuildDailyDecisionBriefs(
        CycleRhythmProfile rhythm,
        CyclePacingProjection projection,
        IReadOnlyList<PriceCreepFinding> priceCreeps,
        IReadOnlyList<CashAnomalyFinding> cashAnomalies,
        IReadOnlyList<WastagePatternFinding> wastagePatterns,
        GameyaCashSuggestion gameyaCash,
        DateTime today)
    {
        var candidates = new List<DecisionBriefCard>();

        if (cashAnomalies.Count > 0)
        {
            var top = cashAnomalies[0];
            candidates.Add(new DecisionBriefCard(
                Priority: 100,
                Severity: AlertSeverity.Critical,
                Title: "شذوذ في نسبة الكاش اليومي",
                Description: top.Explanation,
                ActionLabel: "مراجعة التقفيلات",
                TargetViewKey: "DailySettlement",
                NavigationParameter: null));
        }

        if (priceCreeps.Count > 0)
        {
            var creep = priceCreeps[0];
            candidates.Add(new DecisionBriefCard(
                Priority: 90,
                Severity: AlertSeverity.Warning,
                Title: $"زحف سعري في «{creep.ItemName}» (+{creep.CostClimbPercent:N1}%)",
                Description: $"التكلفة صعدت من {creep.FirstCostInWindow:N2} إلى {creep.LatestCostInWindow:N2} ج.م والهامش {creep.CurrentMarginPercent:N1}% — السعر المقترح {creep.SuggestedNewSellPrice:N2} ج.م.",
                ActionLabel: "تعديل السعر",
                TargetViewKey: "Catalog",
                NavigationParameter: "PriceSpike"));
        }

        if (projection.SafeLandingCutoffActive)
        {
            candidates.Add(new DecisionBriefCard(
                Priority: 85,
                Severity: AlertSeverity.Warning,
                Title: $"تفعيل الهبوط الآمن (متبقي {projection.RemainingDays} يوم)",
                Description: projection.SafeLandingSummary,
                ActionLabel: "مقترح الشراء الذكي",
                TargetViewKey: "Catalog",
                NavigationParameter: "Reorder"));
        }

        var tomorrow = today.AddDays(1).DayOfWeek;
        var tomorrowFactor = rhythm.DayOfWeekFactors.FirstOrDefault(d => d.DayOfWeek == tomorrow);
        if (tomorrowFactor is { SampleCount: >= 3, Factor: >= 1.15m })
        {
            int pctMore = (int)Math.Round((tomorrowFactor.Factor - 1m) * 100m);
            candidates.Add(new DecisionBriefCard(
                Priority: 78,
                Severity: AlertSeverity.Info,
                Title: $"ذروة متوقعة غداً ({tomorrowFactor.ArabicDayName}: +{pctMore}%)",
                Description: $"تاريخياً مبيعات {tomorrowFactor.ArabicDayName} أعلى بنسبة {pctMore}% — راجع رصيد الأصناف سريعة السحب قبل الغد.",
                ActionLabel: "فحص الطلبية",
                TargetViewKey: "Catalog",
                NavigationParameter: "Reorder"));
        }

        if (wastagePatterns.Count > 0)
        {
            var topWaste = wastagePatterns[0];
            candidates.Add(new DecisionBriefCard(
                Priority: 72,
                Severity: AlertSeverity.Warning,
                Title: $"بصمة هالك متكرر: «{topWaste.ItemName}»",
                Description: topWaste.Recommendation,
                ActionLabel: "فتح المرتجعات",
                TargetViewKey: "Returns",
                NavigationParameter: null));
        }

        if (gameyaCash.SuggestedSafePayment >= 500m)
        {
            candidates.Add(new DecisionBriefCard(
                Priority: 65,
                Severity: AlertSeverity.Info,
                Title: $"فرصة سداد آمن للجمعية: {gameyaCash.SuggestedSafePayment:N0} ج.م",
                Description: gameyaCash.Explanation,
                ActionLabel: "سداد الجمعية",
                TargetViewKey: "Returns",
                NavigationParameter: null));
        }

        string paceTitle = projection.IsColdStartLearning
            ? $"الدورة الأولى قيد التعلم (اليوم {projection.ElapsedDays})"
            : $"مسار الدورة ({projection.ElapsedDays}/{projection.EstimatedTotalDays} يوم): ربح متوقع {projection.ProjectedRealisticProfit:N0} ج.م";
        string paceDesc = projection.IsColdStartLearning
            ? "تُبنى منحنيات المقارنة تلقائياً فور إغلاق أول دورة؛ حالياً يتم رصد الأسعار والسيولة بشكل مباشر."
            : $"النطاق المتوقع: {projection.ProjectedConservativeProfit:N0} إلى {projection.ProjectedOptimisticProfit:N0} ج.م" +
              (projection.EstimatedDebtPayoffDate.HasValue
                  ? $" • توقع تغطية دين الجمعية: {projection.EstimatedDebtPayoffDate.Value:yyyy-MM-dd}"
                  : string.Empty);

        candidates.Add(new DecisionBriefCard(
            Priority: 50,
            Severity: AlertSeverity.Info,
            Title: paceTitle,
            Description: paceDesc,
            ActionLabel: "عرض المنحنى",
            TargetViewKey: "Reports",
            NavigationParameter: "Intelligence"));

        return candidates
            .OrderByDescending(c => c.Priority)
            .Take(3)
            .ToList();
    }
}
