using System.Globalization;
using System.Windows;
using System.Windows.Input;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views;

public partial class LoginWindow : FluentWindow
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private bool _isFirstRun;

    public LoginWindow(IDbContextFactory<BuffetDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
        InitializeComponent();
        Loaded += LoginWindow_Loaded;
    }

    private async void LoginWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();
        _isFirstRun = string.IsNullOrWhiteSpace(settings?.PasswordHash);

        if (_isFirstRun)
        {
            TitleText.Text = "تهيئة النظام لأول مرة";
            SubtitleText.Text = "عيّن كلمة مرور للضابط وأدخل الأرصدة الافتتاحية الحالية";
            FirstRunPanel.Visibility = Visibility.Visible;
            LoginPanel.Visibility = Visibility.Collapsed;
            ActionButton.Content = "حفظ وبدء التشغيل";
            SetupPasswordBox.Focus();
        }
        else
        {
            TitleText.Text = settings?.BuffetTitle ?? "حِسبة — بوفيه مركز تدريب المجندين";
            SubtitleText.Text = "أدخل كلمة مرور الضابط لفتح التطبيق";
            FirstRunPanel.Visibility = Visibility.Collapsed;
            LoginPanel.Visibility = Visibility.Visible;
            ActionButton.Content = "دخول للنظام";
            LoginPasswordBox.Focus();
        }
    }

    private void LoginPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            ActionButton_Click(sender, e);
    }

    private async void ActionButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.AppSettings.FirstOrDefaultAsync();

        if (_isFirstRun)
        {
            var p1 = SetupPasswordBox.Password;
            var p2 = SetupConfirmBox.Password;

            if (string.IsNullOrWhiteSpace(p1) || p1.Length < 4)
            {
                ShowError("يجب أن لا تقل كلمة المرور عن 4 أحرف.");
                return;
            }
            if (p1 != p2)
            {
                ShowError("كلمتا المرور غير متطابقتين.");
                return;
            }

            decimal.TryParse(OpeningFloorBox.Text.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var openFloor);
            decimal.TryParse(OpeningDebtBox.Text.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var openDebt);

            var (hash, salt) = AuthService.HashPassword(p1);
            if (settings != null)
            {
                settings.PasswordHash = hash;
                settings.PasswordSalt = salt;
            }

            var acct = new AccountingService(db);
            var cycle = await acct.GetOrCreateActiveCycleAsync();
            cycle.OpeningFloor = openFloor;
            cycle.OpeningGameyaDebt = openDebt;

            await db.SaveChangesAsync();
            DialogResult = true;
            Close();
        }
        else
        {
            var pwd = LoginPasswordBox.Password;
            if (settings != null && AuthService.VerifyPassword(pwd, settings.PasswordHash, settings.PasswordSalt))
            {
                DialogResult = true;
                Close();
            }
            else
            {
                ShowError("كلمة المرور غير صحيحة. حاول مرة أخرى.");
                LoginPasswordBox.Clear();
                LoginPasswordBox.Focus();
            }
        }
    }

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }
}
