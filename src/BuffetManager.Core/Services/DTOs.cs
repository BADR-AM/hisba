using BuffetManager.Core.Models;

namespace BuffetManager.Core.Services;

public class CycleDashboardSummary
{
    public int CycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public DateTime StartDate { get; set; }
    public bool IsClosed { get; set; }

    public decimal OpeningFloor { get; set; }
    public decimal CurrentFloor { get; set; }
    public decimal OpeningGameyaDebt { get; set; }
    public decimal CurrentGameyaDebt { get; set; }

    // إحصائيات اليوم المحدد
    public decimal TodaySalesDeducted { get; set; }
    public decimal TodayExternalImmediateCost { get; set; }
    public decimal TodayOperatingExpenses { get; set; }
    public decimal TodayNetCashCollected { get; set; }
    public decimal TodayFloorAdded { get; set; }
    public decimal TodayInvoicesProfit { get; set; }

    // إحصائيات الشهر الحالي
    public decimal MonthSalesDeducted { get; set; }
    public decimal MonthExternalImmediateCost { get; set; }
    public decimal MonthNetCashCollected { get; set; }
    public decimal MonthInvoicesProfit { get; set; }
    public decimal MonthOperatingExpenses { get; set; }
    public decimal MonthNetRealProfit { get; set; }

    // إحصائيات الدورة كاملة
    public decimal TotalCycleSalesDeducted { get; set; }
    public decimal TotalCycleNetCashCollected { get; set; }
    public decimal TotalCycleGameyaPaid { get; set; }
    public decimal TotalCycleNetRealProfit { get; set; }
    public decimal AvailableCashAfterGameyaPayments => TotalCycleNetCashCollected - TotalCycleGameyaPaid;
}

public class DailyRevenueReportRow
{
    public DateTime Date { get; set; }
    public decimal GameyaInvoicesCost { get; set; }
    public decimal GameyaInvoicesSell { get; set; }
    public decimal ExternalGoodsCost { get; set; }
    public decimal ExternalGoodsSell { get; set; }
    public decimal OperatingExpenses { get; set; }
    public decimal TotalFloorAdded { get; set; }
    public decimal ReturnsSellDeducted { get; set; }
    public decimal CashRefunded { get; set; }
    public decimal FloorSalesDeducted { get; set; }
    public decimal ExternalImmediateTotal => ExternalGoodsCost + OperatingExpenses;
    public decimal NetCashCollected { get; set; }
    public decimal GameyaPaymentsMade { get; set; }
    public decimal FloorEndOfDay { get; set; }
    public decimal GameyaDebtEndOfDay { get; set; }
    public bool HasSettlementEntry { get; set; }
}

public class MonthlyDailyRevenueReport
{
    public int CycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Month { get; set; }
    public string MonthLabel { get; set; } = string.Empty;
    public List<DailyRevenueReportRow> Rows { get; set; } = new();

    public decimal TotalGameyaCost => Rows.Sum(r => r.GameyaInvoicesCost);
    public decimal TotalGameyaSell => Rows.Sum(r => r.GameyaInvoicesSell);
    public decimal TotalExternalGoodsCost => Rows.Sum(r => r.ExternalGoodsCost);
    public decimal TotalExternalGoodsSell => Rows.Sum(r => r.ExternalGoodsSell);
    public decimal TotalOperatingExpenses => Rows.Sum(r => r.OperatingExpenses);
    public decimal TotalFloorAdded => Rows.Sum(r => r.TotalFloorAdded);
    public decimal TotalReturnsDeducted => Rows.Sum(r => r.ReturnsSellDeducted);
    public decimal TotalFloorSalesDeducted => Rows.Sum(r => r.FloorSalesDeducted);
    public decimal TotalExternalImmediate => Rows.Sum(r => r.ExternalImmediateTotal);
    public decimal TotalNetCashCollected => Rows.Sum(r => r.NetCashCollected);
    public decimal TotalGameyaPayments => Rows.Sum(r => r.GameyaPaymentsMade);
}

public class CategoryProfitRow
{
    public string CategoryName { get; set; } = string.Empty;
    public bool IsProfitGroup { get; set; }
    public decimal GoodsCost { get; set; }
    public decimal ConsumablesCost { get; set; }
    public decimal TotalCost => GoodsCost + ConsumablesCost;
    public decimal TotalSellValue { get; set; }
    public decimal NetProfit => TotalSellValue - TotalCost;
    public decimal ProfitPercent => TotalCost > 0 ? Math.Round((NetProfit / TotalCost) * 100m, 1) : 0m;
}

public class GeneralProfitReport
{
    public int CycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public string PeriodLabel { get; set; } = string.Empty;
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }

    // المشتريات والتربيح
    public decimal GameyaCost { get; set; }
    public decimal GameyaSell { get; set; }
    public decimal GameyaMargin => GameyaSell - GameyaCost;

    public decimal ExternalGoodsCost { get; set; }
    public decimal ExternalGoodsSell { get; set; }
    public decimal ExternalGoodsMargin => ExternalGoodsSell - ExternalGoodsCost;

    public decimal ConsumablesCostIncluded { get; set; }
    public decimal TotalInvoicesCost => GameyaCost + ExternalGoodsCost;
    public decimal TotalInvoicesSell => GameyaSell + ExternalGoodsSell;
    public decimal GrossInvoicesProfit => TotalInvoicesSell - TotalInvoicesCost;

    // المرتجعات والهالك
    public decimal GameyaReturnsCost { get; set; }
    public decimal GameyaReturnsSell { get; set; }
    public decimal GameyaReturnsMarginImpact => GameyaReturnsSell - GameyaReturnsCost;

    public decimal ExternalReturnsCost { get; set; }
    public decimal ExternalReturnsSell { get; set; }
    public decimal ExternalReturnsCashRefunded { get; set; }
    public decimal ExternalReturnsMarginImpact => ExternalReturnsSell - ExternalReturnsCashRefunded;

    public decimal WasteSellLoss { get; set; }

    public decimal TotalReturnsProfitImpact =>
        GameyaReturnsMarginImpact + ExternalReturnsMarginImpact + WasteSellLoss;

    // المصروفات التشغيلية وفروقات الجرد
    public decimal OperatingExpensesCost { get; set; }
    public decimal InventoryAuditVariance { get; set; }

    // صافي الربح المحاسبي الحقيقي
    public decimal NetAccountingProfit =>
        GrossInvoicesProfit - TotalReturnsProfitImpact - OperatingExpensesCost + InventoryAuditVariance;

    public decimal ProfitMarginPercent =>
        TotalInvoicesCost > 0 ? Math.Round((NetAccountingProfit / TotalInvoicesCost) * 100m, 2) : 0m;

    // ملخص النقدية والأرضية للمقارنة والشفافية (الفصل عن الإيراد اليومي)
    public decimal PeriodStartFloor { get; set; }
    public decimal PeriodEndFloor { get; set; }
    public decimal TotalDailySalesDeducted { get; set; }
    public decimal TotalExternalImmediatePaid { get; set; }
    public decimal TotalNetCashCollected { get; set; }
    public decimal TotalGameyaPaid { get; set; }

    /// <summary>
    /// معادلة التحقق الشاملة = (صافي الكاش المحصل + الأرضية آخر المدة - الأرضية أول المدة) - (صافي تكلفة الجمعية)
    /// </summary>
    public decimal BalanceVerificationProfit =>
        (TotalNetCashCollected + PeriodEndFloor - PeriodStartFloor) - (GameyaCost - GameyaReturnsCost);

    public List<CategoryProfitRow> CategoryBreakdown { get; set; } = new();
}

public class GameyaStatementRow
{
    public DateTime Date { get; set; }
    public string TransactionType { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public decimal BalanceBefore { get; set; }
    public decimal DebitAdded { get; set; }     // فواتير جمعية (+)
    public decimal CreditDeducted { get; set; } // سداد أو مرتجع (-)
    public decimal BalanceAfter { get; set; }
    public string? Notes { get; set; }
}

public class GameyaStatementReport
{
    public int CycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public decimal OpeningDebt { get; set; }
    public decimal TotalInvoicesDebit { get; set; }
    public decimal TotalReturnsCredit { get; set; }
    public decimal TotalPaymentsCredit { get; set; }
    public decimal ClosingDebt { get; set; }
    public List<GameyaStatementRow> Rows { get; set; } = new();
}

public class DashboardAlert
{
    public AlertSeverity Severity { get; set; } = AlertSeverity.Info;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ActionLabel { get; set; } = string.Empty;
    public string TargetViewKey { get; set; } = string.Empty;
    public string? NavigationParameter { get; set; }
}

public class CycleComparisonDto
{
    public int CycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int ActiveDaysCount { get; set; } = 1;
    public decimal TotalSales { get; set; }
    public decimal TotalPurchasesCost { get; set; }
    public decimal OperatingExpensesCost { get; set; }
    public decimal NetProfit { get; set; }
    public decimal ProfitMarginPercent { get; set; }
    public decimal DailyAverageSales { get; set; }
    public decimal DailyAverageProfit { get; set; }
    public decimal WasteAmount { get; set; }
    public decimal WasteRatioPercent { get; set; }

    // Deltas compared to reference (earliest selected) cycle
    public bool IsReferenceCycle { get; set; }
    public decimal? SalesDeltaPercent { get; set; }
    public decimal? DailySalesDeltaPercent { get; set; }
    public decimal? NetProfitDeltaPercent { get; set; }
    public decimal? WasteRatioDeltaPoints { get; set; }
}

public class CategoryComparisonRowDto
{
    public string CategoryName { get; set; } = string.Empty;
    public int CycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public decimal TotalCost { get; set; }
    public decimal TotalSellValue { get; set; }
    public decimal NetProfit { get; set; }
    public decimal ProfitPercent { get; set; }
    public decimal? ProfitDeltaPercent { get; set; }
}

public class HighWasteItemSummaryDto
{
    public string ItemName { get; set; } = string.Empty;
    public string CycleName { get; set; } = string.Empty;
    public decimal WasteCost { get; set; }
    public decimal WasteSellValue { get; set; }
}

public class CycleComparisonReport
{
    public string ReferenceCycleName { get; set; } = string.Empty;
    public List<CycleComparisonDto> Cycles { get; set; } = new();
    public List<CategoryComparisonRowDto> CategoryRows { get; set; } = new();
    public List<HighWasteItemSummaryDto> TopWasteItems { get; set; } = new();
}

public class ReorderSuggestionDto
{
    public int CatalogItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public decimal AverageDailyConsumption { get; set; }
    public decimal EstimatedCurrentRemainingQty { get; set; }
    public decimal TotalPurchasedInLookback { get; set; }
    public decimal TotalWasteInLookback { get; set; }
    public decimal WastePercent { get; set; }
    public bool IsHighWasteWarning { get; set; }
    public bool HasInsufficientData { get; set; }
    public string StatusNote { get; set; } = string.Empty;
    public decimal UnitCostPrice { get; set; }
    public int SuggestedOrderQuantity { get; set; }
    public decimal EstimatedOrderCost => Math.Round(SuggestedOrderQuantity * UnitCostPrice, 2);
}
