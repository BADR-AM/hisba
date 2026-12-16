using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views.Wizards;
using BuffetManager.Core.Models;

namespace BuffetManager.App.Views;

public partial class ReturnsAndPaymentsView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly ReturnsAndPaymentsViewModel _vm;
    private readonly AppStateService _appState;

    public ReturnsAndPaymentsView(ReturnsAndPaymentsViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        if (string.Equals(navigationParameter, "WasteReturns", StringComparison.OrdinalIgnoreCase))
        {
            MainTabControl.SelectedIndex = 1;
            Dispatcher.BeginInvoke(() =>
            {
                _vm.BeginNewReturn(ReturnSourceType.WasteOrDamage);
                OpenReturnWizard();
            });
        }
        else if (string.Equals(navigationParameter, "GameyaSettlement", StringComparison.OrdinalIgnoreCase))
        {
            MainTabControl.SelectedIndex = 0;
        }
    }

    public Task ExecuteSaveShortcutAsync() => Task.CompletedTask;

    public void ExecuteCancelOrEscape()
    {
        _vm.StatusMessage = string.Empty;
    }

    private void NewPayment_Click(object sender, RoutedEventArgs e)
    {
        MainTabControl.SelectedIndex = 0;
        _vm.BeginNewPayment();
        OpenPaymentDialog();
    }

    private void EditPayment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is GameyaPayment payment)
        {
            _vm.BeginEditPayment(payment);
            OpenPaymentDialog();
        }
    }

    private void NewReturnWizard_Click(object sender, RoutedEventArgs e)
    {
        MainTabControl.SelectedIndex = 1;
        _vm.BeginNewReturn();
        OpenReturnWizard();
    }

    private async void DeletePaymentConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is GameyaPayment payment)
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var confirm = MessageBox.Show(
                    $"هل أنت متأكد من حذف دفعة سداد بقيمة {payment.Amount:N2} ج.م؟",
                    "تأكيد الحذف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                if (confirm == MessageBoxResult.Yes)
                    await _vm.DeletePaymentCommand.ExecuteAsync(payment);
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
    }

    private async void DeleteReturnConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ReturnRecord record)
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var confirm = MessageBox.Show(
                    $"هل أنت متأكد من حذف سجل المرتجع/التالف «{record.Description}»؟",
                    "تأكيد الحذف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                if (confirm == MessageBoxResult.Yes)
                    await _vm.DeleteReturnCommand.ExecuteAsync(record);
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
    }

    private void EditReturnWizard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ReturnRecord record)
        {
            _vm.BeginEditReturn(record);
            OpenReturnWizard();
        }
    }

    private void OpenPaymentDialog()
    {
        if (_appState.IsModalDialogOpen) return;
        _appState.IsModalDialogOpen = true;
        try
        {
            var dlg = new GameyaPaymentDialog(_vm)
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

    private void OpenReturnWizard()
    {
        if (_appState.IsModalDialogOpen) return;
        _appState.IsModalDialogOpen = true;
        try
        {
            var dlg = new ReturnWizardDialog(_vm)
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
}
