using System.Windows.Controls;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Models;

namespace BuffetManager.App.Views;

public partial class ReturnsAndPaymentsView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly ReturnsAndPaymentsViewModel _vm;

    public ReturnsAndPaymentsView(ReturnsAndPaymentsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        if (string.Equals(navigationParameter, "WasteReturns", StringComparison.OrdinalIgnoreCase))
        {
            MainTabControl.SelectedIndex = 1;
            _vm.ReturnSourceType = ReturnSourceType.WasteOrDamage;
        }
        else if (string.Equals(navigationParameter, "GameyaSettlement", StringComparison.OrdinalIgnoreCase))
        {
            MainTabControl.SelectedIndex = 0;
        }
    }

    public Task ExecuteSaveShortcutAsync()
    {
        if (MainTabControl.SelectedIndex == 0 && _vm.SavePaymentCommand.CanExecute(null))
            return _vm.SavePaymentCommand.ExecuteAsync(null);
        if (MainTabControl.SelectedIndex == 1 && _vm.SaveReturnCommand.CanExecute(null))
            return _vm.SaveReturnCommand.ExecuteAsync(null);
        return Task.CompletedTask;
    }

    public void ExecuteCancelOrEscape()
    {
        _vm.StatusMessage = string.Empty;
    }
}
