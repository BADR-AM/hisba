using System.Windows;
using System.Windows.Input;
using BuffetManager.App.ViewModels;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class GameyaPaymentDialog : FluentWindow
{
    private readonly ReturnsAndPaymentsViewModel _vm;
    private bool _isSaving;

    public GameyaPaymentDialog(ReturnsAndPaymentsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();

        DialogTitleBar.Title = vm.EditingPaymentId > 0
            ? $"تعديل دفعة سداد #{vm.EditingPaymentId}"
            : "تسجيل دفعة سداد للجمعية";

        Loaded += (_, _) =>
        {
            AmountBox.Focus();
            AmountBox.SelectAll();
        };
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving) return;
        _isSaving = true;
        if (sender is UIElement btn) btn.IsEnabled = false;
        FlushInputBindings();
        try
        {
            if (await _vm.SavePaymentCoreAsync())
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
            BuffetManager.Core.Services.AppLogger.LogError("GameyaPaymentDialog.Save", "Failed saving Gameya payment", ex);
            ErrorText.Text = $"تعذر حفظ السداد: {ex.Message}";
        }
        finally
        {
            _isSaving = false;
            if (sender is UIElement btn2) btn2.IsEnabled = true;
        }
    }

    private void FlushInputBindings()
    {
        AmountBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        if (Keyboard.FocusedElement is FrameworkElement focused)
            focused.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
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
        else if (e.Key == Key.Enter && NotesBox.IsKeyboardFocusWithin)
        {
            FlushInputBindings();
            Save_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && AmountBox.IsKeyboardFocusWithin)
        {
            ReceiptRefBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ReceiptRefBox.IsKeyboardFocusWithin)
        {
            NotesBox.Focus();
            e.Handled = true;
        }
    }
}
