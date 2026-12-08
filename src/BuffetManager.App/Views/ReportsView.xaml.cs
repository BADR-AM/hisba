using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Services;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class ReportsView : UserControl, IAsyncLoadable
{
    private readonly ReportsViewModel _vm;

    public ReportsView(ReportsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    private void ExportDailyRevenuePdf_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "حفظ تقرير الإيراد اليومي الشهري PDF",
            Filter = "PDF Document|*.pdf",
            FileName = $"DailyRevenue_{_vm.DailyRevenueReport.MonthLabel}.pdf"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportMonthlyDailyRevenuePdf(_vm.DailyRevenueReport, _vm.GetBuffetTitle(), dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportDailyRevenueExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "تصدير تقرير الإيراد اليومي Excel",
            Filter = "Excel Workbook|*.xlsx",
            FileName = $"DailyRevenue_{_vm.DailyRevenueReport.MonthLabel}.xlsx"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportMonthlyDailyRevenueExcel(_vm.DailyRevenueReport, dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportGeneralProfitPdf_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "حفظ تقرير الأرباح العام PDF",
            Filter = "PDF Document|*.pdf",
            FileName = $"GeneralProfit_{_vm.ProfitFromDate:yyyyMMdd}_{_vm.ProfitToDate:yyyyMMdd}.pdf"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportGeneralProfitPdf(_vm.GeneralProfitReport, _vm.GetBuffetTitle(), dlg.FileName, _vm.PreviousCycleComparison);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportGeneralProfitExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "تصدير تقرير الأرباح العام Excel",
            Filter = "Excel Workbook|*.xlsx",
            FileName = $"GeneralProfit_{_vm.ProfitFromDate:yyyyMMdd}_{_vm.ProfitToDate:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportGeneralProfitExcel(_vm.GeneralProfitReport, dlg.FileName, _vm.PreviousCycleComparison);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportGameyaPdf_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "حفظ كشف حساب الجمعية PDF",
            Filter = "PDF Document|*.pdf",
            FileName = $"GameyaStatement_{DateTime.Today:yyyyMMdd}.pdf"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportGameyaStatementPdf(_vm.GameyaStatement, _vm.GetBuffetTitle(), dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportGameyaExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "تصدير كشف حساب الجمعية Excel",
            Filter = "Excel Workbook|*.xlsx",
            FileName = $"GameyaStatement_{DateTime.Today:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportGameyaStatementExcel(_vm.GameyaStatement, dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportComparisonPdf_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "حفظ مقارنة الدورات PDF",
            Filter = "PDF Document|*.pdf",
            FileName = $"CycleComparison_{DateTime.Today:yyyyMMdd}.pdf"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportCycleComparisonPdf(_vm.CycleComparison, _vm.GetBuffetTitle(), dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportComparisonExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "تصدير مقارنة الدورات Excel",
            Filter = "Excel Workbook|*.xlsx",
            FileName = $"CycleComparison_{DateTime.Today:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportCycleComparisonExcel(_vm.CycleComparison, dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }
}
