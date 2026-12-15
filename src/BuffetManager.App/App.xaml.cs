using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using BuffetManager.App.Views;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuffetManager.App;

public partial class App : Application
{
    public static ServiceProvider Services { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();
        var arCulture = new CultureInfo("ar-EG");
        arCulture.NumberFormat.NativeDigits = new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
        arCulture.NumberFormat.DigitSubstitution = DigitShapes.None;
        arCulture.NumberFormat.NumberDecimalSeparator = ".";
        arCulture.NumberFormat.NumberGroupSeparator = ",";
        arCulture.DateTimeFormat.ShortDatePattern = "yyyy-MM-dd";
        CultureInfo.DefaultThreadCurrentCulture = arCulture;
        CultureInfo.DefaultThreadCurrentUICulture = arCulture;
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("en-US")));

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var dbPath = BackupService.GetDatabasePath();
        var services = new ServiceCollection();

        services.AddDbContextFactory<BuffetDbContext>(opt =>
            BuffetDbContext.ConfigureSqliteOptions(opt, $"Data Source={dbPath}"));

        services.AddSingleton<AppStateService>();
        services.AddSingleton<AppUpdateService>();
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
        services.AddTransient<CyclesAndSettingsViewModel>();
        services.AddTransient<DashboardView>();
        services.AddTransient<InvoicesView>();
        services.AddTransient<DailySettlementView>();
        services.AddTransient<ReturnsAndPaymentsView>();
        services.AddTransient<CatalogView>();
        services.AddTransient<ReportsView>();
        services.AddTransient<CyclesAndSettingsView>();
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

            var syncServer = Services.GetRequiredService<LocalSyncServerService>();
            if (startSyncServer)
            {
                syncServer.Start(8080);
                appState.StateChanged += () => _ = syncServer.BroadcastStateAsync();
            }

            var scanQueue = Services.GetRequiredService<OfflineScanQueueService>();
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

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrashException("UI Dispatcher", args.Exception);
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
        try
        {
            var logPath = Path.Combine(BackupService.GetDefaultDataDirectory(), "crash.log");
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({source}) {ex}{Environment.NewLine}{new string('-', 60)}{Environment.NewLine}";
            File.AppendAllText(logPath, entry);
        }
        catch { }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            Services?.GetService<OfflineScanQueueService>()?.Stop();
            Services?.GetService<LocalSyncServerService>()?.Stop();
            var dbFactory = Services?.GetService<IDbContextFactory<BuffetDbContext>>();
            if (dbFactory != null)
            {
                await using var db = await dbFactory.CreateDbContextAsync();
                var settings = await db.AppSettings.FirstOrDefaultAsync();
                if (settings is { AutoBackupEnabled: true })
                {
                    BackupService.CreateBackup(
                        BackupService.GetDatabasePath(),
                        settings.BackupFolderPath,
                        settings.SecondaryBackupFolderPath,
                        settings.BackupRetentionCount);
                    using (db.BeginAuditSuppressedScope())
                    {
                        settings.LastBackupAt = DateTime.Now;
                        await db.SaveChangesAsync();
                    }
                }
            }
        }
        catch
        {
            // Ignore backup errors on shutdown
        }
        base.OnExit(e);
    }
}
