using BuffetManager.Core.Models;

namespace BuffetManager.Core.Services;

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

public class ReorderSuggestionDto : System.ComponentModel.INotifyPropertyChanged
{
    private int _suggestedOrderQuantity;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public int CatalogItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public decimal AverageDailyConsumption { get; set; }
    public decimal EstimatedCurrentRemainingQty { get; set; }
    public decimal? DaysOfSupplyRemaining { get; set; }
    public decimal MinStockQuantity { get; set; }
    public decimal TotalPurchasedInLookback { get; set; }
    public decimal TotalWasteInLookback { get; set; }
    public decimal WastePercent { get; set; }
    public bool IsHighWasteWarning { get; set; }
    public bool IsSafeLandingStopBuy { get; set; }
    public bool HasInsufficientData { get; set; }
    public string StatusNote { get; set; } = string.Empty;
    public decimal UnitCostPrice { get; set; }

    public int SuggestedOrderQuantity
    {
        get => _suggestedOrderQuantity;
        set
        {
            if (_suggestedOrderQuantity == value) return;
            _suggestedOrderQuantity = Math.Max(0, value);
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(SuggestedOrderQuantity)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(EstimatedOrderCost)));
        }
    }

    public decimal EstimatedOrderCost => Math.Round(_suggestedOrderQuantity * UnitCostPrice, 2);
}

public class AuditLogFilterDto
{
    public string? EntityType { get; set; }
    public AuditActionType? ActionType { get; set; }
    public int? CycleId { get; set; }
    public string? SearchText { get; set; }
    public int MaxRows { get; set; } = 200;
    public int PageIndex { get; set; } = 0;
    public int PageSize { get; set; } = 50;
}
