using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class CatalogViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private readonly GeminiInvoiceScannerService _scanner;

    public CatalogViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        AppStateService appState,
        GeminiInvoiceScannerService scanner)
    {
        _dbFactory = dbFactory;
        _appState = appState;
        _scanner = scanner;
    }

    public string GetBuffetTitle() => _appState.BuffetTitle;

    [ObservableProperty] private ObservableCollection<CatalogItem> _items = new();
    [ObservableProperty] private ObservableCollection<ItemCategory> _categories = new();
    [ObservableProperty] private ObservableCollection<Supplier> _suppliers = new();
    [ObservableProperty] private string _searchText = string.Empty;

    // Item Editor
    [ObservableProperty] private int _editingItemId;
    [ObservableProperty] private string _itemName = string.Empty;
    [ObservableProperty] private PricingMode _pricingMode = PricingMode.UnitBased;
    [ObservableProperty] private int _unitsPerPack = 1;
    [ObservableProperty] private decimal _defaultUnitSellPrice;
    [ObservableProperty] private decimal _defaultCostPrice;
    [ObservableProperty] private decimal _defaultSellPrice;
    [ObservableProperty] private ItemCategory? _selectedCategory;
    [ObservableProperty] private bool _itemIsActive = true;

    // Smart Purchase Reorder Suggestions (#11)
    [ObservableProperty] private int _targetCycleDays = 30;
    [ObservableProperty] private ObservableCollection<ReorderSuggestionDto> _reorderSuggestions = new();
    [ObservableProperty] private decimal _estimatedOrderTotalCost;
    [ObservableProperty] private int _highWasteItemsCount;
    public bool HasHighWasteItems => HighWasteItemsCount > 0;
    partial void OnHighWasteItemsCountChanged(int value) => OnPropertyChanged(nameof(HasHighWasteItems));

    // New Category / Group
    [ObservableProperty] private string _newCategoryName = string.Empty;
    [ObservableProperty] private bool _newCategoryIsProfitGroup = true;

    // New Supplier
    [ObservableProperty] private string _newSupplierName = string.Empty;
    [ObservableProperty] private bool _newSupplierIsGameya;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isScanningInvoice;

    public bool IsUnitBased => PricingMode == PricingMode.UnitBased;
    public bool IsConsumable => PricingMode == PricingMode.ConsumableZero;
    public decimal PreviewProfitAmount => PricingMode == PricingMode.ConsumableZero ? 0m : DefaultSellPrice - DefaultCostPrice;
    public decimal PreviewProfitPercent =>
        PricingMode != PricingMode.ConsumableZero && DefaultCostPrice > 0m
            ? Math.Round(((DefaultSellPrice - DefaultCostPrice) / DefaultCostPrice) * 100m, 1)
            : 0m;

    private CancellationTokenSource? _searchCts;

    partial void OnSearchTextChanged(string value)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _ = DebouncedSearchAsync(cts.Token);
    }

    private async Task DebouncedSearchAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(180, ct);
            await LoadItemsOnlyAsync(ct);
        }
        catch (OperationCanceledException) { }
    }
    partial void OnUnitsPerPackChanged(int value) => AutoComputeSellPrice();
    partial void OnDefaultUnitSellPriceChanged(decimal value) => AutoComputeSellPrice();
    partial void OnDefaultCostPriceChanged(decimal value) => NotifyMarginChanged();
    partial void OnPricingModeChanged(PricingMode value)
    {
        OnPropertyChanged(nameof(IsUnitBased));
        OnPropertyChanged(nameof(IsConsumable));
        AutoComputeSellPrice();
    }

    private void NotifyMarginChanged()
    {
        OnPropertyChanged(nameof(PreviewProfitAmount));
        OnPropertyChanged(nameof(PreviewProfitPercent));
    }

    private void AutoComputeSellPrice()
    {
        if (PricingMode == PricingMode.ConsumableZero)
        {
            DefaultSellPrice = 0m;
        }
        else if (PricingMode == PricingMode.UnitBased)
        {
            DefaultSellPrice = Math.Round(Math.Max(1, UnitsPerPack) * DefaultUnitSellPrice, 2);
        }
        else
        {
            DefaultSellPrice = Math.Round(DefaultUnitSellPrice, 2);
        }
        NotifyMarginChanged();
    }

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        Categories = new ObservableCollection<ItemCategory>(await db.ItemCategories.OrderBy(c => c.Id).ToListAsync());
        Suppliers = new ObservableCollection<Supplier>(await db.Suppliers.OrderByDescending(s => s.IsGameya).ToListAsync());
        await LoadItemsOnlyAsync();
        await ComputeReorderSuggestionsAsync();
    }

    [RelayCommand]
    public async Task ComputeReorderSuggestionsAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var forecast = new DemandForecastService(db);
        var list = await forecast.GenerateReorderSuggestionsAsync(TargetCycleDays);
        ReorderSuggestions = new ObservableCollection<ReorderSuggestionDto>(list);
        HighWasteItemsCount = list.Count(i => i.IsHighWasteWarning);
        RefreshOrderTotalCost();
    }

    [RelayCommand]
    public void RefreshOrderTotalCost()
    {
        EstimatedOrderTotalCost = ReorderSuggestions.Sum(s => s.EstimatedOrderCost);
    }

    private async Task LoadItemsOnlyAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var query = db.CatalogItems.Include(c => c.Category).AsQueryable();
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var t = SearchText.Trim();
            query = query.Where(c => c.Name.Contains(t));
        }
        var items = await query.OrderBy(c => c.Name).ToListAsync(ct);
        if (!ct.IsCancellationRequested)
            Items = new ObservableCollection<CatalogItem>(items);
    }

    [RelayCommand]
    private async Task SaveItemAsync() => await SaveItemCoreAsync();

    public async Task<bool> SaveItemCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(ItemName))
        {
            StatusMessage = "يرجى إدخال اسم الصنف.";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }
        if (DefaultCostPrice < 0m || DefaultUnitSellPrice < 0m)
        {
            StatusMessage = "أسعار التكلفة والبيع لا يمكن أن تكون سالبة.";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }

        AutoComputeSellPrice();
        await using var db = await _dbFactory.CreateDbContextAsync();
        var trimmed = ItemName.Trim();
        var normName = GeminiInvoiceScannerService.NormalizeArabic(trimmed);

        var duplicate = (await db.CatalogItems.AsNoTracking().ToListAsync())
            .FirstOrDefault(c => c.Id != EditingItemId &&
                (string.IsNullOrEmpty(c.NormalizedName) ? GeminiInvoiceScannerService.NormalizeArabic(c.Name) : c.NormalizedName) == normName);
        if (duplicate != null)
        {
            StatusMessage = $"يوجد صنف مسجل مسبقاً بنفس الاسم ({duplicate.Name}).";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }

        bool isEdit = EditingItemId > 0;
        if (!isEdit)
        {
            db.CatalogItems.Add(new CatalogItem
            {
                Name = trimmed,
                NormalizedName = normName,
                PricingMode = PricingMode,
                UnitsPerPack = Math.Max(1, UnitsPerPack),
                DefaultUnitSellPrice = DefaultUnitSellPrice,
                DefaultCostPrice = DefaultCostPrice,
                DefaultSellPrice = DefaultSellPrice,
                CategoryId = SelectedCategory?.Id,
                IsActive = ItemIsActive,
                UpdatedAt = DateTime.Now
            });
        }
        else
        {
            var existing = await db.CatalogItems.FindAsync(EditingItemId);
            if (existing != null)
            {
                existing.Name = trimmed;
                existing.NormalizedName = normName;
                existing.PricingMode = PricingMode;
                existing.UnitsPerPack = Math.Max(1, UnitsPerPack);
                existing.DefaultUnitSellPrice = DefaultUnitSellPrice;
                existing.DefaultCostPrice = DefaultCostPrice;
                existing.DefaultSellPrice = DefaultSellPrice;
                existing.CategoryId = SelectedCategory?.Id;
                existing.IsActive = ItemIsActive;
                existing.UpdatedAt = DateTime.Now;
            }
        }

        await db.SaveChangesAsync();
        ClearItemForm();
        await LoadItemsOnlyAsync();
        await ComputeReorderSuggestionsAsync();
        StatusMessage = isEdit ? "تم تحديث الصنف بنجاح." : "تم حفظ الصنف في الكتالوج الذكي بنجاح.";
        _appState.ShowToast(StatusMessage);
        return true;
    }

    [RelayCommand]
    public void EditItem(CatalogItem? item)
    {
        if (item == null) return;
        EditingItemId = item.Id;
        ItemName = item.Name;
        PricingMode = item.PricingMode;
        UnitsPerPack = item.UnitsPerPack;
        DefaultUnitSellPrice = item.PricingMode == PricingMode.DirectPrice ? item.DefaultSellPrice : item.DefaultUnitSellPrice;
        DefaultCostPrice = item.DefaultCostPrice;
        DefaultSellPrice = item.DefaultSellPrice;
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == item.CategoryId);
        ItemIsActive = item.IsActive;
    }

    [RelayCommand]
    private async Task DeleteItemAsync(CatalogItem? item)
    {
        if (item == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var entity = await db.CatalogItems.FindAsync(item.Id);
            if (entity != null)
            {
                db.CatalogItems.Remove(entity);
                await db.SaveChangesAsync();
            }
            if (EditingItemId == item.Id) ClearItemForm();
            await LoadItemsOnlyAsync();
            await ComputeReorderSuggestionsAsync();
            StatusMessage = "تم حذف الصنف من الكتالوج.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذر حذف الصنف: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    public void ClearItemForm()
    {
        EditingItemId = 0;
        ItemName = string.Empty;
        PricingMode = PricingMode.UnitBased;
        UnitsPerPack = 1;
        DefaultUnitSellPrice = 0m;
        DefaultCostPrice = 0m;
        DefaultSellPrice = 0m;
        SelectedCategory = Categories.FirstOrDefault();
        ItemIsActive = true;
        StatusMessage = string.Empty;
        NotifyMarginChanged();
    }

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCategoryName)) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var cat = new ItemCategory
        {
            Name = NewCategoryName.Trim(),
            IsProfitGroup = NewCategoryIsProfitGroup,
            ColorHex = NewCategoryIsProfitGroup ? "#10B981" : "#3B82F6"
        };
        db.ItemCategories.Add(cat);
        await db.SaveChangesAsync();
        NewCategoryName = string.Empty;
        Categories = new ObservableCollection<ItemCategory>(await db.ItemCategories.OrderBy(c => c.Id).ToListAsync());
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == cat.Id);
        StatusMessage = "تمت إضافة المجموعة / الفئة بنجاح.";
        _appState.ShowToast(StatusMessage);
    }

    [RelayCommand]
    private async Task AddSupplierAsync()
    {
        if (string.IsNullOrWhiteSpace(NewSupplierName)) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        db.Suppliers.Add(new Supplier
        {
            Name = NewSupplierName.Trim(),
            IsGameya = NewSupplierIsGameya
        });
        await db.SaveChangesAsync();
        NewSupplierName = string.Empty;
        NewSupplierIsGameya = false;
        await LoadAsync();
        StatusMessage = "تمت إضافة المورد بنجاح.";
        _appState.ShowToast(StatusMessage);
    }

    public async Task<(bool Ok, bool MissingKey, InvoiceScanReviewViewModel? ReviewVm, string Message)> PrepareCatalogImportFromInvoiceAsync(
        string sourceFilePath)
    {
        if (IsScanningInvoice)
            return (false, false, null, "جاري تحليل صورة فاتورة أخرى حالياً...");

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync();
        var apiKey = SecretProtectionService.Unprotect(settings?.GeminiApiKey);
        var model = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(settings?.GeminiModel);

        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, true, null, "لم يتم إضافة مفتاح Gemini API في الإعدادات بعد.");

        IsScanningInvoice = true;
        StatusMessage = "جاري قراءة الأصناف والأسعار من صورة الفاتورة بالذكاء الاصطناعي...";
        try
        {
            var catalogList = await db.CatalogItems.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
            var aliases = await db.CatalogItemAliases.AsNoTracking().ToListAsync();
            var categories = await db.ItemCategories.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            var scanned = await _scanner.ScanInvoiceImageAsync(sourceFilePath, apiKey, catalogList, model, aliases, categories);

            if (scanned.Lines.Count == 0)
                return (false, false, null, "لم يتم العثور على أي أصناف واضحة في صورة الفاتورة.");

            var reviewVm = new InvoiceScanReviewViewModel(
                _dbFactory,
                sourceFilePath,
                scanned,
                catalogList,
                isExpenseOnly: false,
                pendingJobId: null,
                mobileInboxItemId: null,
                isCatalogImportMode: true,
                categories: categories);

            return (true, false, reviewVm, $"تم استخراج {scanned.Lines.Count} صنفاً بنجاح.");
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            return (false, false, null, ex.Message);
        }
        finally
        {
            IsScanningInvoice = false;
        }
    }
}
