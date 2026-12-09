using System.Windows;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views;

public partial class OnboardingWindow : FluentWindow
{
    private readonly OnboardingViewModel _vm;

    public OnboardingWindow(OnboardingViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Title = $"حِسبة {AppStateService.AppVersion} — معالج الإعداد الأولي";
        OnboardingTitleBar.Title = $"معالج الإعداد الأولي لنظام حِسبة ({AppStateService.AppVersion})";
        Loaded += async (_, _) => await _vm.InitializeFromDbAsync();
    }

    public bool ShouldStartLocalSyncServer => _vm.EnableLocalSyncServer;

    private void BrowseBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "اختر مجلد حفظ النسخ الاحتياطية"
        };
        if (dlg.ShowDialog() == true)
        {
            _vm.BackupFolderPath = dlg.FolderName;
        }
    }

    private async void Finish_Click(object sender, RoutedEventArgs e)
    {
        if (await _vm.CompleteAndSaveTransactionAsync())
        {
            DialogResult = true;
            Close();
        }
    }

    private async void Skip_Click(object sender, RoutedEventArgs e)
    {
        await _vm.SkipAndMarkCompletedAsync();
        DialogResult = true;
        Close();
    }
}
