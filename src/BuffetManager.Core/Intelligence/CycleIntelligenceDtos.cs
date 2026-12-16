using BuffetManager.Core.Models;
using BuffetManager.Core.Services;

namespace BuffetManager.Core.Intelligence;

public enum CyclePhase
{
    SetupFoundation = 0,
    PeakWeeklyRhythm = 1,
    SafeLanding = 2
}

public sealed record CycleProgressBucket(
    int BucketIndex,
    int ProgressPercent,
    decimal AverageCumulativeSalesRatio,
    decimal StdDevRatio);

public sealed record DayOfWeekDemandFactor(
    DayOfWeek DayOfWeek,
    string ArabicDayName,
    decimal Factor,
    int SampleCount);

public sealed record CycleRhythmProfile(
    int ClosedCycleCount,
    bool IsColdStart,
    int HistoricalAverageCycleDays,
    decimal HistoricalMeanSales,
    decimal HistoricalMeanNetProfit,
    IReadOnlyList<CycleProgressBucket> LifecycleCurve,
    IReadOnlyList<DayOfWeekDemandFactor> DayOfWeekFactors);

public sealed record CycleCurvePoint(
    int DayIndex,
    decimal ActualCumulativeSales,
    decimal HistoricalBaselineSales);

public sealed record CyclePacingProjection(
    int ActiveCycleId,
    string ActiveCycleName,
    CyclePhase Phase,
    int ElapsedDays,
    int EstimatedTotalDays,
    int RemainingDays,
    decimal ProgressPercent,
    decimal SalesToDate,
    decimal NetProfitToDate,
    decimal ProjectedOptimisticProfit,
    decimal ProjectedRealisticProfit,
    decimal ProjectedConservativeProfit,
    DateTime ProjectedClosingDate,
    DateTime? EstimatedDebtPayoffDate,
    bool SafeLandingCutoffActive,
    string SafeLandingSummary,
    bool IsColdStartLearning,
    IReadOnlyList<CycleCurvePoint> CurvePoints);

public sealed record PriceCreepFinding(
    int CatalogItemId,
    string ItemName,
    decimal FirstCostInWindow,
    decimal LatestCostInWindow,
    decimal CostClimbPercent,
    decimal CurrentSellPrice,
    decimal CurrentMarginPercent,
    decimal SuggestedNewSellPrice);

public sealed record CashAnomalyFinding(
    DateTime Date,
    int DayIndex,
    decimal FloorSalesDeducted,
    decimal NetCashCollected,
    decimal CashRatioPercent,
    double ZScore,
    bool MlSpikeDetected,
    string Explanation);

public sealed record WastagePatternFinding(
    string ItemName,
    int? CatalogItemId,
    int CyclesAffected,
    decimal TotalWasteCost,
    decimal ShareOfTotalWastePercent,
    string Recommendation);

public sealed record GameyaCashSuggestion(
    decimal AvailableCashNow,
    decimal AvgDailyImmediateSpend,
    decimal ReservedLiquidityBuffer,
    decimal SuggestedSafePayment,
    decimal CurrentGameyaDebt,
    string Explanation);

public sealed record DecisionBriefCard(
    int Priority,
    AlertSeverity Severity,
    string Title,
    string Description,
    string ActionLabel,
    string TargetViewKey,
    string? NavigationParameter = null);

public sealed record WhatIfScenarioInput(
    decimal MarginAdjustmentPercent = 0m,
    decimal WasteReductionPercent = 0m,
    decimal FinalWeekPurchaseAdjustmentPercent = 0m);

public sealed record WhatIfScenarioResult(
    decimal BaselineProjectedProfit,
    decimal SimulatedProjectedProfit,
    decimal ProfitDelta,
    decimal BaselineEndingCash,
    decimal SimulatedEndingCash,
    decimal CashDelta,
    IReadOnlyList<int> DayIndices,
    IReadOnlyList<double> BaselineCumulativeProfit,
    IReadOnlyList<double> SimulatedCumulativeProfit);

public sealed record CycleIntelligenceSnapshot(
    CycleRhythmProfile Rhythm,
    CyclePacingProjection Projection,
    IReadOnlyList<PriceCreepFinding> PriceCreeps,
    IReadOnlyList<CashAnomalyFinding> CashAnomalies,
    IReadOnlyList<WastagePatternFinding> WastagePatterns,
    GameyaCashSuggestion GameyaCash,
    IReadOnlyList<DecisionBriefCard> DecisionBriefs);

public interface ICycleIntelligenceService
{
    Task<CycleIntelligenceSnapshot> AnalyzeActiveCycleAsync(
        DateTime? referenceDate = null,
        CancellationToken ct = default);

    Task<WhatIfScenarioResult> SimulateWhatIfAsync(
        WhatIfScenarioInput input,
        DateTime? referenceDate = null,
        CancellationToken ct = default);
}
