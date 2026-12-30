using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class InvoiceWizardDialog : FluentWindow
{
    private readonly InvoicesViewModel _vm;
    private readonly AppStateService _appState;
    private readonly Func<string, Task<bool>>? _scanCallbackAsync;
    private int _step = 1;
    private bool _isSaving;

    public InvoiceWizardDialog(
        InvoicesViewModel vm,
        AppStateService appState,
        int initialStep = 1,
        Func<string, Task<bool>>? scanCallbackAsync = null)
    {
        _vm = vm;
        _appState = appState;
        _scanCallbackAsync = scanCallbackAsync;
        DataContext = vm;
        InitializeComponent();

        WizardTitleBar.Title = vm.EditingInvoiceId > 0
            ? $"معالج تعديل الفاتورة رقم #{vm.EditingInvoiceId}"
            : "معالج تسجيل فاتورة جديدة";

        Loaded += (_, _) =>
        {
            SyncSourceCards();
            SyncPricingCards();
            WizItemSuggestBox.ItemsSource = _vm.FilterCatalogItems(string.Empty);
            _vm.ValidationFailedFocusRequested += OnValidationFailedFocusRequested;
            GoToStep(initialStep);
        };
        Unloaded += (_, _) => _vm.ValidationFailedFocusRequested -= OnValidationFailedFocusRequested;
    }

    private void OnValidationFailedFocusRequested(int lineIndex, string key)
    {
        WizardErrorText.Text = _vm.StatusMessage;
        if (lineIndex < 0 && !string.IsNullOrWhiteSpace(key))
            WizardErrorText.Text = key;

        if (string.Equals(key, "QuickItemName", StringComparison.Ordinal))
            WizItemSuggestBox.Focus();
        else if (string.Equals(key, "QuickQty", StringComparison.Ordinal))
            WizQtyBox.Focus();
        else if (lineIndex >= 0 || string.Equals(key, "Lines", StringComparison.Ordinal))
        {
            GoToStep(2);
            WizItemSuggestBox.Focus();
        }
    }

    private void GoToStep(int step)
    {
        _step = Math.Clamp(step, 1, 3);
        WizardErrorText.Text = string.Empty;

        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;

        PrevBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = _step < 3 ? Visibility.Visible : Visibility.Collapsed;
        SaveBtn.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        SavePdfBtn.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        SaveAddAnotherBtn.Visibility = _step == 3 && _vm.EditingInvoiceId == 0 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Content = _step == 1 ? "التالي: الأصناف" : "التالي: المراجعة";

        UpdateStepCircle(Step1Circle, null, _step >= 1);
        UpdateStepCircle(Step2Circle, Step2CircleText, _step >= 2);
        UpdateStepCircle(Step3Circle, Step3CircleText, _step >= 3);

        if (_step == 2)
        {
            Dispatcher.BeginInvoke(() => WizItemSuggestBox.Focus());
        }
    }

    private static void UpdateStepCircle(Border circle, System.Windows.Controls.TextBlock? label, bool active)
    {
        circle.Background = active
            ? (Application.Current?.TryFindResource("AccentEmeraldButtonBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57)))
            : Brushes.Transparent;
        if (label != null)
        {
            label.Foreground = active
                ? Brushes.White
                : (Application.Current?.Resources["PrimaryTextBrush"] as Brush ?? Brushes.White);
        }
    }

    private void SyncSourceCards()
    {
        CardGameya.IsChecked = _vm.SourceType == InvoiceSourceType.Gameya;
        CardExtGoods.IsChecked = _vm.SourceType == InvoiceSourceType.ExternalGoods;
        CardExtExp.IsChecked = _vm.SourceType == InvoiceSourceType.ExternalExpense;
    }

    private void SyncPricingCards()
    {
        ModeUnitBtn.IsChecked = _vm.QuickPricingMode == PricingMode.UnitBased;
        ModeDirectBtn.IsChecked = _vm.QuickPricingMode == PricingMode.DirectPrice;
        ModeZeroBtn.IsChecked = _vm.QuickPricingMode == PricingMode.ConsumableZero;
    }

    private void SourceCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<InvoiceSourceType>(tag, out var src))
        {
            _vm.SourceType = src;
            SyncPricingCards();
        }
    }

    private void PricingCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<PricingMode>(tag, out var mode))
        {
            _vm.QuickPricingMode = mode;
        }
    }

    private void Step1Header_Click(object sender, MouseButtonEventArgs e) => GoToStep(1);
    private void Step2Header_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedSupplier == null)
        {
            WizardErrorText.Text = "يرجى اختيار المورد أولاً.";
            return;
        }
        GoToStep(2);
    }
    private void Step3Header_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm.Lines.Count == 0)
        {
            WizardErrorText.Text = "أضف صنفاً واحداً على الأقل قبل الانتقال للمراجعة.";
            GoToStep(2);
            return;
        }
        GoToStep(3);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => GoToStep(_step - 1);

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 1)
        {
            if (_vm.SelectedSupplier == null)
            {
                WizardErrorText.Text = "يرجى اختيار المورد أولاً.";
                return;
            }
            GoToStep(2);
        }
        else if (_step == 2)
        {
            if (_vm.Lines.Count == 0)
            {
                WizardErrorText.Text = "أضف صنفاً واحداً على الأقل للمتابعة.";
                WizItemSuggestBox.Focus();
                return;
            }
            GoToStep(3);
        }
    }

    private async Task<bool> ConfirmIfPotentialDuplicateAsync()
    {
        var dup = await _vm.FindDuplicateForCurrentFormAsync();
        if (dup == null) return true;

        var msg = $"توجد فاتورة مشابهة مسجلة مسبقاً في هذه الدورة (#{dup.Id}):\n" +
                  $"• التاريخ: {dup.InvoiceDate:yyyy-MM-dd}\n" +
                  $"• الإجمالي: {dup.TotalCost:N2} ج.م\n" +
                  (!string.IsNullOrWhiteSpace(dup.StatementNumber) ? $"• رقم البيان: {dup.StatementNumber}\n" : "") +
                  (!string.IsNullOrWhiteSpace(dup.ReceiptNumber) ? $"• رقم الإيصال: {dup.ReceiptNumber}\n" : "") +
                  "\nهل أنت متأكد من أن هذه فاتورة جديدة وتريد حفظها رغم التشابه؟";

        var ans = System.Windows.MessageBox.Show(
            msg,
            "تنبيه: احتمال تكرار فاتورة",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No,
            System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);

        return ans == System.Windows.MessageBoxResult.Yes;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        _isSaving = true;
        SaveBtn.IsEnabled = false;
        SavePdfBtn.IsEnabled = false;
        SaveAddAnotherBtn.IsEnabled = false;
        try
        {
            if (!await ConfirmIfPotentialDuplicateAsync())
                return;

            var saved = await _vm.SaveInvoiceCoreAsync();
            if (saved == null)
            {
                WizardErrorText.Text = _vm.StatusMessage;
                return;
            }
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            AppLogger.LogError("InvoiceWizard.Save", "Failed saving invoice", ex);
            WizardErrorText.Text = $"تعذر حفظ الفاتورة: {ex.Message}";
        }
        finally
        {
            _isSaving = false;
            SaveBtn.IsEnabled = true;
            SavePdfBtn.IsEnabled = true;
            SaveAddAnotherBtn.IsEnabled = true;
        }
    }

    private async void SaveAndAddAnother_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving || _vm.EditingInvoiceId > 0) return;
        _isSaving = true;
        SaveBtn.IsEnabled = false;
        SavePdfBtn.IsEnabled = false;
        SaveAddAnotherBtn.IsEnabled = false;
        try
        {
            if (!await ConfirmIfPotentialDuplicateAsync())
                return;

            var lastDate = _vm.InvoiceDate;
            var lastType = _vm.SourceType;
            var lastSupplier = _vm.SelectedSupplier;
            var saved = await _vm.SaveInvoiceCoreAsync();
            if (saved == null)
            {
                WizardErrorText.Text = _vm.StatusMessage;
                return;
            }

            _vm.ClearForm();
            _vm.InvoiceDate = lastDate;
            _vm.SourceType = lastType;
            if (lastSupplier != null)
                _vm.SelectedSupplier = _vm.Suppliers.FirstOrDefault(s => s.Id == lastSupplier.Id) ?? _vm.SelectedSupplier;
            SyncSourceCards();
            SyncPricingCards();
            GoToStep(_vm.SelectedSupplier != null ? 2 : 1);
            WizardErrorText.Text = string.Empty;
            _appState.ShowToast("تم حفظ الفاتورة — جاهز لإدخال الفاتورة التالية.");
        }
        catch (Exception ex)
        {
            AppLogger.LogError("InvoiceWizard.SaveAndAddAnother", "Failed saving invoice in sequential mode", ex);
            WizardErrorText.Text = $"تعذر حفظ الفاتورة: {ex.Message}";
        }
        finally
        {
            _isSaving = false;
            SaveBtn.IsEnabled = true;
            SavePdfBtn.IsEnabled = true;
            SaveAddAnotherBtn.IsEnabled = true;
        }
    }

    private async void SaveAndPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        _isSaving = true;
        SaveBtn.IsEnabled = false;
        SavePdfBtn.IsEnabled = false;
        SaveAddAnotherBtn.IsEnabled = false;
        try
        {
            if (!await ConfirmIfPotentialDuplicateAsync())
                return;

            var saved = await _vm.SaveInvoiceCoreAsync();
            if (saved == null)
            {
                WizardErrorText.Text = _vm.StatusMessage;
                return;
            }

            var dlg = new SaveFileDialog
            {
                Title = "حفظ بيان تربيح الفاتورة PDF",
                Filter = "PDF Document|*.pdf",
                FileName = $"Invoice_{saved.StatementNumber ?? saved.Id.ToString()}_{saved.InvoiceDate:yyyyMMdd}.pdf"
            };
            if (dlg.ShowDialog() == true)
            {
                var (debtBefore, debtAfter) = await _vm.ComputeHistoricalDebtRangeAsync(saved);
                ReportExportService.ExportInvoicePdf(
                    saved,
                    debtBefore,
                    debtAfter,
                    _appState.BuffetTitle,
                    dlg.FileName);
                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
            }

            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            AppLogger.LogError("InvoiceWizard.SaveAndPdf", "Failed saving or exporting invoice PDF", ex);
            WizardErrorText.Text = $"تعذر حفظ أو تصدير الفاتورة: {ex.Message}";
        }
        finally
        {
            _isSaving = false;
            SaveBtn.IsEnabled = true;
            SavePdfBtn.IsEnabled = true;
            SaveAddAnotherBtn.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Lines.Count > 0 && _vm.EditingInvoiceId == 0)
        {
            var res = System.Windows.MessageBox.Show(
                "توجد أصناف مضافة في هذه الفاتورة لم تُحفظ بعد. هل تريد إغلاق المعالج وتجاهلها؟",
                "تأكيد الإغلاق",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question,
                System.Windows.MessageBoxResult.No,
                System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
            if (res != System.Windows.MessageBoxResult.Yes)
                return;
        }
        DialogResult = false;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Cancel_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.S &&
                 (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (_step == 3 && _vm.EditingInvoiceId == 0)
                SaveAndAddAnother_Click(sender, e);
            else if (_vm.Lines.Count > 0 && _vm.EditingInvoiceId == 0)
            {
                GoToStep(3);
                SaveAndAddAnother_Click(sender, e);
            }
            else
                WizardErrorText.Text = "أضف بنداً واحداً على الأقل في الخطوة 2 قبل الحفظ.";
            e.Handled = true;
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (_step == 3)
                Save_Click(sender, e);
            else if (_vm.Lines.Count > 0)
            {
                GoToStep(3);
                Save_Click(sender, e);
            }
            else
                WizardErrorText.Text = "أضف بنداً واحداً على الأقل في الخطوة 2 قبل الحفظ.";
            e.Handled = true;
        }
    }

    private void AttachImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختر صورة الفاتورة",
            Filter = "صور الفواتير|*.jpg;*.jpeg;*.png;*.bmp;*.pdf|كل الملفات|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            _vm.ImagePath = BackupService.SaveAttachmentCopy(dlg.FileName);
            WizardErrorText.Text = "تم إرفاق صورة الفاتورة بنجاح.";
        }
    }

    private async void ScanFromWizard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "اختر صورة الفاتورة لقراءتها بالذكاء الاصطناعي",
                Filter = "صور الفواتير|*.jpg;*.jpeg;*.png;*.webp;*.bmp|كل الملفات|*.*"
            };
            if (dlg.ShowDialog() != true || _scanCallbackAsync == null) return;

            WizardErrorText.Text = string.Empty;
            bool imported = await _scanCallbackAsync(dlg.FileName);
            if (!IsLoaded || DialogResult == true) return;
            if (imported)
            {
                SyncSourceCards();
                GoToStep(2);
            }
            else
            {
                WizardErrorText.Text = _vm.StatusMessage;
            }
        }
        catch (Exception ex)
        {
            WizardErrorText.Text = $"تعذر تحليل صورة الفاتورة: {ex.Message}";
        }
    }

    private void WizItemSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            sender.ItemsSource = _vm.FilterCatalogItems(sender.Text);
        }
    }

    private void WizItemSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is CatalogItem item)
        {
            _vm.SelectedCatalogItem = item;
            SyncPricingCards();
            Dispatcher.BeginInvoke(() => EnterKeyTraversalBehavior.FocusControl(WizQtyBox));
        }
    }

    private void WizItemSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var query = string.IsNullOrWhiteSpace(args.QueryText) ? sender.Text : args.QueryText;
        ApplySuggestOrBarcodeMatch(sender, query);
        Dispatcher.BeginInvoke(() => EnterKeyTraversalBehavior.FocusControl(WizQtyBox));
    }

    private void WizItemSuggestBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !WizItemSuggestBox.IsSuggestionListOpen)
        {
            ApplySuggestOrBarcodeMatch(WizItemSuggestBox, WizItemSuggestBox.Text);
            EnterKeyTraversalBehavior.FocusControl(WizQtyBox);
            e.Handled = true;
        }
    }

    private void ApplySuggestOrBarcodeMatch(AutoSuggestBox box, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return;

        var barcodeMatch = _vm.FindCatalogItemByBarcode(query);
        if (barcodeMatch != null)
        {
            _vm.SelectedCatalogItem = barcodeMatch;
            box.Text = barcodeMatch.Name;
            SyncPricingCards();
            return;
        }

        var exact = _vm.FilterCatalogItems(query).FirstOrDefault();
        if (exact != null && string.Equals(
            GeminiInvoiceScannerService.NormalizeArabic(exact.Name),
            GeminiInvoiceScannerService.NormalizeArabic(query),
            StringComparison.Ordinal))
        {
            _vm.SelectedCatalogItem = exact;
            SyncPricingCards();
        }
    }

    private void WizCostBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (_vm.QuickIsConsumable)
            AddQuickLineAndRefocus();
        else if (_vm.QuickIsUnitBased)
            EnterKeyTraversalBehavior.FocusControl(WizUnitsBox);
        else
            EnterKeyTraversalBehavior.FocusControl(WizSellBox);
        e.Handled = true;
    }

    private void WizSellBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddQuickLineAndRefocus();
        e.Handled = true;
    }

    private void AddOrUpdateLine_Click(object sender, RoutedEventArgs e) => AddQuickLineAndRefocus();

    private void AddQuickLineAndRefocus()
    {
        WizQtyBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        WizCostBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        WizUnitsBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        WizSellBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();

        _vm.AddQuickLineCommand.Execute(null);
        if (!string.IsNullOrWhiteSpace(_vm.StatusMessage))
            WizardErrorText.Text = _vm.StatusMessage;
        else
            WizardErrorText.Text = string.Empty;

        SyncPricingCards();
        WizItemSuggestBox.ItemsSource = _vm.FilterCatalogItems(string.Empty);
        Dispatcher.BeginInvoke(() => WizItemSuggestBox.Focus());
    }

    private void EditLineFromGrid_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is InvoiceLineVm line)
        {
            _vm.BeginEditLineCommand.Execute(line);
            SyncPricingCards();
            WizQtyBox.Focus();
        }
    }
}
