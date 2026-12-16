using System.Windows;
using System.Windows.Input;
using BuffetManager.App.ViewModels;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views.Wizards;

public partial class GameyaPaymentDialog : FluentWindow
{
    private readonly ReturnsAndPaymentsViewModel _vm;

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
            ErrorText.Text = $"تعذر حفظ السداد: {ex.Message}";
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
        else if (e.Key == Key.Enter && e.OriginalSource is FrameworkElement fe &&
                 (fe == AmountBox || fe.Name == "ReceiptRefBox"))
        {
            Save_Click(sender, e);
            e.Handled = true;
        }
    }
}
