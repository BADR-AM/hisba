using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Controls;

namespace BuffetManager.App;

public partial class MainWindow : FluentWindow
{
    private readonly AppStateService _appState;
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly LocalSyncServerService _syncServer;
    private readonly OfflineScanQueueService _scanQueue;
    private string _currentTag = "dashboard";
    private int _navigationSeq;
    private bool _isSidebarCollapsed;
    private CancellationTokenSource? _toastCts;
    private readonly Action<MobileInboxItem> _inboxHandler;
    private readonly Action<InventoryAudit> _auditDraftHandler;
    private readonly Action _queueChangedHandler;

    public ICommand ShortcutNewInvoiceCommand { get; }
    public ICommand ShortcutSettlementCommand { get; }
    public ICommand ShortcutSaveCommand { get; }
    public ICommand ShortcutEscapeCommand { get; }

    public MainWindow(
        AppStateService appState,
        IDbContextFactory<BuffetDbContext> dbFactory,
        LocalSyncServerService syncServer,
        OfflineScanQueueService scanQueue)
    {
        _appState = appState;
        _dbFactory = dbFactory;
        _syncServer = syncServer;
        _scanQueue = scanQueue;

        ShortcutNewInvoiceCommand = new RelayCommand(ExecuteF2Shortcut, CanExecuteWindowShortcut);
        ShortcutSettlementCommand = new RelayCommand(ExecuteF3Shortcut, CanExecuteWindowShortcut);
        ShortcutSaveCommand = new AsyncRelayCommand(ExecuteCtrlSShortcutAsync, CanExecuteWindowShortcut);
        ShortcutEscapeCommand = new RelayCommand(ExecuteEscapeShortcut);

        InitializeComponent();

        _appState.StateChanged += UpdateSidebarInfo;
        _appState.NavigateRequested += NavigateToTag;
        _appState.ToastRequested += ShowToastBanner;
        _syncServer.StatusChanged += UpdateFooterStatus;

        _inboxHandler = _ => Dispatcher.BeginInvoke(async () => await HandleSyncRefreshAsync("mobile-inbox", refreshFooter: true));
        _auditDraftHandler = _ => Dispatcher.BeginInvoke(async () => await HandleSyncRefreshAsync("audit-draft", refreshFooter: false));
        _queueChangedHandler = () => Dispatcher.BeginInvoke(async () => await HandleSyncRefreshAsync("scan-queue", refreshFooter: false));

        _syncServer.InboxItemReceived += _inboxHandler;
        _syncServer.AuditDraftReceived += _auditDraftHandler;
        _scanQueue.QueueChanged += _queueChangedHandler;

        Closed += MainWindow_Closed;

        Loaded += async (_, _) =>
        {
            UpdateSidebarInfo();
            UpdateFooterStatus();
            await NavigateAsync("dashboard");
        };
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _appState.StateChanged -= UpdateSidebarInfo;
        _appState.NavigateRequested -= NavigateToTag;
        _appState.ToastRequested -= ShowToastBanner;
        _syncServer.StatusChanged -= UpdateFooterStatus;
        _syncServer.InboxItemReceived -= _inboxHandler;
        _syncServer.AuditDraftReceived -= _auditDraftHandler;
        _scanQueue.QueueChanged -= _queueChangedHandler;
        try { _toastCts?.Cancel(); } catch { }
        try { _toastCts?.Dispose(); } catch { }
        _toastCts = null;
    }

    private async Task HandleSyncRefreshAsync(string reason, bool refreshFooter)
    {
        try
        {
            await _appState.RefreshStateAsync();
            if (refreshFooter)
                UpdateFooterStatus();
            _appState.NotifyDataActivity(reason);
            if (!_appState.IsModalDialogOpen && PageHost.Content is IAsyncLoadable loadable)
                await loadable.LoadAsync();
            else if (_appState.IsModalDialogOpen)
            {
                var msg = reason switch
                {
                    "mobile-inbox" => "وصل إرسال جديد من الجوال إلى صندوق الوارد.",
                    "audit-draft" => "وصلت مسودة جرد جديدة من الجوال للمراجعة.",
                    _ => "تحديث جديد في طابور المسح الذكي."
                };
                _appState.ShowToast(msg);
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning($"MainWindow.SyncRefresh({reason})", ex.Message);
        }
    }

    private bool CanExecuteWindowShortcut()
    {
        if (_appState.IsModalDialogOpen) return false;
        if (!IsActive) return false;
        return !Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsVisible);
    }

    private void ExecuteF2Shortcut()
    {
        if (!CanExecuteWindowShortcut()) return;
        _appState.RequestNavigate("invoices", "NewInvoice");
    }

    private void ExecuteF3Shortcut()
    {
        if (!CanExecuteWindowShortcut()) return;
        _appState.RequestNavigate("settlement", "FocusInput");
    }

    private async Task ExecuteCtrlSShortcutAsync()
    {
        if (!CanExecuteWindowShortcut()) return;
        if (PageHost.Content is IKeyboardShortcutHandler handler)
            await handler.ExecuteSaveShortcutAsync();
    }

    private void ExecuteEscapeShortcut()
    {
        if (_appState.IsModalDialogOpen) return;
        if (PageHost.Content is IKeyboardShortcutHandler handler)
            handler.ExecuteCancelOrEscape();
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!CanExecuteWindowShortcut()) return;

        switch (e.Key)
        {
            case Key.F1: NavigateToTag("dashboard"); e.Handled = true; break;
            case Key.F4: NavigateToTag("returns"); e.Handled = true; break;
            case Key.F5: NavigateToTag("catalog"); e.Handled = true; break;
            case Key.F6: NavigateToTag("reports"); e.Handled = true; break;
            case Key.F12: NavigateToTag("settings"); e.Handled = true; break;
        }
    }

    private void UpdateSidebarInfo()
    {
        Dispatcher.BeginInvoke(() =>
        {
            var serverStateLabel = _syncServer.IsRunning ? "خادم محلي نشط" : "خادم محلي متوقف";
            Title = $"حِسبة - إدارة الحسابات والتربيح {AppStateService.AppVersion} • {serverStateLabel}";
            AppTitleBar.Title = Title;
            SidebarBuffetTitle.Text = _appState.BuffetTitle;
            SidebarCycleName.Text = $"{_appState.ActiveCycleName} • {(_syncServer.IsRunning ? "متصل" : "غير متصل")}";
            StatusDot.Fill = new SolidColorBrush(_syncServer.IsRunning
                ? Color.FromRgb(0x10, 0xB9, 0x81)
                : Color.FromRgb(0xEF, 0x44, 0x44));
            SidebarCycleName.Foreground = _syncServer.IsRunning
                ? (TryFindResource("AccentEmeraldBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)))
                : (TryFindResource("SecondaryTextBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)));
            SidebarFloorText.Text = $"\u200E{_appState.LiveFloorBalance:N2} ج.م";
            SidebarDebtText.Text = $"\u200E{_appState.LiveGameyaDebt:N2} ج.م";
            ThemeButtonText.Text = _appState.IsDarkTheme ? "تبديل للوضع النهاري" : "تبديل للوضع الليلي";

            if (_appState.PendingInvoicesBadgeCount > 0)
            {
                InvoicesBadgeText.Text = _appState.PendingInvoicesBadgeCount.ToString();
                InvoicesBadgeBorder.Visibility = Visibility.Visible;
            }
            else
            {
                InvoicesBadgeBorder.Visibility = Visibility.Collapsed;
            }

            if (_appState.PendingDraftAuditsBadgeCount > 0)
            {
                SettingsBadgeText.Text = _appState.PendingDraftAuditsBadgeCount.ToString();
                SettingsBadgeBorder.Visibility = Visibility.Visible;
            }
            else
            {
                SettingsBadgeBorder.Visibility = Visibility.Collapsed;
            }

            UpdateFooterStatus();
        });
    }

    private void ShowToastBanner(string message, bool isError)
    {
        _ = Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                var oldCts = _toastCts;
                _toastCts = new CancellationTokenSource();
                if (oldCts != null)
                {
                    try { oldCts.Cancel(); } catch { }
                    try { oldCts.Dispose(); } catch { }
                }
                var ct = _toastCts.Token;

                ToastText.Text = message;
                ToastBanner.Background = new SolidColorBrush(isError
                    ? Color.FromRgb(0x7F, 0x1D, 0x1D)
                    : Color.FromRgb(0x06, 0x5F, 0x46));
                ToastBanner.BorderBrush = new SolidColorBrush(isError
                    ? Color.FromRgb(0xEF, 0x44, 0x44)
                    : Color.FromRgb(0x10, 0xB9, 0x81));
                ToastIcon.Symbol = isError ? SymbolRegular.ErrorCircle24 : SymbolRegular.CheckmarkCircle24;
                ToastIcon.Foreground = new SolidColorBrush(isError
                    ? Color.FromRgb(0xFC, 0xA5, 0xA5)
                    : Color.FromRgb(0x34, 0xD3, 0x99));

                ToastBanner.Opacity = 0;
                ToastBanner.Visibility = Visibility.Visible;
                ToastBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));

                await Task.Delay(3500, ct);
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
                fadeOut.Completed += (_, _) =>
                {
                    if (!ct.IsCancellationRequested)
                        ToastBanner.Visibility = Visibility.Collapsed;
                };
                ToastBanner.BeginAnimation(OpacityProperty, fadeOut);
            }
            catch (TaskCanceledException)
            {
                // Replaced by newer toast
            }
            catch (Exception ex)
            {
                AppLogger.LogWarning("MainWindow.Toast", ex.Message);
            }
        });
    }

    private void UpdateFooterStatus()
    {
        Dispatcher.BeginInvoke(() =>
        {
            var dbPath = BackupService.GetDatabasePath();
            var sizeKb = File.Exists(dbPath) ? new FileInfo(dbPath).Length / 1024.0 : 0;
            FooterDbText.Text = sizeKb >= 1024
                ? $"قاعدة البيانات: SQLite نشطة ({sizeKb / 1024.0:N1} MB)"
                : $"قاعدة البيانات: SQLite نشطة ({sizeKb:N0} KB)";

            FooterServerText.Text = _syncServer.IsRunning
                ? $"الخادم المحلي: Active • {_syncServer.LocalIpAddress}:{_syncServer.BoundPort}"
                : "الخادم المحلي: متوقف";
            FooterServerText.Foreground = new SolidColorBrush(_syncServer.IsRunning
                ? Color.FromRgb(0x34, 0xD3, 0x99)
                : Color.FromRgb(0x94, 0xA3, 0xB8));
            FooterDevicesText.Text = $"الأجهزة المتصلة: {_syncServer.ConnectedClientsCount}";
            FooterVersionText.Text = $"نظام حِسبة \u200E{AppStateService.AppVersion}\u200E • Windows x64";
        });
    }

    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _ = NavigateAsync(tag);
        }
    }

    private void NavigateToTag(string tag)
    {
        var normalized = tag.Trim().ToLowerInvariant() switch
        {
            "daily" or "dailysettlement" => "settlement",
            "returnsandpayments" => "returns",
            "cyclesandsettings" => "settings",
            _ => tag.Trim().ToLowerInvariant()
        };

        switch (normalized)
        {
            case "dashboard": NavDashboard.IsChecked = true; break;
            case "invoices": NavInvoices.IsChecked = true; break;
            case "settlement": NavSettlement.IsChecked = true; break;
            case "returns": NavReturns.IsChecked = true; break;
            case "catalog": NavCatalog.IsChecked = true; break;
            case "reports": NavReports.IsChecked = true; break;
            case "settings": NavSettings.IsChecked = true; break;
        }
        _ = NavigateAsync(normalized);
    }

    private async Task NavigateAsync(string tag)
    {
        int seq = ++_navigationSeq;
        _currentTag = tag;
        UserControl view = tag switch
        {
            "invoices" => App.Services.GetRequiredService<InvoicesView>(),
            "settlement" => App.Services.GetRequiredService<DailySettlementView>(),
            "returns" => App.Services.GetRequiredService<ReturnsAndPaymentsView>(),
            "catalog" => App.Services.GetRequiredService<CatalogView>(),
            "reports" => App.Services.GetRequiredService<ReportsView>(),
            "settings" => App.Services.GetRequiredService<CyclesAndSettingsView>(),
            _ => App.Services.GetRequiredService<DashboardView>()
        };

        PageHost.Opacity = 0;
        PageHost.Content = view;
        AnimatePageEntrance();

        if (view is IAsyncLoadable loadable)
        {
            try
            {
                await loadable.LoadAsync();
            }
            catch (Exception ex)
            {
                AppLogger.LogError("MainWindow.Navigate", $"Failed loading view '{tag}'", ex);
                _appState.ShowToast($"تعذر تحميل بيانات الشاشة: {ex.Message}", isError: true);
                return;
            }
        }

        if (seq != _navigationSeq) return;

        var navParam = _appState.ConsumeNavigationParameter();
        if (view is IKeyboardShortcutHandler handler)
        {
            handler.FocusPrimaryInput(navParam);
        }
    }

    private void AnimatePageEntrance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = ease
        };
        var slide = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = ease
        };

        PageHost.BeginAnimation(OpacityProperty, fade);
        PageSlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    private void ToggleSidebarButton_Click(object sender, RoutedEventArgs e)
    {
        _isSidebarCollapsed = !_isSidebarCollapsed;
        SidebarColumn.Width = _isSidebarCollapsed ? new GridLength(0) : new GridLength(260);
        SidebarPanel.Visibility = _isSidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ExpandSidebarButton.Visibility = _isSidebarCollapsed ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _appState.ToggleThemeAsync();
            if (PageHost.Content is CyclesAndSettingsView { DataContext: CyclesAndSettingsViewModel settingsVm })
                settingsVm.IsDarkTheme = _appState.IsDarkTheme;
        }
        catch (Exception ex)
        {
            AppLogger.LogError("MainWindow.ThemeToggle", "Failed toggling theme", ex);
            _appState.ShowToast($"تعذر تبديل المظهر: {ex.Message}", isError: true);
        }
    }

    private async void QuickBackupButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            var path = BackupService.CreateBackup(
                BackupService.GetDatabasePath(),
                settings?.BackupFolderPath,
                settings?.SecondaryBackupFolderPath,
                settings?.BackupRetentionCount ?? 14);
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
                _appState.ActiveCycleId > 0 ? _appState.ActiveCycleId : null,
                $"نسخ احتياطي سريع: {Path.GetFileName(path)}");

            _appState.ShowToast($"تم حفظ النسخة الاحتياطية بنجاح: {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"فشل النسخ الاحتياطي: {ex.Message}", isError: true);
        }
    }
}

public interface IAsyncLoadable
{
    Task LoadAsync();
}
