using System.Collections.ObjectModel;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class ScanReviewLineVm : ObservableObject
{
    private bool _isUpdating;
    public Action? TotalsChanged { get; set; }

    [ObservableProperty] private int? _matchedCatalogItemId;
    [ObservableProperty] private string _rawExtractedName = string.Empty;
    [ObservableProperty] private string _itemName = string.Empty;
    [ObservableProperty] private int? _categoryId;
    [ObservableProperty] private decimal _quantity = 1m;
    [ObservableProperty] private decimal _unitCostPrice;
    [ObservableProperty] private decimal _totalCost;
    [ObservableProperty] private PricingMode _pricingMode = PricingMode.DirectPrice;
    [ObservableProperty] private int _unitsPerPack = 1;
    [ObservableProperty] private decimal _unitSellPrice;
    [ObservableProperty] private decimal _totalSellValue;
    [ObservableProperty] private MatchConfidence _confidence = MatchConfidence.Unmatched;
    [ObservableProperty] private bool _includeInCatalog = true;

    public bool NeedsAttention => Confidence != MatchConfidence.High;
    public string ConfidenceBadge => Confidence switch
    {
        MatchConfidence.High => "مطابق",
        MatchConfidence.Low => "مراجعة",
        _ => "غير مطابق"
    };

    partial void OnConfidenceChanged(MatchConfidence value)
    {
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(ConfidenceBadge));
    }

    partial void OnQuantityChanged(decimal value) => Recalculate();
    partial void OnUnitCostPriceChanged(decimal value) => Recalculate();
    partial void OnUnitsPerPackChanged(int value) => Recalculate();
    partial void OnUnitSellPriceChanged(decimal value) => Recalculate();
    partial void OnPricingModeChanged(PricingMode value) => Recalculate();

    partial void OnTotalSellValueChanged(decimal value)
    {
        if (_isUpdating) return;
        _isUpdating = true;
        try
        {
            if (PricingMode == PricingMode.ConsumableZero)
            {
                TotalSellValue = 0m;
                UnitSellPrice = 0m;
            }
            else if (Quantity > 0)
            {
                var perPack = value / Quantity;
                if (PricingMode == PricingMode.UnitBased && UnitsPerPack > 0)
                {
                    var candidateUnit = Math.Round(perPack / UnitsPerPack, 2);
                    if (Math.Abs(Math.Round(candidateUnit * UnitsPerPack * Quantity, 2) - value) <= 0.05m)
                    {
                        UnitSellPrice = candidateUnit;
                    }
                    else
                    {
                        PricingMode = PricingMode.DirectPrice;
                        UnitsPerPack = 1;
                        UnitSellPrice = Math.Round(perPack, 2);
                    }
                }
                else
                {
                    PricingMode = PricingMode.DirectPrice;
                    UnitsPerPack = 1;
                    UnitSellPrice = Math.Round(perPack, 2);
                }
            }
            TotalsChanged?.Invoke();
        }
        finally
        {
            _isUpdating = false;
        }
    }

    public void Recalculate()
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
            TotalSellValue = model.TotalSellValue;
            TotalsChanged?.Invoke();
        }
        finally
        {
            _isUpdating = false;
        }
    }

    public void LinkToCatalogItem(CatalogItem item)
    {
        _isUpdating = true;
        try
        {
            MatchedCatalogItemId = item.Id;
            ItemName = item.Name;
            CategoryId = item.CategoryId;
            PricingMode = item.PricingMode;
            UnitsPerPack = Math.Max(1, item.UnitsPerPack);
            if (UnitSellPrice <= 0m)
            {
                UnitSellPrice = item.PricingMode == PricingMode.DirectPrice
                    ? item.DefaultSellPrice
                    : item.DefaultUnitSellPrice;
            }
            Confidence = MatchConfidence.High;
        }
        finally
        {
            _isUpdating = false;
        }
        Recalculate();
    }
}

public partial class InvoiceScanReviewViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;

    public InvoiceScanReviewViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        string imagePath,
        ScannedInvoiceResult parsed,
        IReadOnlyList<CatalogItem> catalogItems,
        bool isExpenseOnly,
        int? pendingJobId = null,
        int? mobileInboxItemId = null,
        bool isCatalogImportMode = false,
        IReadOnlyList<ItemCategory>? categories = null,
        IReadOnlyList<Supplier>? suppliers = null,
        InvoiceSourceType initialSourceType = InvoiceSourceType.Gameya)
    {
        _dbFactory = dbFactory;
        ImagePath = imagePath;
        PendingJobId = pendingJobId;
        MobileInboxItemId = mobileInboxItemId;
        IsCatalogImportMode = isCatalogImportMode;
        CatalogItems = new ObservableCollection<CatalogItem>(catalogItems);
        Categories = new ObservableCollection<ItemCategory>(categories ?? Array.Empty<ItemCategory>());
        AvailableSuppliers = new ObservableCollection<Supplier>(suppliers ?? Array.Empty<Supplier>());
        SelectedDefaultCategory = Categories.FirstOrDefault();
        _sourceType = initialSourceType;
        if (!string.IsNullOrWhiteSpace(parsed.SuggestedSupplierName) && AvailableSuppliers.Count > 0)
        {
            var normSup = GeminiInvoiceScannerService.NormalizeArabic(parsed.SuggestedSupplierName);
            SelectedSupplier = AvailableSuppliers.FirstOrDefault(s =>
            {
                var sn = GeminiInvoiceScannerService.NormalizeArabic(s.Name);
                return sn == normSup || (!string.IsNullOrEmpty(normSup) && (sn.Contains(normSup, StringComparison.Ordinal) || normSup.Contains(sn, StringComparison.Ordinal)));
            });
        }
        SelectedSupplier ??= initialSourceType == InvoiceSourceType.Gameya
            ? AvailableSuppliers.FirstOrDefault(s => s.IsGameya) ?? AvailableSuppliers.FirstOrDefault()
            : AvailableSuppliers.FirstOrDefault(s => !s.IsGameya) ?? AvailableSuppliers.FirstOrDefault();

        StatementNumber = parsed.StatementNumber ?? string.Empty;
        ReceiptNumber = parsed.ReceiptNumber ?? string.Empty;
        InvoiceDate = parsed.InvoiceDate ?? DateTime.Today;
        SuggestedSupplierName = parsed.SuggestedSupplierName;
        PrintedTotal = parsed.PrintedTotal;
        HandwrittenGrandTotal = parsed.HandwrittenGrandTotal;

        foreach (var sLine in parsed.Lines)
        {
            var cat = sLine.MatchedCatalogItem;
            var vm = new ScanReviewLineVm
            {
                MatchedCatalogItemId = cat?.Id,
                RawExtractedName = !string.IsNullOrWhiteSpace(sLine.RawExtractedName) ? sLine.RawExtractedName : sLine.ItemName,
                ItemName = cat?.Name ?? sLine.ItemName,
                CategoryId = cat?.CategoryId ?? sLine.SuggestedCategoryId,
                Quantity = sLine.Quantity,
                UnitCostPrice = sLine.UnitCostPrice,
                Confidence = sLine.Confidence,
                TotalsChanged = RecalculateSummary
            };

            if (isExpenseOnly || sLine.IsLikelyConsumable)
            {
                vm.PricingMode = PricingMode.ConsumableZero;
                vm.UnitsPerPack = 1;
                vm.UnitSellPrice = 0m;
            }
            else if (sLine.HandwrittenTotalSellValue is > 0)
            {
                var totalHandwritten = sLine.HandwrittenTotalSellValue.Value;
                var units = cat?.PricingMode == PricingMode.UnitBased
                    ? Math.Max(1, cat.UnitsPerPack)
                    : Math.Max(1, sLine.DetectedUnitsPerPack);

                var unitSellCandidate = (units > 1 && sLine.Quantity > 0)
                    ? Math.Round(totalHandwritten / (sLine.Quantity * units), 2)
                    : 0m;
                bool fitsUnitBased = units > 1 && sLine.Quantity > 0 &&
                    Math.Abs(Math.Round(unitSellCandidate * units * sLine.Quantity, 2) - totalHandwritten) <= 0.05m;

                if (fitsUnitBased)
                {
                    vm.PricingMode = PricingMode.UnitBased;
                    vm.UnitsPerPack = units;
                    vm.UnitSellPrice = unitSellCandidate;
                }
                else
                {
                    vm.PricingMode = PricingMode.DirectPrice;
                    vm.UnitsPerPack = 1;
                    vm.UnitSellPrice = sLine.Quantity > 0 ? Math.Round(totalHandwritten / sLine.Quantity, 2) : totalHandwritten;
                }
            }
            else if (cat != null)
            {
                vm.PricingMode = cat.PricingMode;
                vm.UnitsPerPack = Math.Max(1, cat.UnitsPerPack);
                vm.UnitSellPrice = cat.PricingMode == PricingMode.DirectPrice
                    ? cat.DefaultSellPrice
                    : cat.DefaultUnitSellPrice;
            }
            else
            {
                vm.PricingMode = PricingMode.DirectPrice;
                vm.UnitsPerPack = Math.Max(1, sLine.DetectedUnitsPerPack);
                vm.UnitSellPrice = 0m;
            }

            vm.Recalculate();
            Lines.Add(vm);
        }

        RecalculateSummary();
    }

    public int? PendingJobId { get; }
    public int? MobileInboxItemId { get; }
    public string? SuggestedSupplierName { get; }
    public string ImagePath { get; }
    public bool IsCatalogImportMode { get; }
    public bool IsInvoiceReviewMode => !IsCatalogImportMode;
    public bool ShowTotalMismatchCheckbox => IsInvoiceReviewMode && HasTotalMismatchAlert;

    public string WindowHeaderTitle => IsCatalogImportMode
        ? "استيراد أصناف الفاتورة إلى الكتالوج (Split-View) — راجع الأسعار والمجموعة قبل الحفظ"
        : "مراجعة الفاتورة المستخرجة (Split-View) — التحقق البشري والربط مع الكتالوج";

    public string PrimaryApproveButtonText => IsCatalogImportMode
        ? "إضافة الأصناف المختارة للكتالوج"
        : "اعتماد وترحيل الفاتورة";

    [ObservableProperty] private ObservableCollection<CatalogItem> _catalogItems = new();
    [ObservableProperty] private ObservableCollection<ItemCategory> _categories = new();
    [ObservableProperty] private ObservableCollection<Supplier> _availableSuppliers = new();
    [ObservableProperty] private Supplier? _selectedSupplier;
    [ObservableProperty] private InvoiceSourceType _sourceType = InvoiceSourceType.Gameya;
    [ObservableProperty] private ItemCategory? _selectedDefaultCategory;

    public IReadOnlyList<InvoiceSourceType> AvailableSourceTypes { get; } = new[]
    {
        InvoiceSourceType.Gameya,
        InvoiceSourceType.ExternalGoods,
        InvoiceSourceType.ExternalExpense
    };

    partial void OnSourceTypeChanged(InvoiceSourceType value)
    {
        if (AvailableSuppliers.Count > 0)
        {
            SelectedSupplier = value == InvoiceSourceType.Gameya
                ? AvailableSuppliers.FirstOrDefault(s => s.IsGameya) ?? AvailableSuppliers.FirstOrDefault()
                : AvailableSuppliers.FirstOrDefault(s => !s.IsGameya) ?? AvailableSuppliers.FirstOrDefault();
        }
        if (value == InvoiceSourceType.ExternalExpense)
        {
            foreach (var l in Lines)
            {
                l.PricingMode = PricingMode.ConsumableZero;
                l.UnitsPerPack = 1;
                l.UnitSellPrice = 0m;
                l.Recalculate();
            }
        }
    }
    [ObservableProperty] private bool _updateExistingPricesInCatalog;
    [ObservableProperty] private bool _autoAddNewItemsToCatalog = true;
    [ObservableProperty] private ObservableCollection<ScanReviewLineVm> _lines = new();
    [ObservableProperty] private string _statementNumber = string.Empty;
    [ObservableProperty] private string _receiptNumber = string.Empty;
    [ObservableProperty] private DateTime _invoiceDate = DateTime.Today;
    [ObservableProperty] private decimal? _printedTotal;
    [ObservableProperty] private decimal? _handwrittenGrandTotal;

    partial void OnPrintedTotalChanged(decimal? value) => RecalculateSummary();
    partial void OnHandwrittenGrandTotalChanged(decimal? value) => RecalculateSummary();

    [ObservableProperty] private decimal _extractedTotalCost;
    [ObservableProperty] private decimal _extractedTotalSell;
    [ObservableProperty] private bool _hasTotalMismatchAlert;
    [ObservableProperty] private string _totalMismatchMessage = string.Empty;
    [ObservableProperty] private bool _mismatchAcknowledged;
    [ObservableProperty] private string _statusMessage = string.Empty;

    // Inline "Link to existing catalog item" picker state
    [ObservableProperty] private ScanReviewLineVm? _linkingLine;
    [ObservableProperty] private bool _isLinkingPanelOpen;
    [ObservableProperty] private string _linkSearchText = string.Empty;

    public void RecalculateSummary()
    {
        ExtractedTotalCost = Lines.Sum(l => l.TotalCost);
        ExtractedTotalSell = Lines.Sum(l => l.TotalSellValue);

        var warnings = new List<string>();
        if (PrintedTotal is > 0m)
        {
            var diffCost = ExtractedTotalCost - PrintedTotal.Value;
            if (Math.Abs(diffCost) > 0.50m)
                warnings.Add($"فرق التكلفة عن المطبوع أسفل الفاتورة: {diffCost:+#,##0.00;-#,##0.00} ج.م (المجموع: {ExtractedTotalCost:N2} مقابل المطبوع: {PrintedTotal.Value:N2})");
        }
        if (HandwrittenGrandTotal is > 0m)
        {
            var diffSell = ExtractedTotalSell - HandwrittenGrandTotal.Value;
            if (Math.Abs(diffSell) > 0.50m)
                warnings.Add($"فرق المتربح عن الإجمالي المكتوب بخط اليد: {diffSell:+#,##0.00;-#,##0.00} ج.م (المجموع: {ExtractedTotalSell:N2} مقابل اليدوي: {HandwrittenGrandTotal.Value:N2})");
        }

        HasTotalMismatchAlert = warnings.Count > 0;
        TotalMismatchMessage = string.Join(" | ", warnings);
        OnPropertyChanged(nameof(ShowTotalMismatchCheckbox));
    }

    public List<CatalogItem> FilterCatalogForLink(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return CatalogItems.Take(20).ToList();

        var norm = GeminiInvoiceScannerService.NormalizeArabic(query);
        var tokens = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return CatalogItems
            .Where(c =>
            {
                var cNorm = GeminiInvoiceScannerService.NormalizeArabic(c.Name);
                return cNorm.Contains(norm, StringComparison.Ordinal) ||
                       (tokens.Length > 0 && tokens.All(t => cNorm.Contains(t, StringComparison.Ordinal)));
            })
            .Take(25)
            .ToList();
    }

    [RelayCommand]
    private void OpenLinkCatalog(ScanReviewLineVm? line)
    {
        if (line == null) return;
        LinkingLine = line;
        LinkSearchText = line.ItemName;
        IsLinkingPanelOpen = true;
    }

    [RelayCommand]
    private void CancelLinkCatalog()
    {
        IsLinkingPanelOpen = false;
        LinkingLine = null;
    }

    public void ApplyCatalogLink(CatalogItem selected)
    {
        if (LinkingLine == null) return;
        var rawAlias = LinkingLine.RawExtractedName;
        LinkingLine.LinkToCatalogItem(selected);
        if (!string.IsNullOrWhiteSpace(rawAlias))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await using var db = await _dbFactory.CreateDbContextAsync();
                    await new AccountingService(db).LearnCatalogAliasAsync(selected.Id, rawAlias, "ManualLink");
                }
                catch
                {
                    // Non-critical self-learning alias write
                }
            });
        }
        StatusMessage = $"تم ربط السطر بصنف الكتالوج: {selected.Name}";
        IsLinkingPanelOpen = false;
        LinkingLine = null;
        RecalculateSummary();
    }

    [RelayCommand]
    private async Task CreateCatalogItemFromLineAsync(ScanReviewLineVm? line)
    {
        if (line == null || string.IsNullOrWhiteSpace(line.ItemName)) return;

        await using var db = await _dbFactory.CreateDbContextAsync();
        var normTarget = GeminiInvoiceScannerService.NormalizeArabic(line.ItemName);
        var existing = (await db.CatalogItems.ToListAsync())
            .FirstOrDefault(c => GeminiInvoiceScannerService.NormalizeArabic(c.Name) == normTarget);

        if (existing == null)
        {
            var defaultCat = await db.ItemCategories.OrderBy(c => c.Id).FirstOrDefaultAsync();
            var packSell = line.PricingMode == PricingMode.UnitBased
                ? Math.Round(line.UnitsPerPack * line.UnitSellPrice, 2)
                : line.UnitSellPrice;

            existing = new CatalogItem
            {
                Name = line.ItemName.Trim(),
                NormalizedName = normTarget,
                CategoryId = line.CategoryId ?? defaultCat?.Id,
                PricingMode = line.PricingMode,
                UnitsPerPack = Math.Max(1, line.UnitsPerPack),
                DefaultCostPrice = line.UnitCostPrice,
                DefaultUnitSellPrice = line.UnitSellPrice,
                DefaultSellPrice = packSell
            };
            db.CatalogItems.Add(existing);
            await db.SaveChangesAsync();
            CatalogItems.Add(existing);
        }

        if (!string.IsNullOrWhiteSpace(line.RawExtractedName))
            await new AccountingService(db).LearnCatalogAliasAsync(existing.Id, line.RawExtractedName, "ScanReviewCreate");

        line.LinkToCatalogItem(existing);
        StatusMessage = $"تم إنشاء الصنف «{existing.Name}» في الكتالوج وربطه بالسطر.";
        RecalculateSummary();
    }

    [RelayCommand]
    private async Task AddAllUnmatchedToCatalogAsync()
    {
        var res = await EnsureUnmatchedLinesInCatalogAsync();
        StatusMessage = res.AddedCount > 0
            ? $"تمت إضافة {res.AddedCount} صنفاً جديداً للكتالوج وربطها تلقائياً بالأسطر."
            : "جميع الأصناف مرتبطة بالفعل بالكتالوج.";
    }

    public async Task<CatalogImportResult> EnsureUnmatchedLinesInCatalogAsync()
    {
        var unmatched = Lines
            .Where(l => !l.MatchedCatalogItemId.HasValue && !string.IsNullOrWhiteSpace(l.ItemName))
            .ToList();

        if (unmatched.Count == 0)
            return new CatalogImportResult(0, 0, 0, Array.Empty<CatalogItem>());

        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var inputs = unmatched.Select(l => new CatalogImportLineInput(
            l.ItemName,
            l.PricingMode,
            l.UnitsPerPack,
            l.UnitCostPrice,
            l.UnitSellPrice,
            l.CategoryId ?? SelectedDefaultCategory?.Id,
            null));

        var result = await acct.ImportCatalogItemsAsync(inputs, SelectedDefaultCategory?.Id, updateExistingPrices: false);

        var freshCatalog = await db.CatalogItems.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        CatalogItems = new ObservableCollection<CatalogItem>(freshCatalog);

        foreach (var line in unmatched)
        {
            var matched = GeminiInvoiceScannerService.FindBestCatalogMatch(line.ItemName, freshCatalog)
                ?? result.LinkedItems.FirstOrDefault(x => string.Equals(x.Name, line.ItemName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (matched != null)
            {
                if (!string.IsNullOrWhiteSpace(line.RawExtractedName))
                    await acct.LearnCatalogAliasAsync(matched.Id, line.RawExtractedName, "ScanReviewBatch");

                var preservedSell = line.UnitSellPrice;
                var preservedMode = line.PricingMode;
                var preservedUnits = line.UnitsPerPack;
                line.LinkToCatalogItem(matched);
                if (preservedSell > 0m)
                {
                    line.PricingMode = preservedMode;
                    line.UnitsPerPack = preservedUnits;
                    line.UnitSellPrice = preservedSell;
                    line.Recalculate();
                }
            }
        }

        RecalculateSummary();
        return result;
    }

    public async Task<CatalogImportResult> ImportCheckedLinesToCatalogAsync()
    {
        var selected = Lines
            .Where(l => l.IncludeInCatalog && !string.IsNullOrWhiteSpace(l.ItemName))
            .ToList();

        if (selected.Count == 0)
            return new CatalogImportResult(0, 0, 0, Array.Empty<CatalogItem>());

        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var inputs = selected.Select(l => new CatalogImportLineInput(
            l.ItemName,
            l.PricingMode,
            l.UnitsPerPack,
            l.UnitCostPrice,
            l.UnitSellPrice,
            l.CategoryId ?? SelectedDefaultCategory?.Id,
            l.MatchedCatalogItemId));

        return await acct.ImportCatalogItemsAsync(inputs, SelectedDefaultCategory?.Id, UpdateExistingPricesInCatalog);
    }

    [RelayCommand]
    private void RemoveReviewLine(ScanReviewLineVm? line)
    {
        if (line == null) return;
        Lines.Remove(line);
        RecalculateSummary();
    }
}
