using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class InvoicesView : UserControl, IAsyncLoadable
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
    }

    public async Task LoadAsync()
    {
        await _vm.LoadAsync();
        SyncRadioButtons();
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

    private void QuickEntry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _vm.AddQuickLineCommand.Execute(null);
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

        var (ok, missingKey, message) = await _vm.ScanInvoiceFromImageAsync(dlg.FileName);
        if (missingKey)
        {
            var goSettings = MessageBox.Show(
                "لم يتم إضافة مفتاح Gemini المجاني بعد.\nهل تريد الانتقال الآن إلى شاشة الإعدادات لإنشاء ولصق المفتاح المجاني في خطوة واحدة؟",
                "تفعيل القراءة الذكية",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                MessageBoxResult.Yes,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

            if (goSettings == MessageBoxResult.Yes)
                _appState.RequestNavigate("settings");
        }
        else if (!ok)
        {
            MessageBox.Show(message, "تنبيه القراءة الذكية", MessageBoxButton.OK, MessageBoxImage.Warning,
                MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        }
    }

    private async void ScanMobileInboxAi_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is MobileInboxItem item && !string.IsNullOrWhiteSpace(item.ImagePath))
        {
            _vm.SourceType = item.SourceTypeHint;
            if (!string.IsNullOrWhiteSpace(item.Note)) _vm.Notes = item.Note;

            var (ok, missingKey, message) = await _vm.ScanInvoiceFromImageAsync(item.ImagePath);
            if (ok)
            {
                await _vm.MarkMobileInboxProcessedAsync(item.Id);
            }
            else if (missingKey)
            {
                var goSettings = MessageBox.Show(
                    "لم يتم إضافة مفتاح Gemini المجاني بعد.\nهل تريد الانتقال الآن إلى شاشة الإعدادات لإضافته في خطوة واحدة؟",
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
                MessageBox.Show(message, "تنبيه القراءة الذكية", MessageBoxButton.OK, MessageBoxImage.Warning,
                    MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            }
        }
    }

    private void ViewImage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Invoice inv && !string.IsNullOrWhiteSpace(inv.ImagePath))
        {
            if (File.Exists(inv.ImagePath))
                Process.Start(new ProcessStartInfo(inv.ImagePath) { UseShellExecute = true });
            else
                MessageBox.Show("لم يتم العثور على ملف الصورة المرفقة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteInvoiceConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is Invoice inv)
        {
            var res = MessageBox.Show(
                $"هل أنت متأكد من حذف الفاتورة ({inv.InvoiceDate:yyyy-MM-dd} — تكلفة {inv.TotalCost:N2} ج.م)؟",
                "تأكيد الحذف",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

            if (res == MessageBoxResult.Yes)
                _vm.DeleteInvoiceCommand.Execute(inv);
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
