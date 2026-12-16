using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views.Wizards;

namespace BuffetManager.App.Views;

public partial class CyclesView : UserControl, IAsyncLoadable
{
    private readonly CyclesViewModel _vm;
    private readonly AppStateService _appState;

    public CyclesView(CyclesViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    private void OpenCycleCloseWizard_Click(object sender, RoutedEventArgs e)
    {
        if (_appState.IsModalDialogOpen) return;
        _appState.IsModalDialogOpen = true;
        try
        {
            var dlg = new CycleCloseWizardDialog(_vm)
            {
                Owner = Window.GetWindow(this)
            };
            dlg.ShowDialog();
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }
    }
}
