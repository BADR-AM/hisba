using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;
using BuffetManager.App.ViewModels;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace BuffetManager.App.Controls;

/// <summary>
/// رسم بياني 2D تفاعلي لحركة الإيراد اليومي والتربيح والأرباح باستخدام LiveCharts2 و SkiaSharp.
/// </summary>
public partial class AnimatedRevenueChart : UserControl
{
    public static readonly DependencyProperty PointsProperty =
        DependencyProperty.Register(nameof(Points), typeof(IEnumerable), typeof(AnimatedRevenueChart),
            new PropertyMetadata(null, OnPointsChanged));

    public static readonly DependencyProperty HasDataProperty =
        DependencyProperty.Register(nameof(HasData), typeof(bool), typeof(AnimatedRevenueChart),
            new PropertyMetadata(false, (_, _) => { }));

    public IEnumerable? Points
    {
        get => (IEnumerable?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public bool HasData
    {
        get => (bool)GetValue(HasDataProperty);
        set => SetValue(HasDataProperty, value);
    }

    public AnimatedRevenueChart()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Points is INotifyCollectionChanged ncc)
        {
            ncc.CollectionChanged -= OnCollectionChanged;
            ncc.CollectionChanged += OnCollectionChanged;
        }
        MotionBehaviors.ReducedMotionChanged -= OnReducedMotionChanged;
        MotionBehaviors.ReducedMotionChanged += OnReducedMotionChanged;
        AppStateService.ThemeApplied -= OnThemeApplied;
        AppStateService.ThemeApplied += OnThemeApplied;
        UpdateChartSeries();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        MotionBehaviors.ReducedMotionChanged -= OnReducedMotionChanged;
        AppStateService.ThemeApplied -= OnThemeApplied;
        if (Points is INotifyCollectionChanged ncc)
            ncc.CollectionChanged -= OnCollectionChanged;
    }

    private void OnThemeApplied(bool _) => Dispatcher.BeginInvoke(UpdateChartSeries);

    private void OnReducedMotionChanged() => Dispatcher.BeginInvoke(UpdateChartSeries);

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(UpdateChartSeries);

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AnimatedRevenueChart chart)
        {
            if (e.OldValue is INotifyCollectionChanged oldNcc)
                oldNcc.CollectionChanged -= chart.OnCollectionChanged;
            if (e.NewValue is INotifyCollectionChanged newNcc)
                newNcc.CollectionChanged += chart.OnCollectionChanged;
            chart.Dispatcher.BeginInvoke(chart.UpdateChartSeries);
        }
    }

    private void UpdateChartSeries()
    {
        var list = Points?.OfType<ChartBarPoint>().ToList() ?? new List<ChartBarPoint>();
        if (list.Count == 0)
        {
            RevenueCartesianChart.Series = Array.Empty<ISeries>();
            return;
        }

        var speed = MotionBehaviors.IsReducedMotion
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(520);

        var secondaryColor = ResolveSkColor("SecondaryTextBrush", new SKColor(0x94, 0xA3, 0xB8));
        var gridColor = ResolveSkColor("CardBorderBrush", new SKColor(0x1E, 0x29, 0x3B)).WithAlpha(135);
        var cardBg = ResolveSkColor("CardBgBrush", new SKColor(0x11, 0x18, 0x27));
        var primaryText = ResolveSkColor("PrimaryTextBrush", new SKColor(0xFF, 0xFF, 0xFF));

        var labels = list.Select(p => p.DateLabel).ToArray();
        var profitVals = list.Select(p => (double)p.InvoiceProfit).ToArray();
        var floorVals = list.Select(p => (double)p.FloorAdded).ToArray();
        var cashVals = list.Select(p => (double)p.NetCash).ToArray();

        RevenueCartesianChart.AnimationsSpeed = speed;
        RevenueCartesianChart.EasingFunction = EasingFunctions.ExponentialOut;
        RevenueCartesianChart.TooltipBackgroundPaint = new SolidColorPaint(cardBg);
        RevenueCartesianChart.TooltipTextPaint = new SolidColorPaint(primaryText);
        RevenueCartesianChart.TooltipTextSize = 12;

        RevenueCartesianChart.XAxes =
        [
            new Axis
            {
                Labels = labels,
                LabelsPaint = new SolidColorPaint(secondaryColor),
                TextSize = 11,
                SeparatorsPaint = null
            }
        ];

        RevenueCartesianChart.YAxes =
        [
            new Axis
            {
                LabelsPaint = new SolidColorPaint(secondaryColor),
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(gridColor) { StrokeThickness = 1 },
                Labeler = v => v.ToString("N0", CultureInfo.InvariantCulture)
            }
        ];

        RevenueCartesianChart.Series =
        [
            new ColumnSeries<double>
            {
                Name = "ربح الفواتير",
                Values = profitVals,
                MaxBarWidth = 18,
                Rx = 5,
                Ry = 5,
                Fill = new LinearGradientPaint(
                    [new SKColor(0x10, 0xB9, 0x81, 225), new SKColor(0x05, 0x96, 0x69, 175)],
                    new SKPoint(0, 0),
                    new SKPoint(0, 1))
            },
            new LineSeries<double>
            {
                Name = "المضاف للأرضية",
                Values = floorVals,
                LineSmoothness = 0.55,
                GeometrySize = 6,
                Stroke = new SolidColorPaint(new SKColor(0x3B, 0x82, 0xF6)) { StrokeThickness = 2.6f },
                GeometryStroke = new SolidColorPaint(new SKColor(0x3B, 0x82, 0xF6)) { StrokeThickness = 2f },
                GeometryFill = new SolidColorPaint(cardBg),
                Fill = new LinearGradientPaint(
                    [new SKColor(0x3B, 0x82, 0xF6, 52), new SKColor(0x3B, 0x82, 0xF6, 0)],
                    new SKPoint(0, 0),
                    new SKPoint(0, 1))
            },
            new LineSeries<double>
            {
                Name = "صافي الكاش اليومي",
                Values = cashVals,
                LineSmoothness = 0.55,
                GeometrySize = 7,
                Stroke = new SolidColorPaint(new SKColor(0x06, 0xB6, 0xD4)) { StrokeThickness = 2.8f },
                GeometryStroke = new SolidColorPaint(new SKColor(0x06, 0xB6, 0xD4)) { StrokeThickness = 2.2f },
                GeometryFill = new SolidColorPaint(cardBg),
                Fill = new LinearGradientPaint(
                    [new SKColor(0x06, 0xB6, 0xD4, 60), new SKColor(0x06, 0xB6, 0xD4, 0)],
                    new SKPoint(0, 0),
                    new SKPoint(0, 1))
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
