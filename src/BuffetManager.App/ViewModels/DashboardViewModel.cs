using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Intelligence;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using Wpf.Ui.Controls;

namespace BuffetManager.App.ViewModels;

public class DashboardAlertItem
{
    public DashboardAlert Alert { get; init; } = new();
    public string Title => Alert.Title;
    public string Description => Alert.Description;
    public string ActionLabel => Alert.ActionLabel;
    public InfoBarSeverity UiSeverity => Alert.Severity switch
    {
        AlertSeverity.Critical => InfoBarSeverity.Error,
        AlertSeverity.Warning => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Informational
    };
}

public partial class RecentActivityItem : ObservableObject
{
    public DateTime Date { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string AmountText { get; set; } = string.Empty;
    public string NumericAmountText { get; set; } = string.Empty;
    public bool IsPositive { get; set; }
}

public class ChartBarPoint
{
    public string DateLabel { get; set; } = string.Empty;
    public decimal NetCash { get; set; }
    public decimal FloorAdded { get; set; }
    public decimal InvoiceProfit { get; set; }
    public double NetCashHeight { get; set; }
    public double FloorAddedHeight { get; set; }
    public double ProfitHeight { get; set; }
    public string TooltipText =>
        $"التاريخ: {DateLabel}\nصافي الكاش: {NetCash:N2} ج.م\nالمضاف للأرضية: {FloorAdded:N2} ج.م\nربح الفواتير: {InvoiceProfit:N2} ج.م";
}

public partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;
    private readonly LocalSyncServerService _syncServer;
    private bool _isAttached;
    private int _firewallCheckSeq;

    public DashboardViewModel(
        IDbContextFactory<BuffetDbContext> dbFactory,
        AppStateService appState,
        LocalSyncServerService syncServer)
    {
        _dbFactory = dbFactory;
        _appState = appState;
        _syncServer = syncServer;
    }

    public void Attach()
    {
        if (_isAttached) return;
        _isAttached = true;
        _syncServer.StatusChanged += UpdateSyncUi;
        WeakReferenceMessenger.Default.Register<BuffetStateChangedMessage>(this, (_, msg) =>
        {
            if (msg.Reason != "state")
                _ = RefreshAlertsOnlyAsync();
        });
    }

    public void Detach()
    {
        if (!_isAttached) return;
        _isAttached = false;
        _syncServer.StatusChanged -= UpdateSyncUi;
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }

    public void Dispose() => Detach();

    [ObservableProperty] private CycleDashboardSummary _summary = new();
    [ObservableProperty] private ObservableCollection<ChartBarPoint> _chartPoints = new();
    [ObservableProperty] private bool _hasChartData;
    [ObservableProperty] private ObservableCollection<RecentActivityItem> _recentActivities = new();
    [ObservableProperty] private bool _isBusy;

    // Executive Alerts (#7)
    [ObservableProperty] private ObservableCollection<DashboardAlertItem> _activeAlerts = new();
    [ObservableProperty] private bool _hasActiveAlerts;
    [ObservableProperty] private int _activeAlertsCount;
    [ObservableProperty] private bool _isAlertsExpanded = true;
    [ObservableProperty] private bool _isAlertsLoading;

    // Cycle Intelligence Engine (#26 — موجز حِسبة الذكي لليوم)
    [ObservableProperty] private ObservableCollection<DecisionBriefCard> _decisionBriefs = new();
    [ObservableProperty] private bool _hasDecisionBriefs;
    [ObservableProperty] private string _cyclePhaseBadgeText = string.Empty;
    [ObservableProperty] private string _cycleProjectionRangeText = string.Empty;
    [ObservableProperty] private bool _isSafeLandingActive;
    [ObservableProperty] private double _cycleProgressPercent;
    [ObservableProperty] private string _cycleProgressDetail = "0 / 30 يوم";
    [ObservableProperty] private double _debtPayoffPercent;
    [ObservableProperty] private double _profitMarginPercent;

    // Mobile Sync & Embedded Server
    [ObservableProperty] private string _serverBadgeText = "الخادم المحلي: غير نشط";
    [ObservableProperty] private bool _isServerRunning;
    [ObservableProperty] private string _serverBaseUrl = string.Empty;
    [ObservableProperty] private string _syncPageUrl = string.Empty;
    [ObservableProperty] private string _mobileStatusText = "في انتظار اتصال الموبايل...";
    [ObservableProperty] private bool _isMobileConnected;
    [ObservableProperty] private int _pendingMobileInboxCount;
    [ObservableProperty] private bool _hasPendingMobileInbox;
    [ObservableProperty] private BitmapImage? _qrCodeImage;
    [ObservableProperty] private bool _isSyncPopoverOpen;
    [ObservableProperty] private ObservableCollection<string> _availableLanIps = new();
    [ObservableProperty] private string _selectedLanIp = string.Empty;
    [ObservableProperty] private bool _isFirewallAllowed;
    [ObservableProperty] private string _firewallStatusText = string.Empty;
    private string _lastQrUrl = string.Empty;

    partial void OnSelectedLanIpChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && _syncServer.IsRunning && !string.Equals(_syncServer.LocalIpAddress, value, StringComparison.Ordinal))
        {
            _syncServer.SetLocalIpAddress(value);
            _lastQrUrl = string.Empty;
            UpdateSyncUi();
        }
    }

    public string ToggleServerButtonText => IsServerRunning ? "إيقاف الخادم المحلي" : "تشغيل الخادم المحلي";

    partial void OnIsServerRunningChanged(bool value) => OnPropertyChanged(nameof(ToggleServerButtonText));

    private void UpdateSyncUi()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsServerRunning = _syncServer.IsRunning;
            if (_syncServer.IsRunning)
            {
                ServerBadgeText = $"الخادم المحلي: نشط • {_syncServer.LocalIpAddress}:{_syncServer.BoundPort}";
                ServerBaseUrl = _syncServer.ServerBaseUrl;
                SyncPageUrl = _syncServer.SyncPageUrl;
                if (!string.Equals(_lastQrUrl, SyncPageUrl, StringComparison.Ordinal))
                {
                    _lastQrUrl = SyncPageUrl;
                    BuildQrCode(SyncPageUrl);
                }
            }
            else
            {
                ServerBadgeText = "الخادم المحلي: متوقف";
            }

            IsMobileConnected = _syncServer.IsMobileConnected;
            MobileStatusText = IsMobileConnected
                ? $"جوال الكاشير • متصل ({_syncServer.ConnectedClientsCount})"
                : "جاهز للمسح بكاميرا الموبايل";

            RefreshNetworkAndFirewallIndicators();
        });
    }

    private void RefreshNetworkAndFirewallIndicators()
    {
        var ips = LocalSyncServerService.DetectCandidateLanIps();
        if (AvailableLanIps.Count != ips.Count || !AvailableLanIps.SequenceEqual(ips))
            AvailableLanIps = new ObservableCollection<string>(ips);

        if (!string.Equals(SelectedLanIp, _syncServer.LocalIpAddress, StringComparison.Ordinal))
            SelectedLanIp = _syncServer.LocalIpAddress;

        int port = _syncServer.BoundPort > 0 ? _syncServer.BoundPort : 8080;
        int seq = Interlocked.Increment(ref _firewallCheckSeq);
        _ = RefreshFirewallIndicatorAsync(port, seq);
    }

    private async Task RefreshFirewallIndicatorAsync(int port, int seq)
    {
        bool allowed = await FirewallHelper.IsPortAllowedAsync(port).ConfigureAwait(false);
        if (seq != Volatile.Read(ref _firewallCheckSeq)) return;

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        _ = dispatcher.BeginInvoke(() =>
        {
            if (seq != Volatile.Read(ref _firewallCheckSeq)) return;
            IsFirewallAllowed = allowed;
            FirewallStatusText = allowed
                ? $"الجدار الناري مفتوح (منفذ {port})"
                : $"قد يمنع جدار الحماية اتصال الموبايل على منفذ {port}";
        });
    }

    private void BuildQrCode(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(data);
        var bytes = pngQr.GetGraphic(8);

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        QrCodeImage = bmp;
    }

    private bool _pendingReload;

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsBusy)
        {
            _pendingReload = true;
            return;
        }
        IsBusy = true;
        try
        {
            UpdateSyncUi();
            if (QrCodeImage == null && !string.IsNullOrWhiteSpace(SyncPageUrl))
                BuildQrCode(SyncPageUrl);

            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();

            var summaryTask = acct.GetDashboardSummaryAsync(cycle.Id, DateTime.Today);
            var alertsTask = LoadAlertsParallelAsync(cycle.Id);
            var intelligenceTask = LoadIntelligenceParallelAsync();
            await Task.WhenAll(summaryTask, alertsTask, intelligenceTask);

            Summary = summaryTask.Result;
            var totalDebtExposure = Summary.TotalCycleGameyaPaid + Summary.CurrentGameyaDebt;
            DebtPayoffPercent = totalDebtExposure > 0m
                ? Math.Round((double)(Summary.TotalCycleGameyaPaid / totalDebtExposure) * 100.0, 1)
                : 100.0;
            ProfitMarginPercent = Summary.TotalCycleSalesDeducted > 0m
                ? Math.Clamp(Math.Round((double)(Summary.TotalCycleNetRealProfit / Summary.TotalCycleSalesDeducted) * 100.0, 1), 0.0, 100.0)
                : 0.0;
            PendingMobileInboxCount = await db.MobileInboxItems.CountAsync(m => !m.IsProcessed);
            HasPendingMobileInbox = PendingMobileInboxCount > 0;

            var report = await acct.GetMonthlyDailyRevenueReportAsync(cycle.Id, DateTime.Today.Year, DateTime.Today.Month);
            var recentRows = report.Rows.TakeLast(12).ToList();

            decimal maxVal = 1m;
            foreach (var r in recentRows)
            {
                var p = r.GameyaInvoicesSell - r.GameyaInvoicesCost + r.ExternalGoodsSell - r.ExternalGoodsCost;
                maxVal = Math.Max(maxVal, Math.Max(Math.Max(r.NetCashCollected, r.TotalFloorAdded), p));
            }

            const double maxChartHeight = 195.0;
            var points = new List<ChartBarPoint>();
            foreach (var r in recentRows)
            {
                var prof = r.GameyaInvoicesSell - r.GameyaInvoicesCost + r.ExternalGoodsSell - r.ExternalGoodsCost;
                points.Add(new ChartBarPoint
                {
                    DateLabel = r.Date.ToString("MM-dd"),
                    NetCash = r.NetCashCollected,
                    FloorAdded = r.TotalFloorAdded,
                    InvoiceProfit = prof,
                    NetCashHeight = r.NetCashCollected > 0 ? Math.Max(8, (double)(r.NetCashCollected / maxVal) * maxChartHeight) : 4,
                    FloorAddedHeight = r.TotalFloorAdded > 0 ? Math.Max(8, (double)(r.TotalFloorAdded / maxVal) * maxChartHeight) : 4,
                    ProfitHeight = prof > 0 ? Math.Max(8, (double)(prof / maxVal) * maxChartHeight) : 4
                });
            }

            ChartPoints = new ObservableCollection<ChartBarPoint>(points);
            HasChartData = points.Count > 0;

            var activities = new List<RecentActivityItem>();
            var latestInvoices = await db.Invoices
                .Where(i => i.CycleId == cycle.Id)
                .OrderByDescending(i => i.InvoiceDate)
                .ThenByDescending(i => i.Id)
                .Take(6)
                .ToListAsync();

            foreach (var inv in latestInvoices)
            {
                var label = inv.SourceType switch
                {
                    InvoiceSourceType.Gameya => "فاتورة جمعية",
                    InvoiceSourceType.ExternalGoods => "فاتورة خارجية",
                    _ => "مصروف تشغيلي"
                };
                activities.Add(new RecentActivityItem
                {
                    Date = inv.InvoiceDate,
                    Type = label,
                    Details = inv.SourceType == InvoiceSourceType.ExternalExpense
                        ? $"مصروف فوري ({inv.StatementNumber ?? inv.ReceiptNumber ?? "#" + inv.Id})"
                        : (string.IsNullOrWhiteSpace(inv.StatementNumber)
                            ? $"تكلفة {inv.TotalCost:N0}"
                            : $"بيان {inv.StatementNumber} • {inv.TotalCost:N0}"),
                    NumericAmountText = inv.SourceType == InvoiceSourceType.ExternalExpense
                        ? $"-{inv.TotalCost:N2}"
                        : $"+{inv.TotalSellValue:N2}",
                    AmountText = inv.SourceType == InvoiceSourceType.ExternalExpense
                        ? $"\u2066-{inv.TotalCost:N2}\u2069 ج.م"
                        : $"\u2066+{inv.TotalSellValue:N2}\u2069 ج.م",
                    IsPositive = inv.SourceType != InvoiceSourceType.ExternalExpense
                });
            }

            var latestSettlements = await db.DailySettlements
                .Where(s => s.CycleId == cycle.Id)
                .OrderByDescending(s => s.Date)
                .Take(4)
                .ToListAsync();

            foreach (var st in latestSettlements)
            {
                activities.Add(new RecentActivityItem
                {
                    Date = st.Date,
                    Type = "تقفيل يومي",
                    Details = $"مبيعات {st.FloorSalesDeducted:N0}",
                    NumericAmountText = $"{st.NetCashCollected:N2}",
                    AmountText = $"\u2066{st.NetCashCollected:N2}\u2069 ج.م",
                    IsPositive = true
                });
            }

            RecentActivities = new ObservableCollection<RecentActivityItem>(
                activities.OrderByDescending(a => a.Date).Take(8));
        }
        finally
        {
            IsBusy = false;
            if (_pendingReload)
            {
                _pendingReload = false;
                _ = LoadAsync();
            }
        }
    }

    private async Task LoadIntelligenceParallelAsync()
    {
        try
        {
            await using var intelDb = await _dbFactory.CreateDbContextAsync();
            var svc = new CycleIntelligenceService(intelDb);
            var snap = await svc.AnalyzeActiveCycleAsync(DateTime.Today);

            string phaseText = snap.Projection.Phase switch
            {
                CyclePhase.SetupFoundation => $"مرحلة التأسيس ({snap.Projection.ElapsedDays}/{snap.Projection.EstimatedTotalDays} يوم)",
                CyclePhase.SafeLanding => $"الهبوط الآمن (متبقي {snap.Projection.RemainingDays} يوم)",
                _ => $"الذروة والإيقاع ({snap.Projection.ElapsedDays}/{snap.Projection.EstimatedTotalDays} يوم)"
            };
            string rangeText = snap.Projection.IsColdStartLearning
                ? "قيد التعلم (الدورة الأولى)"
                : $"الربح المتوقع: {snap.Projection.ProjectedRealisticProfit:N0} ج.م ({snap.Projection.ProjectedConservativeProfit:N0}–{snap.Projection.ProjectedOptimisticProfit:N0})";

            await (System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                CyclePhaseBadgeText = phaseText;
                CycleProjectionRangeText = rangeText;
                IsSafeLandingActive = snap.Projection.SafeLandingCutoffActive;
                CycleProgressPercent = Math.Clamp((double)snap.Projection.ElapsedDays / Math.Max(1, snap.Projection.EstimatedTotalDays) * 100.0, 0.0, 100.0);
                CycleProgressDetail = $"{snap.Projection.ElapsedDays} / {snap.Projection.EstimatedTotalDays} يوم";
                DecisionBriefs = new ObservableCollection<DecisionBriefCard>(snap.DecisionBriefs);
                HasDecisionBriefs = snap.DecisionBriefs.Count > 0;
            }).Task ?? Task.CompletedTask);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("DashboardViewModel.LoadIntelligence", ex.Message);
        }
    }

    private async Task LoadAlertsParallelAsync(int cycleId)
    {
        await (System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => IsAlertsLoading = true).Task ?? Task.CompletedTask);
        try
        {
            await using var alertDb = await _dbFactory.CreateDbContextAsync();
            var alertAcct = new AccountingService(alertDb);
            var rawAlerts = await alertAcct.GetActiveAlertsAsync(cycleId);
            var mapped = rawAlerts.Select(a => new DashboardAlertItem { Alert = a }).ToList();

            await (System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                ActiveAlerts = new ObservableCollection<DashboardAlertItem>(mapped);
                ActiveAlertsCount = mapped.Count;
                HasActiveAlerts = mapped.Count > 0;
            }).Task ?? Task.CompletedTask);
        }
        finally
        {
            await (System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => IsAlertsLoading = false).Task ?? Task.CompletedTask);
        }
    }

    private async Task RefreshAlertsOnlyAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();
            await LoadAlertsParallelAsync(cycle.Id);
            var inboxCount = await db.MobileInboxItems.CountAsync(m => !m.IsProcessed);
            await (System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                PendingMobileInboxCount = inboxCount;
                HasPendingMobileInbox = inboxCount > 0;
            }).Task ?? Task.CompletedTask);
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("DashboardViewModel.RefreshAlerts", ex.Message);
        }
    }

    [RelayCommand]
    private void ToggleAlertsPanel() => IsAlertsExpanded = !IsAlertsExpanded;

    [RelayCommand]
    private void ToggleSyncPopover()
    {
        UpdateSyncUi();
        IsSyncPopoverOpen = !IsSyncPopoverOpen;
    }

    [RelayCommand]
    private void ToggleLocalSyncServer()
    {
        var enable = !_syncServer.IsRunning;
        App.SetLocalSyncServerEnabled(enable, persist: true);
        UpdateSyncUi();
        _appState.ShowToast(enable ? "تم تشغيل الخادم المحلي للموبايل على منفذ 8080." : "تم إيقاف الخادم المحلي للموبايل.");
    }

    [RelayCommand]
    private void RegenerateSyncToken()
    {
        _syncServer.RegenerateSessionToken();
        _lastQrUrl = string.Empty;
        UpdateSyncUi();
        _appState.ShowToast("تم تجديد رمز الربط الأمني للموبايل.");
    }

    [RelayCommand]
    private void RefreshNetworkIps()
    {
        var bestIp = LocalSyncServerService.DetectLanIpAddress();
        if (_syncServer.IsRunning)
            _syncServer.SetLocalIpAddress(bestIp);
        _lastQrUrl = string.Empty;
        UpdateSyncUi();
        _appState.ShowToast($"تم تحديث عنوان الشبكة المحلية: {_syncServer.LocalIpAddress}");
    }

    [RelayCommand]
    private void CopySyncUrl()
    {
        if (string.IsNullOrWhiteSpace(SyncPageUrl)) return;
        System.Windows.Clipboard.SetText(SyncPageUrl);
        _appState.ShowToast("تم نسخ رابط المزامنة — يمكنك إرساله للموبايل مباشرة.");
    }

    [RelayCommand]
    private async Task OpenFirewallPortAsync()
    {
        int port = _syncServer.BoundPort > 0 ? _syncServer.BoundPort : 8080;
        var (ok, err) = await FirewallHelper.TryOpenFirewallWithElevationAsync(port);
        if (ok)
        {
            RefreshNetworkAndFirewallIndicators();
            _appState.ShowToast($"تم السماح للموبايل بالاتصال عبر الجدار الناري (منفذ {port}).");
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            _appState.ShowToast(err, isError: true);
        }
    }

    [RelayCommand]
    private void NavigateFromAlert(DashboardAlertItem? item)
    {
        if (item == null) return;
        _appState.RequestNavigate(item.Alert.TargetViewKey, item.Alert.NavigationParameter);
    }

    [RelayCommand]
    private void NavigateFromBrief(DecisionBriefCard? card)
    {
        if (card == null) return;
        _appState.RequestNavigate(card.TargetViewKey, card.NavigationParameter);
    }

    [RelayCommand]
    private void GoToPage(string tag)
    {
        if (string.Equals(tag, "invoices-new", StringComparison.OrdinalIgnoreCase))
        {
            _appState.RequestNavigate("invoices", "NewInvoice");
            return;
        }
        if (string.Equals(tag, "mobile-inbox", StringComparison.OrdinalIgnoreCase))
        {
            _appState.RequestNavigate("invoices", "MobileInbox");
            return;
        }
        _appState.RequestNavigate(tag);
    }
}
