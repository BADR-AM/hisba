using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using BuffetManager.App.Services;
using BuffetManager.App.Views;
using BuffetManager.Core.Data;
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
        _syncServer.StatusChanged += UpdateFooterStatus;
        _syncServer.InboxItemReceived += _ => Dispatcher.Invoke(async () =>
        {
            UpdateFooterStatus();
            _appState.NotifyDataActivity("mobile-inbox");
            if (PageHost.Content is IAsyncLoadable loadable)
                await loadable.LoadAsync();
        });
        _syncServer.AuditDraftReceived += _ => Dispatcher.Invoke(() => _appState.NotifyDataActivity("audit-draft"));
        _scanQueue.QueueChanged += () => Dispatcher.Invoke(async () =>
        {
            _appState.NotifyDataActivity("scan-queue");
            if (PageHost.Content is IAsyncLoadable loadable)
                await loadable.LoadAsync();
        });

        Loaded += async (_, _) =>
        {
            UpdateSidebarInfo();
            UpdateFooterStatus();
            await NavigateAsync("dashboard");
        };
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
            case Key.F2: ExecuteF2Shortcut(); e.Handled = true; break;
            case Key.F3: ExecuteF3Shortcut(); e.Handled = true; break;
            case Key.F4: NavigateToTag("returns"); e.Handled = true; break;
            case Key.F5: NavigateToTag("catalog"); e.Handled = true; break;
            case Key.F6: NavigateToTag("reports"); e.Handled = true; break;
            case Key.F12: NavigateToTag("settings"); e.Handled = true; break;
        }
    }

    private void UpdateSidebarInfo()
    {
        Dispatcher.Invoke(() =>
        {
            AppTitleBar.Title = $"حِسبة - إدارة الحسابات والتربيح {AppStateService.AppVersion} • خادم محلي";
            SidebarBuffetTitle.Text = _appState.BuffetTitle;
            SidebarCycleName.Text = $"{_appState.ActiveCycleName} • متصل";
            SidebarFloorText.Text = $"\u200E{_appState.LiveFloorBalance:N2} ج.م";
            SidebarDebtText.Text = $"\u200E{_appState.LiveGameyaDebt:N2} ج.م";
            ThemeButtonText.Text = _appState.IsDarkTheme ? "تبديل للوضع النهاري" : "تبديل للوضع الليلي";
            UpdateFooterStatus();
        });
    }

    private void UpdateFooterStatus()
    {
        Dispatcher.Invoke(() =>
        {
            var dbPath = BackupService.GetDatabasePath();
            var sizeKb = File.Exists(dbPath) ? new FileInfo(dbPath).Length / 1024.0 : 0;
            FooterDbText.Text = sizeKb >= 1024
                ? $"قاعدة البيانات: SQLite نشطة ({sizeKb / 1024.0:N1} MB)"
                : $"قاعدة البيانات: SQLite نشطة ({sizeKb:N0} KB)";

            FooterServerText.Text = _syncServer.IsRunning
                ? $"الخادم المحلي: Active • {_syncServer.LocalIpAddress}:{_syncServer.BoundPort}"
                : "الخادم المحلي: متوقف";
            FooterDevicesText.Text = $"الأجهزة المتصلة: {_syncServer.ConnectedClientsCount}";
            FooterVersionText.Text = $"نظام حِسبة {AppStateService.AppVersion} • Windows x64";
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
            await loadable.LoadAsync();
        }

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

    private async void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        await _appState.ToggleThemeAsync();
        await NavigateAsync(_currentTag);
    }

    private async void QuickBackupButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            var path = BackupService.CreateBackup(BackupService.GetDatabasePath(), settings?.BackupFolderPath);
            if (settings != null)
            {
                settings.LastBackupAt = DateTime.Now;
                await db.SaveChangesAsync();
            }
            System.Windows.MessageBox.Show(
                $"تم حفظ نسخة احتياطية بنجاح في:\n{path}",
                "نسخ احتياطي سريع",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information,
                System.Windows.MessageBoxResult.OK,
                System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"حدث خطأ أثناء النسخ الاحتياطي:\n{ex.Message}",
                "خطأ",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }
}

public interface IAsyncLoadable
{
    Task LoadAsync();
}
