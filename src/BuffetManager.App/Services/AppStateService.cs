using System.Reflection;
using System.Windows;
using System.Windows.Media;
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
    }

    public static string AppVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? $"v{v.Major}.{v.Minor}.{v.Build}" : "v3.2.0";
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

    public event Action? StateChanged;
    public event Action<string>? NavigateRequested;
    public event Action<string, bool>? ToastRequested;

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

        var inboxCount = await db.MobileInboxItems.CountAsync(m => !m.IsProcessed);
        var scanCount = await db.PendingScanJobs.CountAsync(j =>
            j.Status == PendingScanStatus.Queued ||
            j.Status == PendingScanStatus.Failed ||
            j.Status == PendingScanStatus.NeedsReview);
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
        ApplicationThemeManager.Apply(isDark ? ApplicationTheme.Dark : ApplicationTheme.Light);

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
    }
}
