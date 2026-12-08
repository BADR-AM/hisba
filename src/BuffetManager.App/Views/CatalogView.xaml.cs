using System.Windows.Controls;
using BuffetManager.App.ViewModels;

namespace BuffetManager.App.Views;

public partial class CatalogView : UserControl, IAsyncLoadable
{
    private readonly CatalogViewModel _vm;

    public CatalogView(CatalogViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();
}
