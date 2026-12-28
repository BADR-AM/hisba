using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class SettingsView : UserControl, IAsyncLoadable
{
    private readonly SettingsViewModel _vm;
    private readonly AppStateService _appState;

    public SettingsView(SettingsViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
        _vm.PasswordBoxesClearRequested += ClearPasswordBoxes;
        Loaded += (_, _) => _vm.Attach();
        Unloaded += (_, _) =>
        {
            _vm.RevertUnsavedMotionPreview();
            _vm.Detach();
        };
    }

    public Task LoadAsync() => _vm.LoadAsync();

    private void RailSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.Tag is not string section)
            return;

        SectionGeneral.Visibility = section == "general" ? Visibility.Visible : Visibility.Collapsed;
        SectionAlerts.Visibility = section == "alerts" ? Visibility.Visible : Visibility.Collapsed;
        SectionMobileAi.Visibility = section == "mobileai" ? Visibility.Visible : Visibility.Collapsed;
        SectionSecurityAudit.Visibility = section == "security" ? Visibility.Visible : Visibility.Collapsed;
        SectionUpdatesDiagnostics.Visibility = section == "updates" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearPasswordBoxes()
    {
        CurrentPwdBox.Clear();
        NewPwdBox.Clear();
        ConfirmPwdBox.Clear();
    }

    private void Pwd_Changed(object sender, RoutedEventArgs e)
    {
        _vm.CurrentPassword = CurrentPwdBox.Password;
        _vm.NewPassword = NewPwdBox.Password;
        _vm.ConfirmPassword = ConfirmPwdBox.Password;
    }

    private void BrowseBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "اختر مجلد حفظ النسخ الاحتياطية (يمكن اختيار فلاشة)"
        };
        if (dlg.ShowDialog() == true)
            _vm.BackupFolderPath = dlg.FolderName;
    }

    private void BrowseSecondaryBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "اختر مجلد النسخ الاحتياطي الثانوي (OneDrive / Google Drive / فلاشة)"
        };
        if (dlg.ShowDialog() == true)
            _vm.SecondaryBackupFolderPath = dlg.FolderName;
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = "اختر ملف النسخة الاحتياطية لاستعادتها",
                Filter = "Database Backup|*.db"
            };
            if (dlg.ShowDialog() != true) return;

            var confirm = MessageBox.Show(
                "سيتم استبدال قاعدة البيانات الحالية بالنسخة المختارة. هل أنت متأكد من المتابعة؟",
                "تأكيد الاستعادة",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                MessageBoxOptions.RtlReading);

            if (confirm != MessageBoxResult.Yes) return;

            var syncServer = App.Services.GetRequiredService<LocalSyncServerService>();
            var scanQueue = App.Services.GetRequiredService<OfflineScanQueueService>();
            bool wasSyncRunning = syncServer.IsRunning;

            scanQueue.Stop();
            if (wasSyncRunning) App.SetLocalSyncServerEnabled(false);

            try
            {
                BackupService.RestoreBackup(dlg.FileName, BackupService.GetDatabasePath());
                var dbFactory = App.Services.GetRequiredService<IDbContextFactory<BuffetDbContext>>();
                await using (var db = await dbFactory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.EnsureInitializedAsync(db);
                }
            }
            finally
            {
                if (wasSyncRunning) App.SetLocalSyncServerEnabled(true);
                scanQueue.StartBackgroundWorker();
            }

            await _appState.RefreshStateAsync();
            await _vm.RecordBackupRestoreAuditAsync(dlg.FileName);
            await _vm.LoadAsync();
            _appState.ShowToast("تمت استعادة النسخة الاحتياطية وترقيتها بنجاح!");
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذرت استعادة النسخة الاحتياطية: {ex.Message}", isError: true);
        }
    }

    private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "حفظ حزمة تشخيص حِسبة (ZIP)",
                Filter = "ZIP Archive|*.zip",
                FileName = $"Hisba_Diagnostics_{DateTime.Now:yyyyMMdd_HHmm}.zip"
            };
            if (dlg.ShowDialog() == true)
                await _vm.ExportDiagnosticsZipAsync(dlg.FileName);
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر تصدير حزمة التشخيص: {ex.Message}", isError: true);
        }
    }
}
