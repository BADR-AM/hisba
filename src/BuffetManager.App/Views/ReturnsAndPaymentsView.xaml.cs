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
    private readonly IDialogService _dialogs;

    public ReturnsAndPaymentsView(ReturnsAndPaymentsViewModel vm, AppStateService appState, IDialogService dialogs)
    {
        _vm = vm;
        _appState = appState;
        _dialogs = dialogs;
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

    private void OpenPaymentActionsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.Tag is not GameyaPayment payment)
            return;

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };

        var editItem = new MenuItem { Header = "تعديل دفعة السداد", Tag = payment };
        editItem.Click += EditPayment_Click;
        menu.Items.Add(editItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem
        {
            Header = "حذف الدفعة",
            Tag = payment,
            Foreground = TryFindResource("ErrorTextBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.IndianRed
        };
        deleteItem.Click += DeletePaymentConfirm_Click;
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void OpenReturnActionsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.Tag is not ReturnRecord record)
            return;

        var menu = new ContextMenu { FlowDirection = FlowDirection.RightToLeft };

        var editItem = new MenuItem { Header = "تعديل سجل المرتجع / التالف", Tag = record };
        editItem.Click += EditReturnWizard_Click;
        menu.Items.Add(editItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem
        {
            Header = "حذف السجل",
            Tag = record,
            Foreground = TryFindResource("ErrorTextBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.IndianRed
        };
        deleteItem.Click += DeleteReturnConfirm_Click;
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private void NewReturnWizard_Click(object sender, RoutedEventArgs e)
    {
        MainTabControl.SelectedIndex = 1;
        _vm.BeginNewReturn();
        OpenReturnWizard();
    }

    private async void DeletePaymentConfirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is GameyaPayment payment &&
                _dialogs.Confirm($"هل أنت متأكد من حذف دفعة سداد بقيمة {payment.Amount:N2} ج.م؟", "تأكيد الحذف", MessageBoxImage.Warning))
            {
                await _vm.DeletePaymentCommand.ExecuteAsync(payment);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر حذف الدفعة: {ex.Message}", isError: true);
        }
    }

    private async void DeleteReturnConfirm_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe && fe.Tag is ReturnRecord record &&
                _dialogs.Confirm($"هل أنت متأكد من حذف سجل المرتجع/التالف «{record.Description}»؟", "تأكيد الحذف", MessageBoxImage.Warning))
            {
                await _vm.DeleteReturnCommand.ExecuteAsync(record);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر حذف المرتجع: {ex.Message}", isError: true);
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
        var result = _dialogs.ShowModal(() => new GameyaPaymentDialog(_vm), Window.GetWindow(this));
        if (result != true)
            _vm.BeginNewPayment();
    }

    private void OpenReturnWizard()
    {
        var result = _dialogs.ShowModal(() => new ReturnWizardDialog(_vm), Window.GetWindow(this));
        if (result != true)
            _vm.BeginNewReturn();
    }
}
