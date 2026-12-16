using System.Windows;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Services;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views;

public partial class OnboardingWindow : FluentWindow
{
    private readonly OnboardingViewModel _vm;
    private bool _isSubmitting;

    public OnboardingWindow(OnboardingViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Title = $"حِسبة {AppStateService.AppVersion} — معالج الإعداد الأولي";
        OnboardingTitleBar.Title = $"معالج الإعداد الأولي لنظام حِسبة ({AppStateService.AppVersion})";
        Loaded += async (_, _) =>
        {
            try
            {
                await _vm.InitializeFromDbAsync();
            }
            catch (Exception ex)
            {
                _vm.ValidationMessage = $"تعذر تهيئة بيانات المعالج: {ex.Message}";
            }
        };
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
        if (_isSubmitting) return;
        _isSubmitting = true;
        if (sender is UIElement btn) btn.IsEnabled = false;
        try
        {
            if (await _vm.CompleteAndSaveTransactionAsync())
            {
                DialogResult = true;
                Close();
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogError("OnboardingWindow.Finish", "Failed onboarding save", ex);
            _vm.ValidationMessage = $"تعذر حفظ الإعدادات الأولية: {ex.Message}";
        }
        finally
        {
            _isSubmitting = false;
            if (sender is UIElement btn2) btn2.IsEnabled = true;
        }
    }

    private async void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting) return;
        _isSubmitting = true;
        if (sender is UIElement btn) btn.IsEnabled = false;
        try
        {
            await _vm.SkipAndMarkCompletedAsync();
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            AppLogger.LogError("OnboardingWindow.Skip", "Failed onboarding skip", ex);
            _vm.ValidationMessage = $"تعذر تخطي المعالج: {ex.Message}";
        }
        finally
        {
            _isSubmitting = false;
            if (sender is UIElement btn2) btn2.IsEnabled = true;
        }
    }
}
