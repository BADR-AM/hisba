using System;
using System.Threading;
using System.Windows;
using Velopack;

namespace BuffetManager.App;

public static class Program
{
    private static Mutex? _singleInstanceMutex;
    private static bool _ownsMutex;

    public static void ReleaseSingleInstanceMutex()
    {
        if (_singleInstanceMutex == null || !_ownsMutex) return;
        try { _singleInstanceMutex.ReleaseMutex(); } catch { }
        _ownsMutex = false;
    }

    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        App.ConfigureProcessCultureAndNumberSubstitution();

        _singleInstanceMutex = new Mutex(false, @"Local\Hisba_BuffetManager_SingleInstance");
        try
        {
            _ownsMutex = _singleInstanceMutex.WaitOne(TimeSpan.FromSeconds(4));
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
        }

        if (!_ownsMutex)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            MessageBox.Show(
                "برنامج حِسبة يعمل بالفعل حالياً.\nتحقق من شريط المهام أو أغلق النسخة المفتوحة أولاً.",
                "تنبيه — حِسبة",
                MessageBoxButton.OK,
                MessageBoxImage.Information,
                MessageBoxResult.OK,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }

        try
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
        finally
        {
            ReleaseSingleInstanceMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
    }
}
