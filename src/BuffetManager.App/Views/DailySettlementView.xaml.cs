using System.Windows;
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

    private void SaveSettlementConfirm_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            $"هل أنت متأكد من اعتماد وترحيل التقفيل الليلي ليوم {_vm.SelectedDate:yyyy-MM-dd}؟\n" +
            $"المبيعات المخصومة: {_vm.FloorSalesDeducted:N2} ج.م\n" +
            $"صافي الكاش المستلم: {_vm.PreviewNetCashCollected:N2} ج.م\n" +
            $"الأرضية الجديدة: {_vm.PreviewFloorAfter:N2} ج.م",
            "تأكيد التقفيل الليلي",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.Yes,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

        if (confirm == MessageBoxResult.Yes)
        {
            _vm.SaveSettlementCommand.Execute(null);
        }
    }
}
