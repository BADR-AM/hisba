using System.Collections.ObjectModel;
using System.IO;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class InvoiceLineVm : ObservableObject
{
    private bool _isUpdating;
    public Action? TotalsChanged { get; set; }

    public int? CatalogItemId { get; set; }

    [ObservableProperty] private string _itemName = string.Empty;
    [ObservableProperty] private int? _categoryId;
    [ObservableProperty] private decimal _quantity = 1m;
    [ObservableProperty] private decimal _unitCostPrice;
    [ObservableProperty] private decimal _totalCost;
    [ObservableProperty] private PricingMode _pricingMode = PricingMode.UnitBased;
    [ObservableProperty] private int _unitsPerPack = 1;
    [ObservableProperty] private decimal _unitSellPrice;
    [ObservableProperty] private decimal _sellPricePerPack;
    [ObservableProperty] private decimal _totalSellValue;
    [ObservableProperty] private decimal _lineProfit;

    public bool IsUnitBased => PricingMode == PricingMode.UnitBased;
    public bool IsConsumable => PricingMode == PricingMode.ConsumableZero;

    partial void OnQuantityChanged(decimal value) => RecalculateFromUnitInputs();
    partial void OnUnitCostPriceChanged(decimal value) => RecalculateFromUnitInputs();
    partial void OnUnitsPerPackChanged(int value) => RecalculateFromUnitInputs();
    partial void OnUnitSellPriceChanged(decimal value) => RecalculateFromUnitInputs();

    partial void OnPricingModeChanged(PricingMode value)
    {
        OnPropertyChanged(nameof(IsUnitBased));
        OnPropertyChanged(nameof(IsConsumable));
        RecalculateFromUnitInputs();
    }

    partial void OnTotalSellValueChanged(decimal value)
    {
        if (_isUpdating) return;
        _isUpdating = true;
        try
        {
            if (PricingMode == PricingMode.ConsumableZero)
            {
                TotalSellValue = 0m;
                SellPricePerPack = 0m;
                UnitSellPrice = 0m;
            }
            else if (Quantity > 0)
            {
                var perPack = Math.Round(value / Quantity, 2);
                SellPricePerPack = perPack;
                if (PricingMode == PricingMode.UnitBased && UnitsPerPack > 0)
                    UnitSellPrice = Math.Round(perPack / UnitsPerPack, 2);
                else
                {
                    PricingMode = PricingMode.DirectPrice;
                    UnitSellPrice = perPack;
                }
            }
            LineProfit = TotalSellValue - TotalCost;
            TotalsChanged?.Invoke();
        }
        finally
        {
            _isUpdating = false;
        }
    }

    public void RecalculateFromUnitInputs()
    {
        if (_isUpdating) return;
        _isUpdating = true;
        try
        {
            var model = new InvoiceLine
            {
                Quantity = Quantity,
                UnitCostPrice = UnitCostPrice,
                PricingMode = PricingMode,
                UnitsPerPack = UnitsPerPack,
                UnitSellPrice = UnitSellPrice
            };
            AccountingService.ComputeLineTotals(model, InvoiceSourceType.Gameya);
            TotalCost = model.TotalCost;
            SellPricePerPack = model.SellPricePerPack;
            TotalSellValue = model.TotalSellValue;
            LineProfit = model.LineProfit;
            TotalsChanged?.Invoke();
        }
        finally
        {
            _isUpdating = false;
        }
    }

    public void ApplyCatalogItem(CatalogItem item)
    {
        _isUpdating = true;
        try
        {
            CatalogItemId = item.Id;
            ItemName = item.Name;
            CategoryId = item.CategoryId;
            PricingMode = item.PricingMode;
            UnitsPerPack = Math.Max(1, item.UnitsPerPack);
            if (UnitCostPrice == 0m) UnitCostPrice = item.DefaultCostPrice;
            UnitSellPrice = item.PricingMode == PricingMode.DirectPrice
                ? item.DefaultSellPrice
                : item.DefaultUnitSellPrice;
        }
        finally
        {
            _isUpdating = false;
        }
        RecalculateFromUnitInputs();
    }
}

public partial class InvoicesViewModel : ObservableObject, IDisposable
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private readonly GeminiInvoiceScannerService _scanner;
    private readonly OfflineScanQueueService _scanQueue;
    private int? _pendingSourceJobId;
    private int? _pendingSourceInboxId;
    private int _historyLoadSeq;

    public InvoicesViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        AppStateService appState,
        GeminiInvoiceScannerService scanner,
        OfflineScanQueueService scanQueue)
    {
        _dbFactory = dbFactory;
        _appState = appState;
        _scanner = scanner;
        _scanQueue = scanQueue;
    }

    public event Action<int, string>? ValidationFailedFocusRequested;
    public event Action<PendingScanJob>? ReviewJobRequested;

    [ObservableProperty] private ObservableCollection<Supplier> _suppliers = new();
    [ObservableProperty] private ObservableCollection<CatalogItem> _catalogItems = new();
    [ObservableProperty] private ObservableCollection<ItemCategory> _categories = new();
    [ObservableProperty] private ObservableCollection<InvoiceLineVm> _lines = new();
    [ObservableProperty] private InvoiceLineVm? _selectedLine;
    [ObservableProperty] private ObservableCollection<Invoice> _invoiceHistory = new();
    [ObservableProperty] private ObservableCollection<MobileInboxItem> _pendingMobileInbox = new();
    [ObservableProperty] private bool _hasMobileInbox;
    [ObservableProperty] private ObservableCollection<PendingScanJob> _pendingScanJobs = new();
    [ObservableProperty] private int _pendingScanJobsCount;
    [ObservableProperty] private bool _hasPendingScanJobs;
    [ObservableProperty] private bool _isProcessingQueue;

    // Header fields
    [ObservableProperty] private int _editingInvoiceId;
    [ObservableProperty] private InvoiceSourceType _sourceType = InvoiceSourceType.Gameya;
    [ObservableProperty] private Supplier? _selectedSupplier;
    [ObservableProperty] private DateTime _invoiceDate = DateTime.Today;
    [ObservableProperty] private string _statementNumber = string.Empty;
    [ObservableProperty] private string _receiptNumber = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private string? _imagePath;

    // Fast entry line bar
    [ObservableProperty] private CatalogItem? _selectedCatalogItem;
    [ObservableProperty] private string _quickItemName = string.Empty;
    [ObservableProperty] private decimal _quickQty = 1m;
    [ObservableProperty] private decimal _quickUnitCost;
    [ObservableProperty] private PricingMode _quickPricingMode = PricingMode.UnitBased;
    [ObservableProperty] private int _quickUnitsPerPack = 1;
    [ObservableProperty] private decimal _quickUnitSellPrice;
    [ObservableProperty] private ItemCategory? _quickCategory;

    // Live totals
    [ObservableProperty] private decimal _totalCost;
    [ObservableProperty] private decimal _totalSellValue;
    [ObservableProperty] private decimal _profitMargin;
    [ObservableProperty] private decimal _debtBefore;
    [ObservableProperty] private decimal _debtAfter;

    // Filters & status
    [ObservableProperty] private ObservableCollection<TrainingCycle> _historyCycles = new();
    [ObservableProperty] private TrainingCycle? _selectedHistoryCycle;
    [ObservableProperty] private string _historySearchText = string.Empty;
    [ObservableProperty] private string _historySourceFilter = "الكل";
    [ObservableProperty] private int _historyPageIndex;
    [ObservableProperty] private int _historyTotalCount;
    [ObservableProperty] private bool _showAllHistoryInCycle;
    [ObservableProperty] private string _historySummaryText = "0 فاتورة";
    public int HistoryPageSize => 50;
    public int HistoryTotalPages => Math.Max(1, (int)Math.Ceiling(HistoryTotalCount / (double)HistoryPageSize));
    public bool CanGoPrevHistoryPage => !ShowAllHistoryInCycle && HistoryPageIndex > 0;
    public bool CanGoNextHistoryPage => !ShowAllHistoryInCycle && HistoryPageIndex + 1 < HistoryTotalPages;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _updateCatalogOnSave = true;
    [ObservableProperty] private bool _isScanningImage;
    [ObservableProperty] private InvoiceLineVm? _editingLine;
    private bool _isLoadingCycles;
    private CancellationTokenSource? _historySearchCts;

    public List<string> AvailableSourceFilters { get; } = new()
    {
        "الكل",
        "جمعية (آجل)",
        "خارجية بضاعة",
        "مصروف تشغيلي"
    };

    public bool IsEditingLine => EditingLine != null;
    public bool QuickIsUnitBased => !IsExpenseOnly && QuickPricingMode == PricingMode.UnitBased;
    public bool QuickIsConsumable => IsExpenseOnly || QuickPricingMode == PricingMode.ConsumableZero;
    public decimal QuickPreviewCostTotal => Math.Round((QuickQty > 0 ? QuickQty : 1m) * QuickUnitCost, 2);
    public decimal QuickPreviewSellTotal
    {
        get
        {
            if (QuickIsConsumable) return 0m;
            var qty = QuickQty > 0 ? QuickQty : 1m;
            var units = QuickPricingMode == PricingMode.UnitBased ? Math.Max(1, QuickUnitsPerPack) : 1;
            return Math.Round(qty * units * QuickUnitSellPrice, 2);
        }
    }
    public decimal QuickPreviewProfit => QuickPreviewSellTotal - QuickPreviewCostTotal;

    public bool IsExpenseOnly => SourceType == InvoiceSourceType.ExternalExpense;
    public bool IsGameya => SourceType == InvoiceSourceType.Gameya;

    partial void OnHistorySourceFilterChanged(string value)
    {
        HistoryPageIndex = 0;
        _ = LoadHistoryAsync();
    }

    partial void OnSelectedHistoryCycleChanged(TrainingCycle? value)
    {
        if (!_isLoadingCycles)
        {
            HistoryPageIndex = 0;
            _ = LoadHistoryAsync();
        }
    }

    partial void OnShowAllHistoryInCycleChanged(bool value)
    {
        HistoryPageIndex = 0;
        _ = LoadHistoryAsync();
    }

    partial void OnHistorySearchTextChanged(string value)
    {
        HistoryPageIndex = 0;
        var oldCts = _historySearchCts;
        try { oldCts?.Cancel(); } catch { }
        try { oldCts?.Dispose(); } catch { }
        var cts = _historySearchCts = new CancellationTokenSource();
        _ = DebouncedHistorySearchAsync(cts.Token);
    }

    public void Dispose()
    {
        var cts = _historySearchCts;
        _historySearchCts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    private async Task DebouncedHistorySearchAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(220, ct);
            if (!ct.IsCancellationRequested)
                await LoadHistoryAsync();
        }
        catch (OperationCanceledException) { }
    }

    partial void OnEditingLineChanged(InvoiceLineVm? value) => OnPropertyChanged(nameof(IsEditingLine));

    partial void OnQuickQtyChanged(decimal value) => NotifyQuickPreviewChanged();
    partial void OnQuickUnitCostChanged(decimal value) => NotifyQuickPreviewChanged();
    partial void OnQuickUnitsPerPackChanged(int value) => NotifyQuickPreviewChanged();
    partial void OnQuickUnitSellPriceChanged(decimal value) => NotifyQuickPreviewChanged();
    partial void OnQuickPricingModeChanged(PricingMode value)
    {
        OnPropertyChanged(nameof(QuickIsUnitBased));
        OnPropertyChanged(nameof(QuickIsConsumable));
        NotifyQuickPreviewChanged();
    }

    private void NotifyQuickPreviewChanged()
    {
        OnPropertyChanged(nameof(QuickPreviewCostTotal));
        OnPropertyChanged(nameof(QuickPreviewSellTotal));
        OnPropertyChanged(nameof(QuickPreviewProfit));
    }

    partial void OnSourceTypeChanged(InvoiceSourceType value)
    {
        OnPropertyChanged(nameof(IsExpenseOnly));
        OnPropertyChanged(nameof(IsGameya));

        if (Suppliers.Any())
        {
            SelectedSupplier = value == InvoiceSourceType.Gameya
                ? Suppliers.FirstOrDefault(s => s.IsGameya) ?? Suppliers.First()
                : Suppliers.FirstOrDefault(s => !s.IsGameya) ?? Suppliers.First();
        }

        if (value == InvoiceSourceType.ExternalExpense)
        {
            QuickPricingMode = PricingMode.ConsumableZero;
            foreach (var l in Lines)
            {
                l.PricingMode = PricingMode.ConsumableZero;
                l.UnitSellPrice = 0m;
                l.RecalculateFromUnitInputs();
            }
        }
        else if (QuickPricingMode == PricingMode.ConsumableZero && SelectedCatalogItem == null)
        {
            QuickPricingMode = PricingMode.UnitBased;
        }
        OnPropertyChanged(nameof(QuickIsUnitBased));
        OnPropertyChanged(nameof(QuickIsConsumable));
        NotifyQuickPreviewChanged();
        RecalculateInvoiceSummary();
    }

    partial void OnQuickItemNameChanged(string value)
    {
        if (SelectedCatalogItem != null &&
            !string.Equals(SelectedCatalogItem.Name, value?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            SelectedCatalogItem = null;
        }
    }

    partial void OnSelectedCatalogItemChanged(CatalogItem? value)
    {
        if (value == null) return;
        QuickItemName = value.Name;
        QuickPricingMode = IsExpenseOnly ? PricingMode.ConsumableZero : value.PricingMode;
        QuickUnitsPerPack = Math.Max(1, value.UnitsPerPack);
        QuickUnitCost = value.DefaultCostPrice;
        QuickUnitSellPrice = value.PricingMode == PricingMode.DirectPrice
            ? value.DefaultSellPrice
            : value.DefaultUnitSellPrice;
        QuickCategory = Categories.FirstOrDefault(c => c.Id == value.CategoryId);
    }

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var active = await acct.GetOrCreateActiveCycleAsync();
        Suppliers = new ObservableCollection<Supplier>(await db.Suppliers.OrderByDescending(s => s.IsGameya).ToListAsync());
        CatalogItems = new ObservableCollection<CatalogItem>(await db.CatalogItems.Include(c => c.Category).OrderBy(c => c.Name).ToListAsync());
        Categories = new ObservableCollection<ItemCategory>(await db.ItemCategories.OrderBy(c => c.Id).ToListAsync());

        _isLoadingCycles = true;
        try
        {
            var prevCycleId = SelectedHistoryCycle?.Id;
            var cyclesList = await db.TrainingCycles.OrderByDescending(c => c.Id).ToListAsync();
            HistoryCycles = new ObservableCollection<TrainingCycle>(cyclesList);
            SelectedHistoryCycle = (prevCycleId.HasValue ? cyclesList.FirstOrDefault(c => c.Id == prevCycleId.Value) : null)
                ?? cyclesList.FirstOrDefault(c => c.Id == active.Id)
                ?? cyclesList.FirstOrDefault();
        }
        finally
        {
            _isLoadingCycles = false;
        }

        if (SelectedSupplier == null && Suppliers.Any())
        {
            SelectedSupplier = SourceType == InvoiceSourceType.Gameya
                ? Suppliers.FirstOrDefault(s => s.IsGameya) ?? Suppliers.First()
                : Suppliers.FirstOrDefault(s => !s.IsGameya) ?? Suppliers.First();
        }

        await LoadHistoryAsync();
        await RefreshDebtPreviewAsync();
    }

    [RelayCommand]
    private async Task PreviousHistoryPageAsync()
    {
        if (!CanGoPrevHistoryPage) return;
        HistoryPageIndex--;
        await LoadHistoryAsync();
    }

    [RelayCommand]
    private async Task NextHistoryPageAsync()
    {
        if (!CanGoNextHistoryPage) return;
        HistoryPageIndex++;
        await LoadHistoryAsync();
    }

    [RelayCommand]
    public async Task LoadHistoryAsync()
    {
        int seq = Interlocked.Increment(ref _historyLoadSeq);
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var activeCycle = await acct.GetOrCreateActiveCycleAsync();
        int targetCycleId = SelectedHistoryCycle?.Id ?? activeCycle.Id;

        var query = db.Invoices
            .AsNoTracking()
            .Include(i => i.Supplier)
            .Include(i => i.Lines)
            .Where(i => i.CycleId == targetCycleId);

        if (HistorySourceFilter == "جمعية (آجل)")
            query = query.Where(i => i.SourceType == InvoiceSourceType.Gameya);
        else if (HistorySourceFilter == "خارجية بضاعة")
            query = query.Where(i => i.SourceType == InvoiceSourceType.ExternalGoods);
        else if (HistorySourceFilter == "مصروف تشغيلي")
            query = query.Where(i => i.SourceType == InvoiceSourceType.ExternalExpense);

        if (!string.IsNullOrWhiteSpace(HistorySearchText))
        {
            var term = HistorySearchText.Trim();
            query = query.Where(i =>
                (i.StatementNumber != null && i.StatementNumber.Contains(term)) ||
                (i.ReceiptNumber != null && i.ReceiptNumber.Contains(term)) ||
                (i.Notes != null && i.Notes.Contains(term)) ||
                i.Lines.Any(l => l.ItemName.Contains(term)));
        }

        var totalCount = await query.CountAsync();
        var orderedQuery = query
            .OrderByDescending(i => i.InvoiceDate)
            .ThenByDescending(i => i.Id);

        int pageIndex = HistoryPageIndex;
        if (!ShowAllHistoryInCycle && totalCount > 0 && pageIndex * HistoryPageSize >= totalCount)
            pageIndex = (totalCount - 1) / HistoryPageSize;

        List<Invoice> list = ShowAllHistoryInCycle
            ? await orderedQuery.ToListAsync()
            : await orderedQuery.Skip(pageIndex * HistoryPageSize).Take(HistoryPageSize).ToListAsync();

        if (seq != Volatile.Read(ref _historyLoadSeq)) return;
        HistoryTotalCount = totalCount;
        HistoryPageIndex = pageIndex;
        InvoiceHistory = new ObservableCollection<Invoice>(list);
        HistorySummaryText = totalCount == 0
            ? "إجمالي الفواتير: 0 فاتورة"
            : ShowAllHistoryInCycle
                ? $"عرض الكل ({totalCount} فاتورة)"
                : $"عرض {list.Count} من أصل {totalCount} فاتورة (صفحة {HistoryPageIndex + 1} من {HistoryTotalPages})";
        OnPropertyChanged(nameof(HistoryTotalPages));
        OnPropertyChanged(nameof(CanGoPrevHistoryPage));
        OnPropertyChanged(nameof(CanGoNextHistoryPage));

        var inbox = await db.MobileInboxItems
            .Where(m => !m.IsProcessed)
            .OrderByDescending(m => m.Id)
            .ToListAsync();
        PendingMobileInbox = new ObservableCollection<MobileInboxItem>(inbox);
        HasMobileInbox = inbox.Count > 0;

        var scanJobs = await db.PendingScanJobs
            .Where(j => j.Status != PendingScanStatus.Completed)
            .OrderByDescending(j => j.Id)
            .ToListAsync();
        PendingScanJobs = new ObservableCollection<PendingScanJob>(scanJobs);
        PendingScanJobsCount = scanJobs.Count;
        HasPendingScanJobs = scanJobs.Count > 0;
    }

    public CatalogItem? FindCatalogItemByBarcode(string? rawBarcode)
    {
        var code = BarcodeService.NormalizeBarcode(rawBarcode);
        if (string.IsNullOrEmpty(code))
            return null;

        return CatalogItems.FirstOrDefault(c =>
            string.Equals(BarcodeService.NormalizeBarcode(c.Barcode), code, StringComparison.OrdinalIgnoreCase));
    }

    public List<CatalogItem> FilterCatalogItems(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return CatalogItems.Take(25).ToList();

        var trimmed = query.Trim();
        var normBarcode = BarcodeService.NormalizeBarcode(trimmed);
        var norm = GeminiInvoiceScannerService.NormalizeArabic(trimmed);
        if (string.IsNullOrEmpty(norm) && string.IsNullOrEmpty(normBarcode))
            return CatalogItems.Take(25).ToList();

        var tokens = string.IsNullOrEmpty(norm)
            ? Array.Empty<string>()
            : norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return CatalogItems
            .Where(c =>
            {
                if (!string.IsNullOrEmpty(normBarcode) && !string.IsNullOrEmpty(c.Barcode) &&
                    c.Barcode.Contains(normBarcode, StringComparison.OrdinalIgnoreCase))
                    return true;
                var cNorm = GeminiInvoiceScannerService.NormalizeArabic(c.Name);
                return (!string.IsNullOrEmpty(norm) && cNorm.Contains(norm, StringComparison.Ordinal)) ||
                       (tokens.Length > 0 && tokens.All(t => cNorm.Contains(t, StringComparison.Ordinal)));
            })
            .Take(25)
            .ToList();
    }

    [RelayCommand]
    private void AttachMobileInbox(MobileInboxItem? item)
    {
        if (item == null) return;
        _pendingSourceInboxId = item.Id;
        SourceType = item.SourceTypeHint;
        if (!string.IsNullOrWhiteSpace(item.Note)) Notes = item.Note;
        if (!string.IsNullOrWhiteSpace(item.ImagePath)) ImagePath = item.ImagePath;

        StatusMessage = "تم استيراد بيانات ومرفق الموبايل — سيُغلق إشعار الوارد تلقائياً عند حفظ الفاتورة.";
        _appState.ShowToast(StatusMessage);
    }

    [RelayCommand]
    private async Task DismissMobileInboxAsync(MobileInboxItem? item)
    {
        if (item == null) return;
        await MarkMobileInboxProcessedAsync(item.Id);
        await _appState.RefreshStateAsync();
        StatusMessage = "تم أرشفة إرسال الموبايل.";
        _appState.ShowToast(StatusMessage);
    }

    public async Task MarkMobileInboxProcessedAsync(int inboxId, int? processedInvoiceId = null)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.MobileInboxItems.FindAsync(inboxId);
        if (entity != null)
        {
            entity.IsProcessed = true;
            if (processedInvoiceId.HasValue && processedInvoiceId.Value > 0)
                entity.ProcessedInvoiceId = processedInvoiceId.Value;
            await db.SaveChangesAsync();
        }
        await LoadHistoryAsync();
    }

    private async Task RefreshDebtPreviewAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();
        DebtBefore = await acct.ComputeGameyaDebtAtCycleEndAsync(cycle.Id);
        if (EditingInvoiceId > 0)
        {
            var existing = await db.Invoices.FindAsync(EditingInvoiceId);
            if (existing != null && existing.SourceType == InvoiceSourceType.Gameya)
                DebtBefore -= existing.TotalCost;
        }
        DebtAfter = IsGameya ? DebtBefore + TotalCost : DebtBefore;
    }

    [RelayCommand]
    private void AddQuickLine()
    {
        var name = string.IsNullOrWhiteSpace(QuickItemName) ? SelectedCatalogItem?.Name : QuickItemName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            IsStatusError = true;
            StatusMessage = "يرجى كتابة اسم الصنف أو اختياره من الكتالوج.";
            return;
        }

        var matchedCatalog = SelectedCatalogItem ?? CatalogItems.FirstOrDefault(c => c.Name == name);
        if (EditingLine != null)
        {
            EditingLine.CatalogItemId = matchedCatalog?.Id ?? EditingLine.CatalogItemId;
            EditingLine.ItemName = name;
            EditingLine.CategoryId = QuickCategory?.Id ?? matchedCatalog?.CategoryId ?? EditingLine.CategoryId;
            EditingLine.Quantity = QuickQty > 0 ? QuickQty : 1m;
            EditingLine.UnitCostPrice = QuickUnitCost;
            EditingLine.PricingMode = IsExpenseOnly ? PricingMode.ConsumableZero : QuickPricingMode;
            EditingLine.UnitsPerPack = Math.Max(1, QuickUnitsPerPack);
            EditingLine.UnitSellPrice = QuickUnitSellPrice;
            EditingLine.RecalculateFromUnitInputs();
            EditingLine = null;
        }
        else
        {
            var line = new InvoiceLineVm
            {
                CatalogItemId = matchedCatalog?.Id,
                ItemName = name,
                CategoryId = QuickCategory?.Id ?? matchedCatalog?.CategoryId,
                Quantity = QuickQty > 0 ? QuickQty : 1m,
                UnitCostPrice = QuickUnitCost,
                PricingMode = IsExpenseOnly ? PricingMode.ConsumableZero : QuickPricingMode,
                UnitsPerPack = Math.Max(1, QuickUnitsPerPack),
                UnitSellPrice = QuickUnitSellPrice,
                TotalsChanged = RecalculateInvoiceSummary
            };
            line.RecalculateFromUnitInputs();
            Lines.Add(line);
        }

        ResetQuickInputs();
        RecalculateInvoiceSummary();
    }

    [RelayCommand]
    private void BeginEditLine(InvoiceLineVm? line)
    {
        if (line == null) return;
        EditingLine = line;
        SelectedCatalogItem = line.CatalogItemId.HasValue
            ? CatalogItems.FirstOrDefault(c => c.Id == line.CatalogItemId.Value)
            : null;
        QuickItemName = line.ItemName;
        QuickQty = line.Quantity;
        QuickUnitCost = line.UnitCostPrice;
        QuickPricingMode = line.PricingMode;
        QuickUnitsPerPack = Math.Max(1, line.UnitsPerPack);
        QuickUnitSellPrice = line.UnitSellPrice;
        QuickCategory = line.CategoryId.HasValue
            ? Categories.FirstOrDefault(c => c.Id == line.CategoryId.Value)
            : null;
        NotifyQuickPreviewChanged();
    }

    [RelayCommand]
    private void CancelEditLine()
    {
        EditingLine = null;
        ResetQuickInputs();
    }

    private void ResetQuickInputs()
    {
        SelectedCatalogItem = null;
        QuickItemName = string.Empty;
        QuickQty = 1m;
        QuickUnitCost = 0m;
        QuickPricingMode = IsExpenseOnly ? PricingMode.ConsumableZero : PricingMode.UnitBased;
        QuickUnitsPerPack = 1;
        QuickUnitSellPrice = 0m;
        QuickCategory = null;
        IsStatusError = false;
        StatusMessage = string.Empty;
        NotifyQuickPreviewChanged();
    }

    [RelayCommand]
    private void AddBlankLine()
    {
        var line = new InvoiceLineVm
        {
            ItemName = "صنف جديد",
            Quantity = 1m,
            PricingMode = IsExpenseOnly ? PricingMode.ConsumableZero : PricingMode.DirectPrice,
            TotalsChanged = RecalculateInvoiceSummary
        };
        line.RecalculateFromUnitInputs();
        Lines.Add(line);
        RecalculateInvoiceSummary();
    }

    [RelayCommand]
    private void RemoveLine(InvoiceLineVm? line)
    {
        if (line == null) return;
        Lines.Remove(line);
        RecalculateInvoiceSummary();
    }

    public void RecalculateInvoiceSummary()
    {
        TotalCost = Lines.Sum(l => l.TotalCost);
        TotalSellValue = IsExpenseOnly ? 0m : Lines.Sum(l => l.TotalSellValue);
        ProfitMargin = IsExpenseOnly ? 0m : TotalSellValue - TotalCost;
        DebtAfter = IsGameya ? DebtBefore + TotalCost : DebtBefore;
    }

    [RelayCommand]
    private async Task SaveInvoiceAsync()
    {
        await SaveInvoiceCoreAsync();
    }

    public async Task<Invoice?> SaveInvoiceCoreAsync()
    {
        if (!Lines.Any())
        {
            IsStatusError = true;
            StatusMessage = "لا يمكن حفظ فاتورة فارغة — أضف صنفاً واحداً على الأقل.";
            ValidationFailedFocusRequested?.Invoke(-1, StatusMessage);
            return null;
        }
        if (SelectedSupplier == null)
        {
            IsStatusError = true;
            StatusMessage = "يرجى اختيار المورد.";
            ValidationFailedFocusRequested?.Invoke(-1, StatusMessage);
            return null;
        }

        for (int idx = 0; idx < Lines.Count; idx++)
        {
            var l = Lines[idx];
            if (string.IsNullOrWhiteSpace(l.ItemName))
            {
                IsStatusError = true;
                StatusMessage = $"البند رقم {idx + 1} ينقصه اسم الصنف.";
                ValidationFailedFocusRequested?.Invoke(idx, "ItemName");
                return null;
            }
            if (l.Quantity <= 0m)
            {
                IsStatusError = true;
                StatusMessage = $"البند «{l.ItemName}» كميته يجب أن تكون أكبر من صفر.";
                ValidationFailedFocusRequested?.Invoke(idx, "Quantity");
                return null;
            }
            if (l.UnitCostPrice < 0m)
            {
                IsStatusError = true;
                StatusMessage = $"البند «{l.ItemName}» تكلفته غير صالحة.";
                ValidationFailedFocusRequested?.Invoke(idx, "UnitCostPrice");
                return null;
            }
            if (!IsExpenseOnly && l.PricingMode != PricingMode.ConsumableZero && l.UnitSellPrice <= 0m && l.TotalSellValue <= 0m)
            {
                IsStatusError = true;
                StatusMessage = $"البند «{l.ItemName}» ينقصه سعر البيع/التربيح (أو حوّله لخامة بدون تربيح).";
                ValidationFailedFocusRequested?.Invoke(idx, "UnitSellPrice");
                return null;
            }
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();

        var invoice = new Invoice
        {
            Id = EditingInvoiceId,
            CycleId = cycle.Id,
            SupplierId = SelectedSupplier.Id,
            SourceType = SourceType,
            InvoiceDate = InvoiceDate.Date,
            StatementNumber = string.IsNullOrWhiteSpace(StatementNumber) ? null : StatementNumber.Trim(),
            ReceiptNumber = string.IsNullOrWhiteSpace(ReceiptNumber) ? null : ReceiptNumber.Trim(),
            ImagePath = ImagePath,
            Notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
            Lines = Lines.Select(l => new InvoiceLine
            {
                CatalogItemId = l.CatalogItemId,
                ItemName = l.ItemName.Trim(),
                CategoryId = l.CategoryId,
                Quantity = l.Quantity,
                UnitCostPrice = l.UnitCostPrice,
                PricingMode = IsExpenseOnly ? PricingMode.ConsumableZero : l.PricingMode,
                UnitsPerPack = l.UnitsPerPack,
                UnitSellPrice = l.UnitSellPrice
            }).ToList()
        };

        var saved = await acct.SaveInvoiceAsync(invoice, UpdateCatalogOnSave);
        if (_pendingSourceJobId.HasValue)
            await _scanQueue.MarkJobCompletedAsync(_pendingSourceJobId.Value, saved.Id);
        if (_pendingSourceInboxId.HasValue)
            await MarkMobileInboxProcessedAsync(_pendingSourceInboxId.Value, saved.Id);

        await _appState.RefreshStateAsync();
        await LoadAsync();

        var savedCost = saved.TotalCost;
        var savedSell = saved.TotalSellValue;
        ClearForm();
        StatusMessage = $"تم حفظ الفاتورة بنجاح! (التكلفة: {savedCost:N2} ج | المتربح المضاف للأرضية: {savedSell:N2} ج)";
        _appState.ShowToast($"تم حفظ الفاتورة بنجاح (التكلفة: {savedCost:N2} ج.م)");
        return saved;
    }

    public async Task<Invoice?> FindDuplicateForCurrentFormAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();
        return await acct.FindPotentialDuplicateInvoiceAsync(
            cycle.Id,
            InvoiceDate.Date,
            TotalCost,
            StatementNumber,
            ReceiptNumber,
            EditingInvoiceId);
    }

    public async Task<(decimal DebtBefore, decimal DebtAfter)> ComputeHistoricalDebtRangeAsync(Invoice inv)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var cycle = await db.TrainingCycles.AsNoTracking().FirstOrDefaultAsync(c => c.Id == inv.CycleId);
        if (cycle == null) return (0m, 0m);

        var invDay = inv.InvoiceDate.Date;
        var priorInvoices = (decimal)await db.Invoices
            .AsNoTracking()
            .Where(i => i.CycleId == inv.CycleId && i.SourceType == InvoiceSourceType.Gameya &&
                        (i.InvoiceDate.Date < invDay || (i.InvoiceDate.Date == invDay && i.Id < inv.Id)))
            .Select(i => (double)i.TotalCost)
            .SumAsync();

        var priorReturns = (decimal)await db.Returns
            .AsNoTracking()
            .Where(r => r.CycleId == inv.CycleId && r.SourceType == ReturnSourceType.Gameya && r.ReturnDate.Date <= invDay)
            .Select(r => (double)r.TotalCostReturned)
            .SumAsync();

        var priorPayments = (decimal)await db.GameyaPayments
            .AsNoTracking()
            .Where(p => p.CycleId == inv.CycleId && p.PaymentDate.Date <= invDay)
            .Select(p => (double)p.Amount)
            .SumAsync();

        var debtBefore = cycle.OpeningGameyaDebt + priorInvoices - priorReturns - priorPayments;
        var debtAfter = inv.SourceType == InvoiceSourceType.Gameya ? debtBefore + inv.TotalCost : debtBefore;
        return (debtBefore, debtAfter);
    }

    [RelayCommand]
    public async Task EditInvoiceAsync(Invoice? invoice)
    {
        if (invoice == null) return;
        EditingInvoiceId = invoice.Id;
        _pendingSourceJobId = null;
        _pendingSourceInboxId = null;
        EditingLine = null;
        SourceType = invoice.SourceType;
        SelectedSupplier = Suppliers.FirstOrDefault(s => s.Id == invoice.SupplierId);
        InvoiceDate = invoice.InvoiceDate;
        StatementNumber = invoice.StatementNumber ?? string.Empty;
        ReceiptNumber = invoice.ReceiptNumber ?? string.Empty;
        Notes = invoice.Notes ?? string.Empty;
        ImagePath = invoice.ImagePath;

        Lines.Clear();
        foreach (var l in invoice.Lines)
        {
            var vm = new InvoiceLineVm
            {
                CatalogItemId = l.CatalogItemId,
                ItemName = l.ItemName,
                CategoryId = l.CategoryId,
                Quantity = l.Quantity,
                UnitCostPrice = l.UnitCostPrice,
                PricingMode = l.PricingMode,
                UnitsPerPack = l.UnitsPerPack,
                UnitSellPrice = l.UnitSellPrice,
                TotalsChanged = RecalculateInvoiceSummary
            };
            vm.RecalculateFromUnitInputs();
            Lines.Add(vm);
        }

        RecalculateInvoiceSummary();
        await RefreshDebtPreviewAsync();
        StatusMessage = $"جاري تعديل الفاتورة رقم #{invoice.Id}";
    }

    [RelayCommand]
    private async Task DeleteInvoiceAsync(Invoice? invoice)
    {
        if (invoice == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            await acct.DeleteInvoiceAsync(invoice.Id);
            if (EditingInvoiceId == invoice.Id) ClearForm();
            await _appState.RefreshStateAsync();
            await LoadAsync();
            StatusMessage = "تم حذف الفاتورة وإعادة احتساب الأرضية والدين.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذر حذف الفاتورة: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private void RemoveSelectedLine()
    {
        if (SelectedLine != null)
            RemoveLine(SelectedLine);
    }

    [RelayCommand]
    public void ClearForm()
    {
        EditingInvoiceId = 0;
        _pendingSourceJobId = null;
        _pendingSourceInboxId = null;
        EditingLine = null;
        InvoiceDate = DateTime.Today;
        StatementNumber = string.Empty;
        ReceiptNumber = string.Empty;
        Notes = string.Empty;
        ImagePath = null;
        Lines.Clear();
        ResetQuickInputs();
        RecalculateInvoiceSummary();
        _ = RefreshDebtPreviewAsync();
    }

    public async Task<(bool ReadyForReview, bool MissingKey, bool QueuedOffline, PendingScanJob? Job, string Message)> EnqueueAndScanImageAsync(
        string sourceFilePath,
        int? mobileInboxItemId = null)
    {
        if (IsScanningImage)
            return (false, false, false, null, "جاري تحليل صورة أخرى حالياً...");

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        var apiKey = SecretProtectionService.Unprotect(settings?.GeminiApiKey);

        var job = await _scanQueue.EnqueueAsync(sourceFilePath, SourceType, Notes, mobileInboxItemId);
        await LoadHistoryAsync();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            StatusMessage = "تم حفظ صورة الفاتورة في الطابور محلياً — أضف مفتاح Gemini من الإعدادات لمعالجتها.";
            return (false, true, true, job, "لم يتم إضافة مفتاح Gemini المجاني في الإعدادات بعد. تم حفظ الصورة في الطابور محلياً.");
        }

        IsScanningImage = true;
        StatusMessage = "تم حفظ نسخة من الصورة محلياً وجاري التحليل عبر Gemini AI...";
        try
        {
            var updated = await _scanQueue.ProcessSingleJobAsync(job.Id);
            await LoadHistoryAsync();

            if (updated?.Status == PendingScanStatus.NeedsReview)
            {
                StatusMessage = "تم استخراج الفاتورة بنجاح — راجع البنود في نافذة المقارنة (Split-View) قبل الاعتماد.";
                return (true, false, false, updated, StatusMessage);
            }

            StatusMessage = $"تم حفظ الفاتورة في طابور العمل دون إنترنت ({updated?.ErrorMessage ?? "تعذر الاتصال الآن"}).";
            return (false, false, true, updated, StatusMessage);
        }
        finally
        {
            IsScanningImage = false;
        }
    }

    [RelayCommand]
    private async Task ProcessPendingQueueNowAsync() => await ProcessPendingQueueInternalAsync(raiseReviewEvent: true, resetFailedRetries: true);

    private async Task ProcessPendingQueueInternalAsync(bool raiseReviewEvent, bool resetFailedRetries = false)
    {
        if (IsProcessingQueue) return;
        IsProcessingQueue = true;
        StatusMessage = "جاري معالجة الفواتير المعلقة في الطابور...";
        try
        {
            int count = await _scanQueue.ProcessPendingJobsAsync(resetFailedRetries, CancellationToken.None);
            await LoadHistoryAsync();
            StatusMessage = count > 0
                ? $"تم تحليل {count} فاتورة بنجاح وأصبحت جاهزة للمراجعة (Split-View)!"
                : "لم تكتمل أي مهام جديدة الآن (تأكد من الاتصال بالإنترنت أو مفتاح Gemini).";

            var readyJob = PendingScanJobs.FirstOrDefault(j => j.Status == PendingScanStatus.NeedsReview);
            if (raiseReviewEvent && count > 0 && readyJob != null)
                ReviewJobRequested?.Invoke(readyJob);
        }
        finally
        {
            IsProcessingQueue = false;
        }
    }

    [RelayCommand]
    private async Task RetryPendingJobAsync(PendingScanJob? job)
    {
        if (job == null || IsProcessingQueue) return;
        IsProcessingQueue = true;
        try
        {
            var updated = await _scanQueue.ProcessSingleJobAsync(job.Id);
            await LoadHistoryAsync();
            if (updated?.Status == PendingScanStatus.NeedsReview)
                ReviewJobRequested?.Invoke(updated);
            else
            {
                StatusMessage = updated?.ErrorMessage ?? "تعذرت المعالجة — بقيت في الطابور.";
                _appState.ShowToast(StatusMessage, isError: true);
            }
        }
        finally
        {
            IsProcessingQueue = false;
        }
    }

    [RelayCommand]
    private async Task DeletePendingJobAsync(PendingScanJob? job)
    {
        if (job == null) return;
        await _scanQueue.DeleteJobAsync(job.Id);
        await _appState.RefreshStateAsync();
        await LoadHistoryAsync();
        StatusMessage = "تم حذف المهمة من طابور المسح.";
        _appState.ShowToast(StatusMessage);
    }

    public async Task<(int QueuedCount, bool MissingKey, PendingScanJob? ReadyJob, string Message)> EnqueueAndScanBatchAsync(
        IReadOnlyList<string> sourceFilePaths)
    {
        if (sourceFilePaths.Count == 0)
            return (0, false, null, "لم يتم اختيار أي ملفات.");

        if (sourceFilePaths.Count == 1)
        {
            var single = await EnqueueAndScanImageAsync(sourceFilePaths[0]);
            return (1, single.MissingKey, single.ReadyForReview ? single.Job : null, single.Message);
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        var apiKey = SecretProtectionService.Unprotect(settings?.GeminiApiKey);

        foreach (var path in sourceFilePaths)
        {
            await _scanQueue.EnqueueAsync(path, SourceType, Notes);
        }

        await LoadHistoryAsync();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            var msgMissing = $"تم حفظ {sourceFilePaths.Count} فواتير في الطابور محلياً — أضف مفتاح Gemini من الإعدادات لمعالجتها.";
            StatusMessage = msgMissing;
            return (sourceFilePaths.Count, true, null, msgMissing);
        }

        await ProcessPendingQueueInternalAsync(raiseReviewEvent: false);
        var firstReady = PendingScanJobs.FirstOrDefault(j => j.Status == PendingScanStatus.NeedsReview);
        return (sourceFilePaths.Count, false, firstReady, StatusMessage);
    }

    public async Task<InvoiceScanReviewViewModel?> CreateReviewViewModelAsync(PendingScanJob job)
    {
        if (string.IsNullOrWhiteSpace(job.RawJsonResult)) return null;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var catalogList = await db.CatalogItems.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        var aliases = await db.CatalogItemAliases.AsNoTracking().ToListAsync();
        var categories = await db.ItemCategories.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
        var suppliers = await db.Suppliers.AsNoTracking().OrderByDescending(s => s.IsGameya).ToListAsync();
        CatalogItems = new ObservableCollection<CatalogItem>(catalogList);
        var parsed = GeminiInvoiceScannerService.ParseAndMatchResponse(job.RawJsonResult, catalogList, aliases, categories);
        return new InvoiceScanReviewViewModel(
            _dbFactory,
            job.ImageFilePath,
            parsed,
            catalogList,
            job.SourceTypeHint == InvoiceSourceType.ExternalExpense || IsExpenseOnly,
            job.Id,
            job.MobileInboxItemId,
            isCatalogImportMode: false,
            categories: categories,
            suppliers: suppliers,
            initialSourceType: job.SourceTypeHint);
    }

    public async Task ApplyReviewedScanAsync(InvoiceScanReviewViewModel reviewVm, bool replaceExistingLines = true)
    {
        if (reviewVm.AutoAddNewItemsToCatalog)
            await reviewVm.EnsureUnmatchedLinesInCatalogAsync();

        _pendingSourceJobId = reviewVm.PendingJobId;
        _pendingSourceInboxId = reviewVm.MobileInboxItemId;
        SourceType = reviewVm.SourceType;
        if (reviewVm.SelectedSupplier != null)
            SelectedSupplier = Suppliers.FirstOrDefault(s => s.Id == reviewVm.SelectedSupplier.Id) ?? SelectedSupplier;
        StatementNumber = reviewVm.StatementNumber;
        ReceiptNumber = reviewVm.ReceiptNumber;
        InvoiceDate = reviewVm.InvoiceDate;
        if (!string.IsNullOrWhiteSpace(reviewVm.ImagePath) && File.Exists(reviewVm.ImagePath))
            ImagePath = BackupService.SaveAttachmentCopy(reviewVm.ImagePath);

        if (EditingInvoiceId == 0 && SelectedSupplier == null && !string.IsNullOrWhiteSpace(reviewVm.SuggestedSupplierName))
        {
            var normSup = GeminiInvoiceScannerService.NormalizeArabic(reviewVm.SuggestedSupplierName);
            var matchedSup = Suppliers.FirstOrDefault(s =>
            {
                var sn = GeminiInvoiceScannerService.NormalizeArabic(s.Name);
                return sn == normSup || (!string.IsNullOrEmpty(normSup) && (sn.Contains(normSup, StringComparison.Ordinal) || normSup.Contains(sn, StringComparison.Ordinal)));
            });
            if (matchedSup != null)
                SelectedSupplier = matchedSup;
        }

        // Refresh catalog items in case user added new items during Split-View review
        await using (var db = await _dbFactory.CreateDbContextAsync())
        {
            CatalogItems = new ObservableCollection<CatalogItem>(await db.CatalogItems.Include(c => c.Category).OrderBy(c => c.Name).ToListAsync());
        }

        if (replaceExistingLines)
            Lines.Clear();
        foreach (var r in reviewVm.Lines)
        {
            var line = new InvoiceLineVm
            {
                CatalogItemId = r.MatchedCatalogItemId,
                ItemName = r.ItemName,
                CategoryId = r.CategoryId,
                Quantity = r.Quantity,
                UnitCostPrice = r.UnitCostPrice,
                PricingMode = IsExpenseOnly ? PricingMode.ConsumableZero : r.PricingMode,
                UnitsPerPack = Math.Max(1, r.UnitsPerPack),
                UnitSellPrice = r.UnitSellPrice,
                TotalsChanged = RecalculateInvoiceSummary
            };
            line.RecalculateFromUnitInputs();
            Lines.Add(line);
        }

        RecalculateInvoiceSummary();

        // Keep PendingJobId & MobileInboxItemId pending until SaveInvoiceCoreAsync persists the invoice
        IsStatusError = false;
        StatusMessage = $"تم اعتماد مراجعة {Lines.Count} صنفاً وترحيلها لنموذج الفاتورة! راجع الإجماليات ثم اضغط «حفظ الفاتورة» (Ctrl+S).";
    }

    public void PopulateFromReorderSuggestions(IEnumerable<ReorderSuggestionDto> suggestions)
    {
        EditingInvoiceId = 0;
        _pendingSourceJobId = null;
        _pendingSourceInboxId = null;
        SourceType = InvoiceSourceType.Gameya;
        SelectedSupplier = Suppliers.FirstOrDefault(s => s.IsGameya) ?? Suppliers.FirstOrDefault();
        InvoiceDate = DateTime.Today;
        Notes = $"طلبية مقترحة بناءً على معدل السحب ({DateTime.Today:yyyy-MM-dd})";
        Lines.Clear();

        var catById = CatalogItems.ToDictionary(c => c.Id);
        foreach (var s in suggestions.Where(x => x.SuggestedOrderQuantity > 0))
        {
            var catItem = catById.TryGetValue(s.CatalogItemId, out var found) ? found : null;
            var line = new InvoiceLineVm
            {
                CatalogItemId = s.CatalogItemId,
                ItemName = catItem?.Name ?? s.ItemName,
                CategoryId = catItem?.CategoryId,
                Quantity = s.SuggestedOrderQuantity,
                UnitCostPrice = catItem?.DefaultCostPrice ?? s.UnitCostPrice,
                PricingMode = catItem?.PricingMode ?? PricingMode.UnitBased,
                UnitsPerPack = Math.Max(1, catItem?.UnitsPerPack ?? 1),
                UnitSellPrice = catItem != null
                    ? (catItem.PricingMode == PricingMode.DirectPrice ? catItem.DefaultSellPrice : catItem.DefaultUnitSellPrice)
                    : 0m,
                TotalsChanged = RecalculateInvoiceSummary
            };
            line.RecalculateFromUnitInputs();
            Lines.Add(line);
        }

        RecalculateInvoiceSummary();
        IsStatusError = false;
        StatusMessage = Lines.Count > 0
            ? $"تم تحويل {Lines.Count} صنفاً من مقترح الشراء إلى مسودة الفاتورة."
            : "لا توجد أصناف بكميات مقترحة أكبر من صفر.";
    }

    public void LoadDraftFromVoice(BuffetManager.Core.OfflineAi.VoiceCommandDraft draft)
    {
        ClearForm();
        SourceType = draft.SourceTypeHint ?? InvoiceSourceType.Gameya;
        SelectedSupplier = SourceType == InvoiceSourceType.Gameya
            ? Suppliers.FirstOrDefault(s => s.IsGameya) ?? Suppliers.FirstOrDefault()
            : Suppliers.FirstOrDefault(s => !s.IsGameya) ?? Suppliers.FirstOrDefault();
        InvoiceDate = DateTime.Today;
        Notes = $"مسودة إملاء صوتي: {draft.RawTranscript}";
        Lines.Clear();

        var catById = CatalogItems.ToDictionary(c => c.Id);
        foreach (var vl in draft.Lines)
        {
            var catItem = vl.MatchedCatalogItemId.HasValue && catById.TryGetValue(vl.MatchedCatalogItemId.Value, out var found)
                ? found
                : null;
            var line = new InvoiceLineVm
            {
                CatalogItemId = catItem?.Id,
                ItemName = catItem?.Name ?? vl.ItemName,
                CategoryId = catItem?.CategoryId ?? Categories.FirstOrDefault()?.Id,
                Quantity = vl.Quantity > 0m ? vl.Quantity : 1m,
                UnitCostPrice = vl.UnitCostPrice ?? catItem?.DefaultCostPrice ?? 0m,
                PricingMode = catItem?.PricingMode ?? PricingMode.UnitBased,
                UnitsPerPack = Math.Max(1, catItem?.UnitsPerPack ?? 1),
                UnitSellPrice = catItem != null
                    ? (catItem.PricingMode == PricingMode.DirectPrice ? catItem.DefaultSellPrice : catItem.DefaultUnitSellPrice)
                    : 0m,
                TotalsChanged = RecalculateInvoiceSummary
            };
            line.RecalculateFromUnitInputs();
            Lines.Add(line);
        }

        RecalculateInvoiceSummary();
        IsStatusError = false;
        StatusMessage = "تم تحميل مسودة الإملاء الصوتي — راجع البنود والأسعار ثم اعتمد الفاتورة.";
    }

    public async Task<(bool Ok, bool MissingKey, string Message)> ScanInvoiceFromImageAsync(string sourceFilePath)
    {
        if (IsScanningImage)
            return (false, false, "جاري تحليل صورة أخرى حالياً...");

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        var apiKey = SecretProtectionService.Unprotect(settings?.GeminiApiKey);
        var model = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(settings?.GeminiModel);

        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, true, "لم يتم إضافة مفتاح Gemini المجاني في الإعدادات بعد.");

        IsScanningImage = true;
        StatusMessage = "جاري تحليل صورة الفاتورة بالذكاء الاصطناعي (Gemini AI)...";

        try
        {
            var archivedPath = BackupService.SaveAttachmentCopy(sourceFilePath);
            var catalogList = await db.CatalogItems.ToListAsync();
            var aliases = await db.CatalogItemAliases.AsNoTracking().ToListAsync();
            var categories = await db.ItemCategories.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            var scannedExec = await _scanner.ScanInvoiceImageWithModelInfoAsync(archivedPath, apiKey, catalogList, model, aliases, categories);
            var scanned = scannedExec.Result;
            if (scannedExec.SwitchedFromRetiredModel && !string.IsNullOrWhiteSpace(scannedExec.EffectiveModel))
            {
                using (db.BeginAuditSuppressedScope())
                {
                    settings!.GeminiModel = scannedExec.EffectiveModel;
                    await db.SaveChangesAsync();
                }
                _appState.ShowToast($"تم التبديل التلقائي لموديل Gemini إلى {scannedExec.EffectiveModel}.");
            }

            ImagePath = archivedPath;
            if (!string.IsNullOrWhiteSpace(scanned.StatementNumber))
                StatementNumber = scanned.StatementNumber;
            if (!string.IsNullOrWhiteSpace(scanned.ReceiptNumber))
                ReceiptNumber = scanned.ReceiptNumber;
            if (scanned.InvoiceDate.HasValue)
                InvoiceDate = scanned.InvoiceDate.Value;

            Lines.Clear();
            foreach (var sLine in scanned.Lines)
            {
                var cat = sLine.MatchedCatalogItem;
                var lineVm = new InvoiceLineVm
                {
                    CatalogItemId = cat?.Id,
                    ItemName = sLine.ItemName,
                    CategoryId = cat?.CategoryId ?? sLine.SuggestedCategoryId,
                    Quantity = sLine.Quantity,
                    UnitCostPrice = sLine.UnitCostPrice,
                    TotalsChanged = RecalculateInvoiceSummary
                };

                var (pricingMode, unitsPerPack, unitSellPrice) =
                    ScanLineMappingHelper.ResolveScannedLinePricing(sLine, cat, IsExpenseOnly);
                lineVm.PricingMode = pricingMode;
                lineVm.UnitsPerPack = unitsPerPack;
                lineVm.UnitSellPrice = unitSellPrice;

                lineVm.RecalculateFromUnitInputs();
                Lines.Add(lineVm);
            }

            RecalculateInvoiceSummary();
            StatusMessage = $"تم استخراج {Lines.Count} صنفاً بنجاح! يرجى مراجعة الأرقام ثم الضغط على «حفظ الفاتورة».";
            return (true, false, StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            return (false, false, ex.Message);
        }
        finally
        {
            IsScanningImage = false;
        }
    }
}
