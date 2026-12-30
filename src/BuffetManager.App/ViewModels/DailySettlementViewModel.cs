using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class DailySettlementViewModel : ObservableObject, IDisposable
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private CancellationTokenSource? _dayContextCts;
    private int _dayContextSeq;

    public DailySettlementViewModel(IDbContextFactory<BuffetDbContext> dbFactory, AppStateService appState)
    {
        _dbFactory = dbFactory;
        _appState = appState;
    }

    [ObservableProperty] private DateTime _selectedDate = DateTime.Today;
    [ObservableProperty] private decimal _floorSalesDeducted;
    [ObservableProperty] private string _notes = string.Empty;

    // Auto-computed daily preview
    [ObservableProperty] private decimal _gameyaCostToday;
    [ObservableProperty] private decimal _gameyaSellToday;
    [ObservableProperty] private decimal _externalGoodsCostToday;
    [ObservableProperty] private decimal _externalGoodsSellToday;
    [ObservableProperty] private decimal _operatingExpensesToday;
    [ObservableProperty] private decimal _returnsDeductedToday;
    [ObservableProperty] private decimal _cashRefundedToday;
    [ObservableProperty] private decimal _currentFloorBeforeTodaySales;
    [ObservableProperty] private decimal _previewNetCashCollected;
    [ObservableProperty] private decimal _previewFloorAfter;

    [ObservableProperty] private ObservableCollection<DailySettlement> _settlementHistory = new();
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;

    partial void OnFloorSalesDeductedChanged(decimal value) => UpdatePreview();

    partial void OnSelectedDateChanged(DateTime value)
    {
        var oldCts = _dayContextCts;
        try { oldCts?.Cancel(); } catch { }
        try { oldCts?.Dispose(); } catch { }
        var cts = _dayContextCts = new CancellationTokenSource();
        _ = LoadDayContextAsync(cts.Token);
    }

    public void Dispose()
    {
        var cts = _dayContextCts;
        _dayContextCts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    public async Task LoadAsync()
    {
        await LoadDayContextAsync();
        await LoadHistoryAsync();
    }

    private async Task LoadDayContextAsync(CancellationToken ct = default)
    {
        int seq = Interlocked.Increment(ref _dayContextSeq);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();
            var day = SelectedDate.Date;

            var dayInvoices = await db.Invoices
                .Where(i => i.CycleId == cycle.Id && i.InvoiceDate.Date == day)
                .ToListAsync(ct);

            var dayReturns = await db.Returns
                .Where(r => r.CycleId == cycle.Id && r.ReturnDate.Date == day)
                .ToListAsync(ct);

            var existingSettlement = await db.DailySettlements
                .FirstOrDefaultAsync(s => s.CycleId == cycle.Id && s.Date == day, ct);

            var floorUpToDay = await acct.ComputeFloorBalanceAsync(cycle.Id, day);

            if (ct.IsCancellationRequested || seq != Volatile.Read(ref _dayContextSeq))
                return;

            GameyaCostToday = dayInvoices.Where(i => i.SourceType == InvoiceSourceType.Gameya).Sum(i => i.TotalCost);
            GameyaSellToday = dayInvoices.Where(i => i.SourceType == InvoiceSourceType.Gameya).Sum(i => i.TotalSellValue);
            ExternalGoodsCostToday = dayInvoices.Where(i => i.SourceType == InvoiceSourceType.ExternalGoods).Sum(i => i.TotalCost);
            ExternalGoodsSellToday = dayInvoices.Where(i => i.SourceType == InvoiceSourceType.ExternalGoods).Sum(i => i.TotalSellValue);
            OperatingExpensesToday = dayInvoices.Where(i => i.SourceType == InvoiceSourceType.ExternalExpense).Sum(i => i.TotalCost);
            ReturnsDeductedToday = dayReturns.Sum(r => r.TotalSellReturned);
            CashRefundedToday = dayReturns.Where(r => r.SourceType == ReturnSourceType.External).Sum(r => r.CashRefunded);

            var existingSalesOnDay = existingSettlement?.FloorSalesDeducted ?? 0m;
            CurrentFloorBeforeTodaySales = floorUpToDay + existingSalesOnDay;

            if (existingSettlement != null)
            {
                FloorSalesDeducted = existingSettlement.FloorSalesDeducted;
                Notes = existingSettlement.Notes ?? string.Empty;
            }
            else
            {
                FloorSalesDeducted = 0m;
                Notes = string.Empty;
            }

            UpdatePreview();
        }
        catch (OperationCanceledException) { }
    }

    private void UpdatePreview()
    {
        PreviewNetCashCollected = FloorSalesDeducted - ExternalGoodsCostToday - OperatingExpensesToday + CashRefundedToday;
        PreviewFloorAfter = CurrentFloorBeforeTodaySales - FloorSalesDeducted;
    }

    private async Task LoadHistoryAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();

        var list = await db.DailySettlements
            .Where(s => s.CycleId == cycle.Id)
            .OrderByDescending(s => s.Date)
            .ToListAsync();

        SettlementHistory = new ObservableCollection<DailySettlement>(list);
    }

    [RelayCommand]
    private async Task SaveSettlementAsync()
    {
        if (FloorSalesDeducted < 0)
        {
            IsStatusError = true;
            StatusMessage = "قيمة المبيعات المخصومة لا يمكن أن تكون سالبة.";
            _appState.ShowToast(StatusMessage, isError: true);
            return;
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();

            var saved = await acct.RecordDailySettlementAsync(cycle.Id, SelectedDate.Date, FloorSalesDeducted, Notes);
            await _appState.RefreshStateAsync();
            await LoadAsync();

            IsStatusError = false;
            StatusMessage = $"تم حفظ تقفيل {SelectedDate:yyyy-MM-dd} بنجاح! صافي الكاش المستلم: {saved.NetCashCollected:N2} ج.م | الأرضية الجديدة: {saved.FloorAfter:N2} ج.م";
            _appState.ShowToast($"تم حفظ تقفيل {SelectedDate:yyyy-MM-dd} (صافي الكاش: {saved.NetCashCollected:N2} ج.م)");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("DailySettlement.Save", "Failed saving daily settlement", ex);
            IsStatusError = true;
            StatusMessage = $"تعذر حفظ التقفيل: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private void SelectForEdit(DailySettlement? settlement)
    {
        if (settlement == null) return;
        IsStatusError = false;
        SelectedDate = settlement.Date;
        StatusMessage = $"تم تحميل بيانات تقفيل {settlement.Date:yyyy-MM-dd} للتعديل.";
    }

    [RelayCommand]
    private async Task PrintThermalReceiptAsync()
    {
        try
        {
            var receipt = new ThermalReceiptData(
                Title: "إيصال التقفيل اليومي",
                BuffetName: _appState.BuffetTitle,
                Subtitle: $"تاريخ التسوية: {SelectedDate:yyyy-MM-dd}",
                Rows:
                [
                    new("الأرضية قبل مبيعات اليوم:", $"{CurrentFloorBeforeTodaySales:N2} ج.م"),
                    new("مبيعات اليوم المسحوبة:", $"{FloorSalesDeducted:N2} ج.م", IsHighlight: true),
                    new("صافي الكاش المتبقي:", $"{PreviewNetCashCollected:N2} ج.م", IsHighlight: true),
                    new("فواتير الجمعية (آجل):", $"{GameyaSellToday:N2} ج.م"),
                    new("المصاريف والفواتير الفورية:", $"{(ExternalGoodsCostToday + OperatingExpensesToday):N2} ج.م"),
                    new("الأرضية المتبقية بعد الإغلاق:", $"{PreviewFloorAfter:N2} ج.م", IsHighlight: true)
                ],
                FooterNote: string.IsNullOrWhiteSpace(Notes) ? "تمت التسوية بواسطة نظام حِسبة" : Notes);

            var res = await ThermalPrintService.PrintReceiptAsync(receipt);
            if (!res.SentToPrinter && !string.IsNullOrWhiteSpace(res.PreviewPngPath) && System.IO.File.Exists(res.PreviewPngPath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(res.PreviewPngPath) { UseShellExecute = true });
            }

            IsStatusError = false;
            StatusMessage = res.Message;
            _appState.ShowToast(res.Message);
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = $"تعذر طباعة الإيصال الحراري: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task DeleteSettlementAsync(DailySettlement? settlement)
    {
        if (settlement == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            await acct.DeleteDailySettlementAsync(settlement.Id);
            await _appState.RefreshStateAsync();
            await LoadAsync();
            IsStatusError = false;
            StatusMessage = "تم حذف التقفيل اليومي وإعادة احتساب الأرضية.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("DailySettlement.Delete", "Failed deleting daily settlement", ex);
            IsStatusError = true;
            StatusMessage = $"تعذر حذف التقفيل: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }
}
