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

        var res = Application.Current.Resources;
        if (isDark)
        {
            res["PageBgBrush"] = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            res["SidebarBgBrush"] = new SolidColorBrush(Color.FromRgb(0x0E, 0x15, 0x24));
            res["CardBgBrush"] = new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27));
            res["CardAltBgBrush"] = new SolidColorBrush(Color.FromRgb(0x17, 0x20, 0x33));
            res["CardHoverBrush"] = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            res["CardBorderBrush"] = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            res["PrimaryTextBrush"] = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["SecondaryTextBrush"] = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
            res["InputBgBrush"] = new SolidColorBrush(Color.FromRgb(0x0B, 0x11, 0x20));
            res["SidebarFloorBrush"] = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
            res["ErrorTextBrush"] = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            res["AccentBlueBrush"] = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            res["AccentAmberBrush"] = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            res["AccentCyanBrush"] = new SolidColorBrush(Color.FromRgb(0x06, 0xB6, 0xD4));
            res["AccentEmeraldBrush"] = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            res["AccentGreenBrush"] = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
            res["AccentRedBrush"] = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            res["BlueKpiBgBrush"] = new LinearGradientBrush(Color.FromArgb(0x38, 0x25, 0x63, 0xEB), Color.FromArgb(0x14, 0x1E, 0x3A, 0x8A), new Point(0, 0), new Point(1, 1));
            res["AmberKpiBgBrush"] = new LinearGradientBrush(Color.FromArgb(0x38, 0xF5, 0x9E, 0x0B), Color.FromArgb(0x14, 0x78, 0x35, 0x0F), new Point(0, 0), new Point(1, 1));
            res["CyanKpiBgBrush"] = new LinearGradientBrush(Color.FromArgb(0x38, 0x06, 0xB6, 0xD4), Color.FromArgb(0x14, 0x16, 0x4E, 0x63), new Point(0, 0), new Point(1, 1));
            res["GreenKpiBgBrush"] = new LinearGradientBrush(Color.FromArgb(0x42, 0x10, 0xB9, 0x81), Color.FromArgb(0x18, 0x06, 0x5F, 0x46), new Point(0, 0), new Point(1, 1));
            res["ShortcutBadgeBgBrush"] = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            res["ShortcutBadgeTextBrush"] = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
        }
        else
        {
            res["PageBgBrush"] = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
            res["SidebarBgBrush"] = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["CardBgBrush"] = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["CardAltBgBrush"] = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
            res["CardHoverBrush"] = new SolidColorBrush(Color.FromRgb(0xEC, 0xFD, 0xF5));
            res["CardBorderBrush"] = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            res["PrimaryTextBrush"] = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            res["SecondaryTextBrush"] = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69));
            res["InputBgBrush"] = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["SidebarFloorBrush"] = new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69));
            res["ErrorTextBrush"] = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
            res["AccentBlueBrush"] = new SolidColorBrush(Color.FromRgb(0x02, 0x84, 0xC7));
            res["AccentAmberBrush"] = new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09));
            res["AccentCyanBrush"] = new SolidColorBrush(Color.FromRgb(0x0E, 0x74, 0x90));
            res["AccentEmeraldBrush"] = new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69));
            res["AccentGreenBrush"] = new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57));
            res["AccentRedBrush"] = new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C));
            res["BlueKpiBgBrush"] = new LinearGradientBrush(Color.FromRgb(0xEF, 0xF6, 0xFF), Color.FromRgb(0xFF, 0xFF, 0xFF), new Point(0, 0), new Point(1, 1));
            res["AmberKpiBgBrush"] = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFB, 0xEB), Color.FromRgb(0xFF, 0xFF, 0xFF), new Point(0, 0), new Point(1, 1));
            res["CyanKpiBgBrush"] = new LinearGradientBrush(Color.FromRgb(0xEC, 0xFE, 0xFF), Color.FromRgb(0xFF, 0xFF, 0xFF), new Point(0, 0), new Point(1, 1));
            res["GreenKpiBgBrush"] = new LinearGradientBrush(Color.FromRgb(0xEC, 0xFD, 0xF5), Color.FromRgb(0xFF, 0xFF, 0xFF), new Point(0, 0), new Point(1, 1));
            res["ShortcutBadgeBgBrush"] = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            res["ShortcutBadgeTextBrush"] = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
        }
    }
}
