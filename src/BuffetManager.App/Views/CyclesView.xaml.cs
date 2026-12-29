using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views.Wizards;

namespace BuffetManager.App.Views;

public partial class CyclesView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
{
    private readonly CyclesViewModel _vm;
    private readonly IDialogService _dialogs;

    public CyclesView(CyclesViewModel vm, IDialogService dialogs)
    {
        _vm = vm;
        _dialogs = dialogs;
        DataContext = vm;
        InitializeComponent();
    }

    public Task LoadAsync() => _vm.LoadAsync();

    public void FocusPrimaryInput(string? navigationParameter = null) { }

    public Task ExecuteSaveShortcutAsync() => _vm.UpdateOpeningBalancesCommand.ExecuteAsync(null);

    public void ExecuteCancelOrEscape() { }

    private void OpenCycleCloseWizard_Click(object sender, RoutedEventArgs e)
    {
        _dialogs.ShowModal(() => new CycleCloseWizardDialog(_vm), Window.GetWindow(this));
    }
}
