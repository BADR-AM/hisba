using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Intelligence;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.App.ViewModels;

public partial class SelectableCycleVm : ObservableObject
{
    public TrainingCycle Cycle { get; init; } = new();
    [ObservableProperty] private bool _isSelected;
}

public partial class ReportsViewModel : ObservableObject
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly AppStateService _appState;

    public ReportsViewModel(IDbContextFactory<BuffetDbContext> dbFactory, AppStateService appState)
    {
        _dbFactory = dbFactory;
        _appState = appState;
    }

    [ObservableProperty] private ObservableCollection<TrainingCycle> _cycles = new();
    [ObservableProperty] private TrainingCycle? _selectedCycle;

    // Tab 1: Monthly Daily Revenue Report
    [ObservableProperty] private int _selectedYear = DateTime.Today.Year;
    [ObservableProperty] private int _selectedMonth = DateTime.Today.Month;
    [ObservableProperty] private MonthlyDailyRevenueReport _dailyRevenueReport = new();

    // Tab 2: General Real Profit Report
    [ObservableProperty] private DateTime _profitFromDate = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    [ObservableProperty] private DateTime _profitToDate = DateTime.Today;
    [ObservableProperty] private GeneralProfitReport _generalProfitReport = new();

    // Tab 3: Gameya Statement
    [ObservableProperty] private DateTime? _gameyaFromDate;
    [ObservableProperty] private DateTime? _gameyaToDate;
    [ObservableProperty] private GameyaStatementReport _gameyaStatement = new();

    // Tab 4: Cycle-over-Cycle Comparison (#9)
    [ObservableProperty] private ObservableCollection<SelectableCycleVm> _selectableCycles = new();
    [ObservableProperty] private CycleComparisonReport _cycleComparison = new();
    [ObservableProperty] private CycleComparisonReport? _previousCycleComparison;
    public CycleComparisonDto? LatestDeltaSummary => PreviousCycleComparison?.Cycles.LastOrDefault();
    public bool HasPreviousCycleComparison => PreviousCycleComparison != null && PreviousCycleComparison.Cycles.Count >= 2;
    partial void OnPreviousCycleComparisonChanged(CycleComparisonReport? value)
    {
        OnPropertyChanged(nameof(HasPreviousCycleComparison));
        OnPropertyChanged(nameof(LatestDeltaSummary));
    }

    [ObservableProperty] private string _statusMessage = string.Empty;
    private bool _isInitializing;
    private decimal _activeWasteToDate;
    private decimal _activePurchasesToDate;
    private int _reportsSeq;
    private int _compareSeq;

    // Tab 5: Cycle Intelligence & What-If Simulator (#26)
    [ObservableProperty] private CycleIntelligenceSnapshot? _intelligenceSnapshot;
    [ObservableProperty] private double _whatIfMarginDelta;
    [ObservableProperty] private double _whatIfWasteReduction = 25d;
    [ObservableProperty] private double _whatIfFinalWeekCut;
    [ObservableProperty] private WhatIfScenarioResult? _whatIfResult;
    [ObservableProperty] private string _intelligencePhaseSummary = "قيد التحليل...";
    [ObservableProperty] private decimal _pillarsFloorValue;
    [ObservableProperty] private decimal _pillarsNetCashValue;
    [ObservableProperty] private decimal _pillarsNetProfitValue;
    [ObservableProperty] private decimal _pillarsGameyaDebtValue;
    [ObservableProperty] private double _cycleProgressPercent;
    [ObservableProperty] private string _cycleProgressDetail = "0 / 30 يوم";
    [ObservableProperty] private double _debtPayoffPercent;
    [ObservableProperty] private double _profitMarginPercent;

    partial void OnWhatIfMarginDeltaChanged(double value) => RecomputeWhatIfInMemory();
    partial void OnWhatIfWasteReductionChanged(double value) => RecomputeWhatIfInMemory();
    partial void OnWhatIfFinalWeekCutChanged(double value) => RecomputeWhatIfInMemory();

    public List<int> AvailableYears { get; } = Enumerable.Range(DateTime.Today.Year - 2, 5).ToList();
    public List<int> AvailableMonths { get; } = Enumerable.Range(1, 12).ToList();

    private void SyncPeriodFiltersToCycle(TrainingCycle cycle)
    {
        bool prevInit = _isInitializing;
        _isInitializing = true;
        try
        {
            var start = cycle.StartDate.Date;
            var end = (cycle.EndDate ?? DateTime.Today).Date;
            if (end < start) end = start;
            var anchor = cycle.IsClosed || DateTime.Today < start || DateTime.Today > end ? end : DateTime.Today;

            ProfitFromDate = start;
            ProfitToDate = end;
            SelectedYear = anchor.Year;
            SelectedMonth = anchor.Month;
        }
        finally
        {
            _isInitializing = prevInit;
        }
    }

    partial void OnSelectedCycleChanged(TrainingCycle? value)
    {
        if (!_isInitializing && value != null)
        {
            SyncPeriodFiltersToCycle(value);
            _ = GenerateAllReportsAsync();
        }
    }

    partial void OnSelectedYearChanged(int value)
    {
        if (!_isInitializing)
            _ = GenerateAllReportsAsync();
    }

    partial void OnSelectedMonthChanged(int value)
    {
        if (!_isInitializing)
            _ = GenerateAllReportsAsync();
    }

    public async Task LoadAsync()
    {
        _isInitializing = true;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var active = await acct.GetOrCreateActiveCycleAsync();
            var selectedId = SelectedCycle?.Id;
            var allCycles = await db.TrainingCycles.OrderByDescending(c => c.Id).ToListAsync();
            Cycles = new ObservableCollection<TrainingCycle>(allCycles);
            SelectedCycle = (selectedId.HasValue ? allCycles.FirstOrDefault(c => c.Id == selectedId.Value) : null)
                ?? allCycles.FirstOrDefault(c => c.Id == active.Id)
                ?? allCycles.FirstOrDefault();

            SelectableCycles = new ObservableCollection<SelectableCycleVm>(
                allCycles.Select((c, idx) => new SelectableCycleVm
                {
                    Cycle = c,
                    IsSelected = idx < 2
                }));
        }
        finally
        {
            _isInitializing = false;
        }

        await GenerateAllReportsAsync();
        await RunCycleComparisonAsync();
        await LoadIntelligenceAsync();
    }

    [RelayCommand]
    public async Task LoadIntelligenceAsync()
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var acct = new AccountingService(db);
            var svc = new CycleIntelligenceService(db);
            var snap = await svc.AnalyzeActiveCycleAsync(DateTime.Today);
            var dash = await acct.GetDashboardSummaryAsync(snap.Projection.ActiveCycleId, DateTime.Today);
            _activeWasteToDate = (await db.Returns
                .Where(r => r.CycleId == snap.Projection.ActiveCycleId && r.SourceType == ReturnSourceType.WasteOrDamage)
                .Select(r => new { r.TotalSellReturned, r.TotalCostReturned })
                .ToListAsync())
                .Sum(r => r.TotalSellReturned > 0m ? r.TotalSellReturned : r.TotalCostReturned);
            _activePurchasesToDate = (await db.Invoices
                .Where(i => i.CycleId == snap.Projection.ActiveCycleId && i.SourceType != InvoiceSourceType.ExternalExpense)
                .Select(i => i.TotalCost)
                .ToListAsync())
                .Sum();

            IntelligenceSnapshot = snap;
            PillarsFloorValue = dash.CurrentFloor;
            PillarsNetCashValue = dash.AvailableCashAfterGameyaPayments;
            PillarsNetProfitValue = dash.TotalCycleNetRealProfit;
            PillarsGameyaDebtValue = dash.CurrentGameyaDebt;
            CycleProgressPercent = Math.Clamp((double)snap.Projection.ElapsedDays / Math.Max(1, snap.Projection.EstimatedTotalDays) * 100.0, 0.0, 100.0);
            CycleProgressDetail = $"{snap.Projection.ElapsedDays} / {snap.Projection.EstimatedTotalDays} يوم";
            var totalExposure = dash.TotalCycleGameyaPaid + dash.CurrentGameyaDebt;
            DebtPayoffPercent = totalExposure > 0m ? Math.Round((double)(dash.TotalCycleGameyaPaid / totalExposure) * 100.0, 1) : 100.0;
            ProfitMarginPercent = dash.TotalCycleSalesDeducted > 0m
                ? Math.Clamp(Math.Round((double)(dash.TotalCycleNetRealProfit / dash.TotalCycleSalesDeducted) * 100.0, 1), 0.0, 100.0)
                : 0.0;
            IntelligencePhaseSummary = snap.Projection.IsColdStartLearning
                ? $"الدورة الأولى (اليوم {snap.Projection.ElapsedDays}) — جاري تجميع بيانات المقارنة"
                : $"{snap.Projection.SafeLandingSummary} • الربح المتوقع: {snap.Projection.ProjectedRealisticProfit:N0} ج.م";

            RecomputeWhatIfInMemory();
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("ReportsViewModel.LoadIntelligence", ex.Message);
        }
    }

    private void RecomputeWhatIfInMemory()
    {
        if (IntelligenceSnapshot == null)
            return;

        WhatIfResult = WhatIfSimulatorService.Simulate(
            IntelligenceSnapshot.Projection,
            _activeWasteToDate,
            IntelligenceSnapshot.GameyaCash.AvailableCashNow,
            new WhatIfScenarioInput(
                MarginAdjustmentPercent: (decimal)WhatIfMarginDelta,
                WasteReductionPercent: (decimal)WhatIfWasteReduction,
                FinalWeekPurchaseAdjustmentPercent: (decimal)WhatIfFinalWeekCut),
            _activePurchasesToDate);
    }

    [RelayCommand]
    public async Task GenerateAllReportsAsync()
    {
        if (SelectedCycle == null) return;
        int seq = Interlocked.Increment(ref _reportsSeq);
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);

        var dailyRev = await acct.GetMonthlyDailyRevenueReportAsync(SelectedCycle.Id, SelectedYear, SelectedMonth);
        var generalProfit = await acct.GetGeneralProfitReportAsync(
            SelectedCycle.Id,
            ProfitFromDate,
            ProfitToDate,
            $"من {ProfitFromDate:yyyy-MM-dd} إلى {ProfitToDate:yyyy-MM-dd}");
        var gameya = await acct.GetGameyaStatementAsync(SelectedCycle.Id, GameyaFromDate, GameyaToDate);

        var prev = await db.TrainingCycles
            .Where(c => c.Id != SelectedCycle.Id && c.StartDate <= SelectedCycle.StartDate)
            .OrderByDescending(c => c.StartDate)
            .ThenByDescending(c => c.Id)
            .FirstOrDefaultAsync();

        var prevCmp = prev != null
            ? await acct.CompareCyclesAsync(new[] { prev.Id, SelectedCycle.Id })
            : null;

        if (seq != Volatile.Read(ref _reportsSeq)) return;

        DailyRevenueReport = dailyRev;
        GeneralProfitReport = generalProfit;
        GameyaStatement = gameya;
        PreviousCycleComparison = prevCmp;
    }

    [RelayCommand]
    public async Task RunCycleComparisonAsync()
    {
        int seq = Interlocked.Increment(ref _compareSeq);
        var ids = SelectableCycles.Where(c => c.IsSelected).Select(c => c.Cycle.Id).ToList();
        if (ids.Count == 0 && Cycles.Count >= 2)
            ids = Cycles.Take(2).Select(c => c.Id).ToList();

        if (ids.Count == 0)
        {
            CycleComparison = new CycleComparisonReport();
            return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);
        var cmp = await acct.CompareCyclesAsync(ids);
        if (seq == Volatile.Read(ref _compareSeq))
            CycleComparison = cmp;
    }

    [RelayCommand]
    private async Task SetProfitPeriodThisMonthAsync()
    {
        ProfitFromDate = new DateTime(SelectedYear, SelectedMonth, 1);
        ProfitToDate = ProfitFromDate.AddMonths(1).AddDays(-1);
        await GenerateAllReportsAsync();
    }

    [RelayCommand]
    private async Task SetProfitPeriodWholeCycleAsync()
    {
        if (SelectedCycle == null) return;
        ProfitFromDate = SelectedCycle.StartDate.Date;
        ProfitToDate = SelectedCycle.EndDate?.Date ?? DateTime.Today;
        await GenerateAllReportsAsync();
    }

    [RelayCommand]
    private async Task ClearGameyaDateFilterAsync()
    {
        GameyaFromDate = null;
        GameyaToDate = null;
        await GenerateAllReportsAsync();
    }

    public string GetBuffetTitle() => _appState.BuffetTitle;
}
