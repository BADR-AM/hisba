using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Services;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class CycleCloseWizardDialog : FluentWindow
{
    private readonly CyclesViewModel _vm;
    private int _step = 1;
    private bool _isSubmitting;

    public CycleCloseWizardDialog(CyclesViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) => GoToStep(1);
    }

    private void GoToStep(int step)
    {
        _step = Math.Clamp(step, 1, 3);
        ErrorText.Text = string.Empty;

        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;

        PrevBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = _step < 3 ? Visibility.Visible : Visibility.Collapsed;
        PrintThermalBtn.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        ConfirmBtn.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Content = _step == 1 ? "التالي: الجرد الفعلي" : "التالي: الدورة الجديدة";

        UpdateStepCircle(Step2Circle, Step2CircleText, _step >= 2);
        UpdateStepCircle(Step3Circle, Step3CircleText, _step >= 3);

        if (_step == 2)
            Dispatcher.BeginInvoke(() => { ActualFloorBox.Focus(); ActualFloorBox.SelectAll(); });
        else if (_step == 3)
            Dispatcher.BeginInvoke(() => NewCycleNameBox.Focus());
    }

    private static void UpdateStepCircle(System.Windows.Controls.Border circle, System.Windows.Controls.TextBlock label, bool active)
    {
        circle.Background = active
            ? (Application.Current?.TryFindResource("AccentEmeraldButtonBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57)))
            : Brushes.Transparent;
        label.Foreground = active ? Brushes.White : (Application.Current?.Resources["PrimaryTextBrush"] as Brush ?? Brushes.White);
    }

    private void FlushBindings()
    {
        ActualFloorBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        NewCycleNameBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        if (Keyboard.FocusedElement is FrameworkElement focused)
            focused.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
    }

    private void Step1Header_Click(object sender, MouseButtonEventArgs e) { FlushBindings(); GoToStep(1); }
    private void Step2Header_Click(object sender, MouseButtonEventArgs e) { FlushBindings(); GoToStep(2); }
    private void Step3Header_Click(object sender, MouseButtonEventArgs e)
    {
        FlushBindings();
        if (!ValidateStep2ForAdvance()) return;
        GoToStep(3);
    }
    private void Prev_Click(object sender, RoutedEventArgs e) { FlushBindings(); GoToStep(_step - 1); }
    private void Next_Click(object sender, RoutedEventArgs e)
    {
        FlushBindings();
        if (_step == 2 && !ValidateStep2ForAdvance()) return;
        GoToStep(_step + 1);
    }

    private bool ValidateStep2ForAdvance()
    {
        if (_vm.ActualClosingFloorInput < 0m)
        {
            ErrorText.Text = "قيمة الجرد الفعلي لا يمكن أن تكون سالبة.";
            ActualFloorBox.Focus();
            return false;
        }
        ErrorText.Text = _vm.PreviewVariance < -500m
            ? $"تنبيه: يوجد عجز جرد كبير ({_vm.PreviewVariance:N2} ج.م) — تأكد من الرقم قبل الاعتماد النهائي."
            : string.Empty;
        return true;
    }

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting) return;
        _isSubmitting = true;
        ConfirmBtn.IsEnabled = false;
        FlushBindings();
        try
        {
            if (await _vm.CloseCycleAndStartNewCoreAsync())
            {
                DialogResult = true;
                Close();
            }
            else
            {
                ErrorText.Text = _vm.StatusMessage;
            }
        }
        catch (Exception ex)
        {
            BuffetManager.Core.Services.AppLogger.LogError("CycleCloseWizard.Confirm", "Failed closing cycle", ex);
            ErrorText.Text = $"تعذر تقفيل الدورة: {ex.Message}";
        }
        finally
        {
            _isSubmitting = false;
            ConfirmBtn.IsEnabled = true;
        }
    }

    private async void PrintThermalSummary_Click(object sender, RoutedEventArgs e)
    {
        FlushBindings();
        PrintThermalBtn.IsEnabled = false;
        try
        {
            var receipt = new ThermalReceiptData(
                Title: "ملخص جرد وتقفيل الدورة",
                BuffetName: "حِسبة — نظام إدارة البوفيه",
                Subtitle: $"الدورة الجديدة: {_vm.NewCycleName}",
                Rows:
                [
                    new("الأرضية المتوقعة:", $"{_vm.ExpectedCurrentFloor:N2} ج.م"),
                    new("الأرضية الفعلية (الجرد):", $"{_vm.ActualClosingFloorInput:N2} ج.م", IsHighlight: true),
                    new("فرق الجرد:", $"{_vm.PreviewVariance:+#,##0.00;-#,##0.00;0.00} ج.م", IsHighlight: true),
                    new("دين الجمعية المرحّل:", $"{_vm.ExpectedGameyaDebt:N2} ج.م", IsHighlight: true)
                ],
                FooterNote: string.IsNullOrWhiteSpace(_vm.AuditNotes) ? "ملخص تقفيل الدورة" : _vm.AuditNotes);

            var res = await ThermalPrintService.PrintReceiptAsync(receipt);
            if (!res.SentToPrinter && !string.IsNullOrWhiteSpace(res.PreviewPngPath) && File.Exists(res.PreviewPngPath))
                Process.Start(new ProcessStartInfo(res.PreviewPngPath) { UseShellExecute = true });

            ErrorText.Text = res.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"تعذر طباعة الإيصال: {ex.Message}";
        }
        finally
        {
            PrintThermalBtn.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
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
        else if (e.Key == Key.Enter && ActualFloorBox.IsKeyboardFocusWithin && _step == 2)
        {
            Next_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && NewCycleNameBox.IsKeyboardFocusWithin && _step == 3)
        {
            Confirm_Click(sender, e);
            e.Handled = true;
        }
    }
}
