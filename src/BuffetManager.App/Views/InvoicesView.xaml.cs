using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace BuffetManager.App.Views;

public partial class InvoicesView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly InvoicesViewModel _vm;
    private readonly AppStateService _appState;

    public InvoicesView(InvoicesViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InvoicesViewModel.SourceType))
                SyncRadioButtons();
        };
        _vm.ValidationFailedFocusRequested += OnValidationFailedFocusRequested;
        _vm.ReviewJobRequested += job => Dispatcher.InvokeAsync(() => OpenReviewDialogForJobAsync(job));
    }

    public async Task LoadAsync()
    {
        await _vm.LoadAsync();
        SyncRadioButtons();
        QuickItemSuggestBox.ItemsSource = _vm.FilterCatalogItems(QuickItemSuggestBox.Text);
    }

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(navigationParameter, "NewInvoice", StringComparison.OrdinalIgnoreCase))
            {
                _vm.ClearForm();
                QuickItemSuggestBox.Focus();
            }
            else if (string.Equals(navigationParameter, "MobileInbox", StringComparison.OrdinalIgnoreCase))
            {
                MobileInboxCard.BringIntoView();
            }
            else if (string.Equals(navigationParameter, "ScanQueue", StringComparison.OrdinalIgnoreCase))
            {
                ScanQueueCard.BringIntoView();
            }
            else
            {
                QuickItemSuggestBox.Focus();
            }
        });
    }

    public Task ExecuteSaveShortcutAsync() => _vm.SaveInvoiceCommand.ExecuteAsync(null);

    public void ExecuteCancelOrEscape()
    {
        _vm.ClearForm();
        _vm.StatusMessage = "تم إلغاء التعديل الحالي وتجهيز فاتورة جديدة.";
        QuickItemSuggestBox.Focus();
    }

    private void OnValidationFailedFocusRequested(int lineIndex, string fieldHint)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (lineIndex >= 0 && lineIndex < _vm.Lines.Count)
            {
                LinesDataGrid.SelectedIndex = lineIndex;
                LinesDataGrid.ScrollIntoView(_vm.Lines[lineIndex]);
                LinesDataGrid.Focus();
            }
            else
            {
                QuickItemSuggestBox.Focus();
            }
        });
    }

    private void SyncRadioButtons()
    {
        RadioGameya.IsChecked = _vm.SourceType == InvoiceSourceType.Gameya;
        RadioExtGoods.IsChecked = _vm.SourceType == InvoiceSourceType.ExternalGoods;
        RadioExtExp.IsChecked = _vm.SourceType == InvoiceSourceType.ExternalExpense;
    }

    private void InvTypeRadio_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<InvoiceSourceType>(tag, out var parsed))
        {
            _vm.SourceType = parsed;
        }
    }

    private void QuickItemSuggestBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            var filtered = _vm.FilterCatalogItems(sender.Text);
            sender.ItemsSource = filtered;
        }
    }

    private void QuickItemSuggestBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is CatalogItem item)
        {
            _vm.SelectedCatalogItem = item;
            Dispatcher.BeginInvoke(() => EnterKeyTraversalBehavior.FocusControl(QuickQtyBox));
        }
    }

    private void QuickItemSuggestBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var query = string.IsNullOrWhiteSpace(args.QueryText) ? sender.Text : args.QueryText;
        if (!string.IsNullOrWhiteSpace(query))
        {
            var exact = _vm.FilterCatalogItems(query).FirstOrDefault();
            if (exact != null && string.Equals(
                GeminiInvoiceScannerService.NormalizeArabic(exact.Name),
                GeminiInvoiceScannerService.NormalizeArabic(query),
                StringComparison.Ordinal))
            {
                _vm.SelectedCatalogItem = exact;
            }
        }
        Dispatcher.BeginInvoke(() => EnterKeyTraversalBehavior.FocusControl(QuickQtyBox));
    }

    private void QuickItemSuggestBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !QuickItemSuggestBox.IsSuggestionListOpen)
        {
            EnterKeyTraversalBehavior.FocusControl(QuickQtyBox);
            e.Handled = true;
        }
    }

    private void QuickUnitCostBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        if (_vm.QuickPricingMode == PricingMode.ConsumableZero)
        {
            AddQuickLineAndRefocus();
        }
        else
        {
            EnterKeyTraversalBehavior.FocusControl(QuickUnitSellBox);
        }
        e.Handled = true;
    }

    private void QuickUnitSellBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddQuickLineAndRefocus();
        e.Handled = true;
    }

    private void AddQuickLineButton_Click(object sender, RoutedEventArgs e)
    {
        AddQuickLineAndRefocus();
    }

    private void AddQuickLineAndRefocus()
    {
        _vm.AddQuickLineCommand.Execute(null);
        QuickItemSuggestBox.ItemsSource = _vm.FilterCatalogItems(string.Empty);
        Dispatcher.BeginInvoke(() => QuickItemSuggestBox.Focus());
    }

    private void LinesDataGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _vm.SelectedLine != null && e.OriginalSource is not System.Windows.Controls.TextBox)
        {
            _vm.RemoveSelectedLineCommand.Execute(null);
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
            _vm.StatusMessage = "تم إرفاق صورة الفاتورة بنجاح.";
        }
    }

    private async void SmartScanImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختر صورة الفاتورة لقراءتها بالذكاء الاصطناعي",
            Filter = "صور الفواتير|*.jpg;*.jpeg;*.png;*.webp;*.bmp|كل الملفات|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        var (readyForReview, missingKey, queuedOffline, job, message) = await _vm.EnqueueAndScanImageAsync(dlg.FileName);
        if (readyForReview && job != null)
        {
            await OpenReviewDialogForJobAsync(job);
        }
        else if (missingKey)
        {
            var goSettings = System.Windows.MessageBox.Show(
                "تم حفظ الصورة محلياً في الطابور، لكن لم يتم إضافة مفتاح Gemini المجاني بعد.\nهل تريد الانتقال الآن إلى شاشة الإعدادات لإضافته؟",
                "تفعيل القراءة الذكية",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                MessageBoxResult.Yes,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

            if (goSettings == MessageBoxResult.Yes)
                _appState.RequestNavigate("settings");
        }
        else if (queuedOffline)
        {
            System.Windows.MessageBox.Show(message, "طابور العمل دون إنترنت", MessageBoxButton.OK, MessageBoxImage.Information,
                MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        }
    }

    private async void ScanMobileInboxAi_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is MobileInboxItem item && !string.IsNullOrWhiteSpace(item.ImagePath))
        {
            _vm.SourceType = item.SourceTypeHint;
            if (!string.IsNullOrWhiteSpace(item.Note)) _vm.Notes = item.Note;

            var (readyForReview, missingKey, queuedOffline, job, message) = await _vm.EnqueueAndScanImageAsync(item.ImagePath, item.Id);
            if (readyForReview && job != null)
            {
                await OpenReviewDialogForJobAsync(job);
            }
            else if (missingKey)
            {
                var goSettings = System.Windows.MessageBox.Show(
                    "تم حفظ الصورة محلياً في الطابور، لكن لم يتم إضافة مفتاح Gemini المجاني بعد.\nهل تريد الانتقال الآن إلى شاشة الإعدادات؟",
                    "تفعيل القراءة الذكية",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information,
                    MessageBoxResult.Yes,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                if (goSettings == MessageBoxResult.Yes)
                    _appState.RequestNavigate("settings");
            }
            else if (queuedOffline)
            {
                System.Windows.MessageBox.Show(message, "طابور العمل دون إنترنت", MessageBoxButton.OK, MessageBoxImage.Information,
                    MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            }
        }
    }

    private async void ReviewQueuedJob_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is PendingScanJob job)
        {
            await OpenReviewDialogForJobAsync(job);
        }
    }

    private async Task OpenReviewDialogForJobAsync(PendingScanJob job)
    {
        var reviewVm = await _vm.CreateReviewViewModelAsync(job);
        if (reviewVm == null) return;

        _appState.IsModalDialogOpen = true;
        try
        {
            var dlg = new InvoiceScanReviewDialog(reviewVm)
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() == true)
            {
                await _vm.ApplyReviewedScanAsync(reviewVm);
            }
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }
    }

    private void ViewImage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Invoice inv && !string.IsNullOrWhiteSpace(inv.ImagePath))
        {
            if (File.Exists(inv.ImagePath))
                Process.Start(new ProcessStartInfo(inv.ImagePath) { UseShellExecute = true });
            else
                System.Windows.MessageBox.Show("لم يتم العثور على ملف الصورة المرفقة.", "تنبيه", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    private void DeleteInvoiceConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Invoice inv)
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var res = System.Windows.MessageBox.Show(
                    $"هل أنت متأكد من حذف الفاتورة ({inv.InvoiceDate:yyyy-MM-dd} — تكلفة {inv.TotalCost:N2} ج.م)؟",
                    "تأكيد الحذف",
                    System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Warning,
                    System.Windows.MessageBoxResult.No,
                    System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);

                if (res == System.Windows.MessageBoxResult.Yes)
                    _vm.DeleteInvoiceCommand.Execute(inv);
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
    }

    private void ExportInvoicePdf_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Invoice inv)
        {
            var dlg = new SaveFileDialog
            {
                Title = "حفظ بيان تربيح الفاتورة PDF",
                Filter = "PDF Document|*.pdf",
                FileName = $"Invoice_{inv.StatementNumber ?? inv.Id.ToString()}_{inv.InvoiceDate:yyyyMMdd}.pdf"
            };
            if (dlg.ShowDialog() == true)
            {
                ReportExportService.ExportInvoicePdf(
                    inv,
                    _appState.LiveGameyaDebt - (inv.SourceType == InvoiceSourceType.Gameya ? inv.TotalCost : 0m),
                    _appState.LiveGameyaDebt,
                    _appState.BuffetTitle,
                    dlg.FileName);

                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
            }
        }
    }
}
