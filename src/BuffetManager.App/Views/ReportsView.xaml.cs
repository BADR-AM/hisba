using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Services;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class ReportsView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly ReportsViewModel _vm;
    private readonly Services.AppStateService _appState;

    public ReportsView(ReportsViewModel vm, Services.AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _appState.StateChanged -= OnAppStateChanged;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _appState.StateChanged += OnAppStateChanged;
        RenderCycleComparisonPlot();
        RenderLifecyclePlot();
        RenderWhatIfPlot();
        RenderFinancialPillarsPlot();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _appState.StateChanged -= OnAppStateChanged;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReportsViewModel.CycleComparison))
            Dispatcher.InvokeAsync(RenderCycleComparisonPlot);
        else if (e.PropertyName == nameof(ReportsViewModel.IntelligenceSnapshot))
            Dispatcher.InvokeAsync(RenderLifecyclePlot);
        else if (e.PropertyName == nameof(ReportsViewModel.WhatIfResult))
            Dispatcher.InvokeAsync(RenderWhatIfPlot);
        else if (e.PropertyName is nameof(ReportsViewModel.PillarsFloorValue)
                 or nameof(ReportsViewModel.PillarsNetCashValue)
                 or nameof(ReportsViewModel.PillarsNetProfitValue)
                 or nameof(ReportsViewModel.PillarsGameyaDebtValue))
            Dispatcher.InvokeAsync(RenderFinancialPillarsPlot);
    }

    private void OnAppStateChanged()
    {
        Dispatcher.InvokeAsync(() =>
        {
            RenderCycleComparisonPlot();
            RenderLifecyclePlot();
            RenderWhatIfPlot();
            RenderFinancialPillarsPlot();
        });
    }

    private void RenderFinancialPillarsPlot()
    {
        if (FinancialPillarsPlot == null) return;
        var plt = FinancialPillarsPlot.Plot;
        plt.Clear();
        ScottPlotThemeHelper.ApplyTheme(FinancialPillarsPlot, _appState.IsDarkTheme);

        var values = new[]
        {
            (double)_vm.PillarsFloorValue,
            (double)_vm.PillarsNetCashValue,
            (double)_vm.PillarsNetProfitValue,
            (double)_vm.PillarsGameyaDebtValue
        };
        var labels = new[] { "الأرضية", "الكاش", "الربح", "الجمعية" };
        var posColors = new[] { "#38BDF8", "#06B6D4", "#10B981", "#F59E0B" };

        var bars = new List<ScottPlot.Bar>(4);
        var ticks = new List<ScottPlot.Tick>(4);
        for (int i = 0; i < 4; i++)
        {
            var hex = values[i] < 0 ? "#EF4444" : posColors[i];
            bars.Add(new ScottPlot.Bar
            {
                Position = i,
                Value = values[i],
                FillColor = ScottPlot.Color.FromHex(hex)
            });
            ticks.Add(new ScottPlot.Tick(i, labels[i]));
        }

        plt.Add.Bars(bars);
        plt.Add.HorizontalLine(0, width: 1.2f, color: ScottPlot.Color.FromHex("#64748B"));
        plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks.ToArray());
        plt.Axes.AutoScale();
        FinancialPillarsPlot.Refresh();
    }

    private void RenderLifecyclePlot()
    {
        var plt = LifecycleCurvePlot.Plot;
        plt.Clear();
        ScottPlotThemeHelper.ApplyTheme(LifecycleCurvePlot, _appState.IsDarkTheme);

        var snap = _vm.IntelligenceSnapshot;
        if (snap == null || snap.Projection.CurvePoints.Count == 0)
        {
            LifecycleCurvePlot.Refresh();
            return;
        }

        double[] days = snap.Projection.CurvePoints.Select(p => (double)p.DayIndex).ToArray();
        double[] actual = snap.Projection.CurvePoints.Select(p => (double)p.ActualCumulativeSales).ToArray();
        double[] baseline = snap.Projection.CurvePoints.Select(p => (double)p.HistoricalBaselineSales).ToArray();

        if (!snap.Projection.IsColdStartLearning)
        {
            var sBase = plt.Add.Scatter(days, baseline);
            sBase.Color = ScottPlot.Color.FromHex("#94A3B8");
            sBase.LineWidth = 2.0f;
            sBase.LinePattern = ScottPlot.LinePattern.Dashed;
            sBase.LegendText = "المتوسط التاريخي";
        }

        var sActual = plt.Add.Scatter(days, actual);
        sActual.Color = ScottPlot.Color.FromHex("#10B981");
        sActual.LineWidth = 2.6f;
        sActual.MarkerSize = 5;
        sActual.LegendText = "مبيعات الدورة";

        if (snap.CashAnomalies.Count > 0)
        {
            double[] anomX = snap.CashAnomalies.Select(a => (double)a.DayIndex).ToArray();
            double[] anomY = snap.CashAnomalies.Select(a =>
            {
                var pt = snap.Projection.CurvePoints.FirstOrDefault(p => p.DayIndex == a.DayIndex);
                return pt != null ? (double)pt.ActualCumulativeSales : 0d;
            }).ToArray();
            var anomMarkers = plt.Add.Markers(anomX, anomY);
            anomMarkers.Color = ScottPlot.Color.FromHex("#EF4444");
            anomMarkers.MarkerSize = 9;
            anomMarkers.LegendText = "انحراف نقدي";
        }

        plt.ShowLegend(ScottPlot.Alignment.UpperLeft);
        plt.Axes.AutoScale();
        LifecycleCurvePlot.Refresh();
    }

    private void RenderWhatIfPlot()
    {
        var plt = WhatIfSimulatorPlot.Plot;
        plt.Clear();
        ScottPlotThemeHelper.ApplyTheme(WhatIfSimulatorPlot, _appState.IsDarkTheme);

        var sim = _vm.WhatIfResult;
        if (sim == null || sim.DayIndices.Count == 0)
        {
            WhatIfSimulatorPlot.Refresh();
            return;
        }

        double[] days = sim.DayIndices.Select(d => (double)d).ToArray();
        var sBase = plt.Add.Scatter(days, sim.BaselineCumulativeProfit.ToArray());
        sBase.Color = ScottPlot.Color.FromHex("#64748B");
        sBase.LineWidth = 1.8f;
        sBase.LinePattern = ScottPlot.LinePattern.Dashed;
        sBase.LegendText = "الأساس";

        var sSim = plt.Add.Scatter(days, sim.SimulatedCumulativeProfit.ToArray());
        sSim.Color = ScottPlot.Color.FromHex("#38BDF8");
        sSim.LineWidth = 2.4f;
        sSim.LegendText = "المحاكاة";

        plt.ShowLegend(ScottPlot.Alignment.UpperLeft);
        plt.Axes.AutoScale();
        WhatIfSimulatorPlot.Refresh();
    }

    private void RenderCycleComparisonPlot()
    {
        var plt = CycleComparisonPlot.Plot;
        plt.Clear();
        ScottPlotThemeHelper.ApplyTheme(CycleComparisonPlot, _appState.IsDarkTheme);

        var rows = _vm.CycleComparison?.Cycles;
        if (rows == null || rows.Count == 0)
        {
            CycleComparisonPlot.Refresh();
            return;
        }

        var bars = new List<ScottPlot.Bar>();
        var ticks = new List<ScottPlot.Tick>();
        var salesColor = ScottPlot.Color.FromHex("#38BDF8");
        var profitColor = ScottPlot.Color.FromHex("#10B981");
        var wasteColor = ScottPlot.Color.FromHex("#EF4444");

        for (int i = 0; i < rows.Count; i++)
        {
            double x = i * 4.0;
            bars.Add(new ScottPlot.Bar { Position = x + 0, Value = (double)rows[i].TotalSales, FillColor = salesColor });
            bars.Add(new ScottPlot.Bar { Position = x + 1, Value = (double)rows[i].NetProfit, FillColor = profitColor });
            bars.Add(new ScottPlot.Bar { Position = x + 2, Value = (double)rows[i].WasteAmount, FillColor = wasteColor });
            ticks.Add(new ScottPlot.Tick(x + 1, $"د{i + 1} ({rows[i].ActiveDaysCount}ي)"));
        }

        plt.Add.Bars(bars);
        plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks.ToArray());

        plt.Legend.IsVisible = true;
        plt.Legend.ManualItems.Clear();
        plt.Legend.ManualItems.Add(new ScottPlot.LegendItem { LabelText = "المبيعات", FillColor = salesColor });
        plt.Legend.ManualItems.Add(new ScottPlot.LegendItem { LabelText = "صافي الربح", FillColor = profitColor });
        plt.Legend.ManualItems.Add(new ScottPlot.LegendItem { LabelText = "الهالك", FillColor = wasteColor });
        plt.ShowLegend(ScottPlot.Alignment.UpperLeft);

        plt.Axes.Margins(bottom: 0);
        plt.Axes.AutoScale();
        CycleComparisonPlot.Refresh();
    }

    private void ExportComparisonChartPng_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("حفظ مخطط مقارنة الدورات PNG", "PNG Image|*.png",
            $"CycleComparisonChart_{DateTime.Today:yyyyMMdd}.png",
            path => CycleComparisonPlot.Plot.SavePng(path, 1200, 620));

    public Task LoadAsync() => _vm.LoadAsync();

    private void ShowRevenueDetailsColsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ColRevGameyaCost == null || ColRevExternal == null || ColRevExpenses == null ||
            ColRevReturns == null || ColRevGameyaPay == null) return;
        var vis = ShowRevenueDetailsColsCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ColRevGameyaCost.Visibility = vis;
        ColRevExternal.Visibility = vis;
        ColRevExpenses.Visibility = vis;
        ColRevReturns.Visibility = vis;
        ColRevGameyaPay.Visibility = vis;
    }

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        if (string.Equals(navigationParameter, "Intelligence", StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(() => ReportsTabControl.SelectedIndex = 4);
        }
    }

    public Task ExecuteSaveShortcutAsync() => Task.CompletedTask;
    public void ExecuteCancelOrEscape() { }

    private void RunSafeExport(string title, string filter, string defaultFileName, Action<string> exportAction)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = title,
                Filter = filter,
                FileName = defaultFileName
            };
            if (dlg.ShowDialog() == true)
            {
                exportAction(dlg.FileName);
                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
                _appState.ShowToast("تم تصدير التقرير بنجاح.");
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر التصدير (تحقق من عدم فتح الملف): {ex.Message}", isError: true);
        }
    }

    private void ExportDailyRevenuePdf_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("حفظ تقرير الإيراد اليومي الشهري PDF", "PDF Document|*.pdf",
            $"DailyRevenue_{_vm.DailyRevenueReport.MonthLabel}.pdf",
            path => ReportExportService.ExportMonthlyDailyRevenuePdf(_vm.DailyRevenueReport, _vm.GetBuffetTitle(), path));

    private void ExportDailyRevenueExcel_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("تصدير تقرير الإيراد اليومي Excel", "Excel Workbook|*.xlsx",
            $"DailyRevenue_{_vm.DailyRevenueReport.MonthLabel}.xlsx",
            path => ReportExportService.ExportMonthlyDailyRevenueExcel(_vm.DailyRevenueReport, path));

    private void ExportGeneralProfitPdf_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("حفظ تقرير الأرباح العام PDF", "PDF Document|*.pdf",
            $"GeneralProfit_{_vm.ProfitFromDate:yyyyMMdd}_{_vm.ProfitToDate:yyyyMMdd}.pdf",
            path => ReportExportService.ExportGeneralProfitPdf(_vm.GeneralProfitReport, _vm.GetBuffetTitle(), path, _vm.PreviousCycleComparison));

    private void ExportGeneralProfitExcel_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("تصدير تقرير الأرباح العام Excel", "Excel Workbook|*.xlsx",
            $"GeneralProfit_{_vm.ProfitFromDate:yyyyMMdd}_{_vm.ProfitToDate:yyyyMMdd}.xlsx",
            path => ReportExportService.ExportGeneralProfitExcel(_vm.GeneralProfitReport, path, _vm.PreviousCycleComparison));

    private void ExportGameyaPdf_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("حفظ كشف حساب الجمعية PDF", "PDF Document|*.pdf",
            $"GameyaStatement_{DateTime.Today:yyyyMMdd}.pdf",
            path => ReportExportService.ExportGameyaStatementPdf(_vm.GameyaStatement, _vm.GetBuffetTitle(), path));

    private void ExportGameyaExcel_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("تصدير كشف حساب الجمعية Excel", "Excel Workbook|*.xlsx",
            $"GameyaStatement_{DateTime.Today:yyyyMMdd}.xlsx",
            path => ReportExportService.ExportGameyaStatementExcel(_vm.GameyaStatement, path));

    private void ExportComparisonPdf_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("حفظ مقارنة الدورات PDF", "PDF Document|*.pdf",
            $"CycleComparison_{DateTime.Today:yyyyMMdd}.pdf",
            path => ReportExportService.ExportCycleComparisonPdf(_vm.CycleComparison, _vm.GetBuffetTitle(), path));

    private void ExportComparisonExcel_Click(object sender, RoutedEventArgs e) =>
        RunSafeExport("تصدير مقارنة الدورات Excel", "Excel Workbook|*.xlsx",
            $"CycleComparison_{DateTime.Today:yyyyMMdd}.xlsx",
            path => ReportExportService.ExportCycleComparisonExcel(_vm.CycleComparison, path));
}
