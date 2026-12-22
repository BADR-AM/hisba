using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class OnboardingViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly GeminiInvoiceScannerService _scanner;

    public OnboardingViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        GeminiInvoiceScannerService scanner)
    {
        _dbFactory = dbFactory;
        _scanner = scanner;

        var docsBackup = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "HisbaBackups");
        BackupFolderPath = docsBackup;
    }

    [ObservableProperty] private int _currentStep = 1;
    [ObservableProperty] private string _validationMessage = string.Empty;

    // Step 1: Identity & Backup
    [ObservableProperty] private string _buffetTitle = "حِسبة — بوفيه مركز تدريب المجندين";
    [ObservableProperty] private string _backupFolderPath = string.Empty;
    [ObservableProperty] private bool _autoBackupEnabled = true;

    // Step 2: First Training Cycle
    [ObservableProperty] private string _cycleName = $"دورة {DateTime.Today:yyyy-MM}";
    [ObservableProperty] private DateTime _cycleStartDate = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    [ObservableProperty] private string _openingFloorText = "0";
    [ObservableProperty] private string _openingGameyaDebtText = "0";

    // Step 3: Gemini AI & Local Server (Optional)
    [ObservableProperty] private string _geminiApiKey = string.Empty;
    [ObservableProperty] private string _geminiModel = GeminiInvoiceScannerService.DefaultModel;
    [ObservableProperty] private string _geminiTestStatus = string.Empty;
    [ObservableProperty] private bool _isTestingGemini;
    [ObservableProperty] private bool _enableLocalSyncServer = true;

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

    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool CanGoBack => CurrentStep > 1;
    public bool CanGoNext => CurrentStep < 3;

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoNext));
        ValidationMessage = string.Empty;
    }

    public async Task InitializeFromDbAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync();
        if (settings != null)
        {
            if (!string.IsNullOrWhiteSpace(settings.BuffetTitle))
                BuffetTitle = settings.BuffetTitle;
            if (!string.IsNullOrWhiteSpace(settings.BackupFolderPath))
                BackupFolderPath = settings.BackupFolderPath;
            AutoBackupEnabled = settings.AutoBackupEnabled;
            GeminiApiKey = SecretProtectionService.Unprotect(settings.GeminiApiKey) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(settings.GeminiModel))
                UpdateAvailableGeminiModels(GeminiInvoiceScannerService.RecommendedModels, settings.GeminiModel);
        }

        var existingCycle = await db.TrainingCycles.AsNoTracking().OrderBy(c => c.Id).FirstOrDefaultAsync();
        if (existingCycle != null)
        {
            CycleName = existingCycle.Name;
            CycleStartDate = existingCycle.StartDate;
            OpeningFloorText = existingCycle.OpeningFloor.ToString("0.##", CultureInfo.InvariantCulture);
            OpeningGameyaDebtText = existingCycle.OpeningGameyaDebt.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    public bool TryParseNumericBalances(out decimal floor, out decimal debt, out string error)
    {
        error = string.Empty;
        floor = 0m;
        debt = 0m;

        var fClean = (OpeningFloorText ?? "0").Replace(",", "").Trim();
        var dClean = (OpeningGameyaDebtText ?? "0").Replace(",", "").Trim();

        if (!decimal.TryParse(fClean, NumberStyles.Any, CultureInfo.InvariantCulture, out floor) || floor < 0m)
        {
            error = "يرجى إدخال قيمة رقمية صحيحة (>= 0) للرصيد النقدي/الأرضية الافتتاحية.";
            return false;
        }
        if (!decimal.TryParse(dClean, NumberStyles.Any, CultureInfo.InvariantCulture, out debt) || debt < 0m)
        {
            error = "يرجى إدخال قيمة رقمية صحيحة (>= 0) لمديونية الجمعية الافتتاحية.";
            return false;
        }
        return true;
    }

    [RelayCommand]
    private void NextStep()
    {
        ValidationMessage = string.Empty;
        if (CurrentStep == 1)
        {
            if (string.IsNullOrWhiteSpace(BuffetTitle))
            {
                ValidationMessage = "يرجى إدخال اسم البوفيه أو المركز.";
                return;
            }
            if (string.IsNullOrWhiteSpace(BackupFolderPath))
            {
                ValidationMessage = "يرجى تحديد مسار مجلد النسخ الاحتياطي.";
                return;
            }
            CurrentStep = 2;
        }
        else if (CurrentStep == 2)
        {
            if (string.IsNullOrWhiteSpace(CycleName))
            {
                ValidationMessage = "يرجى إدخال اسم الدورة الأولى.";
                return;
            }
            if (!TryParseNumericBalances(out _, out _, out var err))
            {
                ValidationMessage = err;
                return;
            }
            CurrentStep = 3;
        }
    }

    [RelayCommand]
    private void PreviousStep()
    {
        if (CurrentStep > 1)
            CurrentStep--;
    }

    [RelayCommand]
    private void OpenGoogleAiStudio()
    {
        Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task TestGeminiConnectionAsync()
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
            GeminiTestStatus = result.Message;
        }
        finally
        {
            IsTestingGemini = false;
        }
    }

    /// <summary>
    /// حفظ كافة إعدادات المعالج وأول دورة داخل Transaction واحدة في الخطوة الأخيرة
    /// </summary>
    public async Task<bool> CompleteAndSaveTransactionAsync()
    {
        if (string.IsNullOrWhiteSpace(CycleName))
        {
            ValidationMessage = "يرجى إدخال اسم الدورة الأولى.";
            CurrentStep = 2;
            return false;
        }
        if (!TryParseNumericBalances(out var openFloor, out var openDebt, out var err))
        {
            ValidationMessage = err;
            CurrentStep = 2;
            return false;
        }

        if (!string.IsNullOrWhiteSpace(BackupFolderPath))
        {
            try { Directory.CreateDirectory(BackupFolderPath.Trim()); } catch { }
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();

        var settings = await db.AppSettings.FirstOrDefaultAsync();
        if (settings == null)
        {
            settings = new AppSettings { Id = 1 };
            db.AppSettings.Add(settings);
        }

        settings.BuffetTitle = string.IsNullOrWhiteSpace(BuffetTitle)
            ? "حِسبة — بوفيه مركز تدريب المجندين"
            : BuffetTitle.Trim();
        settings.BackupFolderPath = string.IsNullOrWhiteSpace(BackupFolderPath)
            ? BackupService.GetDefaultBackupDirectory()
            : BackupFolderPath.Trim();
        settings.AutoBackupEnabled = AutoBackupEnabled;
        settings.GeminiApiKey = string.IsNullOrWhiteSpace(GeminiApiKey)
            ? null
            : SecretProtectionService.Protect(GeminiApiKey.Trim());
        settings.GeminiModel = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(GeminiModel);
        settings.EnableLocalSyncServer = EnableLocalSyncServer;
        settings.IsOnboardingCompleted = true;

        var existingEmptyCycle = await db.TrainingCycles
            .OrderBy(c => c.Id)
            .FirstOrDefaultAsync();

        if (existingEmptyCycle != null &&
            !await db.Invoices.AnyAsync(i => i.CycleId == existingEmptyCycle.Id) &&
            !await db.DailySettlements.AnyAsync(s => s.CycleId == existingEmptyCycle.Id))
        {
            existingEmptyCycle.Name = CycleName.Trim();
            existingEmptyCycle.StartDate = CycleStartDate.Date;
            existingEmptyCycle.OpeningFloor = openFloor;
            existingEmptyCycle.OpeningGameyaDebt = openDebt;
        }
        else if (existingEmptyCycle == null)
        {
            db.TrainingCycles.Add(new TrainingCycle
            {
                Name = CycleName.Trim(),
                StartDate = CycleStartDate.Date,
                OpeningFloor = openFloor,
                OpeningGameyaDebt = openDebt,
                IsClosed = false,
                Notes = "الدورة الافتتاحية من معالج الإعداد"
            });
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return true;
    }

    public async Task SkipAndMarkCompletedAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        if (settings != null)
        {
            settings.IsOnboardingCompleted = true;
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
    }
}
