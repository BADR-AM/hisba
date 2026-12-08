using System.Windows.Controls;
using BuffetManager.App.ViewModels;

namespace BuffetManager.App.Views;

public partial class ReturnsAndPaymentsView : UserControl, IAsyncLoadable
{
    private readonly ReturnsAndPaymentsViewModel _vm;

    public ReturnsAndPaymentsView(ReturnsAndPaymentsViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();
}
