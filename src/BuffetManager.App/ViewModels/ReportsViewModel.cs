using System.Collections.ObjectModel;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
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
    [ObservableProperty] private GameyaStatementReport _gameyaStatement = new();

    // Tab 4: Cycle-over-Cycle Comparison (#9)
    [ObservableProperty] private ObservableCollection<SelectableCycleVm> _selectableCycles = new();
    [ObservableProperty] private CycleComparisonReport _cycleComparison = new();
    [ObservableProperty] private CycleComparisonReport? _previousCycleComparison;

    [ObservableProperty] private string _statusMessage = string.Empty;

    public List<int> AvailableYears { get; } = Enumerable.Range(DateTime.Today.Year - 2, 5).ToList();
    public List<int> AvailableMonths { get; } = Enumerable.Range(1, 12).ToList();

    public async Task LoadAsync()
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

        await GenerateAllReportsAsync();
        await RunCycleComparisonAsync();
    }

    [RelayCommand]
    public async Task GenerateAllReportsAsync()
    {
        if (SelectedCycle == null) return;
        await using var db = await _dbFactory.CreateDbContextAsync();
        var acct = new AccountingService(db);

        DailyRevenueReport = await acct.GetMonthlyDailyRevenueReportAsync(SelectedCycle.Id, SelectedYear, SelectedMonth);
        GeneralProfitReport = await acct.GetGeneralProfitReportAsync(
            SelectedCycle.Id,
            ProfitFromDate,
            ProfitToDate,
            $"من {ProfitFromDate:yyyy-MM-dd} إلى {ProfitToDate:yyyy-MM-dd}");
        GameyaStatement = await acct.GetGameyaStatementAsync(SelectedCycle.Id);

        var prev = await db.TrainingCycles
            .Where(c => c.Id != SelectedCycle.Id && c.StartDate <= SelectedCycle.StartDate)
            .OrderByDescending(c => c.StartDate)
            .ThenByDescending(c => c.Id)
            .FirstOrDefaultAsync();

        PreviousCycleComparison = prev != null
            ? await acct.CompareCyclesAsync(new[] { prev.Id, SelectedCycle.Id })
            : null;
    }

    [RelayCommand]
    public async Task RunCycleComparisonAsync()
    {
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
        CycleComparison = await acct.CompareCyclesAsync(ids);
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

    public string GetBuffetTitle() => _appState.BuffetTitle;
}
