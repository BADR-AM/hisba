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

    // Returns (Add / Edit via ReturnWizardDialog)
    [ObservableProperty] private int _editingReturnId;
    [ObservableProperty] private ReturnSourceType _returnSourceType = ReturnSourceType.Gameya;
    [ObservableProperty] private DateTime _returnDate = DateTime.Today;
    [ObservableProperty] private string _returnDescription = string.Empty;
    [ObservableProperty] private decimal _returnCost;
    [ObservableProperty] private decimal _returnSellValue;
    [ObservableProperty] private decimal _returnCashRefunded;
    [ObservableProperty] private string _returnNotes = string.Empty;
    [ObservableProperty] private CatalogItem? _selectedReturnCatalogItem;
    [ObservableProperty] private decimal _returnQuantity = 1m;
    [ObservableProperty] private ObservableCollection<CatalogItem> _catalogItems = new();
    [ObservableProperty] private ObservableCollection<Supplier> _externalSuppliers = new();
    [ObservableProperty] private Supplier? _selectedReturnSupplier;
    [ObservableProperty] private ObservableCollection<Invoice> _cycleInvoices = new();
    [ObservableProperty] private Invoice? _selectedOriginalInvoice;
    [ObservableProperty] private ObservableCollection<ReturnLine> _returnLines = new();
    [ObservableProperty] private ObservableCollection<ReturnRecord> _returnsHistory = new();
    public bool HasReturnLines => ReturnLines.Count > 0;

    // Gameya Payments & Statement (Add / Edit via GameyaPaymentDialog)
    [ObservableProperty] private int _editingPaymentId;
    [ObservableProperty] private DateTime _paymentDate = DateTime.Today;
    [ObservableProperty] private decimal _paymentAmount;
    [ObservableProperty] private string _paymentReceiptRef = string.Empty;
    [ObservableProperty] private bool _paidFromBuffetCash = true;
    [ObservableProperty] private string _paymentNotes = string.Empty;
    [ObservableProperty] private decimal _currentGameyaDebt;
    [ObservableProperty] private ObservableCollection<GameyaPayment> _paymentsHistory = new();
    [ObservableProperty] private GameyaStatementReport _statement = new();

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;

    private decimal _editingPaymentOriginalAmount;
    private int? _editingReturnSupplierId;

    public bool IsExternalReturn => ReturnSourceType == ReturnSourceType.External;
    public bool IsGameyaReturn => ReturnSourceType == ReturnSourceType.Gameya;
    public bool IsWasteReturn => ReturnSourceType == ReturnSourceType.WasteOrDamage;
    public decimal PreviewDebtAfterPayment => Math.Max(0m, CurrentGameyaDebt + _editingPaymentOriginalAmount - PaymentAmount);

    partial void OnPaymentAmountChanged(decimal value) => OnPropertyChanged(nameof(PreviewDebtAfterPayment));
    partial void OnCurrentGameyaDebtChanged(decimal value) => OnPropertyChanged(nameof(PreviewDebtAfterPayment));

    partial void OnReturnSourceTypeChanged(ReturnSourceType value)
    {
        OnPropertyChanged(nameof(IsExternalReturn));
        OnPropertyChanged(nameof(IsGameyaReturn));
        OnPropertyChanged(nameof(IsWasteReturn));
        if (value == ReturnSourceType.External && ReturnCashRefunded == 0m && ReturnCost > 0m)
            ReturnCashRefunded = ReturnCost;
    }

    partial void OnSelectedReturnCatalogItemChanged(CatalogItem? value)
    {
        if (value == null || ReturnLines.Count > 0) return;
        ReturnDescription = $"{value.Name} ({ReturnQuantity:0.##})";
        RecalculateReturnFromCatalogItem();
    }

    partial void OnReturnQuantityChanged(decimal value)
    {
        if (SelectedReturnCatalogItem == null || ReturnLines.Count > 0) return;
        ReturnDescription = $"{SelectedReturnCatalogItem.Name} ({Math.Max(0.1m, value):0.##})";
        RecalculateReturnFromCatalogItem();
    }

    private void RecalculateReturnFromCatalogItem()
    {
        if (SelectedReturnCatalogItem == null) return;
        var qty = Math.Max(0.1m, ReturnQuantity);
        ReturnCost = Math.Round(qty * SelectedReturnCatalogItem.DefaultCostPrice, 2);
        ReturnSellValue = Math.Round(qty * SelectedReturnCatalogItem.DefaultSellPrice, 2);
        if (IsExternalReturn)
            ReturnCashRefunded = ReturnCost;
    }

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();

        CurrentGameyaDebt = await acct.ComputeGameyaDebtAtCycleEndAsync(cycle.Id);
        Statement = await acct.GetGameyaStatementAsync(cycle.Id);

        CatalogItems = new ObservableCollection<CatalogItem>(
            await db.CatalogItems.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync());

        ExternalSuppliers = new ObservableCollection<Supplier>(
            await db.Suppliers.AsNoTracking().Where(s => !s.IsGameya).OrderBy(s => s.Name).ToListAsync());

        CycleInvoices = new ObservableCollection<Invoice>(
            await db.Invoices.AsNoTracking().Include(i => i.Supplier)
                .Where(i => i.CycleId == cycle.Id && i.SourceType != InvoiceSourceType.ExternalExpense)
                .OrderByDescending(i => i.InvoiceDate)
                .ThenByDescending(i => i.Id)
                .Take(200)
                .ToListAsync());

        ReturnsHistory = new ObservableCollection<ReturnRecord>(
            await db.Returns.AsNoTracking().Include(r => r.Supplier).Include(r => r.Lines).Include(r => r.OriginalInvoice)
                .Where(r => r.CycleId == cycle.Id)
                .OrderByDescending(r => r.ReturnDate)
                .ThenByDescending(r => r.Id)
                .Take(200)
                .ToListAsync());

        PaymentsHistory = new ObservableCollection<GameyaPayment>(
            await db.GameyaPayments.AsNoTracking()
                .Where(p => p.CycleId == cycle.Id)
                .OrderByDescending(p => p.PaymentDate)
                .ThenByDescending(p => p.Id)
                .Take(200)
                .ToListAsync());
    }

    public void BeginNewReturn(ReturnSourceType initialType = ReturnSourceType.Gameya)
    {
        EditingReturnId = 0;
        _editingReturnSupplierId = null;
        ReturnSourceType = initialType;
        ReturnDate = DateTime.Today;
        SelectedReturnCatalogItem = null;
        SelectedReturnSupplier = ExternalSuppliers.FirstOrDefault();
        SelectedOriginalInvoice = null;
        ReturnQuantity = 1m;
        ReturnLines.Clear();
        OnPropertyChanged(nameof(HasReturnLines));
        ReturnDescription = string.Empty;
        ReturnCost = 0m;
        ReturnSellValue = 0m;
        ReturnCashRefunded = 0m;
        ReturnNotes = string.Empty;
        IsStatusError = false;
        StatusMessage = string.Empty;
    }

    public void BeginEditReturn(ReturnRecord record)
    {
        EditingReturnId = record.Id;
        _editingReturnSupplierId = record.SupplierId;
        ReturnSourceType = record.SourceType;
        ReturnDate = record.ReturnDate;
        SelectedReturnCatalogItem = null;
        SelectedReturnSupplier = record.SupplierId.HasValue
            ? ExternalSuppliers.FirstOrDefault(s => s.Id == record.SupplierId.Value)
            : null;
        SelectedOriginalInvoice = record.OriginalInvoiceId.HasValue
            ? CycleInvoices.FirstOrDefault(i => i.Id == record.OriginalInvoiceId.Value)
            : null;
        ReturnQuantity = 1m;
        ReturnLines = new ObservableCollection<ReturnLine>(record.Lines.Select(l => new ReturnLine
        {
            CatalogItemId = l.CatalogItemId,
            ItemName = l.ItemName,
            Quantity = l.Quantity,
            UnitCostPrice = l.UnitCostPrice,
            TotalCost = l.TotalCost,
            UnitSellPrice = l.UnitSellPrice,
            TotalSellValue = l.TotalSellValue
        }));
        OnPropertyChanged(nameof(HasReturnLines));
        ReturnDescription = record.Description;
        ReturnCost = record.TotalCostReturned;
        ReturnSellValue = record.TotalSellReturned;
        ReturnCashRefunded = record.CashRefunded;
        ReturnNotes = record.Notes ?? string.Empty;
        IsStatusError = false;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void AddReturnLine()
    {
        if (SelectedReturnCatalogItem == null)
        {
            StatusMessage = "اختر صنفاً من الكتالوج أولاً لإضافته لبنود المرتجع.";
            return;
        }
        var qty = Math.Max(0.1m, ReturnQuantity);
        var unitCost = SelectedReturnCatalogItem.DefaultCostPrice;
        var unitSell = SelectedReturnCatalogItem.DefaultSellPrice;
        ReturnLines.Add(new ReturnLine
        {
            CatalogItemId = SelectedReturnCatalogItem.Id,
            ItemName = SelectedReturnCatalogItem.Name,
            Quantity = qty,
            UnitCostPrice = unitCost,
            TotalCost = Math.Round(qty * unitCost, 2),
            UnitSellPrice = unitSell,
            TotalSellValue = Math.Round(qty * unitSell, 2)
        });
        OnPropertyChanged(nameof(HasReturnLines));
        SyncTotalsFromReturnLines();
        SelectedReturnCatalogItem = null;
        ReturnQuantity = 1m;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void RemoveReturnLine(ReturnLine? line)
    {
        if (line == null) return;
        ReturnLines.Remove(line);
        OnPropertyChanged(nameof(HasReturnLines));
        SyncTotalsFromReturnLines();
    }

    private void SyncTotalsFromReturnLines()
    {
        if (ReturnLines.Count == 0) return;
        ReturnCost = ReturnLines.Sum(l => l.TotalCost);
        ReturnSellValue = ReturnLines.Sum(l => l.TotalSellValue);
        if (IsExternalReturn)
            ReturnCashRefunded = ReturnCost;
        ReturnDescription = string.Join(" + ", ReturnLines.Select(l => $"{l.ItemName} ({l.Quantity:0.##})"));
    }

    public void BeginNewPayment()
    {
        EditingPaymentId = 0;
        _editingPaymentOriginalAmount = 0m;
        PaymentDate = DateTime.Today;
        PaymentAmount = 0m;
        PaymentReceiptRef = string.Empty;
        PaidFromBuffetCash = true;
        PaymentNotes = string.Empty;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(PreviewDebtAfterPayment));
    }

    public void BeginEditPayment(GameyaPayment payment)
    {
        EditingPaymentId = payment.Id;
        _editingPaymentOriginalAmount = payment.Amount;
        PaymentDate = payment.PaymentDate;
        PaymentAmount = payment.Amount;
        PaymentReceiptRef = payment.ReceiptRef ?? string.Empty;
        PaidFromBuffetCash = payment.PaidFromBuffetCash;
        PaymentNotes = payment.Notes ?? string.Empty;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(PreviewDebtAfterPayment));
    }

    [RelayCommand]
    private async Task SaveReturnAsync() => await SaveReturnCoreAsync();

    public async Task<bool> SaveReturnCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(ReturnDescription))
        {
            StatusMessage = "يرجى كتابة بيان المرتجع أو التالف.";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }
        if (ReturnCost < 0 || ReturnSellValue < 0 || ReturnCashRefunded < 0)
        {
            StatusMessage = "القيم لا يمكن أن تكون سالبة.";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();

            int? supplierId = null;
            if (ReturnSourceType == ReturnSourceType.Gameya)
                supplierId = (await db.Suppliers.FirstOrDefaultAsync(s => s.IsGameya))?.Id;
            else if (ReturnSourceType == ReturnSourceType.External)
                supplierId = SelectedReturnSupplier?.Id ?? _editingReturnSupplierId ?? (await db.Suppliers.FirstOrDefaultAsync(s => !s.IsGameya))?.Id;

            if (ReturnLines.Count > 0)
            {
                ReturnCost = ReturnLines.Sum(l => l.TotalCost);
                ReturnSellValue = ReturnLines.Sum(l => l.TotalSellValue);
            }

            var record = new ReturnRecord
            {
                Id = EditingReturnId,
                CycleId = cycle.Id,
                ReturnDate = ReturnDate.Date,
                SourceType = ReturnSourceType,
                SupplierId = supplierId,
                OriginalInvoiceId = SelectedOriginalInvoice?.Id,
                Description = ReturnDescription.Trim(),
                TotalCostReturned = ReturnCost,
                TotalSellReturned = ReturnSellValue,
                CashRefunded = ReturnSourceType == ReturnSourceType.External ? ReturnCashRefunded : 0m,
                Notes = string.IsNullOrWhiteSpace(ReturnNotes) ? null : ReturnNotes.Trim(),
                Lines = ReturnLines.Select(l => new ReturnLine
                {
                    CatalogItemId = l.CatalogItemId,
                    ItemName = l.ItemName,
                    Quantity = l.Quantity,
                    UnitCostPrice = l.UnitCostPrice,
                    TotalCost = l.TotalCost,
                    UnitSellPrice = l.UnitSellPrice,
                    TotalSellValue = l.TotalSellValue
                }).ToList()
            };

            await acct.RecordReturnAsync(record);
            await _appState.RefreshStateAsync();
            await LoadAsync();

            var actionWord = EditingReturnId > 0 ? "تحديث" : "تسجيل";
            BeginNewReturn();
            _appState.ShowToast($"تم {actionWord} المرتجع وتحديث الأرضية وحساب الجمعية.");
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذر حفظ المرتجع: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }
    }

    [RelayCommand]
    private async Task DeleteReturnAsync(ReturnRecord? record)
    {
        if (record == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            await acct.DeleteReturnAsync(record.Id);
            await _appState.RefreshStateAsync();
            await LoadAsync();
            _appState.ShowToast("تم حذف سجل المرتجع وإعادة احتساب الأرصدة.");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("ReturnsAndPayments.DeleteReturn", "Failed deleting return record", ex);
            IsStatusError = true;
            StatusMessage = $"تعذر حذف المرتجع: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task SavePaymentAsync() => await SavePaymentCoreAsync();

    public async Task<bool> SavePaymentCoreAsync()
    {
        if (PaymentAmount <= 0)
        {
            StatusMessage = "يرجى إدخال مبلغ سداد صحيح أكبر من صفر.";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();

            await acct.RecordGameyaPaymentAsync(new GameyaPayment
            {
                Id = EditingPaymentId,
                CycleId = cycle.Id,
                PaymentDate = PaymentDate.Date,
                Amount = PaymentAmount,
                ReceiptRef = string.IsNullOrWhiteSpace(PaymentReceiptRef) ? null : PaymentReceiptRef.Trim(),
                PaidFromBuffetCash = PaidFromBuffetCash,
                Notes = string.IsNullOrWhiteSpace(PaymentNotes) ? null : PaymentNotes.Trim()
            });

            await _appState.RefreshStateAsync();
            await LoadAsync();

            var actionWord = EditingPaymentId > 0 ? "تحديث" : "تسجيل";
            BeginNewPayment();
            _appState.ShowToast($"تم {actionWord} دفعة السداد! المتبقي للجمعية: {CurrentGameyaDebt:N2} ج.م");
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذر حفظ السداد: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }
    }

    [RelayCommand]
    private async Task DeletePaymentAsync(GameyaPayment? payment)
    {
        if (payment == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            await acct.DeleteGameyaPaymentAsync(payment.Id);
            await _appState.RefreshStateAsync();
            await LoadAsync();
            IsStatusError = false;
            StatusMessage = "تم حذف دفعة السداد وإعادة احتساب دين الجمعية.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("ReturnsAndPayments.DeletePayment", "Failed deleting Gameya payment", ex);
            IsStatusError = true;
            StatusMessage = $"تعذر حذف دفعة السداد: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }
}
