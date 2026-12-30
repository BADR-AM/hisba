using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class ClosingAuditLineVm : ObservableObject
{
    public int? CatalogItemId { get; init; }
    public string ItemName { get; init; } = string.Empty;
    public decimal ExpectedQty { get; init; }
    public decimal UnitCostValue { get; init; }
    public decimal UnitSellValue { get; init; }
    public Action? ChangedCallback { get; set; }

    [ObservableProperty] private decimal _actualQty;
    [ObservableProperty] private decimal _varianceAmount;

    partial void OnActualQtyChanged(decimal value)
    {
        if (value < 0m)
        {
            ActualQty = 0m;
            return;
        }
        VarianceAmount = Math.Round(value * UnitSellValue, 2);
        ChangedCallback?.Invoke();
    }

    public InventoryAuditLine ToEntity() => new()
    {
        CatalogItemId = CatalogItemId,
        ItemName = ItemName,
        ExpectedQty = ExpectedQty,
        ActualQty = ActualQty,
        UnitCostValue = UnitCostValue,
        UnitSellValue = UnitSellValue,
        VarianceAmount = VarianceAmount
    };
}

public partial class CyclesViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private List<InventoryAuditLine> _pendingClosingAuditLines = new();

    public ObservableCollection<ClosingAuditLineVm> PendingClosingAuditLines { get; } = new();
    public bool HasPendingClosingAuditLines => PendingClosingAuditLines.Count > 0;

    public CyclesViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        AppStateService appState)
    {
        _dbFactory = dbFactory;
        _appState = appState;
    }

    [ObservableProperty] private TrainingCycle _activeCycle = new();
    [ObservableProperty] private decimal _openingFloorInput;
    [ObservableProperty] private decimal _openingGameyaDebtInput;
    [ObservableProperty] private decimal _expectedCurrentFloor;
    [ObservableProperty] private decimal _expectedGameyaDebt;
    [ObservableProperty] private decimal _actualClosingFloorInput;
    [ObservableProperty] private decimal _previewVariance;
    [ObservableProperty] private string _newCycleName = $"دورة {DateTime.Today.AddMonths(1):yyyy-MM}";
    [ObservableProperty] private string _auditNotes = string.Empty;
    [ObservableProperty] private ObservableCollection<TrainingCycle> _allCycles = new();

    [ObservableProperty] private ObservableCollection<InventoryAudit> _pendingAuditDrafts = new();
    [ObservableProperty] private bool _hasPendingAuditDrafts;
    [ObservableProperty] private InventoryAudit? _selectedDraftForPreview;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;

    private void SetStatus(string msg, bool isError = false)
    {
        IsStatusError = isError;
        StatusMessage = msg;
    }

    partial void OnActualClosingFloorInputChanged(decimal value)
    {
        PreviewVariance = value - ExpectedCurrentFloor;
    }

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);

        ActiveCycle = await acct.GetOrCreateActiveCycleAsync();
        OpeningFloorInput = ActiveCycle.OpeningFloor;
        OpeningGameyaDebtInput = ActiveCycle.OpeningGameyaDebt;
        ExpectedCurrentFloor = await acct.ComputeFloorBalanceAsync(ActiveCycle.Id);
        ExpectedGameyaDebt = await acct.ComputeGameyaDebtAtCycleEndAsync(ActiveCycle.Id);
        ActualClosingFloorInput = ExpectedCurrentFloor;
        PreviewVariance = 0m;

        AllCycles = new ObservableCollection<TrainingCycle>(
            await db.TrainingCycles.OrderByDescending(c => c.Id).ToListAsync());

        var drafts = await db.InventoryAudits
            .Include(a => a.Lines)
            .Where(a => a.IsDraft && a.CycleId == ActiveCycle.Id)
            .OrderByDescending(a => a.Id)
            .ToListAsync();
        PendingAuditDrafts = new ObservableCollection<InventoryAudit>(drafts);
        HasPendingAuditDrafts = drafts.Count > 0;
    }

    [RelayCommand]
    private async Task ApplyAuditDraftAsync(InventoryAudit? draft)
    {
        if (draft == null) return;
        try
        {
            var appliedFloor = draft.ActualFloor;
            var appliedNotes = string.IsNullOrWhiteSpace(draft.Notes) ? "معتمد من مسودة جرد الموبايل" : draft.Notes.Trim();

            await using var db = await _dbFactory.CreateDbContextAsync();
            var entity = await db.InventoryAudits
                .Include(a => a.Lines)
                .FirstOrDefaultAsync(a => a.Id == draft.Id);
            if (entity != null)
            {
                SelectedDraftForPreview = entity;
                _pendingClosingAuditLines = entity.Lines.Select(l => new InventoryAuditLine
                {
                    CatalogItemId = l.CatalogItemId,
                    ItemName = l.ItemName,
                    ExpectedQty = l.ExpectedQty,
                    ActualQty = l.ActualQty,
                    UnitCostValue = l.UnitCostValue,
                    UnitSellValue = l.UnitSellValue,
                    VarianceAmount = l.VarianceAmount
                }).ToList();
                SyncPendingAuditLinesCollection();

                await new AuditLogService(db).RecordAsync(
                    AuditActionType.ApplyAuditDraft,
                    nameof(InventoryAudit),
                    draft.Id,
                    draft.CycleId,
                    $"تحميل مسودة جرد الموبايل ({appliedFloor:N2} ج.م، {_pendingClosingAuditLines.Count} صنف) للمراجعة والاعتماد",
                    newValues: new { ActualFloor = appliedFloor, Notes = appliedNotes, LinesCount = _pendingClosingAuditLines.Count });
            }

            ActualClosingFloorInput = appliedFloor;
            AuditNotes = appliedNotes;
            SetStatus($"تم تحميل مسودة الجرد ({appliedFloor:N2} ج.م، {_pendingClosingAuditLines.Count} صنفاً) إلى خانة الأرضية الفعلية — تبقى محفوظة حتى إتمام التقفيل.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesViewModel.ApplyDraft", "Failed transferring mobile audit draft", ex);
            SetStatus($"تعذر تحميل مسودة الجرد: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task DismissAuditDraftAsync(InventoryAudit? draft)
    {
        if (draft == null) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var entity = await db.InventoryAudits.FindAsync(draft.Id);
            if (entity != null)
            {
                var staleInbox = await db.MobileInboxItems
                    .Where(m => !m.IsProcessed && m.CycleId == entity.CycleId && m.Note != null && m.Note.Contains("مسودة جرد ميداني"))
                    .ToListAsync();
                foreach (var item in staleInbox)
                    item.IsProcessed = true;

                using (db.BeginAuditSuppressedScope())
                {
                    db.InventoryAudits.Remove(entity);
                    await db.SaveChangesAsync();
                }
                await new AuditLogService(db).RecordAsync(
                    AuditActionType.DismissAuditDraft,
                    nameof(InventoryAudit),
                    draft.Id,
                    draft.CycleId,
                    $"تجاهل مسودة جرد الموبايل ({draft.ActualFloor:N2} ج.م)");
            }
            if (SelectedDraftForPreview?.Id == draft.Id)
            {
                SelectedDraftForPreview = null;
                _pendingClosingAuditLines.Clear();
                SyncPendingAuditLinesCollection();
            }
            await _appState.RefreshStateAsync();
            await LoadAsync();
            SetStatus("تم تجاهل مسودة الجرد الميداني.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesViewModel.DismissDraft", "Failed dismissing audit draft", ex);
            SetStatus($"تعذر تجاهل مسودة الجرد: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task UpdateOpeningBalancesAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveCycle.Name))
        {
            SetStatus("اسم الدورة الحالية لا يمكن أن يكون فارغاً.", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
            return;
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var cycle = await db.TrainingCycles.FindAsync(ActiveCycle.Id);
            if (cycle == null) return;

            cycle.Name = ActiveCycle.Name.Trim();
            cycle.OpeningFloor = OpeningFloorInput;
            cycle.OpeningGameyaDebt = OpeningGameyaDebtInput;
            await db.SaveChangesAsync();

            var acct = new AccountingService(db);
            await acct.RecalculateDailySettlementsAsync(cycle.Id);
            await _appState.RefreshStateAsync();
            await LoadAsync();
            SetStatus("تم تحديث الأرصدة الافتتاحية للدورة الحالية بنجاح.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            SetStatus($"تعذر تحديث بيانات الدورة: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task CloseCycleAndStartNewAsync() => await CloseCycleAndStartNewCoreAsync();

    public async Task<bool> CloseCycleAndStartNewCoreAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCycleName))
        {
            SetStatus("يرجى إدخال اسم للدورة الجديدة.", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var (audit, nextCycle) = await acct.CloseCycleWithAuditAsync(
                ActiveCycle.Id,
                ActualClosingFloorInput,
                NewCycleName.Trim(),
                AuditNotes,
                _pendingClosingAuditLines);
            _pendingClosingAuditLines.Clear();
            SyncPendingAuditLinesCollection();
            SelectedDraftForPreview = null;

            await _appState.RefreshStateAsync();
            await LoadAsync();
            SetStatus($"تم تقفيل الدورة! فرق الجرد: {audit.Variance:N2} ج.م — وبدأت الدورة الجديدة ({nextCycle.Name}).");
            _appState.ShowToast(StatusMessage);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesViewModel.CloseCycle", "Failed closing cycle", ex);
            SetStatus($"تعذر تقفيل الدورة: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }
    }

    private void SyncPendingAuditLinesCollection()
    {
        PendingClosingAuditLines.Clear();
        foreach (var l in _pendingClosingAuditLines)
        {
            PendingClosingAuditLines.Add(new ClosingAuditLineVm
            {
                CatalogItemId = l.CatalogItemId,
                ItemName = l.ItemName,
                ExpectedQty = l.ExpectedQty,
                ActualQty = l.ActualQty,
                UnitCostValue = l.UnitCostValue,
                UnitSellValue = l.UnitSellValue,
                VarianceAmount = l.VarianceAmount,
                ChangedCallback = OnAuditLineEditedLive
            });
        }
        OnPropertyChanged(nameof(HasPendingClosingAuditLines));
    }

    private void OnAuditLineEditedLive()
    {
        decimal total = 0m;
        foreach (var l in PendingClosingAuditLines)
            total += l.VarianceAmount;
        _pendingClosingAuditLines = PendingClosingAuditLines.Where(l => l.ActualQty > 0m).Select(l => l.ToEntity()).ToList();
        ActualClosingFloorInput = total;
    }

    [RelayCommand]
    private async Task PopulateDesktopAuditSheetAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var items = await db.CatalogItems.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync();
            var existingByCat = _pendingClosingAuditLines
                .Where(l => l.CatalogItemId.HasValue)
                .ToDictionary(l => l.CatalogItemId!.Value, l => l.ActualQty);

            _pendingClosingAuditLines = items.Select(c =>
            {
                var qty = existingByCat.TryGetValue(c.Id, out var q) ? q : 0m;
                return new InventoryAuditLine
                {
                    CatalogItemId = c.Id,
                    ItemName = c.Name,
                    ExpectedQty = 0m,
                    ActualQty = qty,
                    UnitCostValue = c.DefaultCostPrice,
                    UnitSellValue = c.DefaultSellPrice,
                    VarianceAmount = Math.Round(qty * c.DefaultSellPrice, 2)
                };
            }).ToList();
            SyncPendingAuditLinesCollection();
            SetStatus($"تم تحميل {PendingClosingAuditLines.Count} صنفاً نشطاً للجرد التفصيلي على سطح المكتب.");
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CyclesViewModel.PopulateAuditSheet", ex.Message);
        }
    }

    [RelayCommand]
    private void RecalculateFloorFromAuditLines()
    {
        decimal total = 0m;
        foreach (var l in PendingClosingAuditLines)
        {
            if (l.ActualQty < 0m) l.ActualQty = 0m;
            l.VarianceAmount = Math.Round(l.ActualQty * l.UnitSellValue, 2);
            total += l.VarianceAmount;
        }
        _pendingClosingAuditLines = PendingClosingAuditLines.Where(l => l.ActualQty > 0m).Select(l => l.ToEntity()).ToList();
        ActualClosingFloorInput = total;
        SetStatus($"تم احتساب إجمالي البضاعة الفعلية من الجرد التفصيلي ({total:N2} ج.م).");
    }
}
