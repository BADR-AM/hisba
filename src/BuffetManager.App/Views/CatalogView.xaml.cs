using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views.Wizards;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class CatalogView : UserControl, IAsyncLoadable
{
    private readonly CatalogViewModel _vm;
    private readonly AppStateService _appState;

    public CatalogView(CatalogViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    private void NewItemWizard_Click(object sender, RoutedEventArgs e)
    {
        _vm.ClearItemForm();
        OpenItemWizard();
    }

    private async void ImportFromInvoiceAi_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "اختر صورة فاتورة لقراءة أصنافها وإضافتها للكتالوج",
                Filter = "صور الفواتير|*.jpg;*.jpeg;*.png;*.webp;*.bmp|كل الملفات|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            var (ok, missingKey, reviewVm, message) = await _vm.PrepareCatalogImportFromInvoiceAsync(dlg.FileName);
            if (missingKey)
            {
                var goSettings = MessageBox.Show(
                    "لم يتم إضافة مفتاح Gemini API المجاني بعد.\nهل تريد الانتقال إلى الإعدادات لإضافته وتفعيل القراءة الذكية؟",
                    "تفعيل القراءة الذكية",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information,
                    MessageBoxResult.Yes,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                if (goSettings == MessageBoxResult.Yes)
                    _appState.RequestNavigate("settings");
                return;
            }

            if (!ok || reviewVm == null)
            {
                _appState.ShowToast(message, isError: true);
                return;
            }

            _appState.IsModalDialogOpen = true;
            try
            {
                var reviewDlg = new InvoiceScanReviewDialog(reviewVm)
                {
                    Owner = Window.GetWindow(this)
                };
                if (reviewDlg.ShowDialog() == true)
                {
                    var importResult = await reviewVm.ImportCheckedLinesToCatalogAsync();
                    await _vm.LoadAsync();
                    var summary = $"تم استيراد {importResult.AddedCount} صنفاً جديداً للكتالوج" +
                                  (importResult.UpdatedCount > 0 ? $"، وتحديث {importResult.UpdatedCount}" : string.Empty) +
                                  (importResult.SkippedCount > 0 ? $"، وتخطي {importResult.SkippedCount} موجود مسبقاً." : ".");
                    _appState.ShowToast(summary);
                }
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر استيراد الأصناف من الفاتورة: {ex.Message}", isError: true);
        }
    }

    private void EditItemWizard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is CatalogItem item)
        {
            _vm.EditItem(item);
            OpenItemWizard();
        }
    }

    private void OpenItemWizard()
    {
        if (_appState.IsModalDialogOpen) return;
        _appState.IsModalDialogOpen = true;
        try
        {
            var dlg = new CatalogItemWizardDialog(_vm)
            {
                Owner = Window.GetWindow(this)
            };
            dlg.ShowDialog();
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }
    }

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
            _appState.ShowToast("تم تصدير طلبية الجمعية بصيغة PDF.");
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
            _appState.ShowToast("تم تصدير طلبية الجمعية بصيغة Excel.");
        }
    }
}
