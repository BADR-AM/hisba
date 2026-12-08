using System.Collections.ObjectModel;
using System.Diagnostics;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class CyclesAndSettingsViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private readonly GeminiInvoiceScannerService _scanner;
    private readonly LocalSyncServerService _syncServer;

    public CyclesAndSettingsViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        AppStateService appState,
        GeminiInvoiceScannerService scanner,
        LocalSyncServerService syncServer)
    {
        _dbFactory = dbFactory;
        _appState = appState;
        _scanner = scanner;
        _syncServer = syncServer;
        _syncServer.StatusChanged += RefreshSyncSecurityInfo;
    }

    // Active Cycle & Audit
    [ObservableProperty] private TrainingCycle _activeCycle = new();
    [ObservableProperty] private decimal _openingFloorInput;
    [ObservableProperty] private decimal _openingGameyaDebtInput;
    [ObservableProperty] private decimal _expectedCurrentFloor;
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

    // Gemini AI Settings (Optional)
    [ObservableProperty] private string _geminiApiKey = string.Empty;
    [ObservableProperty] private string _geminiModel = "gemini-2.5-flash";
    [ObservableProperty] private string _geminiTestStatus = string.Empty;
    [ObservableProperty] private bool _isTestingGemini;

    public List<string> AvailableGeminiModels { get; } = new()
    {
        "gemini-2.5-flash",
        "gemini-2.5-flash-lite",
        "gemini-2.0-flash"
    };

    // Change Password
    [ObservableProperty] private string _currentPassword = string.Empty;
    [ObservableProperty] private string _newPassword = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;

    [ObservableProperty] private string _statusMessage = string.Empty;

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
            GeminiModel = string.IsNullOrWhiteSpace(settings.GeminiModel) ? "gemini-2.5-flash" : settings.GeminiModel;
        }

        var drafts = await db.InventoryAudits
            .Where(a => a.IsDraft)
            .OrderByDescending(a => a.Id)
            .ToListAsync();
        PendingAuditDrafts = new ObservableCollection<InventoryAudit>(drafts);
        HasPendingAuditDrafts = drafts.Count > 0;

        RefreshSyncSecurityInfo();
    }

    [RelayCommand]
    private async Task ApplyAuditDraftAsync(InventoryAudit? draft)
    {
        if (draft == null) return;
        ActualClosingFloorInput = draft.ActualFloor;
        AuditNotes = draft.Notes ?? "معتمد من مسودة جرد الموبايل";

        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.InventoryAudits.FindAsync(draft.Id);
        if (entity != null)
        {
            db.InventoryAudits.Remove(entity);
            await db.SaveChangesAsync();
        }
        await LoadAsync();
        StatusMessage = $"تم نقل قيمة مسودة الجرد ({draft.ActualFloor:N2} ج.م) إلى خانة «الأرضية الفعلية» تمهيداً للاعتماد أو تقفيل الدورة.";
    }

    [RelayCommand]
    private async Task DismissAuditDraftAsync(InventoryAudit? draft)
    {
        if (draft == null) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var entity = await db.InventoryAudits.FindAsync(draft.Id);
        if (entity != null)
        {
            db.InventoryAudits.Remove(entity);
            await db.SaveChangesAsync();
        }
        await LoadAsync();
        StatusMessage = "تم تجاهل مسودة الجرد الميداني.";
    }

    private void RefreshSyncSecurityInfo()
    {
        var token = _syncServer.SessionToken;
        SessionTokenDisplay = string.IsNullOrEmpty(token)
            ? "—"
            : token.Length > 12 ? $"{token[..6]}••••••{token[^6..]}" : token;
        SyncServerUrlDisplay = _syncServer.IsRunning ? _syncServer.SyncPageUrl : "الخادم المحلي متوقف حالياً";
    }

    [RelayCommand]
    private void RegenerateSessionToken()
    {
        _syncServer.RegenerateSessionToken();
        RefreshSyncSecurityInfo();
        StatusMessage = "تم تحديث رمز الجلسة (Session Token) وإبطال الجلسات القديمة وتحديث كود QR.";
    }

    [RelayCommand]
    private async Task UpdateOpeningBalancesAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var cycle = await db.TrainingCycles.FindAsync(ActiveCycle.Id);
        if (cycle == null) return;

        cycle.Name = ActiveCycle.Name;
        cycle.OpeningFloor = OpeningFloorInput;
        cycle.OpeningGameyaDebt = OpeningGameyaDebtInput;
        await db.SaveChangesAsync();

        var acct = new AccountingService(db);
        await acct.RecalculateDailySettlementsAsync(cycle.Id);
        await _appState.RefreshStateAsync();
        await LoadAsync();
        StatusMessage = "تم تحديث الأرصدة الافتتاحية للدورة الحالية بنجاح.";
    }

    [RelayCommand]
    private async Task CloseCycleAndStartNewAsync()
    {
        if (string.IsNullOrWhiteSpace(NewCycleName))
        {
            StatusMessage = "يرجى إدخال اسم للدورة الجديدة.";
            return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var (audit, nextCycle) = await acct.CloseCycleWithAuditAsync(
            ActiveCycle.Id,
            ActualClosingFloorInput,
            NewCycleName.Trim(),
            AuditNotes);

        await _appState.RefreshStateAsync();
        await LoadAsync();
        StatusMessage = $"تم تقفيل الدورة! فرق الجرد: {audit.Variance:N2} ج.م — وبدأت الدورة الجديدة ({nextCycle.Name}).";
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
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
        settings.GeminiModel = string.IsNullOrWhiteSpace(GeminiModel) ? "gemini-2.5-flash" : GeminiModel.Trim();
        await db.SaveChangesAsync();

        AppStateService.ApplyTheme(IsDarkTheme);
        await _appState.RefreshStateAsync();
        StatusMessage = "تم حفظ الإعدادات بنجاح.";
    }

    [RelayCommand]
    private void OpenGoogleAiStudio()
    {
        Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task SaveAndTestGeminiKeyAsync()
    {
        if (IsTestingGemini) return;
        IsTestingGemini = true;
        GeminiTestStatus = "جاري حفظ المفتاح واختبار الاتصال بـ Gemini AI...";
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            if (settings != null)
            {
                settings.GeminiApiKey = string.IsNullOrWhiteSpace(GeminiApiKey)
                    ? null
                    : SecretProtectionService.Protect(GeminiApiKey.Trim());
                settings.GeminiModel = string.IsNullOrWhiteSpace(GeminiModel) ? "gemini-2.5-flash" : GeminiModel.Trim();
                await db.SaveChangesAsync();
            }

            var (ok, msg) = await _scanner.TestApiKeyAsync(GeminiApiKey, GeminiModel);
            GeminiTestStatus = msg;
            if (ok) StatusMessage = msg;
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
            StatusMessage = "كلمة المرور الجديدة يجب أن تكون 4 أحرف على الأقل.";
            return;
        }
        if (NewPassword != ConfirmPassword)
        {
            StatusMessage = "كلمتا المرور غير متطابقتين.";
            return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        if (settings == null) return;

        if (!string.IsNullOrWhiteSpace(settings.PasswordHash) &&
            !AuthService.VerifyPassword(CurrentPassword, settings.PasswordHash, settings.PasswordSalt))
        {
            StatusMessage = "كلمة المرور الحالية غير صحيحة.";
            return;
        }

        var (hash, salt) = AuthService.HashPassword(NewPassword);
        settings.PasswordHash = hash;
        settings.PasswordSalt = salt;
        await db.SaveChangesAsync();

        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
        StatusMessage = "تم تغيير كلمة المرور بنجاح.";
    }

    [RelayCommand]
    private async Task CreateBackupNowAsync()
    {
        var dbPath = BackupService.GetDatabasePath();
        var retention = Math.Clamp(BackupRetentionCount, 3, 90);
        var file = BackupService.CreateBackup(dbPath, BackupFolderPath, SecondaryBackupFolderPath, retention);

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        if (settings != null)
        {
            settings.LastBackupAt = DateTime.Now;
            await db.SaveChangesAsync();
        }
        await LoadAsync();
        StatusMessage = $"تم إنشاء نسخة احتياطية بنجاح في: {file}";
    }
}
