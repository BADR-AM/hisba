using ScottPlot;
using ScottPlot.WPF;

namespace BuffetManager.App.Helpers;

/// <summary>
/// تنسيق موحد للرسوم البيانية (ScottPlot) متزامن تلقائياً مع الوضع الليلي والنهاري لنظام حِسبة.
/// </summary>
public static class ScottPlotThemeHelper
{
    public static void ApplyTheme(WpfPlot control, bool isDark)
    {
        var plt = control.Plot;

        if (isDark)
        {
            plt.FigureBackground.Color = Color.FromHex("#1E293B");
            plt.DataBackground.Color = Color.FromHex("#0F172A");
            plt.Axes.Color(Color.FromHex("#CBD5E1"));
            plt.Grid.MajorLineColor = Color.FromHex("#334155").WithAlpha(0.55);
            plt.Legend.BackgroundColor = Color.FromHex("#1E293B");
            plt.Legend.FontColor = Color.FromHex("#F8FAFC");
            plt.Legend.OutlineColor = Color.FromHex("#334155");
        }
        else
        {
            plt.FigureBackground.Color = Color.FromHex("#FFFFFF");
            plt.DataBackground.Color = Color.FromHex("#F8FAFC");
            plt.Axes.Color(Color.FromHex("#334155"));
            plt.Grid.MajorLineColor = Color.FromHex("#CBD5E1").WithAlpha(0.75);
            plt.Legend.BackgroundColor = Color.FromHex("#FFFFFF");
            plt.Legend.FontColor = Color.FromHex("#0F172A");
            plt.Legend.OutlineColor = Color.FromHex("#CBD5E1");
        }

        // استخدام خط نظام واضح وتفضيل الأرقام اللاتينية 0-9 داخل الرسم
        plt.Axes.Bottom.TickLabelStyle.FontName = "Segoe UI";
        plt.Axes.Left.TickLabelStyle.FontName = "Segoe UI";
        plt.Axes.Title.Label.FontName = "Segoe UI";
        plt.Axes.Title.Label.ForeColor = isDark ? Color.FromHex("#F8FAFC") : Color.FromHex("#0F172A");
    }
}
