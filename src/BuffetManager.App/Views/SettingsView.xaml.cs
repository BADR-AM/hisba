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

public partial class SettingsView : UserControl, IAsyncLoadable, IKeyboardShortcutHandler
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

    public void FocusPrimaryInput(string? navigationParameter = null)
    {
        if (string.Equals(navigationParameter, "Backup", StringComparison.OrdinalIgnoreCase))
        {
            RailGeneral.IsChecked = true;
            SectionGeneral.Visibility = Visibility.Visible;
            SectionAlerts.Visibility = Visibility.Collapsed;
            SectionMobileAi.Visibility = Visibility.Collapsed;
            SectionSecurityAudit.Visibility = Visibility.Collapsed;
            SectionUpdatesDiagnostics.Visibility = Visibility.Collapsed;
        }
    }

    public Task ExecuteSaveShortcutAsync()
    {
        if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox tb)
            tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
        else if (System.Windows.Input.Keyboard.FocusedElement is DependencyObject dep)
            System.Windows.Input.FocusManager.SetFocusedElement(this, null);

        return _vm.SaveSettingsCommand.ExecuteAsync(null);
    }

    public void ExecuteCancelOrEscape() { }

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
                Filter = "Hisba Backups (*.db;*.zip)|*.db;*.zip|Database Backup (*.db)|*.db|Portable Archive (*.zip)|*.zip"
            };
            if (dlg.ShowDialog() != true) return;

            var confirm = MessageBox.Show(
                "سيتم استبدال قاعدة البيانات الحالية بالنسخة المختارة (واستعادة المرفقات إن كانت أرشيفاً كاملاً). هل أنت متأكد من المتابعة؟",
                "تأكيد الاستعادة",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

            if (confirm != MessageBoxResult.Yes) return;

            var syncServer = App.Services.GetRequiredService<LocalSyncServerService>();
            var scanQueue = App.Services.GetRequiredService<OfflineScanQueueService>();
            bool wasSyncRunning = syncServer.IsRunning;

            scanQueue.Stop();
            if (wasSyncRunning) App.SetLocalSyncServerEnabled(false);

            RestoreExecutionResult restoreResult;
            try
            {
                restoreResult = await BackupService.RestoreFullArchiveOrDbAsync(
                    dlg.FileName,
                    BackupService.GetDatabasePath(),
                    BackupService.GetAttachmentsDirectory());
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
            AppStateService.ApplyTheme(_appState.IsDarkTheme);
            await _vm.RecordBackupRestoreAuditAsync(dlg.FileName);
            await _vm.LoadAsync();

            var toastMsg = restoreResult.RestoredAttachmentCount > 0
                ? $"تمت استعادة القاعدة و {restoreResult.RestoredAttachmentCount} صورة مرفقة بنجاح!"
                : "تمت استعادة النسخة الاحتياطية وترقيتها بنجاح!";
            _appState.ShowToast(toastMsg);

            if (restoreResult.NeedsApiKeyReentry)
            {
                MessageBox.Show(
                    "تم استرداد البيانات بنجاح، لكن مفتاح Gemini API كان مشفراً لحساب مستخدم ويندوز آخر.\nيُرجى إعادة إدخال مفتاح Gemini وحفظه في قسم «الموبايل والذكاء الاصطناعي».",
                    "مطلوب إعادة إدخال مفتاح Gemini",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information,
                    MessageBoxResult.OK,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            }
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذرت استعادة النسخة الاحتياطية: {ex.Message}", isError: true);
        }
    }

    private async void CreateFullArchive_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "حفظ أرشيف محمول كامل (القاعدة + صور الفواتير)",
                Filter = "Portable Archive (*.zip)|*.zip",
                FileName = $"Hisba_FullArchive_{DateTime.Now:yyyyMMdd_HHmm}.zip"
            };
            if (dlg.ShowDialog() == true)
                await _vm.CreateFullArchiveBackupAsync(dlg.FileName);
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر إنشاء الأرشيف الكامل: {ex.Message}", isError: true);
        }
    }

    private async void ArchiveAgedAttachments_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var confirm = MessageBox.Show(
                $"سيتم ضغط صور الفواتير التابعة للدورات المغلقة الأقدم من {_vm.ArchivedAttachmentsRetentionDays} يوماً في ملف ZIP وحذفها من المجلد النشط لتوفير المساحة، مع حذف المرفقات اليتيمة القديمة.\nهل تود المتابعة؟",
                "تأكيد أرشفة المرفقات القديمة",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            if (confirm != MessageBoxResult.Yes) return;

            var dlg = new SaveFileDialog
            {
                Title = "حفظ أرشيف الصور القديمة قبل التفريغ (ZIP)",
                Filter = "ZIP Archive|*.zip",
                FileName = $"Hisba_AgedAttachments_{DateTime.Now:yyyyMMdd}.zip"
            };
            if (dlg.ShowDialog() == true)
                await _vm.ArchiveAgedAttachmentsAsync(dlg.FileName);
        }
        catch (Exception ex)
        {
            _appState.ShowToast($"تعذر أرشفة المرفقات: {ex.Message}", isError: true);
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
