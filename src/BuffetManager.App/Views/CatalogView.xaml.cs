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
    private readonly IDialogService _dialogs;

    private CatalogItem? _selectedChartItem;

    public CatalogView(CatalogViewModel vm, AppStateService appState, IDialogService dialogs)
    {
        _vm = vm;
        _appState = appState;
        _dialogs = dialogs;
        DataContext = vm;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void ShowExtraCatalogColsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ColBarcode == null || ColSupplier == null || ColMinStock == null) return;
        var vis = ShowExtraCatalogColsCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ColBarcode.Visibility = vis;
        ColSupplier.Visibility = vis;
        ColMinStock.Visibility = vis;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _appState.StateChanged -= OnAppStateChanged;
        _appState.StateChanged += OnAppStateChanged;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _appState.StateChanged -= OnAppStateChanged;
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
                s1.LegendText = "التكلفة";
                var s2 = plt.Add.Scatter(xs, sell);
                s2.Color = ScottPlot.Color.FromHex("#10B981");
                s2.LineWidth = 2.2f;
                s2.LegendText = "البيع";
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
                scCost.LegendText = "التكلفة";

                var scSell = plt.Add.Scatter(dates, sells);
                scSell.Color = ScottPlot.Color.FromHex("#10B981");
                scSell.LineWidth = 2.4f;
                scSell.MarkerSize = 6;
                scSell.LegendText = "البيع";

                plt.Axes.DateTimeTicksBottom();
                PriceChartSubtext.Text = $"عدد التغيرات المسجلة: {history.Count}";
            }

            plt.ShowLegend(ScottPlot.Alignment.UpperLeft);
            plt.Axes.AutoScale();
            PriceChartCard.Visibility = Visibility.Visible;
            _ = Dispatcher.BeginInvoke(() => PriceSparklinePlot.Refresh(), System.Windows.Threading.DispatcherPriority.Loaded);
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
            else if (!string.IsNullOrWhiteSpace(navigationParameter))
            {
                CatalogTabs.SelectedIndex = 0;
                _vm.SearchText = navigationParameter.Trim();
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

    private void CatalogDataGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (CatalogDataGrid.SelectedItem is CatalogItem item)
        {
            _vm.EditItem(item);
            OpenItemWizard();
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

    private void OpenItemActionsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.Tag is not CatalogItem item)
            return;

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };

        var editItem = new MenuItem { Header = "تعديل بيانات الصنف", Tag = item };
        editItem.Click += EditItemWizard_Click;
        menu.Items.Add(editItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem
        {
            Header = "حذف الصنف",
            Tag = item,
            Foreground = TryFindResource("ErrorTextBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.IndianRed
        };
        deleteItem.Click += DeleteItemConfirm_Click;
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void OpenCategoryActionsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.Tag is not ItemCategory cat)
            return;

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };

        var editItem = new MenuItem { Header = "تعديل المجموعة" };
        editItem.Click += (_, _) => _vm.BeginEditCategoryCommand.Execute(cat);
        menu.Items.Add(editItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem
        {
            Header = "حذف المجموعة",
            Tag = cat,
            Foreground = TryFindResource("ErrorTextBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.IndianRed
        };
        deleteItem.Click += DeleteCategoryConfirm_Click;
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void OpenSupplierActionsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.Tag is not Supplier sup)
            return;

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };

        var editItem = new MenuItem { Header = "تعديل المورد" };
        editItem.Click += (_, _) => _vm.BeginEditSupplierCommand.Execute(sup);
        menu.Items.Add(editItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem
        {
            Header = "حذف المورد",
            Tag = sup,
            Foreground = TryFindResource("ErrorTextBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.IndianRed
        };
        deleteItem.Click += DeleteSupplierConfirm_Click;
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private async void DeleteItemConfirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is CatalogItem item &&
                _dialogs.Confirm($"هل أنت متأكد من حذف الصنف «{item.Name}» من الكتالوج؟", "تأكيد الحذف", MessageBoxImage.Warning))
            {
                await _vm.DeleteItemCommand.ExecuteAsync(item);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر حذف الصنف: {ex.Message}", isError: true);
        }
    }

    private void OpenItemWizard()
    {
        var result = _dialogs.ShowModal(() => new CatalogItemWizardDialog(_vm), Window.GetWindow(this));
        if (result != true)
            _vm.ClearItemForm();
    }

    private async void CreateInvoiceDraftFromReorder_Click(object sender, RoutedEventArgs e)
    {
        if (_appState.IsModalDialogOpen) return;
        try
        {
            using var scope = App.Services.CreateScope();
            var invVm = scope.ServiceProvider.GetRequiredService<InvoicesViewModel>();
            await invVm.LoadAsync();
            invVm.PopulateFromReorderSuggestions(_vm.ReorderSuggestions);
            if (invVm.Lines.Count == 0)
            {
                _appState.ShowToast("لا توجد أصناف بكميات مقترحة أكبر من صفر لتحويلها لمسودة فاتورة.", isError: true);
                return;
            }

            if (_dialogs.ShowModal(() => new InvoiceWizardDialog(invVm, _appState, initialStep: 2), Window.GetWindow(this)) == true)
                await _vm.LoadAsync();
        }
        catch (Exception ex)
        {
            AppLogger.LogError("CatalogView.ReorderToDraft", "Failed converting reorder suggestions to draft invoice", ex);
            _appState.ShowToast($"تعذر فتح مسودة الفاتورة: {ex.Message}", isError: true);
        }
    }

    private async void DeleteCategoryConfirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is ItemCategory cat &&
                _dialogs.Confirm($"هل أنت متأكد من حذف المجموعة «{cat.Name}»؟", "تأكيد الحذف", MessageBoxImage.Warning))
            {
                await _vm.DeleteCategoryCommand.ExecuteAsync(cat);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر حذف المجموعة: {ex.Message}", isError: true);
        }
    }

    private async void DeleteSupplierConfirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is Supplier sup &&
                _dialogs.Confirm($"هل أنت متأكد من حذف المورد «{sup.Name}»؟", "تأكيد الحذف", MessageBoxImage.Warning))
            {
                await _vm.DeleteSupplierCommand.ExecuteAsync(sup);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر حذف المورد: {ex.Message}", isError: true);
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
