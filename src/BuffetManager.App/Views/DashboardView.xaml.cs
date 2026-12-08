using System.Windows.Controls;
using BuffetManager.App.ViewModels;

namespace BuffetManager.App.Views;

public partial class DashboardView : UserControl, IAsyncLoadable
{
    private readonly DashboardViewModel _vm;

    public DashboardView(DashboardViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();
}
