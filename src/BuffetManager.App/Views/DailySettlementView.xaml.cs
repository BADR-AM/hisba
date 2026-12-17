using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;

namespace BuffetManager.App.Views;

public partial class DailySettlementView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly DailySettlementViewModel _vm;
    private readonly AppStateService _appState;

    public DailySettlementView(DailySettlementViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    private void ShowAllColsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ColReturns == null || ColExpenses == null || ColGameyaDebt == null) return;
        var vis = ShowAllColsCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ColReturns.Visibility = vis;
        ColExpenses.Visibility = vis;
        ColGameyaDebt.Visibility = vis;
    }

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(navigationParameter, "VoiceDraft", StringComparison.OrdinalIgnoreCase) &&
                _appState.PendingVoiceDraft is { } draft)
            {
                _appState.PendingVoiceDraft = null;
                if (draft.SettlementSalesAmount is > 0m)
                    _vm.FloorSalesDeducted = draft.SettlementSalesAmount.Value;
                _vm.Notes = $"مسودة إملاء صوتي: {draft.RawTranscript}";
                _appState.ShowToast("تمت تعبئة مسودة التقفيل الصوتي — راجع المبلغ ثم احفظ.");
            }
            FloorSalesBox.Focus();
            FloorSalesBox.SelectAll();
        });
    }

    public Task ExecuteSaveShortcutAsync() => SaveSettlementConfirmCoreAsync();

    public void ExecuteCancelOrEscape()
    {
        if (_vm.FloorSalesDeducted > 0m || !string.IsNullOrWhiteSpace(_vm.Notes))
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var res = MessageBox.Show(
                    "هل تريد مسح حقول التسوية الحالية؟",
                    "تأكيد المسح",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                if (res != MessageBoxResult.Yes) return;
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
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

    private async void EditSettlementRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BuffetManager.Core.Models.DailySettlement settlement)
        {
            _vm.SelectForEditCommand.Execute(settlement);
            await Task.Delay(60);
            FloorSalesBox.Focus();
            FloorSalesBox.SelectAll();
        }
    }

    private async void DeleteSettlementRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BuffetManager.Core.Models.DailySettlement settlement)
        {
            _appState.IsModalDialogOpen = true;
            try
            {
                var confirm = MessageBox.Show(
                    $"هل أنت متأكد من حذف التقفيل اليومي لتاريخ {settlement.Date:yyyy-MM-dd}؟",
                    "تأكيد حذف التقفيل",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                if (confirm == MessageBoxResult.Yes)
                    await _vm.DeleteSettlementCommand.ExecuteAsync(settlement);
            }
            finally
            {
                _appState.IsModalDialogOpen = false;
            }
        }
    }

    private async void SaveSettlementConfirm_Click(object sender, RoutedEventArgs e)
    {
        await SaveSettlementConfirmCoreAsync();
    }

    private async Task SaveSettlementConfirmCoreAsync()
    {
        FloorSalesBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        SettlementNotesBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (Keyboard.FocusedElement is FrameworkElement focused)
            focused.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        if (_vm.FloorSalesDeducted < 0m)
        {
            _appState.ShowToast("قيمة المبيعات المخصومة لا يمكن أن تكون سالبة.", isError: true);
            FloorSalesBox.Focus();
            FloorSalesBox.SelectAll();
            return;
        }

        _appState.IsModalDialogOpen = true;
        try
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
                await _vm.SaveSettlementCommand.ExecuteAsync(null);
            }
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }
    }
}
