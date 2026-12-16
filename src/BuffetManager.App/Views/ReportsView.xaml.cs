using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Helpers;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Services;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class ReportsView : UserControl, IAsyncLoadable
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
        _vm.PropertyChanged += OnVmPropertyChanged;
        _appState.StateChanged += OnAppStateChanged;
        RenderCycleComparisonPlot();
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
    }

    private void OnAppStateChanged() => Dispatcher.InvokeAsync(RenderCycleComparisonPlot);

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
            ticks.Add(new ScottPlot.Tick(x + 1, $"C{i + 1} ({rows[i].ActiveDaysCount}d)"));
        }

        plt.Add.Bars(bars);
        plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(ticks.ToArray());

        plt.Legend.IsVisible = true;
        plt.Legend.ManualItems.Clear();
        plt.Legend.ManualItems.Add(new ScottPlot.LegendItem { LabelText = "Sales", FillColor = salesColor });
        plt.Legend.ManualItems.Add(new ScottPlot.LegendItem { LabelText = "Net Profit", FillColor = profitColor });
        plt.Legend.ManualItems.Add(new ScottPlot.LegendItem { LabelText = "Waste", FillColor = wasteColor });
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
