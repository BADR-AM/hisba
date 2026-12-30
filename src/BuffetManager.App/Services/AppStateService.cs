using System.Reflection;
using System.Windows;
using System.Windows.Media;
using BuffetManager.App.Helpers;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;
using Wpf.Ui.Appearance;

namespace BuffetManager.App.Services;

public sealed record BuffetStateChangedMessage(string Reason = "refresh");

public class AppStateService
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;

    public AppStateService(IDbContextFactory<BuffetDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
        LoadUiPreferences();
    }

    public static string AppVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"v{v.Major}.{v.Minor}.{v.Build}" : "v4.4.1";
        }
    }

    public int ActiveCycleId { get; private set; }
    public string ActiveCycleName { get; private set; } = string.Empty;
    public string BuffetTitle { get; private set; } = "حِسبة — بوفيه مركز تدريب المجندين";
    public bool IsDarkTheme { get; private set; } = true;
    public decimal LiveFloorBalance { get; private set; }
    public decimal LiveGameyaDebt { get; private set; }
    public int PendingInvoicesBadgeCount { get; private set; }
    public int PendingDraftAuditsBadgeCount { get; private set; }
    public BuffetManager.Core.OfflineAi.VoiceCommandDraft? PendingVoiceDraft { get; set; }
    public bool ReducedMotion { get; private set; }

    public void SetReducedMotion(bool reduced, bool persist = true)
    {
        ReducedMotion = reduced;
        MotionBehaviors.SetReducedMotion(reduced);
        if (!persist) return;
        try
        {
            var prefsPath = GetUiPrefsPath();
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(prefsPath)!);
            var json = System.Text.Json.JsonSerializer.Serialize(new { ReducedMotion = reduced });
            System.IO.File.WriteAllText(prefsPath, json);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("AppStateService.SetReducedMotion", ex.Message);
        }
    }

    private void LoadUiPreferences()
    {
        try
        {
            var prefsPath = GetUiPrefsPath();
            if (!System.IO.File.Exists(prefsPath)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(prefsPath));
            if (doc.RootElement.TryGetProperty("ReducedMotion", out var prop) && prop.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
            {
                ReducedMotion = prop.GetBoolean();
                MotionBehaviors.SetReducedMotion(ReducedMotion);
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("AppStateService.LoadUiPreferences", ex.Message);
        }
    }

    private static string GetUiPrefsPath() =>
        System.IO.Path.Combine(BackupService.GetDefaultDataDirectory(), "ui-prefs.json");

    public event Action? StateChanged;
    public event Action<string>? NavigateRequested;
    public event Action<string, bool>? ToastRequested;
    public static event Action<bool>? ThemeApplied;

    public string? PendingNavigationParameter { get; private set; }
    public bool IsModalDialogOpen { get; set; }

    public void ShowToast(string message, bool isError = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        ToastRequested?.Invoke(message, isError);
    }

    public async Task RefreshStateAsync()
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cycle = await acct.GetOrCreateActiveCycleAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();

        ActiveCycleId = cycle.Id;
        ActiveCycleName = cycle.Name;
        BuffetTitle = settings?.BuffetTitle ?? "حِسبة — بوفيه مركز تدريب المجندين";
        IsDarkTheme = settings?.IsDarkTheme ?? true;
        LiveFloorBalance = await acct.ComputeFloorBalanceAsync(cycle.Id);
        LiveGameyaDebt = await acct.ComputeGameyaDebtAtCycleEndAsync(cycle.Id);

        var actionableJobsQuery = db.PendingScanJobs.Where(j =>
            j.Status == PendingScanStatus.Queued ||
            j.Status == PendingScanStatus.Processing ||
            j.Status == PendingScanStatus.Failed ||
            j.Status == PendingScanStatus.NeedsReview);
        var scanCount = await actionableJobsQuery.CountAsync();
        var inboxCount = await db.MobileInboxItems.CountAsync(m =>
            !m.IsProcessed && !actionableJobsQuery.Any(j => j.MobileInboxItemId == m.Id));
        PendingInvoicesBadgeCount = inboxCount + scanCount;
        PendingDraftAuditsBadgeCount = await db.InventoryAudits.CountAsync(a => a.IsDraft && a.CycleId == cycle.Id);

        StateChanged?.Invoke();
        WeakReferenceMessenger.Default.Send(new BuffetStateChangedMessage("state"));
    }

    public void RequestNavigate(string pageTag, string? navigationParameter = null)
    {
        PendingNavigationParameter = navigationParameter;
        NavigateRequested?.Invoke(pageTag);
    }

    public string? ConsumeNavigationParameter()
    {
        var p = PendingNavigationParameter;
        PendingNavigationParameter = null;
        return p;
    }

    public void NotifyDataActivity(string reason = "activity")
    {
        WeakReferenceMessenger.Default.Send(new BuffetStateChangedMessage(reason));
    }

    public async Task ToggleThemeAsync()
    {
        IsDarkTheme = !IsDarkTheme;
        ApplyTheme(IsDarkTheme);

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        if (settings != null)
        {
            settings.IsDarkTheme = IsDarkTheme;
            await db.SaveChangesAsync();
        }
        StateChanged?.Invoke();
    }

    public static void ApplyTheme(bool isDark)
    {
        var wpfUiTheme = isDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        var accentColor = isDark
            ? Color.FromRgb(0x10, 0xB9, 0x81)
            : Color.FromRgb(0x05, 0x96, 0x69);

        ApplicationThemeManager.Apply(wpfUiTheme);
        ApplicationAccentColorManager.Apply(accentColor, wpfUiTheme, false);

        if (Application.Current is null)
            return;

        var targetColorDictUri = new Uri(
            isDark ? "Styles/Colors.Dark.xaml" : "Styles/Colors.Light.xaml",
            UriKind.Relative);

        var merged = Application.Current.Resources.MergedDictionaries;
        var existingIndex = -1;
        for (int i = 0; i < merged.Count; i++)
        {
            var src = merged[i].Source?.OriginalString ?? string.Empty;
            if (src.Contains("Colors.Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                src.Contains("Colors.Light.xaml", StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        var colorDictionary = new ResourceDictionary { Source = targetColorDictUri };
        if (existingIndex >= 0)
            merged[existingIndex] = colorDictionary;
        else
            merged.Add(colorDictionary);

        ThemeApplied?.Invoke(isDark);
    }
}
