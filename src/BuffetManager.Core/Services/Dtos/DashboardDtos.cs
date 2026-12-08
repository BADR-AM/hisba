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

public class DashboardAlert
{
    public AlertSeverity Severity { get; set; } = AlertSeverity.Info;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ActionLabel { get; set; } = string.Empty;
    public string TargetViewKey { get; set; } = string.Empty;
    public string? NavigationParameter { get; set; }
}
