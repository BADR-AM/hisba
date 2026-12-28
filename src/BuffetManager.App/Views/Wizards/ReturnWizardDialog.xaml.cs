using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class ReturnWizardDialog : FluentWindow
{
    private readonly ReturnsAndPaymentsViewModel _vm;
    private int _step = 1;
    private bool _isSaving;

    public ReturnWizardDialog(ReturnsAndPaymentsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        WizardTitleBar.Title = vm.EditingReturnId > 0
            ? $"تعديل سجل المرتجع #{vm.EditingReturnId}"
            : "معالج تسجيل مرتجع أو هالك";

        Loaded += (_, _) =>
        {
            SyncCards();
            GoToStep(1);
            DescBox.Focus();
        };
    }

    private void SyncCards()
    {
        CardGameya.IsChecked = _vm.ReturnSourceType == ReturnSourceType.Gameya;
        CardExternal.IsChecked = _vm.ReturnSourceType == ReturnSourceType.External;
        CardWaste.IsChecked = _vm.ReturnSourceType == ReturnSourceType.WasteOrDamage;
    }

    private void GoToStep(int step)
    {
        _step = Math.Clamp(step, 1, 2);
        ErrorText.Text = string.Empty;

        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;

        PrevBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = _step < 2 ? Visibility.Visible : Visibility.Collapsed;
        SaveBtn.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;

        Step2Circle.Background = _step >= 2
            ? (TryFindResource("AccentEmeraldButtonBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x04, 0x78, 0x57)))
            : Brushes.Transparent;
        Step2CircleText.Foreground = _step >= 2
            ? Brushes.White
            : (Brush)Application.Current.Resources["PrimaryTextBrush"];
    }

    private void SourceCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<ReturnSourceType>(tag, out var parsed))
        {
            _vm.ReturnSourceType = parsed;
        }
    }

    private void Step1Header_Click(object sender, MouseButtonEventArgs e) => GoToStep(1);

    private void Step2Header_Click(object sender, MouseButtonEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_vm.ReturnDescription))
        {
            ErrorText.Text = "اكتب بيان المرتجع أو اختر صنفاً أولاً.";
            return;
        }
        GoToStep(2);
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => GoToStep(1);

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_vm.ReturnDescription))
        {
            ErrorText.Text = "يرجى كتابة بيان المرتجع أو اختيار صنف من القائمة.";
            DescBox.Focus();
            return;
        }
        GoToStep(2);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        _isSaving = true;
        SaveBtn.IsEnabled = false;
        if (Keyboard.FocusedElement is FrameworkElement focused)
            focused.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        try
        {
            if (await _vm.SaveReturnCoreAsync())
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
            BuffetManager.Core.Services.AppLogger.LogError("ReturnWizard.Save", "Failed saving return record", ex);
            ErrorText.Text = $"تعذر حفظ المرتجع: {ex.Message}";
        }
        finally
        {
            _isSaving = false;
            SaveBtn.IsEnabled = true;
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
    }
}
