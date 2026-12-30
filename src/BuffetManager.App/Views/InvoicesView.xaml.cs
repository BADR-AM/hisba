using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views.Wizards;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Win32;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace BuffetManager.App.Views;

public partial class InvoicesView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly InvoicesViewModel _vm;
    private readonly AppStateService _appState;
    private readonly IDialogService _dialogs;
    private readonly Action<PendingScanJob> _reviewRequestedHandler;
    private PendingScanJob? _deferredBackgroundJob;

    public InvoicesView(InvoicesViewModel vm, AppStateService appState, IDialogService dialogs)
    {
        _vm = vm;
        _appState = appState;
        _dialogs = dialogs;
        DataContext = vm;
        InitializeComponent();

        _reviewRequestedHandler = job => Dispatcher.InvokeAsync(() => OpenReviewDialogForJobAsync(job));
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm.ReviewJobRequested -= _reviewRequestedHandler;
        _vm.ReviewJobRequested += _reviewRequestedHandler;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _vm.ReviewJobRequested -= _reviewRequestedHandler;
    }

    public Task LoadAsync() => _vm.LoadAsync();

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(navigationParameter, "NewInvoice", StringComparison.OrdinalIgnoreCase))
            {
                _vm.ClearForm();
                OpenWizardDialog(initialStep: 1);
            }
            else if (string.Equals(navigationParameter, "VoiceDraft", StringComparison.OrdinalIgnoreCase) &&
                     _appState.PendingVoiceDraft != null)
            {
                var voiceDraft = _appState.PendingVoiceDraft;
                _appState.PendingVoiceDraft = null;
                _vm.LoadDraftFromVoice(voiceDraft);
                OpenWizardDialog(initialStep: voiceDraft.Lines.Count > 0 ? 2 : 1);
            }
            else if (string.Equals(navigationParameter, "MobileInbox", StringComparison.OrdinalIgnoreCase))
            {
                MobileInboxCard.BringIntoView();
            }
            else if (string.Equals(navigationParameter, "ScanQueue", StringComparison.OrdinalIgnoreCase))
            {
                ScanQueueCard.BringIntoView();
            }
        });
    }

    public Task ExecuteSaveShortcutAsync() => Task.CompletedTask;

    public void ExecuteCancelOrEscape()
    {
        _vm.HistorySearchText = string.Empty;
        _vm.HistorySourceFilter = "الكل";
    }

    private void NewInvoiceWizard_Click(object sender, RoutedEventArgs e)
    {
        _vm.ClearForm();
        OpenWizardDialog(initialStep: 1);
    }

    private async void EditInvoiceWizard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is Invoice inv)
            {
                await _vm.EditInvoiceAsync(inv);
                OpenWizardDialog(initialStep: 2);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر فتح الفاتورة للتعديل: {ex.Message}", isError: true);
        }
    }

    private async void InvoicesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        try
        {
            if (InvoicesDataGrid.SelectedItem is Invoice inv)
            {
                await _vm.EditInvoiceAsync(inv);
                OpenWizardDialog(initialStep: 2);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر فتح الفاتورة للتعديل: {ex.Message}", isError: true);
        }
    }

    private void OpenInvoiceActionsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.Tag is not Invoice inv)
            return;

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };

        var editItem = new MenuItem { Header = "تعديل الفاتورة", Tag = inv };
        editItem.Click += EditInvoiceWizard_Click;
        menu.Items.Add(editItem);

        var pdfItem = new MenuItem { Header = "تصدير PDF", Tag = inv };
        pdfItem.Click += ExportInvoicePdf_Click;
        menu.Items.Add(pdfItem);

        var imageItem = new MenuItem
        {
            Header = "عرض صورة الفاتورة",
            Tag = inv,
            IsEnabled = !string.IsNullOrWhiteSpace(inv.ImagePath)
        };
        imageItem.Click += ViewImage_Click;
        menu.Items.Add(imageItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = "حذف الفاتورة", Tag = inv };
        deleteItem.Click += DeleteInvoiceConfirm_Click;
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void OpenInboxInWizard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is MobileInboxItem item)
            {
                _vm.ClearForm();
                _vm.AttachMobileInboxCommand.Execute(item);
                OpenWizardDialog(initialStep: 2);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر فتح الوارد بالمعالج: {ex.Message}", isError: true);
        }
    }

    private async void OpenWizardDialog(int initialStep)
    {
        bool wasEditing = _vm.EditingInvoiceId > 0;
        var res = _dialogs.ShowModal(
            () => new InvoiceWizardDialog(_vm, _appState, initialStep, ScanFromWizardAsync),
            Window.GetWindow(this));
        if (res == null) return;

        if (res != true && wasEditing)
            _vm.ClearForm();

        if (_deferredBackgroundJob != null)
        {
            var job = _deferredBackgroundJob;
            _deferredBackgroundJob = null;
            await OpenReviewDialogForJobAsync(job);
        }
    }

    private async Task<bool> ScanFromWizardAsync(string filePath)
    {
        try
        {
            var (readyForReview, missingKey, queuedOffline, job, message) = await _vm.EnqueueAndScanImageAsync(filePath);
            if (readyForReview && job != null)
            {
                var reviewVm = await _vm.CreateReviewViewModelAsync(job);
                if (reviewVm != null)
                {
                    var activeOwner = Application.Current.Windows.OfType<Window>().LastOrDefault(w => w.IsVisible)
                                      ?? Window.GetWindow(this);
                    var reviewDlg = new InvoiceScanReviewDialog(reviewVm)
                    {
                        Owner = activeOwner
                    };
                    if (reviewDlg.ShowDialog() == true)
                    {
                        bool replace = _vm.Lines.Count == 0 || ConfirmReplaceOrAppendIfLinesExist();
                        await _vm.ApplyReviewedScanAsync(reviewVm, replaceExistingLines: replace);
                        if (reviewDlg.DirectSaveRequested)
                        {
                            if (!await ConfirmDirectSaveIfDuplicateAsync())
                                return true;

                            var saved = await _vm.SaveInvoiceCoreAsync();
                            if (saved != null)
                            {
                                _appState.ShowToast("تم اعتماد الفاتورة وحفظها نهائياً!");
                                if (activeOwner is InvoiceWizardDialog wiz && wiz.IsLoaded)
                                {
                                    wiz.DialogResult = true;
                                    wiz.Close();
                                }
                                return true;
                            }
                            return false;
                        }
                        return true;
                    }
                }
                return false;
            }

            if (missingKey)
            {
                _vm.StatusMessage = "تم حفظ الصورة في الطابور، لكن أضف مفتاح Gemini من الإعدادات لتفعيل القراءة التلقائية.";
                return false;
            }

            if (queuedOffline)
            {
                _vm.StatusMessage = message;
            }
            return false;
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"حدث خطأ أثناء تحليل الصورة: {ex.Message}";
            return false;
        }
    }

    private async Task<bool> ConfirmDirectSaveIfDuplicateAsync()
    {
        var dup = await _vm.FindDuplicateForCurrentFormAsync();
        if (dup == null) return true;

        var msg = $"توجد فاتورة مشابهة مسجلة مسبقاً في هذه الدورة (#{dup.Id}):\n" +
                  $"• التاريخ: {dup.InvoiceDate:yyyy-MM-dd}\n" +
                  $"• الإجمالي: {dup.TotalCost:N2} ج.م\n" +
                  (!string.IsNullOrWhiteSpace(dup.StatementNumber) ? $"• رقم البيان: {dup.StatementNumber}\n" : "") +
                  (!string.IsNullOrWhiteSpace(dup.ReceiptNumber) ? $"• رقم الإيصال: {dup.ReceiptNumber}\n" : "") +
                  "\nهل أنت متأكد من أن هذه فاتورة جديدة وتريد حفظها رغم التشابه؟";

        return _dialogs.Confirm(msg, "تنبيه: احتمال تكرار فاتورة", System.Windows.MessageBoxImage.Warning);
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.LoadHistoryCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void SmartScanImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "اختر صورة أو أكثر للفواتير لقراءتها بالذكاء الاصطناعي",
                Filter = "صور الفواتير|*.jpg;*.jpeg;*.png;*.webp;*.bmp|كل الملفات|*.*",
                Multiselect = true
            };
            if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;

            var (queuedCount, missingKey, readyJob, message) = await _vm.EnqueueAndScanBatchAsync(dlg.FileNames);
            if (readyJob != null && queuedCount == 1)
            {
                await OpenReviewDialogForJobAsync(readyJob);
            }
            else if (missingKey)
            {
                var goSettings = System.Windows.MessageBox.Show(
                    "تم حفظ الصور محلياً في الطابور، لكن لم يتم إضافة مفتاح Gemini المجاني بعد.\nهل تريد الانتقال الآن إلى شاشة الإعدادات لإضافته؟",
                    "تفعيل القراءة الذكية",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information,
                    MessageBoxResult.Yes,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                if (goSettings == MessageBoxResult.Yes)
                    _appState.RequestNavigate("settings");
            }
            else
            {
                _appState.ShowToast(message);
                if (readyJob != null)
                    await OpenReviewDialogForJobAsync(readyJob);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر إتمام القراءة الذكية: {ex.Message}", isError: true);
        }
    }

    private async void ScanMobileInboxAi_Click(object sender, RoutedEventArgs e)
    {
        try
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
                    _appState.ShowToast(message);
                }
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر معالجة الصورة الواردة: {ex.Message}", isError: true);
        }
    }

    private async void ReviewQueuedJob_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is PendingScanJob job)
            {
                await OpenReviewDialogForJobAsync(job);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر فتح مراجعة الفاتورة: {ex.Message}", isError: true);
        }
    }

    private bool ConfirmReplaceOrAppendIfLinesExist()
    {
        if (_vm.Lines.Count == 0) return true;
        var res = System.Windows.MessageBox.Show(
            $"توجد {_vm.Lines.Count} بنود حالية في مسودة الفاتورة.\n• نعم: استبدال البنود الحالية ببنود الصورة الممسوحة.\n• لا: إضافة بنود الصورة إلى البنود الحالية.",
            "مسودة فاتورة مفتوحة",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.Yes,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        return res == MessageBoxResult.Yes;
    }

    private async Task OpenReviewDialogForJobAsync(PendingScanJob job)
    {
        if (_appState.IsModalDialogOpen)
        {
            _deferredBackgroundJob = job;
            _appState.ShowToast($"اكتملت قراءة الفاتورة (#{job.Id}) وستُفتح للمراجعة فور إغلاق النافذة الحالية.");
            return;
        }
        var reviewVm = await _vm.CreateReviewViewModelAsync(job);
        if (reviewVm == null) return;

        bool openWizardAfter = false;
        bool directSave = false;
        var dlg = new InvoiceScanReviewDialog(reviewVm);
        var reviewRes = _dialogs.ShowModal(() => dlg, Window.GetWindow(this));
        if (reviewRes == true)
        {
            if (dlg.DirectSaveRequested)
            {
                bool replace = _vm.Lines.Count == 0 || ConfirmReplaceOrAppendIfLinesExist();
                await _vm.ApplyReviewedScanAsync(reviewVm, replaceExistingLines: replace);
                directSave = true;
            }
            else
            {
                bool replace = ConfirmReplaceOrAppendIfLinesExist();
                await _vm.ApplyReviewedScanAsync(reviewVm, replaceExistingLines: replace);
                openWizardAfter = true;
            }
        }

        if (directSave)
        {
            if (!await ConfirmDirectSaveIfDuplicateAsync())
            {
                OpenWizardDialog(initialStep: 3);
                return;
            }

            var saved = await _vm.SaveInvoiceCoreAsync();
            if (saved != null)
            {
                _appState.ShowToast("تم اعتماد الفاتورة وحفظها نهائياً!");
            }
            else
            {
                _appState.ShowToast(_vm.StatusMessage, isError: true);
                OpenWizardDialog(initialStep: 3);
            }
        }
        else if (openWizardAfter)
        {
            OpenWizardDialog(initialStep: 3);
        }
    }

    private void ViewImage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Invoice inv && !string.IsNullOrWhiteSpace(inv.ImagePath))
        {
            if (File.Exists(inv.ImagePath))
                Process.Start(new ProcessStartInfo(inv.ImagePath) { UseShellExecute = true });
            else
                _appState.ShowToast("لم يتم العثور على ملف الصورة المرفقة.", isError: true);
        }
    }

    private async void DeleteInvoiceConfirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is Invoice inv &&
                _dialogs.Confirm(
                    $"هل أنت متأكد من حذف الفاتورة ({inv.InvoiceDate:yyyy-MM-dd} — تكلفة {inv.TotalCost:N2} ج.م)؟",
                    "تأكيد الحذف",
                    MessageBoxImage.Warning))
            {
                await _vm.DeleteInvoiceCommand.ExecuteAsync(inv);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر حذف الفاتورة: {ex.Message}", isError: true);
        }
    }

    private async void ExportInvoicePdf_Click(object sender, RoutedEventArgs e)
    {
        try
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
                    var (debtBefore, debtAfter) = await _vm.ComputeHistoricalDebtRangeAsync(inv);
                    ReportExportService.ExportInvoicePdf(
                        inv,
                        debtBefore,
                        debtAfter,
                        _appState.BuffetTitle,
                        dlg.FileName);

                    Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
                    _appState.ShowToast("تم تصدير بيان الفاتورة بصيغة PDF بنجاح.");
                }
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر تصدير ملف PDF: {ex.Message}", isError: true);
        }
    }
}
