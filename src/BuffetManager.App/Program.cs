using System;
using System.Threading;
using System.Windows;
using Velopack;

namespace BuffetManager.App;

public static class Program
{
    private static Mutex? _singleInstanceMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        App.ConfigureProcessCultureAndNumberSubstitution();

        _singleInstanceMutex = new Mutex(true, @"Local\Hisba_BuffetManager_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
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
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            _singleInstanceMutex?.Dispose();
        }
    }
}
