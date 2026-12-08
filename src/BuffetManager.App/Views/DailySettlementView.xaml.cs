using System.Windows.Controls;
using BuffetManager.App.ViewModels;

namespace BuffetManager.App.Views;

public partial class DailySettlementView : UserControl, IAsyncLoadable
{
    private readonly DailySettlementViewModel _vm;

    public DailySettlementView(DailySettlementViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();
}
