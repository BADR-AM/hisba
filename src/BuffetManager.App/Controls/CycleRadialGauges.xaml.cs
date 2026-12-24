using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BuffetManager.App.Helpers;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace BuffetManager.App.Controls;

/// <summary>
/// لوحة مؤشرات دائرية 2D تفاعلية (LiveCharts2) تعرض تقدم الدورة وسداد الجمعية وهامش الربح.
/// </summary>
public partial class CycleRadialGauges : UserControl
{
    public static readonly DependencyProperty CycleProgressPercentProperty =
        DependencyProperty.Register(nameof(CycleProgressPercent), typeof(double), typeof(CycleRadialGauges),
            new PropertyMetadata(0.0, OnMetricChanged));

    public static readonly DependencyProperty CycleProgressDetailProperty =
        DependencyProperty.Register(nameof(CycleProgressDetail), typeof(string), typeof(CycleRadialGauges),
            new PropertyMetadata("0 / 30 يوم", OnMetricChanged));

    public static readonly DependencyProperty DebtPayoffPercentProperty =
        DependencyProperty.Register(nameof(DebtPayoffPercent), typeof(double), typeof(CycleRadialGauges),
            new PropertyMetadata(0.0, OnMetricChanged));

    public static readonly DependencyProperty ProfitMarginPercentProperty =
        DependencyProperty.Register(nameof(ProfitMarginPercent), typeof(double), typeof(CycleRadialGauges),
            new PropertyMetadata(0.0, OnMetricChanged));

    public double CycleProgressPercent
    {
        get => (double)GetValue(CycleProgressPercentProperty);
        set => SetValue(CycleProgressPercentProperty, value);
    }

    public string CycleProgressDetail
    {
        get => (string)GetValue(CycleProgressDetailProperty);
        set => SetValue(CycleProgressDetailProperty, value);
    }

    public double DebtPayoffPercent
    {
        get => (double)GetValue(DebtPayoffPercentProperty);
        set => SetValue(DebtPayoffPercentProperty, value);
    }

    public double ProfitMarginPercent
    {
        get => (double)GetValue(ProfitMarginPercentProperty);
        set => SetValue(ProfitMarginPercentProperty, value);
    }

    public CycleRadialGauges()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateCharts();
    }

    private static void OnMetricChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CycleRadialGauges g)
            g.Dispatcher.BeginInvoke(g.UpdateCharts);
    }

    private void UpdateCharts()
    {
        var speed = MotionBehaviors.IsReducedMotion
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(480);

        var trackColor = ResolveSkColor("CardBorderBrush", new SKColor(0x1E, 0x29, 0x3B));
        var cyan = ResolveSkColor("AccentCyanBrush", new SKColor(0x06, 0xB6, 0xD4));
        var amber = ResolveSkColor("AccentAmberBrush", new SKColor(0xF5, 0x9E, 0x0B));
        var emerald = ResolveSkColor("AccentEmeraldBrush", new SKColor(0x10, 0xB9, 0x81));

        double pCycle = Math.Clamp(CycleProgressPercent, 0, 100);
        CycleProgressChart.AnimationsSpeed = speed;
        CycleProgressChart.Series = BuildRingSeries(pCycle, cyan, trackColor);
        CycleProgressLabel.Text = $"{pCycle:0}%";
        CycleProgressSub.Text = string.IsNullOrWhiteSpace(CycleProgressDetail) ? "نشطة" : CycleProgressDetail;

        double pDebt = Math.Clamp(DebtPayoffPercent, 0, 100);
        DebtPayoffChart.AnimationsSpeed = speed;
        DebtPayoffChart.Series = BuildRingSeries(pDebt, amber, trackColor);
        DebtPayoffLabel.Text = $"{pDebt:0}%";

        double pMargin = Math.Clamp(ProfitMarginPercent, 0, 100);
        MarginChart.AnimationsSpeed = speed;
        MarginChart.Series = BuildRingSeries(pMargin, emerald, trackColor);
        MarginLabel.Text = $"{pMargin:0.#}%";
    }

    private static ISeries[] BuildRingSeries(double percent, SKColor activeColor, SKColor trackColor)
    {
        double clamped = Math.Clamp(percent, 0, 100);
        double remainder = Math.Max(0, 100 - clamped);
        return
        [
            new PieSeries<double>
            {
                Values = [clamped],
                InnerRadius = 21,
                MaxRadialColumnWidth = 8,
                Fill = new SolidColorPaint(activeColor),
                IsHoverable = false,
                AnimationsSpeed = TimeSpan.FromMilliseconds(420)
            },
            new PieSeries<double>
            {
                Values = [remainder],
                InnerRadius = 21,
                MaxRadialColumnWidth = 8,
                Fill = new SolidColorPaint(trackColor.WithAlpha(160)),
                IsHoverable = false,
                AnimationsSpeed = TimeSpan.FromMilliseconds(420)
            }
        ];
    }

    private SKColor ResolveSkColor(string key, SKColor fallback)
    {
        if (TryFindResource(key) is SolidColorBrush b)
            return new SKColor(b.Color.R, b.Color.G, b.Color.B, b.Color.A);
        return fallback;
    }
}
