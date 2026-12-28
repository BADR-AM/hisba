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
    private bool _hasInitialNavigation;
    private IServiceScope? _currentViewScope;
    private int _navigationSeq;
    private bool _isSidebarCollapsed;
    private bool? _manualCompactOverride;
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
        SizeChanged += MainWindow_SizeChanged;

        Loaded += async (_, _) =>
        {
            ApplyResponsiveSidebarState();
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
        SizeChanged -= MainWindow_SizeChanged;
        try { _toastCts?.Cancel(); } catch { }
        try { _toastCts?.Dispose(); } catch { }
        _toastCts = null;
        try { _currentViewScope?.Dispose(); } catch { }
        _currentViewScope = null;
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

        if (PageHost.Content is DashboardView { DataContext: DashboardViewModel { IsSyncPopoverOpen: true } dashVm })
        {
            dashVm.IsSyncPopoverOpen = false;
            return;
        }

        if (TryCloseOpenDropDownFromFocus())
            return;

        if (PageHost.Content is IKeyboardShortcutHandler handler)
            handler.ExecuteCancelOrEscape();
    }

    private static bool TryCloseOpenDropDownFromFocus()
    {
        var cur = Keyboard.FocusedElement as DependencyObject;
        while (cur != null)
        {
            if (cur is System.Windows.Controls.ComboBox { IsDropDownOpen: true } cb)
            {
                cb.IsDropDownOpen = false;
                return true;
            }
            if (cur is System.Windows.Controls.DatePicker { IsDropDownOpen: true } dp)
            {
                dp.IsDropDownOpen = false;
                return true;
            }
            if (cur is System.Windows.Controls.Primitives.Popup { IsOpen: true } popup)
            {
                popup.IsOpen = false;
                return true;
            }
            cur = System.Windows.Media.VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!CanExecuteWindowShortcut()) return;

        if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            OpenCommandPalette();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.M && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            OpenVoiceDraftDialog();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.I && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            OpenAskHisbaDialog();
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.F1: NavigateToTag("dashboard"); e.Handled = true; break;
            case Key.F4: NavigateToTag("returns"); e.Handled = true; break;
            case Key.F5: NavigateToTag("catalog"); e.Handled = true; break;
            case Key.F6: NavigateToTag("reports"); e.Handled = true; break;
            case Key.F7: NavigateToTag("cycles"); e.Handled = true; break;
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
            StatusDot.Fill = _syncServer.IsRunning
                ? (TryFindResource("AccentEmeraldBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)))
                : (TryFindResource("AccentRedBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
            SidebarCycleName.Foreground = _syncServer.IsRunning
                ? (TryFindResource("AccentEmeraldBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)))
                : (TryFindResource("SecondaryTextBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)));
            SidebarFloorText.Text = $"\u2066{_appState.LiveFloorBalance:N2}\u2069 ج.م";
            SidebarDebtText.Text = $"\u2066{_appState.LiveGameyaDebt:N2}\u2069 ج.م";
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
            FooterVersionText.Text = $"نظام حِسبة \u2066{AppStateService.AppVersion}\u2069 • Windows x64";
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
            "cyclesandsettings" => "cycles",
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
            case "cycles": NavCycles.IsChecked = true; break;
            case "settings": NavSettings.IsChecked = true; break;
        }
        _ = NavigateAsync(normalized);
    }

    private async Task NavigateAsync(string tag)
    {
        if (_hasInitialNavigation &&
            string.Equals(tag, _currentTag, StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(_appState.PendingNavigationParameter))
        {
            return;
        }

        if (PageHost.Content is DashboardView { DataContext: DashboardViewModel oldDashVm })
            oldDashVm.IsSyncPopoverOpen = false;

        int seq = ++_navigationSeq;
        _currentTag = tag;
        _hasInitialNavigation = true;

        var newScope = App.Services.CreateScope();
        UserControl view;
        try
        {
            var sp = newScope.ServiceProvider;
            view = tag switch
            {
                "invoices" => sp.GetRequiredService<InvoicesView>(),
                "settlement" => sp.GetRequiredService<DailySettlementView>(),
                "returns" => sp.GetRequiredService<ReturnsAndPaymentsView>(),
                "catalog" => sp.GetRequiredService<CatalogView>(),
                "reports" => sp.GetRequiredService<ReportsView>(),
                "cycles" => sp.GetRequiredService<CyclesView>(),
                "settings" => sp.GetRequiredService<SettingsView>(),
                _ => sp.GetRequiredService<DashboardView>()
            };
        }
        catch
        {
            newScope.Dispose();
            throw;
        }

        var prevScope = _currentViewScope;
        _currentViewScope = newScope;

        PageHost.Content = view;
        prevScope?.Dispose();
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
        PageSlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
        PageSlideTransform.Y = 0;
        Helpers.MotionBehaviors.ApplyPageTransition(PageHost);
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.PreviousSize.Width - e.NewSize.Width) > 1.0)
            ApplyResponsiveSidebarState();
    }

    private void ApplyResponsiveSidebarState()
    {
        bool shouldCollapse = _manualCompactOverride ?? (ActualWidth > 0 && ActualWidth < 1366);
        SetSidebarCompactState(shouldCollapse);
    }

    private void SetSidebarCompactState(bool isCompact)
    {
        _isSidebarCollapsed = isCompact;
        SidebarColumn.Width = isCompact ? new GridLength(68) : new GridLength(260);
        SidebarPanel.Padding = isCompact ? new Thickness(8, 12, 8, 12) : new Thickness(14, 16, 14, 16);

        var textVis = isCompact ? Visibility.Collapsed : Visibility.Visible;
        SidebarBrandText.Visibility = textVis;
        SidebarLogo.Visibility = Visibility.Visible;
        SidebarLogo.IconSize = isCompact ? 32 : 40;
        SidebarLogo.Margin = isCompact ? new Thickness(0, 8, 0, 0) : new Thickness(0, 0, 8, 0);
        Grid.SetRow(SidebarLogo, isCompact ? 1 : 0);
        Grid.SetColumn(SidebarLogo, 0);
        Grid.SetColumnSpan(SidebarLogo, isCompact ? 3 : 1);
        Grid.SetColumn(CollapseSidebarButton, isCompact ? 0 : 2);
        Grid.SetColumnSpan(CollapseSidebarButton, isCompact ? 3 : 1);
        SidebarContextCard.Visibility = textVis;
        NavSection1.Visibility = textVis;
        NavSection2.Visibility = textVis;
        NavSection3.Visibility = textVis;

        NavLabelDashboard.Visibility = textVis;
        NavShortcutDashboard.Visibility = textVis;
        NavLabelInvoices.Visibility = textVis;
        NavShortcutInvoices.Visibility = textVis;
        NavLabelSettlement.Visibility = textVis;
        NavShortcutSettlement.Visibility = textVis;
        NavLabelReturns.Visibility = textVis;
        NavShortcutReturns.Visibility = textVis;
        NavLabelCatalog.Visibility = textVis;
        NavShortcutCatalog.Visibility = textVis;
        NavLabelReports.Visibility = textVis;
        NavShortcutReports.Visibility = textVis;
        NavLabelCycles.Visibility = textVis;
        NavShortcutCycles.Visibility = textVis;
        NavLabelSettings.Visibility = textVis;
        NavShortcutSettings.Visibility = textVis;

        AskHisbaLabel.Visibility = textVis;
        VoiceDraftLabel.Visibility = textVis;
        CommandPaletteLabel.Visibility = textVis;
        QuickBackupText.Visibility = textVis;
        ThemeButtonText.Visibility = textVis;

        AiButtonsColGap.Width = isCompact ? new GridLength(0) : new GridLength(6);
        AiButtonsSecondCol.Width = isCompact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        AiButtonsRowGap.Height = isCompact ? new GridLength(6) : new GridLength(0);
        Grid.SetRow(VoiceDraftButton, isCompact ? 2 : 0);
        Grid.SetColumn(VoiceDraftButton, isCompact ? 0 : 2);

        var compactBtnPadding = isCompact ? new Thickness(0) : new Thickness(10, 5, 10, 5);
        AskHisbaButton.Padding = compactBtnPadding;
        VoiceDraftButton.Padding = compactBtnPadding;
        CommandPaletteButton.Padding = compactBtnPadding;
        QuickBackupButton.Padding = compactBtnPadding;
        ThemeToggleButton.Padding = compactBtnPadding;

        var iconMargin = isCompact ? new Thickness(0) : new Thickness(0, 0, 10, 0);
        var footerMargin = isCompact ? new Thickness(0) : new Thickness(0, 0, 8, 0);
        NavIconDashboard.Margin = iconMargin;
        NavIconInvoices.Margin = iconMargin;
        NavIconSettlement.Margin = iconMargin;
        NavIconReturns.Margin = iconMargin;
        NavIconCatalog.Margin = iconMargin;
        NavIconReports.Margin = iconMargin;
        NavIconCycles.Margin = iconMargin;
        NavIconSettings.Margin = iconMargin;
        AskHisbaIcon.Margin = isCompact ? new Thickness(0) : new Thickness(0, 0, 6, 0);
        VoiceDraftIcon.Margin = isCompact ? new Thickness(0) : new Thickness(0, 0, 6, 0);
        CommandPaletteIcon.Margin = footerMargin;
        QuickBackupIcon.Margin = footerMargin;
        ThemeToggleIcon.Margin = footerMargin;

        var navPadding = isCompact ? new Thickness(2, 0, 2, 0) : new Thickness(12, 0, 12, 0);
        var navAlign = isCompact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        foreach (var rb in new[] { NavDashboard, NavInvoices, NavSettlement, NavReturns, NavCatalog, NavReports, NavCycles, NavSettings })
        {
            rb.Padding = navPadding;
            rb.HorizontalContentAlignment = navAlign;
        }

        if (isCompact)
        {
            InvoicesBadgeText.Visibility = Visibility.Collapsed;
            InvoicesBadgeBorder.Width = 7;
            InvoicesBadgeBorder.Height = 7;
            InvoicesBadgeBorder.Padding = new Thickness(0);
            InvoicesBadgeBorder.Margin = new Thickness(-4, 0, 0, 12);
            SettingsBadgeText.Visibility = Visibility.Collapsed;
            SettingsBadgeBorder.Width = 7;
            SettingsBadgeBorder.Height = 7;
            SettingsBadgeBorder.Padding = new Thickness(0);
            SettingsBadgeBorder.Margin = new Thickness(-4, 0, 0, 12);
        }
        else
        {
            InvoicesBadgeText.Visibility = Visibility.Visible;
            InvoicesBadgeBorder.Width = double.NaN;
            InvoicesBadgeBorder.Height = double.NaN;
            InvoicesBadgeBorder.Padding = new Thickness(5, 1, 5, 1);
            InvoicesBadgeBorder.Margin = new Thickness(0, 0, 6, 0);
            SettingsBadgeText.Visibility = Visibility.Visible;
            SettingsBadgeBorder.Width = double.NaN;
            SettingsBadgeBorder.Height = double.NaN;
            SettingsBadgeBorder.Padding = new Thickness(5, 1, 5, 1);
            SettingsBadgeBorder.Margin = new Thickness(0, 0, 6, 0);
        }

        CollapseSidebarIcon.Symbol = isCompact ? SymbolRegular.Navigation24 : SymbolRegular.PanelRightContract24;
    }

    private void ToggleSidebarButton_Click(object sender, RoutedEventArgs e)
    {
        var nextCompact = !_isSidebarCollapsed;
        _manualCompactOverride = nextCompact;
        SetSidebarCompactState(nextCompact);
    }

    private void AskHisbaButton_Click(object sender, RoutedEventArgs e) => OpenAskHisbaDialog();

    private void VoiceDraftButton_Click(object sender, RoutedEventArgs e) => OpenVoiceDraftDialog();

    private void OpenAskHisbaDialog()
    {
        if (_appState.IsModalDialogOpen) return;
        _appState.IsModalDialogOpen = true;
        try
        {
            var dlg = new Controls.AskHisbaDialog(
                App.Services.GetRequiredService<BuffetManager.Core.OfflineAi.LocalAiAssistantService>(),
                App.Services.GetRequiredService<BuffetManager.Core.OfflineAi.ILocalAiProvider>())
            {
                Owner = this
            };
            dlg.ShowDialog();
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }
    }

    private void OpenVoiceDraftDialog()
    {
        if (_appState.IsModalDialogOpen) return;
        _appState.IsModalDialogOpen = true;
        BuffetManager.Core.OfflineAi.VoiceCommandDraft? accepted = null;
        try
        {
            var dlg = new Controls.VoiceDraftDialog(
                _dbFactory,
                App.Services.GetRequiredService<BuffetManager.Core.OfflineAi.VoiceCommandService>())
            {
                Owner = this
            };
            if (dlg.ShowDialog() == true)
                accepted = dlg.AcceptedDraft;
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }

        if (accepted == null) return;
        _appState.PendingVoiceDraft = accepted;
        if (accepted.Intent == BuffetManager.Core.OfflineAi.VoiceDraftIntent.DailySettlementDraft)
            _appState.RequestNavigate("settlement", "VoiceDraft");
        else if (accepted.Intent == BuffetManager.Core.OfflineAi.VoiceDraftIntent.InvoiceDraft)
            _appState.RequestNavigate("invoices", "VoiceDraft");
    }

    private void CommandPaletteButton_Click(object sender, RoutedEventArgs e) => OpenCommandPalette();

    private void OpenCommandPalette()
    {
        if (_appState.IsModalDialogOpen) return;
        _appState.IsModalDialogOpen = true;
        Controls.CommandPaletteEntry? picked = null;
        try
        {
            var dlg = new Controls.CommandPaletteDialog(_dbFactory) { Owner = this };
            if (dlg.ShowDialog() == true)
                picked = dlg.SelectedCommand;
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }

        if (picked == null) return;
        switch (picked.ActionKey)
        {
            case "nav" when !string.IsNullOrWhiteSpace(picked.Payload):
                var parts = picked.Payload.Split(':', 2);
                if (parts.Length == 2)
                    _appState.RequestNavigate(parts[0], parts[1]);
                else
                    NavigateToTag(parts[0]);
                break;
            case "theme":
                ThemeToggleButton_Click(this, new RoutedEventArgs());
                break;
            case "ask-hisba":
                OpenAskHisbaDialog();
                break;
            case "voice-draft":
                OpenVoiceDraftDialog();
                break;
            case "server":
                App.SetLocalSyncServerEnabled(!_syncServer.IsRunning, persist: true);
                UpdateSidebarInfo();
                UpdateFooterStatus();
                _appState.ShowToast(_syncServer.IsRunning ? "تم تشغيل خادم المزامنة المحلي." : "تم إيقاف خادم المزامنة المحلي.");
                break;
            case "backup":
                QuickBackupButton_Click(this, new RoutedEventArgs());
                break;
        }
    }

    private async void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _appState.ToggleThemeAsync();
            if (PageHost.Content is SettingsView { DataContext: SettingsViewModel settingsVm })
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
            var backupRes = BackupService.CreateBackupDetailed(
                BackupService.GetDatabasePath(),
                settings?.BackupFolderPath,
                settings?.SecondaryBackupFolderPath,
                settings?.BackupRetentionCount ?? 14);
            var path = backupRes.PrimaryBackupPath;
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
                _appState.ActiveCycleId > 0 ? _appState.ActiveCycleId : null,
                $"نسخ احتياطي سريع: {Path.GetFileName(path)}");

            if (backupRes.SecondaryAttempted && !backupRes.SecondarySucceeded)
            {
                _appState.ShowToast(
                    $"تم الحفظ محلياً ({Path.GetFileName(path)})، لكن تعذر النسخ الثانوي: {backupRes.SecondaryErrorMessage}",
                    isError: true);
            }
            else
            {
                _appState.ShowToast($"تم حفظ النسخة الاحتياطية بنجاح: {Path.GetFileName(path)}");
            }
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
