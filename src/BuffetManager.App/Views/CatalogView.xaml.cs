using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Services;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class CatalogView : UserControl, IAsyncLoadable
{
    private readonly CatalogViewModel _vm;

    public CatalogView(CatalogViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    private void ReorderGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(() => _vm.RefreshOrderTotalCostCommand.Execute(null));
    }

    private void ExportGameyaOrderPdf_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "تصدير مقترح طلبية الجمعية PDF",
            Filter = "PDF Document|*.pdf",
            FileName = $"GameyaReorder_{DateTime.Today:yyyyMMdd}.pdf"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportGameyaOrderPdf(_vm.ReorderSuggestions, _vm.GetBuffetTitle(), _vm.TargetCycleDays, dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }

    private void ExportGameyaOrderExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "تصدير مقترح طلبية الجمعية Excel",
            Filter = "Excel Workbook|*.xlsx",
            FileName = $"GameyaReorder_{DateTime.Today:yyyyMMdd}.xlsx"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExportService.ExportGameyaOrderExcel(_vm.ReorderSuggestions, _vm.TargetCycleDays, dlg.FileName);
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
    }
}
