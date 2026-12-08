using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class RecentActivityItem : ObservableObject
{
    public DateTime Date { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string AmountText { get; set; } = string.Empty;
    public bool IsPositive { get; set; }
}

public class ChartBarPoint
{
    public string DateLabel { get; set; } = string.Empty;
    public decimal NetCash { get; set; }
    public decimal FloorAdded { get; set; }
    public decimal InvoiceProfit { get; set; }
    public double NetCashHeight { get; set; }
    public double FloorAddedHeight { get; set; }
    public double ProfitHeight { get; set; }
    public string TooltipText =>
        $"التاريخ: {DateLabel}\nصافي الكاش: {NetCash:N2} ج.م\nالمضاف للأرضية: {FloorAdded:N2} ج.م\nربح الفواتير: {InvoiceProfit:N2} ج.م";
}

public partial class DashboardViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;

    public DashboardViewModel(IDbContextFactory<BuffetDbContext> dbFactory, AppStateService appState)
    {
        _dbFactory = dbFactory;
        _appState = appState;
    }

    [ObservableProperty] private CycleDashboardSummary _summary = new();
    [ObservableProperty] private ObservableCollection<ChartBarPoint> _chartPoints = new();
    [ObservableProperty] private bool _hasChartData;
    [ObservableProperty] private ObservableCollection<RecentActivityItem> _recentActivities = new();
    [ObservableProperty] private bool _isBusy;

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();

            Summary = await acct.GetDashboardSummaryAsync(cycle.Id, DateTime.Today);

            var report = await acct.GetMonthlyDailyRevenueReportAsync(cycle.Id, DateTime.Today.Year, DateTime.Today.Month);
            var recentRows = report.Rows.TakeLast(12).ToList();

            decimal maxVal = 1m;
            foreach (var r in recentRows)
            {
                var p = r.GameyaInvoicesSell - r.GameyaInvoicesCost + r.ExternalGoodsSell - r.ExternalGoodsCost;
                maxVal = Math.Max(maxVal, Math.Max(Math.Max(r.NetCashCollected, r.TotalFloorAdded), p));
            }

            const double maxChartHeight = 195.0;
            var points = new List<ChartBarPoint>();
            foreach (var r in recentRows)
            {
                var prof = r.GameyaInvoicesSell - r.GameyaInvoicesCost + r.ExternalGoodsSell - r.ExternalGoodsCost;
                points.Add(new ChartBarPoint
                {
                    DateLabel = r.Date.ToString("MM/dd"),
                    NetCash = r.NetCashCollected,
                    FloorAdded = r.TotalFloorAdded,
                    InvoiceProfit = prof,
                    NetCashHeight = r.NetCashCollected > 0 ? Math.Max(8, (double)(r.NetCashCollected / maxVal) * maxChartHeight) : 4,
                    FloorAddedHeight = r.TotalFloorAdded > 0 ? Math.Max(8, (double)(r.TotalFloorAdded / maxVal) * maxChartHeight) : 4,
                    ProfitHeight = prof > 0 ? Math.Max(8, (double)(prof / maxVal) * maxChartHeight) : 4
                });
            }

            ChartPoints = new ObservableCollection<ChartBarPoint>(points);
            HasChartData = points.Count > 0;

            var activities = new List<RecentActivityItem>();
            var latestInvoices = await db.Invoices
                .Where(i => i.CycleId == cycle.Id)
                .OrderByDescending(i => i.InvoiceDate)
                .ThenByDescending(i => i.Id)
                .Take(6)
                .ToListAsync();

            foreach (var inv in latestInvoices)
            {
                var label = inv.SourceType switch
                {
                    InvoiceSourceType.Gameya => "فاتورة جمعية",
                    InvoiceSourceType.ExternalGoods => "فاتورة خارجية",
                    _ => "مصروف تشغيلي"
                };
                activities.Add(new RecentActivityItem
                {
                    Date = inv.InvoiceDate,
                    Type = label,
                    Details = inv.SourceType == InvoiceSourceType.ExternalExpense
                        ? $"مصروف فوري ({inv.StatementNumber ?? inv.ReceiptNumber ?? "#" + inv.Id})"
                        : $"بيان {inv.StatementNumber ?? "-"} | تكلفة {inv.TotalCost:N2} ← متربح {inv.TotalSellValue:N2}",
                    AmountText = inv.SourceType == InvoiceSourceType.ExternalExpense
                        ? $"\u200E-{inv.TotalCost:N2} ج.م"
                        : $"\u200E+{inv.TotalSellValue:N2} ج.م",
                    IsPositive = inv.SourceType != InvoiceSourceType.ExternalExpense
                });
            }

            var latestSettlements = await db.DailySettlements
                .Where(s => s.CycleId == cycle.Id)
                .OrderByDescending(s => s.Date)
                .Take(4)
                .ToListAsync();

            foreach (var st in latestSettlements)
            {
                activities.Add(new RecentActivityItem
                {
                    Date = st.Date,
                    Type = "تقفيل يومي",
                    Details = $"مبيعات {st.FloorSalesDeducted:N2} | كاش {st.NetCashCollected:N2}",
                    AmountText = $"\u200E{st.NetCashCollected:N2} ج.م",
                    IsPositive = true
                });
            }

            RecentActivities = new ObservableCollection<RecentActivityItem>(
                activities.OrderByDescending(a => a.Date).Take(8));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void GoToPage(string tag) => _appState.RequestNavigate(tag);
}
