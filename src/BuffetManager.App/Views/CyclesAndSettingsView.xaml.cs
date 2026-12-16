using System.Windows;
using System.Windows.Controls;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views.Wizards;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace BuffetManager.App.Views;

public partial class CyclesAndSettingsView : UserControl, IAsyncLoadable
{
    private readonly CyclesAndSettingsViewModel _vm;
    private readonly AppStateService _appState;

    public CyclesAndSettingsView(CyclesAndSettingsViewModel vm, AppStateService appState)
    {
        _vm = vm;
        _appState = appState;
        DataContext = vm;
        InitializeComponent();
        _vm.PasswordBoxesClearRequested += ClearPasswordBoxes;
        Loaded += (_, _) => _vm.Attach();
        Unloaded += (_, _) => _vm.Detach();
    }

    private void ClearPasswordBoxes()
    {
        CurrentPwdBox.Clear();
        NewPwdBox.Clear();
        ConfirmPwdBox.Clear();
    }

    public Task LoadAsync() => _vm.LoadAsync();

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
        {
            _vm.BackupFolderPath = dlg.FolderName;
        }
    }

    private void BrowseSecondaryBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "اختر مجلد النسخ الاحتياطي الثانوي (OneDrive / Google Drive / فلاشة)"
        };
        if (dlg.ShowDialog() == true)
        {
            _vm.SecondaryBackupFolderPath = dlg.FolderName;
        }
    }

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

    private void CloseCycleConfirm_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            $"هل أنت متأكد من اعتماد الجرد وتقفيل الدورة الحالية وبدء دورة جديدة ({_vm.NewCycleName})؟",
            "تأكيد تقفيل الدورة",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

        if (confirm == MessageBoxResult.Yes)
        {
            _vm.CloseCycleAndStartNewCommand.Execute(null);
        }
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
            if (dlg.ShowDialog() == true)
            {
                var confirm = MessageBox.Show(
                    "سيتم استبدال قاعدة البيانات الحالية بالنسخة المختارة. هل أنت متأكد من المتابعة؟",
                    "تأكيد الاستعادة",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RtlReading);

                if (confirm == MessageBoxResult.Yes)
                {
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
            }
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
            {
                await _vm.ExportDiagnosticsZipAsync(dlg.FileName);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر تصدير حزمة التشخيص: {ex.Message}", isError: true);
        }
    }
}
