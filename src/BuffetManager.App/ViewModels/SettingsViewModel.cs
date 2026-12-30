using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.OfflineAi;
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

public partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private readonly GeminiInvoiceScannerService _scanner;
    private readonly LocalSyncServerService _syncServer;
    private readonly AppUpdateService _updateService;
    private readonly ModelManagerService _modelManager;
    private readonly ILocalAiProvider _localAi;
    private readonly OfflineScanQueueService? _scanQueue;
    private UpdateInfo? _pendingUpdateInfo;
    private string? _pendingInstallerUrl;
    private string? _pendingChecksumsUrl;
    private CancellationTokenSource? _auditSearchCts;
    private int _activeCycleId;
    private bool _isAttached;

    public event Action? PasswordBoxesClearRequested;

    public SettingsViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        AppStateService appState,
        GeminiInvoiceScannerService scanner,
        LocalSyncServerService syncServer,
        AppUpdateService updateService,
        ModelManagerService modelManager,
        ILocalAiProvider localAi,
        OfflineScanQueueService? scanQueue = null)
    {
        _dbFactory = dbFactory;
        _appState = appState;
        _scanner = scanner;
        _syncServer = syncServer;
        _updateService = updateService;
        _modelManager = modelManager;
        _localAi = localAi;
        _scanQueue = scanQueue;
        _appVersionDisplay = $"v{_updateService.CurrentVersion}";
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

    public void Dispose()
    {
        Detach();
        try { _auditSearchCts?.Cancel(); } catch { }
        try { _auditSearchCts?.Dispose(); } catch { }
        _auditSearchCts = null;
    }

    // General & Backup
    [ObservableProperty] private string _buffetTitle = "حِسبة — بوفيه مركز تدريب المجندين";
    [ObservableProperty] private bool _isDarkTheme = true;
    [ObservableProperty] private bool _reducedMotion;
    [ObservableProperty] private bool _autoBackupEnabled = true;

    partial void OnReducedMotionChanged(bool value) => MotionBehaviors.SetReducedMotion(value);

    public void RevertUnsavedMotionPreview() => MotionBehaviors.SetReducedMotion(_appState.ReducedMotion);
    [ObservableProperty] private string _backupFolderPath = BackupService.GetDefaultBackupDirectory();
    [ObservableProperty] private string _secondaryBackupFolderPath = string.Empty;
    [ObservableProperty] private int _backupRetentionCount = 14;
    [ObservableProperty] private int _archivedAttachmentsRetentionDays = 180;
    [ObservableProperty] private string _lastBackupText = "لم يتم النسخ الاحتياطي بعد";
    [ObservableProperty] private string _secondaryBackupStatusText = string.Empty;
    [ObservableProperty] private bool _hasSecondaryBackupError;
    [ObservableProperty] private string _storageFootprintText = string.Empty;
    [ObservableProperty] private string _needsGeminiKeyReentryNotice = string.Empty;
    [ObservableProperty] private decimal _wasteAlertThresholdPercent = 5m;
    [ObservableProperty] private decimal _gameyaDebtAlertLimit = 100_000m;
    [ObservableProperty] private decimal _highWasteItemThresholdPercent = 10m;
    [ObservableProperty] private int _completedScanImageRetentionDays = 30;

    // Local Sync Server
    [ObservableProperty] private string _sessionTokenDisplay = string.Empty;
    [ObservableProperty] private string _syncServerUrlDisplay = string.Empty;
    [ObservableProperty] private bool _isLocalServerRunning;
    [ObservableProperty] private string _localServerToggleText = "تشغيل الخادم المحلي";

    // App Updates (Velopack / Installer)
    [ObservableProperty] private string _appVersionDisplay = "v4.4.1";
    [ObservableProperty] private string _updateStatusText = string.Empty;
    [ObservableProperty] private bool _isCheckingUpdate;
    [ObservableProperty] private bool _hasPendingUpdate;

    // Immutable Audit Log (#12)
    [ObservableProperty] private ObservableCollection<AuditLogRowVm> _auditLogs = new();
    [ObservableProperty] private string _auditEntityFilter = "الكل";
    [ObservableProperty] private string _auditSearchText = string.Empty;
    [ObservableProperty] private int _auditPageIndex;
    [ObservableProperty] private int _auditTotalCount;
    [ObservableProperty] private string _auditPageSummaryText = "0 سجل";
    public int AuditPageSize => 50;
    public int AuditTotalPages => Math.Max(1, (int)Math.Ceiling(AuditTotalCount / (double)AuditPageSize));
    public bool CanGoPrevAuditPage => AuditPageIndex > 0;
    public bool CanGoNextAuditPage => AuditPageIndex + 1 < AuditTotalPages;

    // Thermal Printer (#24)
    [ObservableProperty] private ThermalPrinterConnectionType _printerConnectionType = ThermalPrinterConnectionType.PreviewOnly;
    [ObservableProperty] private int _printerPaperWidthMm = 80;
    [ObservableProperty] private string _printerNetworkHost = "192.168.1.200";
    [ObservableProperty] private int _printerNetworkPort = 9100;
    [ObservableProperty] private string _printerSerialPort = "COM3";
    [ObservableProperty] private int _printerSerialBaudRate = 9600;
    [ObservableProperty] private string _printerSharedPath = @"\\localhost\POS80";
    [ObservableProperty] private bool _isPrintingReceipt;

    public IReadOnlyList<ThermalPrinterConnectionType> PrinterConnectionTypes { get; } =
        Enum.GetValues<ThermalPrinterConnectionType>();

    public IReadOnlyList<int> PrinterPaperWidths { get; } = [80, 58];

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

    // Gemini AI Settings
    [ObservableProperty] private string _geminiApiKey = string.Empty;
    [ObservableProperty] private string _geminiModel = GeminiInvoiceScannerService.DefaultModel;
    [ObservableProperty] private string _geminiTestStatus = string.Empty;
    [ObservableProperty] private bool _isTestingGemini;

    public ObservableCollection<string> AvailableGeminiModels { get; } = new(GeminiInvoiceScannerService.RecommendedModels);

    // Offline AI Suite (#28, #29, #30, ModelManagerService)
    [ObservableProperty] private string _ollamaEndpoint = "http://localhost:11434";
    [ObservableProperty] private string _ollamaChatModel = "qwen2.5:7b";
    [ObservableProperty] private string _ollamaVisionModel = "qwen2.5vl";
    [ObservableProperty] private bool _enableOfflineOcrFallback = true;
    [ObservableProperty] private string _ollamaStatusText = string.Empty;
    [ObservableProperty] private ObservableCollection<ManagedAiModelInfo> _managedModels = new();
    [ObservableProperty] private string _modelsDiskUsageText = "0 MB";
    [ObservableProperty] private bool _isDownloadingModel;
    [ObservableProperty] private double _modelDownloadPercent;
    [ObservableProperty] private string _modelDownloadStatus = string.Empty;

    // Change Password
    [ObservableProperty] private string _currentPassword = string.Empty;
    [ObservableProperty] private string _newPassword = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isStatusError;

    private void SetStatus(string msg, bool isError = false)
    {
        IsStatusError = isError;
        StatusMessage = msg;
    }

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

    public async Task LoadAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var active = await acct.GetOrCreateActiveCycleAsync();
        _activeCycleId = active.Id;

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
            ArchivedAttachmentsRetentionDays = Math.Clamp(settings.ArchivedAttachmentsRetentionDays, 30, 1095);
            LastBackupText = settings.LastBackupAt.HasValue
                ? ArabicTimeFormatter.ToRelativeWithTimestamp(settings.LastBackupAt.Value)
                : "لم يتم بعد";

            if (string.IsNullOrWhiteSpace(settings.SecondaryBackupFolderPath))
            {
                HasSecondaryBackupError = false;
                SecondaryBackupStatusText = string.Empty;
            }
            else if (settings.LastSecondaryBackupOk == false)
            {
                HasSecondaryBackupError = true;
                SecondaryBackupStatusText = string.IsNullOrWhiteSpace(settings.LastSecondaryBackupError)
                    ? "تعذر النسخ الاحتياطي الثانوي في آخر محاولة."
                    : $"فشل النسخ الثانوي: {settings.LastSecondaryBackupError}";
            }
            else if (settings.LastSecondaryBackupOk == true && settings.LastSecondaryBackupAt.HasValue)
            {
                HasSecondaryBackupError = false;
                SecondaryBackupStatusText = $"تم النسخ الثانوي بنجاح ({ArabicTimeFormatter.ToRelativeWithTimestamp(settings.LastSecondaryBackupAt.Value)})";
            }
            else
            {
                HasSecondaryBackupError = false;
                SecondaryBackupStatusText = "مُفعّل — سيتم النسخ عند الحفظ أو الإغلاق.";
            }

            WasteAlertThresholdPercent = settings.WasteAlertThresholdPercent > 0 ? settings.WasteAlertThresholdPercent : 5m;
            GameyaDebtAlertLimit = settings.GameyaDebtAlertLimit >= 0 ? settings.GameyaDebtAlertLimit : 100_000m;
            HighWasteItemThresholdPercent = settings.HighWasteItemThresholdPercent > 0 ? settings.HighWasteItemThresholdPercent : 10m;
            CompletedScanImageRetentionDays = Math.Clamp(settings.CompletedScanImageRetentionDays, 1, 365);

            if (!SecretProtectionService.TryUnprotect(settings.GeminiApiKey, out var unlockedKey, out var failedDpapi) && failedDpapi)
            {
                GeminiApiKey = string.Empty;
                NeedsGeminiKeyReentryNotice = "تنبيه: تم نقل قاعدة البيانات من جهاز أو حساب ويندوز آخر؛ يُرجى إعادة إدخال مفتاح Gemini API وحفظه.";
            }
            else
            {
                GeminiApiKey = unlockedKey ?? string.Empty;
                NeedsGeminiKeyReentryNotice = string.Empty;
            }

            var activeModel = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(settings.GeminiModel);
            UpdateAvailableGeminiModels(GeminiInvoiceScannerService.RecommendedModels, activeModel);
            RefreshStorageFootprint(settings.BackupFolderPath);
        }

        var printerCfg = ThermalPrintService.LoadConfig();
        PrinterConnectionType = printerCfg.ConnectionType;
        PrinterPaperWidthMm = printerCfg.PaperWidthMm;
        PrinterNetworkHost = printerCfg.NetworkHost;
        PrinterNetworkPort = printerCfg.NetworkPort;
        PrinterSerialPort = printerCfg.SerialPortName;
        PrinterSerialBaudRate = printerCfg.SerialBaudRate;
        PrinterSharedPath = printerCfg.SharedOrDevicePath;

        var offlineAiCfg = _modelManager.LoadConfig();
        OllamaEndpoint = offlineAiCfg.OllamaEndpoint;
        OllamaChatModel = offlineAiCfg.OllamaChatModel;
        OllamaVisionModel = offlineAiCfg.OllamaVisionModel;
        EnableOfflineOcrFallback = offlineAiCfg.EnableOfflineOcrFallback;
        RefreshManagedModelsList();

        RefreshSyncSecurityInfo();
        ReducedMotion = _appState.ReducedMotion;
        await RefreshAuditLogsAsync();
    }

    partial void OnAuditEntityFilterChanged(string value)
    {
        AuditPageIndex = 0;
        _ = RefreshAuditLogsAsync();
    }

    partial void OnAuditSearchTextChanged(string value)
    {
        AuditPageIndex = 0;
        var prevCts = _auditSearchCts;
        try { prevCts?.Cancel(); } catch { }
        try { prevCts?.Dispose(); } catch { }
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
    private async Task PreviousAuditPageAsync()
    {
        if (!CanGoPrevAuditPage) return;
        AuditPageIndex--;
        await RefreshAuditLogsAsync();
    }

    [RelayCommand]
    private async Task NextAuditPageAsync()
    {
        if (!CanGoNextAuditPage) return;
        AuditPageIndex++;
        await RefreshAuditLogsAsync();
    }

    [RelayCommand]
    private async Task RefreshAuditLogsAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var auditSvc = new AuditLogService(db);
            var paged = await auditSvc.QueryPagedAsync(new AuditLogFilterDto
            {
                EntityType = AuditEntityFilter,
                SearchText = AuditSearchText,
                PageIndex = AuditPageIndex,
                PageSize = AuditPageSize
            });

            AuditTotalCount = paged.TotalCount;
            var totalPages = AuditTotalPages;
            if (AuditPageIndex >= totalPages)
                AuditPageIndex = Math.Max(0, totalPages - 1);

            AuditLogs = new ObservableCollection<AuditLogRowVm>(paged.Items.Select(a => new AuditLogRowVm(
                a.Id,
                ArabicTimeFormatter.ToRelativeWithTimestamp(a.TimestampUtc, "yyyy-MM-dd HH:mm:ss"),
                FormatActionType(a.ActionType),
                FormatEntityType(a.EntityType),
                a.Actor,
                a.Summary)));

            AuditPageSummaryText = AuditTotalCount == 0
                ? "0 سجل"
                : $"عرض {AuditLogs.Count} من أصل {AuditTotalCount} سجل (صفحة {AuditPageIndex + 1} من {totalPages})";
            OnPropertyChanged(nameof(AuditTotalPages));
            OnPropertyChanged(nameof(CanGoPrevAuditPage));
            OnPropertyChanged(nameof(CanGoNextAuditPage));
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("SettingsViewModel.RefreshAuditLogs", ex.Message);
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
        await new AuditLogService(db).RecordAsync(
            AuditActionType.BackupAction,
            nameof(BackupService),
            null,
            _activeCycleId > 0 ? _activeCycleId : null,
            $"استعادة قاعدة البيانات من نسخة احتياطية: {Path.GetFileName(backupFilePath)}");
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
        _pendingChecksumsUrl = null;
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
                _pendingChecksumsUrl = res.ChecksumsDownloadUrl;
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
                onBeforeRestart: null,
                checksumsDownloadUrl: _pendingChecksumsUrl);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("SettingsViewModel.ApplyUpdate", "Failed downloading/applying update", ex);
            UpdateStatusText = $"فشل تثبيت التحديث: {ex.Message}";
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenReleasesPage() => AppUpdateService.OpenReleasesPage();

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
        App.SetLocalSyncServerEnabled(nextState, persist: true);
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
            _activeCycleId > 0 ? _activeCycleId : null,
            "تحديث رمز جلسة المزامنة (Session Token) وإبطال الجلسات السابقة");
        await RefreshAuditLogsAsync();
        SetStatus("تم تحديث رمز الجلسة (Session Token) وإبطال الجلسات القديمة وتحديث كود QR.");
        _appState.ShowToast(StatusMessage);
    }

    [RelayCommand]
    private async Task OpenFirewallForSyncAsync()
    {
        int port = _syncServer.BoundPort > 0 ? _syncServer.BoundPort : 8080;
        var (ok, err) = await FirewallHelper.TryOpenFirewallWithElevationAsync(port);
        if (ok)
        {
            SetStatus($"تم فتح المنفذ {port} في جدار الحماية بنجاح — يمكنك مسح الـ QR من الموبايل الآن.");
            _appState.ShowToast(StatusMessage);
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            SetStatus(err, isError: true);
            _appState.ShowToast(err, isError: true);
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
            settings.ArchivedAttachmentsRetentionDays = Math.Clamp(ArchivedAttachmentsRetentionDays, 30, 1095);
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
            _appState.SetReducedMotion(ReducedMotion, persist: true);
            await _appState.RefreshStateAsync();

            if (!string.IsNullOrWhiteSpace(GeminiApiKey) && _scanQueue != null)
            {
                await _scanQueue.ResetFailedRetriesAsync(includePermanentFailures: true);
                _ = _scanQueue.TriggerImmediateProcessAsync();
            }

            SetStatus("تم حفظ الإعدادات بنجاح.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            AppLogger.LogError("SettingsViewModel.SaveSettings", "Failed saving settings", ex);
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
            AppLogger.LogWarning("SettingsViewModel.OpenAiStudio", ex.Message);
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
                if (!string.IsNullOrWhiteSpace(GeminiApiKey) && _scanQueue != null)
                {
                    await _scanQueue.ResetFailedRetriesAsync(includePermanentFailures: true);
                    _ = _scanQueue.TriggerImmediateProcessAsync();
                }
                SetStatus(result.Message);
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
            AppLogger.LogError("SettingsViewModel.ChangePassword", "Failed updating password", ex);
            SetStatus($"تعذر تغيير كلمة المرور: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    private void RefreshStorageFootprint(string? backupDir = null)
    {
        try
        {
            var info = BackupService.GetStorageFootprint(BackupService.GetDatabasePath(), backupDir ?? BackupFolderPath);
            static string Fmt(long bytes) => bytes >= 1024 * 1024
                ? $"{bytes / (1024.0 * 1024.0):0.##} MB"
                : $"{bytes / 1024.0:0.#} KB";

            StorageFootprintText =
                $"القاعدة: {Fmt(info.DatabaseBytes + info.WalBytes)} • المرفقات ({info.AttachmentsCount} ملف): {Fmt(info.AttachmentsBytes)} • النسخ الاحتياطي: {Fmt(info.BackupsBytes)}";
        }
        catch
        {
            StorageFootprintText = string.Empty;
        }
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        try
        {
            var dir = BackupService.GetDefaultDataDirectory();
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر فتح مجلد البيانات: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private void CopyDefenderExclusionCommand()
    {
        try
        {
            var appDir = AppContext.BaseDirectory.TrimEnd('\\');
            var dataDir = BackupService.GetDefaultDataDirectory().TrimEnd('\\');
            var script = $"Add-MpPreference -ExclusionPath \"{appDir}\",\"{dataDir}\"";
            System.Windows.Clipboard.SetText(script);
            SetStatus("تم نسخ أمر استثناء Windows Defender — شغّل PowerShell كمسؤول للصقه.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر النسخ إلى الحافظة: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private async Task PruneOrphanedAttachmentsAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var res = await BackupService.PruneOrphanedAndAgedAttachmentsAsync(
                db,
                BackupService.GetAttachmentsDirectory(),
                orphanMinAgeDays: 7);

            RefreshStorageFootprint();
            await new AuditLogService(db).RecordAsync(
                AuditActionType.BackupAction,
                nameof(BackupService),
                null,
                _activeCycleId > 0 ? _activeCycleId : null,
                $"تنظيف المرفقات اليتيمة: حذف {res.OrphansDeleted} ملف ({res.BytesFreed / 1024.0:0.#} KB)");

            var msg = res.OrphansDeleted == 0
                ? "لا توجد مرفقات يتيمة قديمة للحذف."
                : $"تم حذف {res.OrphansDeleted} ملف يتيم وتحرير {res.BytesFreed / 1024.0:0.#} KB.";
            SetStatus(msg);
            _appState.ShowToast(msg);
        }
        catch (Exception ex)
        {
            SetStatus($"تعذر تنظيف المرفقات: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    public async Task<string> CreateFullArchiveBackupAsync(string outputZipPath)
    {
        await BackupService.CreateFullPortableArchiveAsync(
            BackupService.GetDatabasePath(),
            BackupService.GetAttachmentsDirectory(),
            outputZipPath);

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
            _activeCycleId > 0 ? _activeCycleId : null,
            $"إنشاء أرشيف محمول كامل (.zip): {Path.GetFileName(outputZipPath)}");
        await _appState.RefreshStateAsync();
        await LoadAsync();
        SetStatus($"تم حفظ الأرشيف الكامل مع الصور في: {Path.GetFileName(outputZipPath)}");
        _appState.ShowToast(StatusMessage);
        return outputZipPath;
    }

    public async Task ArchiveAgedAttachmentsAsync(string outputZipPath)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var days = Math.Clamp(ArchivedAttachmentsRetentionDays, 30, 1095);
        var res = await BackupService.PruneOrphanedAndAgedAttachmentsAsync(
            db,
            BackupService.GetAttachmentsDirectory(),
            orphanMinAgeDays: 7,
            agedClosedCycleDays: days,
            archiveZipBeforeDeletePath: outputZipPath);

        RefreshStorageFootprint();
        await new AuditLogService(db).RecordAsync(
            AuditActionType.BackupAction,
            nameof(BackupService),
            null,
            _activeCycleId > 0 ? _activeCycleId : null,
            $"أرشفة وتفريغ مرفقات الدورات المغلقة الأقدم من {days} يوماً: {res.AgedArchivedDeleted} ملف مؤرشف + {res.OrphansDeleted} يتيم");

        var msg = res.AgedArchivedDeleted == 0 && res.OrphansDeleted == 0
            ? $"لا توجد مرفقات من دورات مغلقة أقدم من {days} يوماً."
            : $"تم أرشفة {res.AgedArchivedDeleted} صورة فاتورة قديمة (وحذف {res.OrphansDeleted} يتيم) وتحرير {res.BytesFreed / (1024.0 * 1024.0):0.##} MB.";
        SetStatus(msg);
        _appState.ShowToast(msg);
    }

    [RelayCommand]
    private async Task CreateBackupNowAsync()
    {
        try
        {
            var dbPath = BackupService.GetDatabasePath();
            var retention = Math.Clamp(BackupRetentionCount, 3, 90);
            var backupRes = BackupService.CreateBackupDetailed(dbPath, BackupFolderPath, SecondaryBackupFolderPath, retention);
            var file = backupRes.PrimaryBackupPath;

            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            if (settings != null)
            {
                using (db.BeginAuditSuppressedScope())
                {
                    BackupService.ApplyBackupOutcome(settings, backupRes);
                    await db.SaveChangesAsync();
                }
            }
            await new AuditLogService(db).RecordAsync(
                AuditActionType.BackupAction,
                nameof(BackupService),
                null,
                _activeCycleId > 0 ? _activeCycleId : null,
                $"إنشاء نسخة احتياطية يدوية: {Path.GetFileName(file)}" +
                (backupRes.SecondaryAttempted && !backupRes.SecondarySucceeded
                    ? $" (تعذر النسخ الثانوي: {backupRes.SecondaryErrorMessage})"
                    : string.Empty));
            await _appState.RefreshStateAsync();
            await LoadAsync();

            if (backupRes.SecondaryAttempted && !backupRes.SecondarySucceeded)
            {
                SetStatus($"تم إنشاء النسخة محلياً ({Path.GetFileName(file)})، لكن فشل النسخ الثانوي: {backupRes.SecondaryErrorMessage}", isError: true);
                _appState.ShowToast(StatusMessage, isError: true);
            }
            else
            {
                SetStatus($"تم إنشاء نسخة احتياطية بنجاح في: {file}");
                _appState.ShowToast($"تم إنشاء النسخة الاحتياطية: {Path.GetFileName(file)}");
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogError("SettingsViewModel.Backup", "Failed creating backup", ex);
            SetStatus($"تعذر إنشاء النسخة الاحتياطية: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    public async Task<string> ExportDiagnosticsZipAsync(string outputZipPath)
    {
        var dataDir = BackupService.GetDefaultDataDirectory();
        var dbPath = BackupService.GetDatabasePath();
        var crashLogPath = Path.Combine(dataDir, "crash.log");
        var appLogPath = AppLogger.GetLogFilePath();
        var footprint = BackupService.GetStorageFootprint(dbPath, BackupFolderPath);

        await using var db = await _dbFactory.CreateDbContextAsync();
        var cyclesCount = await db.TrainingCycles.CountAsync();
        var invoicesCount = await db.Invoices.CountAsync();
        var catalogCount = await db.CatalogItems.CountAsync();
        var aliasesCount = await db.CatalogItemAliases.CountAsync();
        var priceHistoryCount = await db.CatalogPriceHistories.CountAsync();
        var auditCount = await db.AuditLogs.CountAsync();
        var pendingJobsCount = await db.PendingScanJobs.CountAsync(j => j.Status != PendingScanStatus.Completed);

        var recentAudit = await new AuditLogService(db).QueryAsync(new AuditLogFilterDto { MaxRows = 30 });
        var settingsSnap = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync();
        var fwPortAllowed = await FirewallHelper.IsPortAllowedAsync(_syncServer.BoundPort > 0 ? _syncServer.BoundPort : 8080);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Hisba Diagnostics Report — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"AppVersion: {AppVersionDisplay}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"ProcessArch: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"DataDirectory: {dataDir}");
        sb.AppendLine($"DbPath: {dbPath}");
        sb.AppendLine($"DbExists: {File.Exists(dbPath)}");
        sb.AppendLine($"DbSizeBytes: {footprint.DatabaseBytes} (+WAL/SHM: {footprint.WalBytes})");
        sb.AppendLine($"AttachmentsCount: {footprint.AttachmentsCount}, AttachmentsBytes: {footprint.AttachmentsBytes}");
        sb.AppendLine($"BackupsBytes: {footprint.BackupsBytes}, ScanQueueBytes: {footprint.ScanQueueBytes}");
        sb.AppendLine($"LastBackupAt: {settingsSnap?.LastBackupAt}");
        sb.AppendLine($"SecondaryBackupOk: {settingsSnap?.LastSecondaryBackupOk}, LastAt: {settingsSnap?.LastSecondaryBackupAt}, Error: {settingsSnap?.LastSecondaryBackupError}");
        sb.AppendLine($"LocalSyncRunning: {_syncServer.IsRunning}, Url: {_syncServer.ServerBaseUrl}, FirewallRulePresent: {fwPortAllowed}");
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

        SetStatus($"تم تصدير حزمة التشخيص بنجاح إلى: {Path.GetFileName(outputZipPath)}");
        _appState.ShowToast(StatusMessage);
        return outputZipPath;
    }

    private ThermalPrinterConfig BuildPrinterConfigFromVm() => new()
    {
        ConnectionType = PrinterConnectionType,
        PaperWidthMm = PrinterPaperWidthMm == 58 ? 58 : 80,
        NetworkHost = PrinterNetworkHost,
        NetworkPort = PrinterNetworkPort,
        SerialPortName = PrinterSerialPort,
        SerialBaudRate = PrinterSerialBaudRate,
        SharedOrDevicePath = PrinterSharedPath
    };

    [RelayCommand]
    private void SavePrinterSettings()
    {
        try
        {
            ThermalPrintService.SaveConfig(BuildPrinterConfigFromVm());
            SetStatus("تم حفظ إعدادات الطابعة الحرارية بنجاح.");
            _appState.ShowToast(StatusMessage);
        }
        catch (Exception ex)
        {
            SetStatus($"تعذر حفظ إعدادات الطابعة: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
    }

    [RelayCommand]
    private async Task TestThermalPrintAsync()
    {
        if (IsPrintingReceipt) return;
        IsPrintingReceipt = true;
        try
        {
            var cfg = BuildPrinterConfigFromVm();
            ThermalPrintService.SaveConfig(cfg);

            var sample = new ThermalReceiptData(
                Title: "اختبار الطباعة الحرارية",
                BuffetName: BuffetTitle,
                Subtitle: $"عرض الورق: {cfg.PaperWidthMm} مم • {DateTime.Now:yyyy-MM-dd HH:mm}",
                Rows:
                [
                    new("كاش اليوم التجريبي:", "2,500.00 ج.م"),
                    new("فواتير خارجية:", "450.00 ج.م"),
                    new("صافي النقدية:", "2,050.00 ج.م", IsHighlight: true),
                    new("حالة الاتصال:", cfg.ConnectionType.ToString())
                ],
                FooterNote: "إيصال تجريبي من نظام حِسبة",
                BarcodeValue: "HSB000001");

            var result = await ThermalPrintService.PrintReceiptAsync(sample, cfg);
            if (!result.SentToPrinter && !string.IsNullOrWhiteSpace(result.PreviewPngPath) && File.Exists(result.PreviewPngPath))
            {
                Process.Start(new ProcessStartInfo(result.PreviewPngPath) { UseShellExecute = true });
            }

            SetStatus(result.Message);
            _appState.ShowToast(result.Message);
        }
        catch (Exception ex)
        {
            SetStatus($"فشلت تجربة الطباعة الحرارية: {ex.Message}", isError: true);
            _appState.ShowToast(StatusMessage, isError: true);
        }
        finally
        {
            IsPrintingReceipt = false;
        }
    }

    private void RefreshManagedModelsList()
    {
        ManagedModels = new ObservableCollection<ManagedAiModelInfo>(_modelManager.ListManagedModels());
        double mb = _modelManager.GetTotalDiskUsageBytes() / (1024.0 * 1024.0);
        ModelsDiskUsageText = $"{mb:N1} MB ({_modelManager.ModelsDirectory})";
    }

    [RelayCommand]
    private void SaveOfflineAiConfig()
    {
        var current = _modelManager.LoadConfig();
        current.OllamaEndpoint = OllamaEndpoint;
        current.OllamaChatModel = OllamaChatModel;
        current.OllamaVisionModel = OllamaVisionModel;
        current.EnableOfflineOcrFallback = EnableOfflineOcrFallback;
        _modelManager.SaveConfig(current);
        SetStatus("تم حفظ إعدادات الذكاء الاصطناعي المحلي بنجاح.");
        _appState.ShowToast(StatusMessage);
    }

    [RelayCommand]
    private async Task CheckOllamaConnectionAsync()
    {
        SaveOfflineAiConfig();
        OllamaStatusText = "جاري فحص اتصال Ollama المحلي...";
        var avail = await _localAi.CheckAvailabilityAsync();
        OllamaStatusText = avail.IsOllamaReachable
            ? $"متصل بـ Ollama ({avail.InstalledModels.Count} نموذج محلي: {string.Join(", ", avail.InstalledModels.Take(4))})"
            : $"غير متصل بـ Ollama: {avail.ErrorMessage}";
        _appState.ShowToast(OllamaStatusText, isError: !avail.IsOllamaReachable);
    }

    [RelayCommand]
    private async Task DownloadManagedModelAsync(ManagedAiModelInfo? model)
    {
        if (model == null || IsDownloadingModel) return;
        IsDownloadingModel = true;
        ModelDownloadPercent = 0;
        ModelDownloadStatus = $"جاري تنزيل {model.DisplayName}...";
        try
        {
            var progress = new Progress<ModelDownloadProgress>(p =>
            {
                ModelDownloadPercent = p.Percent;
                ModelDownloadStatus = $"تنزيل {model.FileName}: {p.Percent:N1}% ({p.BytesDownloaded / (1024.0 * 1024.0):N1} MB)";
            });
            await _modelManager.DownloadModelAsync(model.Kind, progress);
            RefreshManagedModelsList();
            ModelDownloadStatus = $"تم تثبيت {model.DisplayName} بنجاح.";
            _appState.ShowToast(ModelDownloadStatus);
        }
        catch (Exception ex)
        {
            ModelDownloadStatus = $"تعذر تنزيل النموذج: {ex.Message}";
            _appState.ShowToast(ModelDownloadStatus, isError: true);
        }
        finally
        {
            IsDownloadingModel = false;
        }
    }

    [RelayCommand]
    private void DeleteManagedModel(ManagedAiModelInfo? model)
    {
        if (model == null) return;
        if (_modelManager.DeleteModel(model.Kind))
        {
            RefreshManagedModelsList();
            _appState.ShowToast($"تم حذف النموذج {model.FileName} وتوفير المساحة.");
        }
    }
}
