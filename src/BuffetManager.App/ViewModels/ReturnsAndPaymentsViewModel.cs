using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class ReturnsAndPaymentsViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;

    public ReturnsAndPaymentsViewModel(IDbContextFactory<BuffetDbContext> dbFactory, AppStateService appState)
    {
        _dbFactory = dbFactory;
        _appState = appState;
    }

    // Tab 1: Returns
    [ObservableProperty] private ReturnSourceType _returnSourceType = ReturnSourceType.Gameya;
    [ObservableProperty] private DateTime _returnDate = DateTime.Today;
    [ObservableProperty] private string _returnDescription = string.Empty;
    [ObservableProperty] private decimal _returnCost;
    [ObservableProperty] private decimal _returnSellValue;
    [ObservableProperty] private decimal _returnCashRefunded;
    [ObservableProperty] private string _returnNotes = string.Empty;
    [ObservableProperty] private ObservableCollection<ReturnRecord> _returnsHistory = new();

    // Tab 2: Gameya Payments & Statement
    [ObservableProperty] private DateTime _paymentDate = DateTime.Today;
    [ObservableProperty] private decimal _paymentAmount;
    [ObservableProperty] private string _paymentReceiptRef = string.Empty;
    [ObservableProperty] private bool _paidFromBuffetCash = true;
    [ObservableProperty] private string _paymentNotes = string.Empty;
    [ObservableProperty] private decimal _currentGameyaDebt;
    [ObservableProperty] private ObservableCollection<GameyaPayment> _paymentsHistory = new();
    [ObservableProperty] private GameyaStatementReport _statement = new();

    [ObservableProperty] private string _statusMessage = string.Empty;

    public bool IsExternalReturn => ReturnSourceType == ReturnSourceType.External;
    public bool IsGameyaReturn => ReturnSourceType == ReturnSourceType.Gameya;

    partial void OnReturnSourceTypeChanged(ReturnSourceType value)
    {
        OnPropertyChanged(nameof(IsExternalReturn));
        OnPropertyChanged(nameof(IsGameyaReturn));
    }

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();

        CurrentGameyaDebt = await acct.ComputeGameyaDebtAtCycleEndAsync(cycle.Id);
        Statement = await acct.GetGameyaStatementAsync(cycle.Id);

        ReturnsHistory = new ObservableCollection<ReturnRecord>(
            await db.Returns.Include(r => r.Supplier)
                .Where(r => r.CycleId == cycle.Id)
                .OrderByDescending(r => r.ReturnDate)
                .ThenByDescending(r => r.Id)
                .ToListAsync());

        PaymentsHistory = new ObservableCollection<GameyaPayment>(
            await db.GameyaPayments
                .Where(p => p.CycleId == cycle.Id)
                .OrderByDescending(p => p.PaymentDate)
                .ThenByDescending(p => p.Id)
                .ToListAsync());
    }

    [RelayCommand]
    private async Task SaveReturnAsync()
    {
        if (string.IsNullOrWhiteSpace(ReturnDescription))
        {
            StatusMessage = "يرجى كتابة بيان المرتجع أو التالف.";
            return;
        }
        if (ReturnCost < 0 || ReturnSellValue < 0)
        {
            StatusMessage = "القيم لا يمكن أن تكون سالبة.";
            return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();

        int? supplierId = null;
        if (ReturnSourceType == ReturnSourceType.Gameya)
            supplierId = (await db.Suppliers.FirstOrDefaultAsync(s => s.IsGameya))?.Id;
        else if (ReturnSourceType == ReturnSourceType.External)
            supplierId = (await db.Suppliers.FirstOrDefaultAsync(s => !s.IsGameya))?.Id;

        var record = new ReturnRecord
        {
            CycleId = cycle.Id,
            ReturnDate = ReturnDate.Date,
            SourceType = ReturnSourceType,
            SupplierId = supplierId,
            Description = ReturnDescription.Trim(),
            TotalCostReturned = ReturnCost,
            TotalSellReturned = ReturnSellValue,
            CashRefunded = ReturnSourceType == ReturnSourceType.External ? ReturnCashRefunded : 0m,
            Notes = string.IsNullOrWhiteSpace(ReturnNotes) ? null : ReturnNotes.Trim()
        };

        await acct.RecordReturnAsync(record);
        await _appState.RefreshStateAsync();
        await LoadAsync();

        ReturnDescription = string.Empty;
        ReturnCost = 0m;
        ReturnSellValue = 0m;
        ReturnCashRefunded = 0m;
        ReturnNotes = string.Empty;
        StatusMessage = "تم تسجيل المرتجع وتحديث الأرضية وحساب الجمعية.";
    }

    [RelayCommand]
    private async Task DeleteReturnAsync(ReturnRecord? record)
    {
        if (record == null) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        await acct.DeleteReturnAsync(record.Id);
        await _appState.RefreshStateAsync();
        await LoadAsync();
        StatusMessage = "تم حذف سجل المرتجع.";
    }

    [RelayCommand]
    private async Task SavePaymentAsync()
    {
        if (PaymentAmount <= 0)
        {
            StatusMessage = "يرجى إدخال مبلغ سداد صحيح أكبر من صفر.";
            return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();

        await acct.RecordGameyaPaymentAsync(new GameyaPayment
        {
            CycleId = cycle.Id,
            PaymentDate = PaymentDate.Date,
            Amount = PaymentAmount,
            ReceiptRef = string.IsNullOrWhiteSpace(PaymentReceiptRef) ? null : PaymentReceiptRef.Trim(),
            PaidFromBuffetCash = PaidFromBuffetCash,
            Notes = string.IsNullOrWhiteSpace(PaymentNotes) ? null : PaymentNotes.Trim()
        });

        await _appState.RefreshStateAsync();
        await LoadAsync();

        PaymentAmount = 0m;
        PaymentReceiptRef = string.Empty;
        PaymentNotes = string.Empty;
        StatusMessage = $"تم تسجيل دفعة السداد للجمعية! المتبقي حالياً: {CurrentGameyaDebt:N2} ج.م";
    }

    [RelayCommand]
    private async Task DeletePaymentAsync(GameyaPayment? payment)
    {
        if (payment == null) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        await acct.DeleteGameyaPaymentAsync(payment.Id);
        await _appState.RefreshStateAsync();
        await LoadAsync();
        StatusMessage = "تم حذف دفعة السداد وإعادة احتساب دين الجمعية.";
    }
}
