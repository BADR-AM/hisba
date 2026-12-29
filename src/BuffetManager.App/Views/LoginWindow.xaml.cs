using System.Windows;
using System.Windows.Input;
using BuffetManager.App.Services;
using BuffetManager.Core.Data;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Views;

public partial class LoginWindow : FluentWindow
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private bool _isFirstRun;
    private bool _isSubmitting;

    public LoginWindow(IDbContextFactory<BuffetDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
        InitializeComponent();
        Loaded += LoginWindow_Loaded;
    }

    private async void LoginWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Title = $"حِسبة {AppStateService.AppVersion} — تسجيل الدخول";
            LoginTitleBar.Title = $"حِسبة {AppStateService.AppVersion} — حِسبتك صح، وأرباحك أوضح";

            await using var db = await _dbFactory.CreateDbContextAsync();
            var settings = await db.AppSettings.FirstOrDefaultAsync();
            _isFirstRun = string.IsNullOrWhiteSpace(settings?.PasswordHash);

            if (_isFirstRun)
            {
                TitleText.Text = "أهلاً بك في حِسبة";
                SubtitleText.Text = "الخطوة الأولى: أنشئ كلمة مرور بسيطة لحماية حساباتك";
                FirstRunPanel.Visibility = Visibility.Visible;
                LoginPanel.Visibility = Visibility.Collapsed;
                ActionButton.Content = "حفظ والمتابعة للمعالج";
                SetupPasswordBox.Focus();
            }
            else
            {
                TitleText.Text = settings?.BuffetTitle ?? "حِسبة — إدارة الحسابات والتربيح";
                SubtitleText.Text = "أدخل كلمة مرور المدير / المسؤول لفتح التطبيق";
                FirstRunPanel.Visibility = Visibility.Collapsed;
                LoginPanel.Visibility = Visibility.Visible;
                ActionButton.Content = "دخول للنظام";
                LoginPasswordBox.Focus();
            }
        }
        catch (Exception ex)
        {
            ShowError($"تعذر تحميل بيانات الدخول: {ex.Message}");
        }
    }

    private void SetupPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SetupConfirmBox.Focus();
            e.Handled = true;
        }
    }

    private void LoginPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            ActionButton_Click(sender, e);
    }

    private async void ActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting) return;
        _isSubmitting = true;
        ActionButton.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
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

                var (hash, salt) = AuthService.HashPassword(p1);
                if (settings == null)
                {
                    settings = new BuffetManager.Core.Models.AppSettings { Id = 1 };
                    db.AppSettings.Add(settings);
                }
                settings.PasswordHash = hash;
                settings.PasswordSalt = salt;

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
        catch (Exception ex)
        {
            AppLogger.LogError("LoginWindow", "Authentication failed", ex);
            ShowError($"تعذر إتمام تسجيل الدخول: {ex.Message}");
        }
        finally
        {
            _isSubmitting = false;
            ActionButton.IsEnabled = true;
        }
    }

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }
}
