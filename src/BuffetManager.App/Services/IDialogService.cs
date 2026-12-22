using System.Windows;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxOptions = System.Windows.MessageBoxOptions;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace BuffetManager.App.Services;

public interface IDialogService
{
    bool? ShowModal(Func<Window> createDialog, Window? owner = null);

    bool Confirm(
        string message,
        string title,
        MessageBoxImage icon = MessageBoxImage.Question,
        MessageBoxResult defaultResult = MessageBoxResult.No);
}

public sealed class WpfDialogService : IDialogService
{
    private readonly AppStateService _appState;

    public WpfDialogService(AppStateService appState)
    {
        _appState = appState;
    }

    public bool? ShowModal(Func<Window> createDialog, Window? owner = null)
    {
        if (_appState.IsModalDialogOpen)
            return null;

        _appState.IsModalDialogOpen = true;
        try
        {
            var dlg = createDialog();
            dlg.Owner ??= owner ?? Application.Current?.MainWindow;
            return dlg.ShowDialog();
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }
    }

    public bool Confirm(
        string message,
        string title,
        MessageBoxImage icon = MessageBoxImage.Question,
        MessageBoxResult defaultResult = MessageBoxResult.No)
    {
        if (_appState.IsModalDialogOpen)
            return false;

        _appState.IsModalDialogOpen = true;
        try
        {
            var res = MessageBox.Show(
                message,
                title,
                MessageBoxButton.YesNo,
                icon,
                defaultResult,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return res == MessageBoxResult.Yes;
        }
        finally
        {
            _appState.IsModalDialogOpen = false;
        }
    }
}
