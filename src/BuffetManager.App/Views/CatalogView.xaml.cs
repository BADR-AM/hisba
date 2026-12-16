using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views.Wizards;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class CatalogView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly CatalogViewModel _vm;
    private readonly AppStateService _appState;

    private CatalogItem? _selectedChartItem;

    public CatalogView(CatalogViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) => _appState.StateChanged += OnAppStateChanged;
        Unloaded += (_, _) => _appState.StateChanged -= OnAppStateChanged;
    }

    private void OnAppStateChanged()
    {
        if (_selectedChartItem != null)
            _ = Dispatcher.InvokeAsync(() => RenderPriceHistoryChartAsync(_selectedChartItem));
    }

    private async void CatalogDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CatalogDataGrid.SelectedItem is CatalogItem item)
        {
            _selectedChartItem = item;
            await RenderPriceHistoryChartAsync(item);
        }
        else
        {
            _selectedChartItem = null;
            PriceChartCard.Visibility = Visibility.Collapsed;
        }
    }

    private async Task RenderPriceHistoryChartAsync(CatalogItem item)
    {
        try
        {
            var history = await _vm.GetPriceHistoryForItemAsync(item.Id);
            PriceChartHeader.Text = $"تطور سعر: {item.Name}";

            var plt = PriceSparklinePlot.Plot;
            plt.Clear();
            ScottPlotThemeHelper.ApplyTheme(PriceSparklinePlot, _appState.IsDarkTheme);

            if (history.Count == 0)
            {
                double[] xs = { 0, 1 };
                double[] cost = { (double)item.DefaultCostPrice, (double)item.DefaultCostPrice };
                double[] sell = { (double)item.DefaultSellPrice, (double)item.DefaultSellPrice };
                var s1 = plt.Add.Scatter(xs, cost);
                s1.Color = ScottPlot.Color.FromHex("#F59E0B");
                s1.LineWidth = 2.2f;
                s1.LegendText = "Cost";
                var s2 = plt.Add.Scatter(xs, sell);
                s2.Color = ScottPlot.Color.FromHex("#10B981");
                s2.LineWidth = 2.2f;
                s2.LegendText = "Sell";
                PriceChartSubtext.Text = "السعر الافتراضي الحالي (لم تُسجل تغيرات سابقة)";
            }
            else
            {
                var dates = history.Select(h => h.RecordedAt.ToOADate()).ToArray();
                if (dates.Length == 1)
                {
                    dates = [dates[0] - 0.5, dates[0] + 0.5];
                }
                double[] costs = history.Count == 1
                    ? [(double)history[0].CostPrice, (double)history[0].CostPrice]
                    : history.Select(h => (double)h.CostPrice).ToArray();
                double[] sells = history.Count == 1
                    ? [(double)history[0].PackSellPrice, (double)history[0].PackSellPrice]
                    : history.Select(h => (double)h.PackSellPrice).ToArray();

                var scCost = plt.Add.Scatter(dates, costs);
                scCost.Color = ScottPlot.Color.FromHex("#F59E0B");
                scCost.LineWidth = 2.4f;
                scCost.MarkerSize = 6;
                scCost.LegendText = "Cost";

                var scSell = plt.Add.Scatter(dates, sells);
                scSell.Color = ScottPlot.Color.FromHex("#10B981");
                scSell.LineWidth = 2.4f;
                scSell.MarkerSize = 6;
                scSell.LegendText = "Sell";

                plt.Axes.DateTimeTicksBottom();
                PriceChartSubtext.Text = $"عدد التغيرات المسجلة: {history.Count}";
            }

            plt.ShowLegend(ScottPlot.Alignment.UpperLeft);
            plt.Axes.AutoScale();
            PriceSparklinePlot.Refresh();
            PriceChartCard.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("CatalogView.RenderPriceChart", ex.Message);
        }
    }

    public Task LoadAsync() => _vm.LoadAsync();

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(navigationParameter, "PriceSpike", StringComparison.OrdinalIgnoreCase))
            {
                CatalogTabs.SelectedIndex = 0;
                _vm.ShowOnlyPriceSpike = true;
                _appState.ShowToast("تمت التصفية على الأصناف التي ارتفعت تكلفة شرائها مؤخراً.");
            }
            else if (string.Equals(navigationParameter, "Reorder", StringComparison.OrdinalIgnoreCase))
            {
                CatalogTabs.SelectedIndex = 2;
            }
        });
    }

    public Task ExecuteSaveShortcutAsync() => Task.CompletedTask;

    public void ExecuteCancelOrEscape()
    {
        _vm.SearchText = string.Empty;
    }

    private void NewItemWizard_Click(object sender, RoutedEventArgs e)
    {
        _vm.ClearItemForm();
        OpenItemWizard();
    }

    private void ExportBarcodeLabelsPdf_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_vm.Items.Count == 0)
            {
                _appState.ShowToast("لا توجد أصناف معروضة لطباعة ملصقات الباركود.", isError: true);
                return;
            }
            var dlg = new SaveFileDialog
            {
                Title = "حفظ ملصقات باركود الأصناف PDF",
                Filter = "PDF Document|*.pdf",
                FileName = $"Hisba_Barcodes_{DateTime.Today:yyyyMMdd}.pdf"
            };
            if (dlg.ShowDialog() == true)
            {
                ReportExportService.ExportBarcodeLabelsPdf(_vm.Items, _vm.GetBuffetTitle(), dlg.FileName);
                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
                _appState.ShowToast("تم إنشاء ملف ملصقات الباركود بصيغة PDF بنجاح.");
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر إنشاء ملصقات الباركود: {ex.Message}", isError: true);
        }
    }

    private async void ImportFromInvoiceAi_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "اختر صورة فاتورة أو أكثر لقراءة أصنافها وإضافتها للكتالوج",
                Filter = "صور الفواتير|*.jpg;*.jpeg;*.png;*.webp;*.bmp|كل الملفات|*.*",
                Multiselect = true
            };
            if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;

            int totalAdded = 0, totalUpdated = 0;
            foreach (var filePath in dlg.FileNames)
            {
                var (ok, missingKey, reviewVm, message) = await _vm.PrepareCatalogImportFromInvoiceAsync(filePath);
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
                    continue;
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
                        totalAdded += importResult.AddedCount;
                        totalUpdated += importResult.UpdatedCount;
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
            if (dlg.FileNames.Length > 1 && (totalAdded > 0 || totalUpdated > 0))
            {
                _appState.ShowToast($"اكتمل الاستيراد المجمّع: +{totalAdded} صنف جديد، وتحديث {totalUpdated}.");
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

    private async void DeleteItemConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is CatalogItem item)
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var confirm = MessageBox.Show(
                    $"هل أنت متأكد من حذف الصنف «{item.Name}» من الكتالوج؟",
                    "تأكيد الحذف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                if (confirm == MessageBoxResult.Yes)
                    await _vm.DeleteItemCommand.ExecuteAsync(item);
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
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

    private async void CreateInvoiceDraftFromReorder_Click(object sender, RoutedEventArgs e)
    {
        if (_appState.IsModalDialogOpen) return;
        try
        {
            var invVm = App.Services.GetRequiredService<InvoicesViewModel>();
            await invVm.LoadAsync();
            invVm.PopulateFromReorderSuggestions(_vm.ReorderSuggestions);
            if (invVm.Lines.Count == 0)
            {
                _appState.ShowToast("لا توجد أصناف بكميات مقترحة أكبر من صفر لتحويلها لمسودة فاتورة.", isError: true);
                return;
            }

            _appState.IsModalDialogOpen = true;
            try
            {
                var dlg = new InvoiceWizardDialog(invVm, _appState, initialStep: 2)
                {
                    Owner = Window.GetWindow(this)
                };
                if (dlg.ShowDialog() == true)
                    await _vm.LoadAsync();
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CatalogView.ReorderToDraft", "Failed converting reorder suggestions to draft invoice", ex);
            _appState.ShowToast($"تعذر فتح مسودة الفاتورة: {ex.Message}", isError: true);
        }
    }

    private async void DeleteCategoryConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ItemCategory cat)
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var confirm = MessageBox.Show(
                    $"هل أنت متأكد من حذف المجموعة «{cat.Name}»؟",
                    "تأكيد الحذف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                if (confirm == MessageBoxResult.Yes)
                    await _vm.DeleteCategoryCommand.ExecuteAsync(cat);
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
    }

    private async void DeleteSupplierConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Supplier sup)
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var confirm = MessageBox.Show(
                    $"هل أنت متأكد من حذف المورد «{sup.Name}»؟",
                    "تأكيد الحذف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                if (confirm == MessageBoxResult.Yes)
                    await _vm.DeleteSupplierCommand.ExecuteAsync(sup);
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
    }

    private void ReorderGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(() => _vm.RefreshOrderTotalCostCommand.Execute(null));
    }

    private void ExportGameyaOrderPdf_Click(object sender, RoutedEventArgs e)
    {
        try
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
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر تصدير ملف PDF: {ex.Message}", isError: true);
        }
    }

    private void ExportGameyaOrderExcel_Click(object sender, RoutedEventArgs e)
    {
        try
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
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر تصدير ملف Excel: {ex.Message}", isError: true);
        }
    }
}
