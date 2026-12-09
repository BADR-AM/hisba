using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;

namespace BuffetManager.App.Views;

public partial class DailySettlementView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly DailySettlementViewModel _vm;

    public DailySettlementView(DailySettlementViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            FloorSalesBox.Focus();
            FloorSalesBox.SelectAll();
        });
    }

    public async Task ExecuteSaveShortcutAsync()
    {
        SaveSettlementConfirm_Click(this, new RoutedEventArgs());
        await Task.CompletedTask;
    }

    public void ExecuteCancelOrEscape()
    {
        _vm.FloorSalesDeducted = 0m;
        _vm.Notes = string.Empty;
        FloorSalesBox.Focus();
    }

    private void SettlementNotesBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SaveSettlementConfirm_Click(sender, e);
            e.Handled = true;
        }
    }

    private void EditSettlementRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BuffetManager.Core.Models.DailySettlement settlement)
        {
            _vm.SelectForEditCommand.Execute(settlement);
            FloorSalesBox.Focus();
            FloorSalesBox.SelectAll();
        }
    }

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
