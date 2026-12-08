using System.Globalization;
using System.Windows;
using System.Windows.Markup;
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
        var arCulture = new CultureInfo("ar-EG");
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
