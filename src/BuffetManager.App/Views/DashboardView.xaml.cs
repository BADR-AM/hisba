using System.Diagnostics;
using System.Windows;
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
        Loaded += (_, _) => _vm.Attach();
        Unloaded += (_, _) =>
        {
            _vm.IsSyncPopoverOpen = false;
            SyncQrPopup.IsOpen = false;
            _vm.Detach();
        };
    }

    public Task LoadAsync() => _vm.LoadAsync();

    private void OpenSyncBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_vm.SyncPageUrl))
            Process.Start(new ProcessStartInfo(_vm.SyncPageUrl) { UseShellExecute = true });
    }
}
