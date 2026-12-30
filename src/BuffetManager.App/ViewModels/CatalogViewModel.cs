using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class CatalogViewModel : ObservableObject, IDisposable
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
    [ObservableProperty] private string _itemBarcode = string.Empty;
    [ObservableProperty] private PricingMode _pricingMode = PricingMode.UnitBased;
    [ObservableProperty] private int _unitsPerPack = 1;
    [ObservableProperty] private decimal _defaultUnitSellPrice;
    [ObservableProperty] private decimal _defaultCostPrice;
    [ObservableProperty] private decimal _defaultSellPrice;
    [ObservableProperty] private ItemCategory? _selectedCategory;
    [ObservableProperty] private Supplier? _preferredSupplier;
    [ObservableProperty] private decimal _minStockQuantity;
    [ObservableProperty] private bool _itemIsActive = true;
    [ObservableProperty] private bool _showOnlyPriceSpike;
    [ObservableProperty] private ObservableCollection<CatalogPriceHistory> _editingItemPriceHistory = new();
    [ObservableProperty] private ObservableCollection<CatalogItemAlias> _editingItemAliases = new();
    [ObservableProperty] private ObservableCollection<CatalogAliasRowVm> _allAliases = new();
    [ObservableProperty] private string _aliasSearchText = string.Empty;
    public bool IsEditingItem => EditingItemId > 0;
    partial void OnEditingItemIdChanged(int value) => OnPropertyChanged(nameof(IsEditingItem));

    // Smart Purchase Reorder Suggestions (#11)
    [ObservableProperty] private int _targetCycleDays = 30;
    [ObservableProperty] private ObservableCollection<ReorderSuggestionDto> _reorderSuggestions = new();
    [ObservableProperty] private decimal _estimatedOrderTotalCost;
    [ObservableProperty] private int _highWasteItemsCount;
    public bool HasHighWasteItems => HighWasteItemsCount > 0;
    partial void OnHighWasteItemsCountChanged(int value) => OnPropertyChanged(nameof(HasHighWasteItems));

    // New / Edit Category / Group
    [ObservableProperty] private ItemCategory? _editingCategory;
    [ObservableProperty] private string _newCategoryName = string.Empty;
    [ObservableProperty] private bool _newCategoryIsProfitGroup = true;
    public string CategorySubmitText => EditingCategory != null ? "حفظ تعديل المجموعة" : "+ إضافة";

    // New / Edit Supplier
    [ObservableProperty] private Supplier? _editingSupplier;
    [ObservableProperty] private string _newSupplierName = string.Empty;
    [ObservableProperty] private bool _newSupplierIsGameya;
    public string SupplierSubmitText => EditingSupplier != null ? "حفظ تعديل المورد" : "+ إضافة";

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _isScanningInvoice;

    public bool IsUnitBased => PricingMode == PricingMode.UnitBased;
    public bool IsConsumable => PricingMode == PricingMode.ConsumableZero;
    public decimal PreviewProfitAmount => PricingMode == PricingMode.ConsumableZero ? 0m : DefaultSellPrice - DefaultCostPrice;
    public decimal PreviewProfitPercent =>
        PricingMode != PricingMode.ConsumableZero && DefaultCostPrice > 0m
            ? Math.Round(((DefaultSellPrice - DefaultCostPrice) / DefaultCostPrice) * 100m, 1)
            : 0m;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _aliasSearchCts;
    private int _itemsLoadSeq;

    partial void OnSearchTextChanged(string value)
    {
        var oldCts = _searchCts;
        try { oldCts?.Cancel(); } catch { }
        try { oldCts?.Dispose(); } catch { }
        var cts = _searchCts = new CancellationTokenSource();
        _ = DebouncedSearchAsync(cts.Token);
    }

    public void Dispose()
    {
        var cts = _searchCts;
        _searchCts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }

        var aliasCts = _aliasSearchCts;
        _aliasSearchCts = null;
        try { aliasCts?.Cancel(); } catch { }
        try { aliasCts?.Dispose(); } catch { }
    }

    partial void OnAliasSearchTextChanged(string value)
    {
        var oldCts = _aliasSearchCts;
        try { oldCts?.Cancel(); } catch { }
        try { oldCts?.Dispose(); } catch { }
        var cts = _aliasSearchCts = new CancellationTokenSource();
        _ = DebouncedAliasSearchAsync(cts.Token);
    }

    private async Task DebouncedAliasSearchAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(200, ct);
            if (!ct.IsCancellationRequested)
                await LoadAllAliasesAsync();
        }
        catch (OperationCanceledException) { }
    }

    public sealed record CatalogAliasRowVm(
        int Id,
        int CatalogItemId,
        string CatalogItemName,
        string AliasName,
        string SourceLabel,
        int UsageCount,
        string LastUsedText);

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
        await LoadAllAliasesAsync();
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

    partial void OnShowOnlyPriceSpikeChanged(bool value) => _ = LoadItemsOnlyAsync();

    private async Task LoadItemsOnlyAsync(CancellationToken ct = default)
    {
        int seq = Interlocked.Increment(ref _itemsLoadSeq);
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        IEnumerable<CatalogItem> filtered;

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var hits = await CatalogSearchService.SearchAsync(db, SearchText, maxResults: 200, includeInactive: true, ct: ct);
            filtered = hits.Select(h => h.Item);
        }
        else
        {
            filtered = await db.CatalogItems
                .Include(c => c.Category)
                .Include(c => c.PreferredSupplier)
                .AsNoTracking()
                .OrderBy(c => c.Name)
                .ToListAsync(ct);
        }

        if (ShowOnlyPriceSpike)
        {
            var spikeCutoff = DateTime.Now.AddDays(-60);
            var recentHistories = await db.CatalogPriceHistories
                .AsNoTracking()
                .Where(h => h.RecordedAt >= spikeCutoff)
                .OrderByDescending(h => h.RecordedAt)
                .ThenByDescending(h => h.Id)
                .Take(2000)
                .ToListAsync(ct);

            var spikedIds = new HashSet<int>();
            foreach (var grp in recentHistories.GroupBy(h => h.CatalogItemId))
            {
                var arr = grp.Take(2).ToList();
                if (arr.Count == 2 && arr[1].CostPrice > 0m && arr[0].CostPrice > arr[1].CostPrice)
                    spikedIds.Add(grp.Key);
            }
            filtered = filtered.Where(c => spikedIds.Contains(c.Id));
        }

        if (!ct.IsCancellationRequested && seq == Volatile.Read(ref _itemsLoadSeq))
            Items = new ObservableCollection<CatalogItem>(filtered);
    }

    [RelayCommand]
    private async Task SaveItemAsync() => await SaveItemCoreAsync();

    public async Task<bool> SaveItemCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(ItemName))
        {
            IsStatusError = true;
            StatusMessage = "يرجى إدخال اسم الصنف.";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }
        if (DefaultCostPrice < 0m || DefaultUnitSellPrice < 0m || MinStockQuantity < 0m)
        {
            IsStatusError = true;
            StatusMessage = "أسعار التكلفة والبيع والحد الأدنى لا يمكن أن تكون سالبة.";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }

        AutoComputeSellPrice();
        await using var db = await _dbFactory.CreateDbContextAsync();
        var trimmed = ItemName.Trim();
        var normName = GeminiInvoiceScannerService.NormalizeArabic(trimmed);
        var normBarcode = BarcodeService.NormalizeBarcode(ItemBarcode);

        var allSnap = await db.CatalogItems.AsNoTracking().ToListAsync();
        var duplicate = allSnap.FirstOrDefault(c => c.Id != EditingItemId &&
            (string.IsNullOrEmpty(c.NormalizedName) ? GeminiInvoiceScannerService.NormalizeArabic(c.Name) : c.NormalizedName) == normName);
        if (duplicate != null)
        {
            IsStatusError = true;
            StatusMessage = $"يوجد صنف مسجل مسبقاً بنفس الاسم ({duplicate.Name}).";
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }

        if (!string.IsNullOrEmpty(normBarcode))
        {
            var bcConflict = allSnap.FirstOrDefault(c => c.Id != EditingItemId &&
                string.Equals(c.Barcode, normBarcode, StringComparison.OrdinalIgnoreCase));
            if (bcConflict != null)
            {
                IsStatusError = true;
                StatusMessage = $"الباركود ({normBarcode}) مرتبط بالفعل بالصنف «{bcConflict.Name}».";
                _appState.ShowToast(StatusMessage, isError: true);
                return false;
            }
        }

        bool isEdit = EditingItemId > 0;
        if (!isEdit)
        {
            db.CatalogItems.Add(new CatalogItem
            {
                Name = trimmed,
                NormalizedName = normName,
                Barcode = normBarcode,
                PricingMode = PricingMode,
                UnitsPerPack = Math.Max(1, UnitsPerPack),
                DefaultUnitSellPrice = DefaultUnitSellPrice,
                DefaultCostPrice = DefaultCostPrice,
                DefaultSellPrice = DefaultSellPrice,
                CategoryId = SelectedCategory?.Id,
                SupplierId = PreferredSupplier?.Id,
                MinStockQuantity = MinStockQuantity,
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
                existing.Barcode = normBarcode;
                existing.PricingMode = PricingMode;
                existing.UnitsPerPack = Math.Max(1, UnitsPerPack);
                existing.DefaultUnitSellPrice = DefaultUnitSellPrice;
                existing.DefaultCostPrice = DefaultCostPrice;
                existing.DefaultSellPrice = DefaultSellPrice;
                existing.CategoryId = SelectedCategory?.Id;
                existing.SupplierId = PreferredSupplier?.Id;
                existing.MinStockQuantity = MinStockQuantity;
                existing.IsActive = ItemIsActive;
                existing.UpdatedAt = DateTime.Now;
            }
        }

        await db.SaveChangesAsync();
        await CatalogSearchService.RebuildIndexAsync(db);
        ClearItemForm();
        await LoadItemsOnlyAsync();
        await ComputeReorderSuggestionsAsync();
        IsStatusError = false;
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
        ItemBarcode = item.Barcode ?? string.Empty;
        PricingMode = item.PricingMode;
        UnitsPerPack = item.UnitsPerPack;
        DefaultUnitSellPrice = item.PricingMode == PricingMode.DirectPrice ? item.DefaultSellPrice : item.DefaultUnitSellPrice;
        DefaultCostPrice = item.DefaultCostPrice;
        DefaultSellPrice = item.DefaultSellPrice;
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == item.CategoryId);
        PreferredSupplier = Suppliers.FirstOrDefault(s => s.Id == item.SupplierId);
        MinStockQuantity = item.MinStockQuantity;
        ItemIsActive = item.IsActive;
        _ = LoadEditingItemDetailsAsync(item.Id);
    }

    public async Task<IReadOnlyList<CatalogPriceHistory>> GetPriceHistoryForItemAsync(int catalogItemId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        return await db.CatalogPriceHistories
            .AsNoTracking()
            .Where(h => h.CatalogItemId == catalogItemId)
            .OrderBy(h => h.RecordedAt)
            .ThenBy(h => h.Id)
            .ToListAsync();
    }

    public async Task LoadEditingItemDetailsAsync(int catalogItemId)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var histories = await db.CatalogPriceHistories
                .Include(h => h.Supplier)
                .AsNoTracking()
                .Where(h => h.CatalogItemId == catalogItemId)
                .OrderByDescending(h => h.RecordedAt)
                .ThenByDescending(h => h.Id)
                .Take(20)
                .ToListAsync();
            EditingItemPriceHistory = new ObservableCollection<CatalogPriceHistory>(histories);

            var aliases = await db.CatalogItemAliases
                .AsNoTracking()
                .Where(a => a.CatalogItemId == catalogItemId)
                .OrderByDescending(a => a.UsageCount)
                .ThenByDescending(a => a.LastUsedAtUtc)
                .ToListAsync();
            EditingItemAliases = new ObservableCollection<CatalogItemAlias>(aliases);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CatalogViewModel.LoadItemDetails", ex.Message);
        }
    }

    [RelayCommand]
    private async Task LoadAllAliasesAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var q = db.CatalogItemAliases
                .AsNoTracking()
                .Include(a => a.CatalogItem)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(AliasSearchText))
            {
                var norm = GeminiInvoiceScannerService.NormalizeArabic(AliasSearchText);
                var raw = AliasSearchText.Trim();
                q = q.Where(a =>
                    a.AliasName.Contains(raw) ||
                    a.NormalizedAlias.Contains(norm) ||
                    (a.CatalogItem != null && a.CatalogItem.Name.Contains(raw)));
            }

            var list = await q
                .OrderByDescending(a => a.LastUsedAtUtc)
                .ThenBy(a => a.UsageCount)
                .Take(300)
                .ToListAsync();

            AllAliases = new ObservableCollection<CatalogAliasRowVm>(list.Select(a => new CatalogAliasRowVm(
                a.Id,
                a.CatalogItemId,
                a.CatalogItem?.Name ?? $"#{a.CatalogItemId}",
                a.AliasName,
                a.Source switch
                {
                    "ManualLink" => "ربط يدوي",
                    "ScanReviewCreate" => "إنشاء من المسح",
                    "ScanReviewBatch" => "استيراد جماعي",
                    _ => a.Source
                },
                a.UsageCount,
                ArabicTimeFormatter.ToRelativeWithTimestamp(a.LastUsedAtUtc))));
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CatalogViewModel.LoadAllAliases", ex.Message);
        }
    }

    [RelayCommand]
    private async Task DeleteGlobalAliasAsync(CatalogAliasRowVm? row)
    {
        if (row == null) return;
        await DeleteAliasCoreAsync(row.Id);
        AllAliases.Remove(row);
    }

    [RelayCommand]
    private async Task PruneLowUsageAliasesAsync()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-90);
            await using var db = await _dbFactory.CreateDbContextAsync();
            var stale = await db.CatalogItemAliases
                .Where(a => a.UsageCount <= 1 && a.LastUsedAtUtc < cutoff)
                .ToListAsync();
            if (stale.Count == 0)
            {
                _appState.ShowToast("لا توجد مرادفات مهجورة (استخدام واحد أقدم من 90 يوماً).");
                return;
            }
            db.CatalogItemAliases.RemoveRange(stale);
            await db.SaveChangesAsync();
            await CatalogSearchService.RebuildIndexAsync(db);
            await LoadAllAliasesAsync();
            _appState.ShowToast($"تم تطهير {stale.Count} مرادف مهجور.");
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر تطهير المرادفات: {ex.Message}", isError: true);
        }
    }

    private async Task DeleteAliasCoreAsync(int aliasId)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.CatalogItemAliases.FindAsync(aliasId);
        if (entity != null)
        {
            db.CatalogItemAliases.Remove(entity);
            await db.SaveChangesAsync();
            await CatalogSearchService.RebuildIndexAsync(db);
        }
        _appState.ShowToast("تم حذف المرادف.");
    }

    [RelayCommand]
    private async Task DeleteAliasAsync(CatalogItemAlias? alias)
    {
        if (alias == null) return;
        try
        {
            await DeleteAliasCoreAsync(alias.Id);
            EditingItemAliases.Remove(alias);
            await LoadAllAliasesAsync();
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = $"تعذر حذف المرادف: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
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
            IsStatusError = false;
            StatusMessage = "تم حذف الصنف من الكتالوج.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = $"تعذر حذف الصنف: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    public void GenerateItemBarcode()
    {
        int seed = EditingItemId > 0 ? EditingItemId : (Items.Count > 0 ? Items.Max(i => i.Id) + 1 : 1);
        ItemBarcode = BarcodeService.GenerateInternalCode(seed);
    }

    [RelayCommand]
    public void ClearItemForm()
    {
        EditingItemId = 0;
        ItemName = string.Empty;
        ItemBarcode = string.Empty;
        PricingMode = PricingMode.UnitBased;
        UnitsPerPack = 1;
        DefaultUnitSellPrice = 0m;
        DefaultCostPrice = 0m;
        DefaultSellPrice = 0m;
        SelectedCategory = Categories.FirstOrDefault();
        PreferredSupplier = null;
        MinStockQuantity = 0m;
        ItemIsActive = true;
        EditingItemPriceHistory.Clear();
        EditingItemAliases.Clear();
        CancelEditCategory();
        IsStatusError = false;
        StatusMessage = string.Empty;
        NotifyMarginChanged();
    }

    [RelayCommand]
    private void BeginEditCategory(ItemCategory? category)
    {
        if (category == null) return;
        EditingCategory = category;
        NewCategoryName = category.Name;
        NewCategoryIsProfitGroup = category.IsProfitGroup;
        OnPropertyChanged(nameof(CategorySubmitText));
    }

    [RelayCommand]
    private void CancelEditCategory()
    {
        EditingCategory = null;
        NewCategoryName = string.Empty;
        NewCategoryIsProfitGroup = true;
        OnPropertyChanged(nameof(CategorySubmitText));
    }

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCategoryName)) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            ItemCategory? savedCat = null;
            if (EditingCategory != null)
            {
                savedCat = await db.ItemCategories.FindAsync(EditingCategory.Id);
                if (savedCat != null)
                {
                    savedCat.Name = NewCategoryName.Trim();
                    savedCat.IsProfitGroup = NewCategoryIsProfitGroup;
                    savedCat.ColorHex = NewCategoryIsProfitGroup ? "#047857" : "#3B82F6";
                }
            }
            else
            {
                savedCat = new ItemCategory
                {
                    Name = NewCategoryName.Trim(),
                    IsProfitGroup = NewCategoryIsProfitGroup,
                    ColorHex = NewCategoryIsProfitGroup ? "#047857" : "#3B82F6"
                };
                db.ItemCategories.Add(savedCat);
            }
            await db.SaveChangesAsync();
            var wasEdit = EditingCategory != null;
            EditingCategory = null;
            NewCategoryName = string.Empty;
            OnPropertyChanged(nameof(CategorySubmitText));
            Categories = new ObservableCollection<ItemCategory>(await db.ItemCategories.OrderBy(c => c.Id).ToListAsync());
            if (savedCat != null)
                SelectedCategory = Categories.FirstOrDefault(c => c.Id == savedCat.Id);
            await LoadItemsOnlyAsync();
            IsStatusError = false;
            StatusMessage = wasEdit ? "تم تحديث المجموعة بنجاح." : "تمت إضافة المجموعة / الفئة بنجاح.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = $"تعذر حفظ المجموعة: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task DeleteCategoryAsync(ItemCategory? category)
    {
        if (category == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            bool inUse = await db.CatalogItems.AnyAsync(c => c.CategoryId == category.Id) ||
                         await db.InvoiceLines.AnyAsync(l => l.CategoryId == category.Id);
            if (inUse)
            {
                IsStatusError = true;
                StatusMessage = $"لا يمكن حذف المجموعة «{category.Name}» لأنها مستخدمة في أصناف أو فواتير حالية.";
                _appState.ShowToast(StatusMessage, isError: true);
                return;
            }
            var entity = await db.ItemCategories.FindAsync(category.Id);
            if (entity != null)
            {
                db.ItemCategories.Remove(entity);
                await db.SaveChangesAsync();
            }
            if (EditingCategory?.Id == category.Id) CancelEditCategory();
            Categories = new ObservableCollection<ItemCategory>(await db.ItemCategories.OrderBy(c => c.Id).ToListAsync());
            IsStatusError = false;
            StatusMessage = "تم حذف المجموعة بنجاح.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = $"تعذر حذف المجموعة: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private void BeginEditSupplier(Supplier? supplier)
    {
        if (supplier == null) return;
        EditingSupplier = supplier;
        NewSupplierName = supplier.Name;
        NewSupplierIsGameya = supplier.IsGameya;
        OnPropertyChanged(nameof(SupplierSubmitText));
    }

    [RelayCommand]
    private void CancelEditSupplier()
    {
        EditingSupplier = null;
        NewSupplierName = string.Empty;
        NewSupplierIsGameya = false;
        OnPropertyChanged(nameof(SupplierSubmitText));
    }

    [RelayCommand]
    private async Task AddSupplierAsync()
    {
        if (string.IsNullOrWhiteSpace(NewSupplierName)) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            bool wasEdit = EditingSupplier != null;
            if (EditingSupplier != null)
            {
                var existing = await db.Suppliers.FindAsync(EditingSupplier.Id);
                if (existing != null)
                {
                    existing.Name = NewSupplierName.Trim();
                    existing.IsGameya = NewSupplierIsGameya;
                }
            }
            else
            {
                db.Suppliers.Add(new Supplier
                {
                    Name = NewSupplierName.Trim(),
                    IsGameya = NewSupplierIsGameya
                });
            }
            await db.SaveChangesAsync();
            EditingSupplier = null;
            NewSupplierName = string.Empty;
            NewSupplierIsGameya = false;
            OnPropertyChanged(nameof(SupplierSubmitText));
            await LoadAsync();
            IsStatusError = false;
            StatusMessage = wasEdit ? "تم تحديث بيانات المورد بنجاح." : "تمت إضافة المورد بنجاح.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = $"تعذر حفظ المورد: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task DeleteSupplierAsync(Supplier? supplier)
    {
        if (supplier == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            bool inUse = await db.Invoices.AnyAsync(i => i.SupplierId == supplier.Id) ||
                         await db.Returns.AnyAsync(r => r.SupplierId == supplier.Id);
            if (inUse)
            {
                IsStatusError = true;
                StatusMessage = $"لا يمكن حذف المورد «{supplier.Name}» لارتباطه بفواتير أو مرتجعات مسجلة.";
                _appState.ShowToast(StatusMessage, isError: true);
                return;
            }
            var entity = await db.Suppliers.FindAsync(supplier.Id);
            if (entity != null)
            {
                db.Suppliers.Remove(entity);
                await db.SaveChangesAsync();
            }
            if (EditingSupplier?.Id == supplier.Id) CancelEditSupplier();
            await LoadAsync();
            IsStatusError = false;
            StatusMessage = "تم حذف المورد بنجاح.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            IsStatusError = true;
            StatusMessage = $"تعذر حذف المورد: {ex.Message}";
            _appState.ShowToast(StatusMessage, isError: true);
        }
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
