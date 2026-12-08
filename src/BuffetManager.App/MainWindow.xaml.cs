using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using BuffetManager.App.Services;
using BuffetManager.App.Views;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Controls;

namespace BuffetManager.App;

public partial class MainWindow : FluentWindow
{
    private readonly AppStateService _appState;
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private string _currentTag = "dashboard";

    public MainWindow(AppStateService appState, IDbContextFactory<BuffetDbContext> dbFactory)
    {
        _appState = appState;
        _dbFactory = dbFactory;
        InitializeComponent();

        _appState.StateChanged += UpdateSidebarInfo;
        _appState.NavigateRequested += NavigateToTag;

        Loaded += async (_, _) =>
        {
            UpdateSidebarInfo();
            await NavigateAsync("dashboard");
        };
    }

    private void UpdateSidebarInfo()
    {
        Dispatcher.Invoke(() =>
        {
            AppTitleBar.Title = $"{_appState.BuffetTitle} ({AppStateService.AppVersion})";
            SidebarBuffetTitle.Text = _appState.BuffetTitle;
            SidebarCycleName.Text = $"{_appState.ActiveCycleName} • {AppStateService.AppVersion}";
            SidebarFloorText.Text = $"\u200E{_appState.LiveFloorBalance:N2} ج.م";
            SidebarDebtText.Text = $"\u200E{_appState.LiveGameyaDebt:N2} ج.م";
            ThemeButtonText.Text = _appState.IsDarkTheme ? "تبديل للوضع النهاري" : "تبديل للوضع الليلي";
        });
    }

    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _ = NavigateAsync(tag);
        }
    }

    private void NavigateToTag(string tag)
    {
        switch (tag)
        {
            case "dashboard": NavDashboard.IsChecked = true; break;
            case "invoices": NavInvoices.IsChecked = true; break;
            case "settlement": NavSettlement.IsChecked = true; break;
            case "returns": NavReturns.IsChecked = true; break;
            case "catalog": NavCatalog.IsChecked = true; break;
            case "reports": NavReports.IsChecked = true; break;
            case "settings": NavSettings.IsChecked = true; break;
        }
        _ = NavigateAsync(tag);
    }

    private async Task NavigateAsync(string tag)
    {
        _currentTag = tag;
        UserControl view = tag switch
        {
            "invoices" => App.Services.GetRequiredService<InvoicesView>(),
            "settlement" => App.Services.GetRequiredService<DailySettlementView>(),
            "returns" => App.Services.GetRequiredService<ReturnsAndPaymentsView>(),
            "catalog" => App.Services.GetRequiredService<CatalogView>(),
            "reports" => App.Services.GetRequiredService<ReportsView>(),
            "settings" => App.Services.GetRequiredService<CyclesAndSettingsView>(),
            _ => App.Services.GetRequiredService<DashboardView>()
        };

        PageHost.Opacity = 0;
        PageHost.Content = view;
        AnimatePageEntrance();

        if (view is IAsyncLoadable loadable)
        {
            await loadable.LoadAsync();
        }
    }

    private void AnimatePageEntrance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = ease
        };
        var slide = new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = ease
        };

        PageHost.BeginAnimation(OpacityProperty, fade);
        PageSlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    private async void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        await _appState.ToggleThemeAsync();
        await NavigateAsync(_currentTag);
    }

    private async void QuickBackupButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            var path = BackupService.CreateBackup(BackupService.GetDatabasePath(), settings?.BackupFolderPath);
            if (settings != null)
            {
                settings.LastBackupAt = DateTime.Now;
                await db.SaveChangesAsync();
            }
            System.Windows.MessageBox.Show(
                $"تم حفظ نسخة احتياطية بنجاح في:\n{path}",
                "نسخ احتياطي سريع",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information,
                System.Windows.MessageBoxResult.OK,
                System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"حدث خطأ أثناء النسخ الاحتياطي:\n{ex.Message}",
                "خطأ",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }
}

public interface IAsyncLoadable
{
    Task LoadAsync();
}
