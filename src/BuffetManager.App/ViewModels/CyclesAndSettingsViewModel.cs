using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Velopack;

namespace BuffetManager.App.ViewModels;

public sealed record AuditLogRowVm(
    int Id,
    string LocalTimeText,
    string ActionLabel,
    string EntityType,
    string Actor,
    string Summary);

public partial class CyclesAndSettingsViewModel : ObservableObject, IDisposable
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private readonly GeminiInvoiceScannerService _scanner;
    private readonly LocalSyncServerService _syncServer;
    private readonly AppUpdateService _updateService;
    private UpdateInfo? _pendingUpdateInfo;
    private string? _pendingInstallerUrl;
    private List<InventoryAuditLine> _pendingClosingAuditLines = new();
    private bool _isAttached;

    public ObservableCollection<InventoryAuditLine> PendingClosingAuditLines { get; } = new();
    public bool HasPendingClosingAuditLines => PendingClosingAuditLines.Count > 0;

    public event Action? PasswordBoxesClearRequested;

    public CyclesAndSettingsViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        AppStateService appState,
        GeminiInvoiceScannerService scanner,
        LocalSyncServerService syncServer,
        AppUpdateService updateService)
    {
        _dbFactory = dbFactory;
        _appState = appState;
        _scanner = scanner;
        _syncServer = syncServer;
        _updateService = updateService;
        _appVersionDisplay = $"v{_updateService.CurrentVersion}";
        Attach();
    }

    public void Attach()
    {
        if (_isAttached) return;
        _isAttached = true;
        _syncServer.StatusChanged += RefreshSyncSecurityInfo;
    }

    public void Detach()
    {
        if (!_isAttached) return;
        _isAttached = false;
        _syncServer.StatusChanged -= RefreshSyncSecurityInfo;
    }

    public void Dispose() => Detach();

    // Active Cycle & Audit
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

    // Settings & Security
    [ObservableProperty] private string _buffetTitle = "حِسبة — بوفيه مركز تدريب المجندين";
    [ObservableProperty] private bool _isDarkTheme = true;
    [ObservableProperty] private bool _autoBackupEnabled = true;
    [ObservableProperty] private string _backupFolderPath = BackupService.GetDefaultBackupDirectory();
    [ObservableProperty] private string _secondaryBackupFolderPath = string.Empty;
    [ObservableProperty] private int _backupRetentionCount = 14;
    [ObservableProperty] private string _lastBackupText = "لم يتم النسخ الاحتياطي بعد";
    [ObservableProperty] private decimal _wasteAlertThresholdPercent = 5m;
    [ObservableProperty] private decimal _gameyaDebtAlertLimit = 100_000m;
    [ObservableProperty] private decimal _highWasteItemThresholdPercent = 10m;
    [ObservableProperty] private int _completedScanImageRetentionDays = 30;
    [ObservableProperty] private ObservableCollection<InventoryAudit> _pendingAuditDrafts = new();
    [ObservableProperty] private bool _hasPendingAuditDrafts;

    // Local Sync Server Token
    [ObservableProperty] private string _sessionTokenDisplay = string.Empty;
    [ObservableProperty] private string _syncServerUrlDisplay = string.Empty;

    // App Updates (Velopack)
    [ObservableProperty] private string _appVersionDisplay = "v2.0.0";
    [ObservableProperty] private string _updateStatusText = string.Empty;
    [ObservableProperty] private bool _isCheckingUpdate;
    [ObservableProperty] private bool _hasPendingUpdate;

    // Immutable Audit Log (#12)
    [ObservableProperty] private ObservableCollection<AuditLogRowVm> _auditLogs = new();
    [ObservableProperty] private string _auditEntityFilter = "الكل";
    [ObservableProperty] private string _auditSearchText = string.Empty;

    public List<string> AvailableAuditEntityTypes { get; } = new()
    {
        "الكل",
        nameof(Invoice),
        nameof(DailySettlement),
        nameof(GameyaPayment),
        nameof(ReturnRecord),
        nameof(InventoryAudit),
        nameof(TrainingCycle),
        nameof(CatalogItem),
        nameof(AppSettings),
        nameof(BackupService),
        nameof(LocalSyncServerService)
    };

    // Gemini AI Settings (Optional)
    [ObservableProperty] private string _geminiApiKey = string.Empty;
    [ObservableProperty] private string _geminiModel = GeminiInvoiceScannerService.DefaultModel;
    [ObservableProperty] private string _geminiTestStatus = string.Empty;
    [ObservableProperty] private bool _isTestingGemini;

    public ObservableCollection<string> AvailableGeminiModels { get; } = new(GeminiInvoiceScannerService.RecommendedModels);

    private void UpdateAvailableGeminiModels(IEnumerable<string> models, string? preferredModel = null)
    {
        var current = string.IsNullOrWhiteSpace(preferredModel) ? GeminiModel : preferredModel;
        var cleanCurrent = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(current);

        var merged = models
            .Concat(GeminiInvoiceScannerService.RecommendedModels)
            .Select(GeminiInvoiceScannerService.NormalizeModelName)
            .Where(m => !GeminiInvoiceScannerService.IsRetiredModel(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        AvailableGeminiModels.Clear();
        foreach (var item in merged)
            AvailableGeminiModels.Add(item);

        if (!AvailableGeminiModels.Contains(cleanCurrent, StringComparer.OrdinalIgnoreCase))
            AvailableGeminiModels.Insert(0, cleanCurrent);

        GeminiModel = cleanCurrent;
    }

    // Change Password
    [ObservableProperty] private string _currentPassword = string.Empty;
    [ObservableProperty] private string _newPassword = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private InventoryAudit? _selectedDraftForPreview;
    private CancellationTokenSource? _auditSearchCts;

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

        var settings = await db.AppSettings.FirstOrDefaultAsync();
        if (settings != null)
        {
            BuffetTitle = settings.BuffetTitle;
            IsDarkTheme = settings.IsDarkTheme;
            AutoBackupEnabled = settings.AutoBackupEnabled;
            BackupFolderPath = string.IsNullOrWhiteSpace(settings.BackupFolderPath)
                ? BackupService.GetDefaultBackupDirectory()
                : settings.BackupFolderPath;
            SecondaryBackupFolderPath = settings.SecondaryBackupFolderPath ?? string.Empty;
            BackupRetentionCount = Math.Clamp(settings.BackupRetentionCount, 3, 90);
            LastBackupText = settings.LastBackupAt.HasValue
                ? settings.LastBackupAt.Value.ToString("yyyy-MM-dd HH:mm")
                : "لم يتم بعد";
            WasteAlertThresholdPercent = settings.WasteAlertThresholdPercent > 0 ? settings.WasteAlertThresholdPercent : 5m;
            GameyaDebtAlertLimit = settings.GameyaDebtAlertLimit >= 0 ? settings.GameyaDebtAlertLimit : 100_000m;
            HighWasteItemThresholdPercent = settings.HighWasteItemThresholdPercent > 0 ? settings.HighWasteItemThresholdPercent : 10m;
            CompletedScanImageRetentionDays = Math.Clamp(settings.CompletedScanImageRetentionDays, 1, 365);
            GeminiApiKey = SecretProtectionService.Unprotect(settings.GeminiApiKey) ?? string.Empty;
            var activeModel = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(settings.GeminiModel);
            UpdateAvailableGeminiModels(GeminiInvoiceScannerService.RecommendedModels, activeModel);
        }

        var drafts = await db.InventoryAudits
            .Include(a => a.Lines)
            .Where(a => a.IsDraft && a.CycleId == ActiveCycle.Id)
            .OrderByDescending(a => a.Id)
            .ToListAsync();
        PendingAuditDrafts = new ObservableCollection<InventoryAudit>(drafts);
        HasPendingAuditDrafts = drafts.Count > 0;

        RefreshSyncSecurityInfo();
        await RefreshAuditLogsAsync();
    }

    partial void OnAuditEntityFilterChanged(string value)
    {
        _ = RefreshAuditLogsAsync();
    }

    partial void OnAuditSearchTextChanged(string value)
    {
        _auditSearchCts?.Cancel();
        var cts = _auditSearchCts = new CancellationTokenSource();
        _ = DebouncedAuditSearchAsync(cts.Token);
    }

    private async Task DebouncedAuditSearchAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(220, ct);
            if (!ct.IsCancellationRequested)
                await RefreshAuditLogsAsync();
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    private async Task RefreshAuditLogsAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var auditSvc = new AuditLogService(db);
            var items = await auditSvc.QueryAsync(new AuditLogFilterDto
            {
                EntityType = AuditEntityFilter,
                SearchText = AuditSearchText,
                MaxRows = 150
            });

            AuditLogs = new ObservableCollection<AuditLogRowVm>(items.Select(a => new AuditLogRowVm(
                a.Id,
                a.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                FormatActionType(a.ActionType),
                FormatEntityType(a.EntityType),
                a.Actor,
                a.Summary)));
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CyclesAndSettings.RefreshAuditLogs", ex.Message);
        }
    }

    private static string FormatEntityType(string entityType) => entityType switch
    {
        nameof(Invoice) => "فاتورة",
        nameof(DailySettlement) => "تقفيل يومي",
        nameof(GameyaPayment) => "سداد جمعية",
        nameof(ReturnRecord) => "مرتجع / هالك",
        nameof(InventoryAudit) => "جرد دورة",
        nameof(TrainingCycle) => "دورة تدريب",
        nameof(CatalogItem) => "صنف كتالوج",
        nameof(ItemCategory) => "مجموعة أصناف",
        nameof(Supplier) => "مورد",
        nameof(AppSettings) => "الإعدادات",
        nameof(BackupService) => "نسخ احتياطي",
        nameof(LocalSyncServerService) => "مزامنة محلية",
        nameof(MobileInboxItem) => "وارد الجوال",
        _ => entityType
    };

    private static string FormatActionType(AuditActionType action) => action switch
    {
        AuditActionType.Create => "إضافة",
        AuditActionType.Update => "تعديل",
        AuditActionType.Delete => "حذف",
        AuditActionType.CloseCycle => "تقفيل دورة",
        AuditActionType.ApplyAuditDraft => "اعتماد مسودة جرد",
        AuditActionType.DismissAuditDraft => "تجاهل مسودة جرد",
        AuditActionType.BackupAction => "نسخ احتياطي",
        AuditActionType.SecurityAction => "أمان",
        _ => action.ToString()
    };

    public async Task RecordBackupRestoreAuditAsync(string backupFilePath)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var auditSvc = new AuditLogService(db);
        await auditSvc.RecordAsync(
            AuditActionType.BackupAction,
            nameof(BackupService),
            null,
            ActiveCycle?.Id > 0 ? ActiveCycle.Id : null,
            $"استعادة قاعدة البيانات من نسخة احتياطية: {System.IO.Path.GetFileName(backupFilePath)}");
        await RefreshAuditLogsAsync();
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdate) return;
        IsCheckingUpdate = true;
        HasPendingUpdate = false;
        _pendingUpdateInfo = null;
        _pendingInstallerUrl = null;
        UpdateStatusText = "جاري التحقق من التحديثات عبر GitHub Releases...";
        try
        {
            var res = await _updateService.CheckForUpdatesAsync();
            AppVersionDisplay = $"v{res.CurrentVersion}";
            UpdateStatusText = res.Message;
            if (res.IsUpdateAvailable && (res.PendingUpdate != null || !string.IsNullOrWhiteSpace(res.InstallerDownloadUrl)))
            {
                _pendingUpdateInfo = res.PendingUpdate;
                _pendingInstallerUrl = res.InstallerDownloadUrl;
                HasPendingUpdate = true;
            }
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private async Task ApplyPendingUpdateAsync()
    {
        if (_pendingUpdateInfo == null && string.IsNullOrWhiteSpace(_pendingInstallerUrl))
        {
            AppUpdateService.OpenReleasesPage();
            return;
        }

        IsCheckingUpdate = true;
        UpdateStatusText = "جاري تنزيل التحديث وتجهيزه...";
        try
        {
            await _updateService.DownloadAndApplyUpdateAsync(
                _pendingUpdateInfo,
                _pendingInstallerUrl,
                pct => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    UpdateStatusText = $"جاري تنزيل التحديث... {pct}%"),
                onBeforeRestart: () =>
                {
                    try
                    {
                        App.Services.GetService<OfflineScanQueueService>()?.Stop();
                        App.Services.GetService<LocalSyncServerService>()?.Stop();
                    }
                    catch { }
                });
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesAndSettings.ApplyUpdate", "Failed downloading/applying update", ex);
            UpdateStatusText = $"فشل تثبيت التحديث: {ex.Message}";
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenReleasesPage() => AppUpdateService.OpenReleasesPage();

    [ObservableProperty] private bool _isLocalServerRunning;
    [ObservableProperty] private string _localServerToggleText = "تشغيل الخادم المحلي";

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

                // Non-destructive transfer: keep draft InventoryAudit row in DB until CloseCycleWithAuditAsync finalizes closure.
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
            await RefreshAuditLogsAsync();
            SetStatus($"تم تحميل مسودة الجرد ({appliedFloor:N2} ج.م، {_pendingClosingAuditLines.Count} صنفاً) إلى خانة الأرضية الفعلية — تبقى محفوظة حتى إتمام التقفيل.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesAndSettings.ApplyDraft", "Failed transferring mobile audit draft", ex);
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
                SelectedDraftForPreview = null;
            await _appState.RefreshStateAsync();
            await LoadAsync();
            SetStatus("تم تجاهل مسودة الجرد الميداني.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesAndSettings.DismissDraft", "Failed dismissing audit draft", ex);
            SetStatus($"تعذر تجاهل مسودة الجرد: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    private void RefreshSyncSecurityInfo()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsLocalServerRunning = _syncServer.IsRunning;
            LocalServerToggleText = _syncServer.IsRunning ? "إيقاف الخادم المحلي" : "تشغيل الخادم المحلي";
            var token = _syncServer.SessionToken;
            SessionTokenDisplay = string.IsNullOrEmpty(token)
                ? "—"
                : token.Length > 12 ? $"{token[..6]}••••••{token[^6..]}" : token;
            SyncServerUrlDisplay = _syncServer.IsRunning ? _syncServer.SyncPageUrl : "الخادم المحلي متوقف حالياً";
        });
    }

    [RelayCommand]
    private void ToggleLocalServer()
    {
        bool nextState = !_syncServer.IsRunning;
        App.SetLocalSyncServerEnabled(nextState);
        RefreshSyncSecurityInfo();
        _appState.ShowToast(nextState ? "تم تشغيل الخادم المحلي للموبايل على منفذ 8080." : "تم إيقاف الخادم المحلي للموبايل.");
    }

    [RelayCommand]
    private async Task RegenerateSessionTokenAsync()
    {
        _syncServer.RegenerateSessionToken();
        RefreshSyncSecurityInfo();
        await using var db = await _dbFactory.CreateDbContextAsync();
        await new AuditLogService(db).RecordAsync(
            AuditActionType.SecurityAction,
            nameof(LocalSyncServerService),
            null,
            ActiveCycle?.Id > 0 ? ActiveCycle.Id : null,
            "تحديث رمز جلسة المزامنة (Session Token) وإبطال الجلسات السابقة");
        await RefreshAuditLogsAsync();
        StatusMessage = "تم تحديث رمز الجلسة (Session Token) وإبطال الجلسات القديمة وتحديث كود QR.";
        _appState.ShowToast(StatusMessage);
    }

    [RelayCommand]
    private void OpenFirewallForSync()
    {
        int port = _syncServer.BoundPort > 0 ? _syncServer.BoundPort : 8080;
        if (FirewallHelper.TryOpenFirewallWithElevation(port, out var err))
        {
            StatusMessage = $"تم فتح المنفذ {port} في جدار الحماية بنجاح — يمكنك مسح الـ QR من الموبايل الآن.";
            _appState.ShowToast(StatusMessage);
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            StatusMessage = err;
            _appState.ShowToast(err, isError: true);
        }
    }

    [RelayCommand]
    private async Task UpdateOpeningBalancesAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveCycle.Name))
        {
            StatusMessage = "اسم الدورة الحالية لا يمكن أن يكون فارغاً.";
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
            StatusMessage = "تم تحديث الأرصدة الافتتاحية للدورة الحالية بنجاح.";
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            StatusMessage = $"تعذر تحديث بيانات الدورة: {ex.Message}";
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
            AppLogger.LogError("CyclesAndSettings.CloseCycle", "Failed closing cycle", ex);
            SetStatus($"تعذر تقفيل الدورة: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
            return false;
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            if (settings == null) return;

            settings.BuffetTitle = string.IsNullOrWhiteSpace(BuffetTitle) ? "حِسبة — بوفيه مركز تدريب المجندين" : BuffetTitle.Trim();
            settings.IsDarkTheme = IsDarkTheme;
            settings.AutoBackupEnabled = AutoBackupEnabled;
            settings.BackupFolderPath = BackupFolderPath;
            settings.SecondaryBackupFolderPath = string.IsNullOrWhiteSpace(SecondaryBackupFolderPath)
                ? null
                : SecondaryBackupFolderPath.Trim();
            settings.BackupRetentionCount = Math.Clamp(BackupRetentionCount, 3, 90);
            settings.WasteAlertThresholdPercent = Math.Clamp(WasteAlertThresholdPercent, 0.5m, 100m);
            settings.GameyaDebtAlertLimit = Math.Max(0m, GameyaDebtAlertLimit);
            settings.HighWasteItemThresholdPercent = Math.Clamp(HighWasteItemThresholdPercent, 1m, 100m);
            settings.CompletedScanImageRetentionDays = Math.Clamp(CompletedScanImageRetentionDays, 1, 365);
            settings.GeminiApiKey = string.IsNullOrWhiteSpace(GeminiApiKey)
                ? null
                : SecretProtectionService.Protect(GeminiApiKey.Trim());
            settings.GeminiModel = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(GeminiModel);
            await db.SaveChangesAsync();

            AppStateService.ApplyTheme(IsDarkTheme);
            await _appState.RefreshStateAsync();
            SetStatus("تم حفظ الإعدادات بنجاح.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesAndSettings.SaveSettings", "Failed saving settings", ex);
            SetStatus($"تعذر حفظ الإعدادات: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private void OpenGoogleAiStudio()
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CyclesAndSettings.OpenAiStudio", ex.Message);
            _appState.ShowToast($"تعذر فتح المتصفح: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private async Task RefreshGeminiModelsAsync()
    {
        if (IsTestingGemini) return;
        if (string.IsNullOrWhiteSpace(GeminiApiKey))
        {
            GeminiTestStatus = "أدخل مفتاح Gemini API أولاً لجلب الموديلات المتاحة لحسابك.";
            return;
        }

        IsTestingGemini = true;
        GeminiTestStatus = "جاري جلب قائمة الموديلات المتاحة من حسابك في جوجل...";
        try
        {
            var res = await _scanner.ListAvailableModelsAsync(GeminiApiKey);
            if (!res.Ok || res.Models.Count == 0)
            {
                var detail = string.IsNullOrWhiteSpace(res.ErrorMessage) ? "تأكد من صحة المفتاح." : res.ErrorMessage;
                GeminiTestStatus = $"تعذر جلب الموديلات ({(res.StatusCode.HasValue ? (int)res.StatusCode.Value : 0)}): {detail}";
                return;
            }

            var preferred = res.Models.Contains(GeminiModel, StringComparer.OrdinalIgnoreCase)
                ? GeminiModel
                : res.Models[0];
            UpdateAvailableGeminiModels(res.Models, preferred);
            GeminiTestStatus = $"تم تحديث القائمة بنجاح ({res.Models.Count} موديل متاح). المختار: {GeminiModel}";
        }
        catch (Exception ex)
        {
            GeminiTestStatus = $"تعذر الاتصال لجلب الموديلات: {ex.Message}";
        }
        finally
        {
            IsTestingGemini = false;
        }
    }

    [RelayCommand]
    private async Task SaveAndTestGeminiKeyAsync()
    {
        if (IsTestingGemini) return;
        IsTestingGemini = true;
        GeminiTestStatus = "جاري اختبار الاتصال وجلب الموديلات المتاحة من Gemini AI...";
        try
        {
            var result = await _scanner.TestAndResolveModelAsync(GeminiApiKey, GeminiModel);
            if (result.DiscoveredModels.Count > 0)
                UpdateAvailableGeminiModels(result.DiscoveredModels, result.EffectiveModel);
            else
                GeminiModel = result.EffectiveModel;

            // Persist API key only on successful validation or when explicitly clearing an empty field
            if (result.Ok || string.IsNullOrWhiteSpace(GeminiApiKey))
            {
                await using var db = await _dbFactory.CreateDbContextAsync();
                var settings = await db.AppSettings.FirstOrDefaultAsync();
                if (settings != null)
                {
                    settings.GeminiApiKey = string.IsNullOrWhiteSpace(GeminiApiKey)
                        ? null
                        : SecretProtectionService.Protect(GeminiApiKey.Trim());
                    settings.GeminiModel = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(GeminiModel);
                    await db.SaveChangesAsync();
                }
            }

            GeminiTestStatus = result.Message;
            if (result.Ok)
            {
                StatusMessage = result.Message;
                _appState.ShowToast(result.Message);
            }
            else
            {
                _appState.ShowToast(result.Message, isError: true);
            }
        }
        catch (Exception ex)
        {
            GeminiTestStatus = $"تعذر إتمام الاختبار: {ex.Message}";
            _appState.ShowToast(GeminiTestStatus, isError: true);
        }
        finally
        {
            IsTestingGemini = false;
        }
    }

    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        if (string.IsNullOrWhiteSpace(NewPassword) || NewPassword.Length < 4)
        {
            SetStatus("كلمة المرور الجديدة يجب أن تكون 4 أحرف على الأقل.", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
            return;
        }
        if (NewPassword != ConfirmPassword)
        {
            SetStatus("كلمتا المرور غير متطابقتين.", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
            return;
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            if (settings == null) return;

            if (!string.IsNullOrWhiteSpace(settings.PasswordHash) &&
                !AuthService.VerifyPassword(CurrentPassword, settings.PasswordHash, settings.PasswordSalt))
            {
                SetStatus("كلمة المرور الحالية غير صحيحة.", isError: true);
                _appState.ShowToast(StatusMessage, isError: true);
                return;
            }

            var (hash, salt) = AuthService.HashPassword(NewPassword);
            settings.PasswordHash = hash;
            settings.PasswordSalt = salt;
            await db.SaveChangesAsync();

            CurrentPassword = string.Empty;
            NewPassword = string.Empty;
            ConfirmPassword = string.Empty;
            PasswordBoxesClearRequested?.Invoke();
            SetStatus("تم تغيير كلمة المرور بنجاح.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesAndSettings.ChangePassword", "Failed updating password", ex);
            SetStatus($"تعذر تغيير كلمة المرور: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task CreateBackupNowAsync()
    {
        try
        {
            var dbPath = BackupService.GetDatabasePath();
            var retention = Math.Clamp(BackupRetentionCount, 3, 90);
            var file = BackupService.CreateBackup(dbPath, BackupFolderPath, SecondaryBackupFolderPath, retention);

            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            if (settings != null)
            {
                using (db.BeginAuditSuppressedScope())
                {
                    settings.LastBackupAt = DateTime.Now;
                    await db.SaveChangesAsync();
                }
            }
            await new AuditLogService(db).RecordAsync(
                AuditActionType.BackupAction,
                nameof(BackupService),
                null,
                ActiveCycle?.Id > 0 ? ActiveCycle.Id : null,
                $"إنشاء نسخة احتياطية يدوية: {System.IO.Path.GetFileName(file)}");
            await LoadAsync();
            SetStatus($"تم إنشاء نسخة احتياطية بنجاح في: {file}");
            _appState.ShowToast($"تم إنشاء النسخة الاحتياطية: {System.IO.Path.GetFileName(file)}");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CyclesAndSettings.Backup", "Failed creating backup", ex);
            SetStatus($"تعذر إنشاء النسخة الاحتياطية: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    private void SyncPendingAuditLinesCollection()
    {
        PendingClosingAuditLines.Clear();
        foreach (var l in _pendingClosingAuditLines)
            PendingClosingAuditLines.Add(l);
        OnPropertyChanged(nameof(HasPendingClosingAuditLines));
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
            AppLogger.LogWarning("CyclesAndSettings.PopulateAuditSheet", ex.Message);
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
        _pendingClosingAuditLines = PendingClosingAuditLines.Where(l => l.ActualQty > 0m).ToList();
        ActualClosingFloorInput = total;
        SetStatus($"تم احتساب إجمالي البضاعة الفعلية من الجرد التفصيلي ({total:N2} ج.م).");
    }

    public async Task<string> ExportDiagnosticsZipAsync(string outputZipPath)
    {
        var dataDir = BackupService.GetDefaultDataDirectory();
        var dbPath = BackupService.GetDatabasePath();
        var crashLogPath = System.IO.Path.Combine(dataDir, "crash.log");
        var appLogPath = AppLogger.GetLogFilePath();

        await using var db = await _dbFactory.CreateDbContextAsync();
        var cyclesCount = await db.TrainingCycles.CountAsync();
        var invoicesCount = await db.Invoices.CountAsync();
        var catalogCount = await db.CatalogItems.CountAsync();
        var aliasesCount = await db.CatalogItemAliases.CountAsync();
        var priceHistoryCount = await db.CatalogPriceHistories.CountAsync();
        var auditCount = await db.AuditLogs.CountAsync();
        var pendingJobsCount = await db.PendingScanJobs.CountAsync(j => j.Status != PendingScanStatus.Completed);

        var recentAudit = await new AuditLogService(db).QueryAsync(new AuditLogFilterDto { MaxRows = 30 });

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Hisba Diagnostics Report — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"AppVersion: {AppVersionDisplay}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"ProcessArch: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"DataDirectory: {dataDir}");
        sb.AppendLine($"DbPath: {dbPath}");
        sb.AppendLine($"DbExists: {File.Exists(dbPath)}");
        if (File.Exists(dbPath))
            sb.AppendLine($"DbSizeBytes: {new FileInfo(dbPath).Length}");
        sb.AppendLine($"TrainingCycles: {cyclesCount}");
        sb.AppendLine($"Invoices: {invoicesCount}");
        sb.AppendLine($"CatalogItems: {catalogCount}");
        sb.AppendLine($"CatalogItemAliases: {aliasesCount}");
        sb.AppendLine($"CatalogPriceHistories: {priceHistoryCount}");
        sb.AppendLine($"PendingScanJobsOpen: {pendingJobsCount}");
        sb.AppendLine($"AuditLogsTotal: {auditCount}");
        sb.AppendLine();
        sb.AppendLine("--- Recent Audit Events (Redacted, No Secrets) ---");
        foreach (var ev in recentAudit)
        {
            sb.AppendLine($"[{ev.TimestampUtc:yyyy-MM-dd HH:mm:ss}] {ev.ActionType} {ev.EntityType}#{ev.EntityId}: {ev.Summary}");
        }

        if (File.Exists(outputZipPath))
            File.Delete(outputZipPath);

        using (var fs = new FileStream(outputZipPath, FileMode.CreateNew, FileAccess.ReadWrite))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            var summaryEntry = zip.CreateEntry("diagnostics_summary.txt");
            using (var writer = new StreamWriter(summaryEntry.Open(), System.Text.Encoding.UTF8))
            {
                await writer.WriteAsync(sb.ToString());
            }

            if (File.Exists(crashLogPath))
            {
                var crashEntry = zip.CreateEntry("crash.log");
                using var src = File.OpenRead(crashLogPath);
                using var dst = crashEntry.Open();
                await src.CopyToAsync(dst);
            }

            if (File.Exists(appLogPath))
            {
                var appEntry = zip.CreateEntry("app.log");
                using var src = File.Open(appLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var dst = appEntry.Open();
                await src.CopyToAsync(dst);
            }
        }

        StatusMessage = $"تم تصدير حزمة التشخيص بنجاح إلى: {System.IO.Path.GetFileName(outputZipPath)}";
        _appState.ShowToast(StatusMessage);
        return outputZipPath;
    }
}
