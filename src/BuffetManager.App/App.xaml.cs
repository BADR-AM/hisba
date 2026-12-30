using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views;
using BuffetManager.Core.Data;
using BuffetManager.Core.OfflineAi;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuffetManager.App;

public partial class App : Application
{
    public static ServiceProvider Services { get; private set; } = null!;
    private static bool _cultureConfigured;
    private static readonly object CrashLogLock = new();
    private static DateTime _lastUiErrorUtc = DateTime.MinValue;
    private static int _rapidUiErrorCount;

    private Action? _syncBroadcastHandler;

    public static void ConfigureProcessCultureAndNumberSubstitution()
    {
        var arCulture = new CultureInfo("ar-EG");
        arCulture.NumberFormat.NativeDigits = new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
        arCulture.NumberFormat.DigitSubstitution = DigitShapes.None;
        arCulture.NumberFormat.NumberDecimalSeparator = ".";
        arCulture.NumberFormat.NumberGroupSeparator = ",";
        arCulture.DateTimeFormat.ShortDatePattern = "yyyy-MM-dd";
        arCulture.DateTimeFormat.LongDatePattern = "yyyy-MM-dd";
        arCulture.DateTimeFormat.FullDateTimePattern = "yyyy-MM-dd HH:mm";
        arCulture.DateTimeFormat.YearMonthPattern = "yyyy-MM";

        System.Threading.Thread.CurrentThread.CurrentCulture = arCulture;
        System.Threading.Thread.CurrentThread.CurrentUICulture = arCulture;
        CultureInfo.DefaultThreadCurrentCulture = arCulture;
        CultureInfo.DefaultThreadCurrentUICulture = arCulture;

        if (_cultureConfigured)
            return;
        _cultureConfigured = true;

        var enUsLang = XmlLanguage.GetLanguage("en-US");
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(enUsLang));
        System.Windows.Documents.TextElement.LanguageProperty.OverrideMetadata(
            typeof(System.Windows.Documents.TextElement),
            new FrameworkPropertyMetadata(enUsLang));

        var enUsCulture = CultureInfo.GetCultureInfo("en-US");
        foreach (var targetType in new[]
                 {
                     typeof(System.Windows.Controls.TextBlock),
                     typeof(System.Windows.Controls.Control),
                     typeof(System.Windows.Documents.TextElement)
                 })
        {
            System.Windows.Media.NumberSubstitution.CultureSourceProperty.OverrideMetadata(
                targetType, new FrameworkPropertyMetadata(System.Windows.Media.NumberCultureSource.Override));
            System.Windows.Media.NumberSubstitution.CultureOverrideProperty.OverrideMetadata(
                targetType, new FrameworkPropertyMetadata(enUsCulture));
            System.Windows.Media.NumberSubstitution.SubstitutionProperty.OverrideMetadata(
                targetType, new FrameworkPropertyMetadata(System.Windows.Media.NumberSubstitutionMethod.AsCulture));
        }
    }

    public static void SetLocalSyncServerEnabled(bool enable, bool persist = false)
    {
        var appState = Services.GetRequiredService<AppStateService>();
        var syncServer = Services.GetRequiredService<LocalSyncServerService>();
        var currentApp = Current as App;

        if (enable)
        {
            if (!syncServer.IsRunning)
                syncServer.Start(8080);

            if (currentApp != null && currentApp._syncBroadcastHandler == null)
            {
                currentApp._syncBroadcastHandler = () => _ = syncServer.BroadcastStateAsync();
                appState.StateChanged += currentApp._syncBroadcastHandler;
            }
        }
        else
        {
            if (currentApp?._syncBroadcastHandler != null)
            {
                appState.StateChanged -= currentApp._syncBroadcastHandler;
                currentApp._syncBroadcastHandler = null;
            }
            if (syncServer.IsRunning)
                syncServer.Stop();
        }

        if (persist)
        {
            _ = PersistLocalSyncPreferenceAsync(enable);
        }
    }

    private static async Task PersistLocalSyncPreferenceAsync(bool enable)
    {
        try
        {
            var dbFactory = Services?.GetService<IDbContextFactory<BuffetDbContext>>();
            if (dbFactory == null) return;
            await using var db = await dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            if (settings != null && settings.EnableLocalSyncServer != enable)
            {
                using (db.BeginAuditSuppressedScope())
                {
                    settings.EnableLocalSyncServer = enable;
                    await db.SaveChangesAsync();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("App.PersistSyncPref", ex.Message);
        }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            base.OnStartup(e);
            RegisterGlobalExceptionHandlers();
            ConfigureProcessCultureAndNumberSubstitution();

            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var dbPath = BackupService.GetDatabasePath();
            var services = new ServiceCollection();

            services.AddDbContextFactory<BuffetDbContext>(opt =>
                BuffetDbContext.ConfigureSqliteOptions(opt, $"Data Source={dbPath}"));

            services.AddSingleton<AppStateService>();
            services.AddSingleton<IDialogService, WpfDialogService>();
            services.AddSingleton<AppUpdateService>();
            services.AddSingleton<ModelManagerService>();
            services.AddSingleton<IPlatformTextOcrProvider, WindowsMediaOcrProvider>();
            services.AddSingleton<ILocalAiProvider, OllamaLocalAiProvider>();
            services.AddSingleton<IOfflineInvoiceOcrService, LocalOcrInvoiceService>();
            services.AddSingleton<LocalAiAssistantService>();
            services.AddSingleton<VoiceCommandService>();
            services.AddSingleton<GeminiInvoiceScannerService>();
            services.AddSingleton<OfflineScanQueueService>();
            services.AddSingleton<LocalSyncServerService>();
            services.AddTransient<OnboardingViewModel>();
            services.AddTransient<OnboardingWindow>();
            services.AddTransient<DashboardViewModel>();
            services.AddTransient<InvoicesViewModel>();
            services.AddTransient<DailySettlementViewModel>();
            services.AddTransient<ReturnsAndPaymentsViewModel>();
            services.AddTransient<CatalogViewModel>();
            services.AddTransient<ReportsViewModel>();
            services.AddTransient<CyclesViewModel>();
            services.AddTransient<SettingsViewModel>();
            services.AddTransient<DashboardView>();
            services.AddTransient<InvoicesView>();
            services.AddTransient<DailySettlementView>();
            services.AddTransient<ReturnsAndPaymentsView>();
            services.AddTransient<CatalogView>();
            services.AddTransient<ReportsView>();
            services.AddTransient<CyclesView>();
            services.AddTransient<SettingsView>();
            services.AddTransient<MainWindow>();
            services.AddTransient<LoginWindow>();

            Services = services.BuildServiceProvider();

            var dbFactory = Services.GetRequiredService<IDbContextFactory<BuffetDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var settings = await db.AppSettings.FirstOrDefaultAsync();
                AppStateService.ApplyTheme(settings?.IsDarkTheme ?? true);
            }

            var loginWindow = Services.GetRequiredService<LoginWindow>();
            bool? unlocked = loginWindow.ShowDialog();

            if (unlocked == true)
            {
                bool startSyncServer = true;
                bool onboardingPending = false;
                await using (var checkDb = await dbFactory.CreateDbContextAsync())
                {
                    var settings = await checkDb.AppSettings.AsNoTracking().FirstOrDefaultAsync();
                    onboardingPending = settings is { IsOnboardingCompleted: false };
                    startSyncServer = settings?.EnableLocalSyncServer ?? true;
                }

                if (onboardingPending)
                {
                    var wizard = Services.GetRequiredService<OnboardingWindow>();
                    bool? wizardResult = wizard.ShowDialog();
                    if (wizardResult != true)
                    {
                        Shutdown();
                        return;
                    }
                    startSyncServer = wizard.ShouldStartLocalSyncServer;
                }

                var appState = Services.GetRequiredService<AppStateService>();
                await appState.RefreshStateAsync();

                SetLocalSyncServerEnabled(startSyncServer);

                var scanQueue = Services.GetRequiredService<OfflineScanQueueService>();
                var syncServer = Services.GetRequiredService<LocalSyncServerService>();
                syncServer.ScanJobQueued += () => _ = scanQueue.TriggerImmediateProcessAsync();
                scanQueue.StartBackgroundWorker();

                var mainWindow = Services.GetRequiredService<MainWindow>();
                MainWindow = mainWindow;
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                mainWindow.Show();
            }
            else
            {
                Shutdown();
            }
        }
        catch (Exception ex)
        {
            LogCrashException("Startup", ex);
            try
            {
                MessageBox.Show(
                    $"تعذر تشغيل حِسبة بسبب خطأ أثناء التهيئة:\n{ex.Message}",
                    "خطأ في التشغيل — حِسبة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error,
                    MessageBoxResult.OK,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            }
            catch { }
            Shutdown(-1);
        }
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrashException("UI Dispatcher", args.Exception);
            var now = DateTime.UtcNow;
            if ((now - _lastUiErrorUtc).TotalSeconds <= 2.0)
                _rapidUiErrorCount++;
            else
                _rapidUiErrorCount = 1;
            _lastUiErrorUtc = now;

            if (_rapidUiErrorCount > 3)
            {
                args.Handled = false;
                return;
            }

            args.Handled = true;
            try
            {
                MessageBox.Show(
                    $"حدث خطأ غير متوقع وتم حفظ التفاصيل في سجل الأخطاء:\n{args.Exception.Message}",
                    "تنبيه — حِسبة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning,
                    MessageBoxResult.OK,
                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            }
            catch { }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrashException("AppDomain", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrashException("TaskScheduler", args.Exception);
            args.SetObserved();
        };
    }

    private static void LogCrashException(string source, Exception ex)
    {
        AppLogger.LogError($"App.{source}", "Unhandled application exception", ex);
        try
        {
            var logPath = Path.Combine(BackupService.GetDefaultDataDirectory(), "crash.log");
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({source}) {ex}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            lock (CrashLogLock)
            {
                File.AppendAllText(logPath, entry);
            }
        }
        catch { }
    }

    public static void PrepareForUpdateRestart()
    {
        try
        {
            Services?.GetService<OfflineScanQueueService>()?.Stop();
            Services?.GetService<LocalSyncServerService>()?.Stop();
            RunExitAutoBackupAsync().Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            AppLogger.LogError("App.PrepareUpdateRestart", "Failed preparing update restart", ex);
        }
        finally
        {
            Program.ReleaseSingleInstanceMutex();
        }
    }

    private static async Task RunExitAutoBackupAsync()
    {
        var dbFactory = Services?.GetService<IDbContextFactory<BuffetDbContext>>();
        if (dbFactory == null) return;

        await using var db = await dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync().ConfigureAwait(false);
        if (settings is { AutoBackupEnabled: true })
        {
            var backupRes = BackupService.CreateBackupDetailed(
                BackupService.GetDatabasePath(),
                settings.BackupFolderPath,
                settings.SecondaryBackupFolderPath,
                settings.BackupRetentionCount);
            using (db.BeginAuditSuppressedScope())
            {
                BackupService.ApplyBackupOutcome(settings, backupRes);
                await db.SaveChangesAsync().ConfigureAwait(false);
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Services?.GetService<OfflineScanQueueService>()?.Stop();
            Services?.GetService<LocalSyncServerService>()?.Stop();
            Task.Run(RunExitAutoBackupAsync).Wait(TimeSpan.FromSeconds(8));
        }
        catch (Exception ex)
        {
            AppLogger.LogError("App.OnExit", "Failed auto-backup on exit", ex);
        }
        finally
        {
            try { (Services as IDisposable)?.Dispose(); } catch { }
            Program.ReleaseSingleInstanceMutex();
        }
        base.OnExit(e);
    }
}
