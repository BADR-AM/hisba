using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using BuffetManager.App.ViewModels;

namespace BuffetManager.App.Controls;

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
        Loaded += (_, _) => RedrawLines();
    }

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AnimatedRevenueChart chart)
        {
            if (e.NewValue is INotifyCollectionChanged ncc)
                ncc.CollectionChanged += (_, _) => chart.RedrawLines();
            chart.Dispatcher.BeginInvoke(chart.RedrawLines);
        }
    }

    private void Chart_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawLines();

    private void RedrawLines()
    {
        LinesCanvas.Children.Clear();
        if (Points == null) return;

        var list = Points.OfType<ChartBarPoint>().ToList();
        if (list.Count == 0) return;

        double w = LinesCanvas.ActualWidth;
        double h = LinesCanvas.ActualHeight;
        if (w <= 10 || h <= 10) return;

        // Find max scale matching heights computed in VM (maxChartHeight = 195)
        double maxH = 195.0;
        double colW = w / list.Count;

        var cashPts = new PointCollection();
        var floorPts = new PointCollection();

        // Notice parent Grid is FlowDirection=RightToLeft, so UniformGrid places item 0 on the right!
        // In Canvas (FlowDirection=LeftToRight), item i center X = w - (i + 0.5) * colW
        for (int i = 0; i < list.Count; i++)
        {
            double x = w - (i + 0.5) * colW;
            double yCash = h - Math.Min(h - 6, (list[i].NetCashHeight / maxH) * (h - 10));
            double yFloor = h - Math.Min(h - 6, (list[i].FloorAddedHeight / maxH) * (h - 10));

            cashPts.Add(new Point(x, yCash));
            floorPts.Add(new Point(x, yFloor));
        }

        DrawSeriesLine(floorPts, Color.FromRgb(0x25, 0x63, 0xEB));
        DrawSeriesLine(cashPts, Color.FromRgb(0x06, 0xB6, 0xD4));
    }

    private void DrawSeriesLine(PointCollection pts, Color color)
    {
        var brush = new SolidColorBrush(color);
        if (pts.Count > 1)
        {
            var poly = new Polyline
            {
                Points = pts,
                Stroke = brush,
                StrokeThickness = 2.5,
                StrokeLineJoin = PenLineJoin.Round
            };
            LinesCanvas.Children.Add(poly);
        }

        foreach (var pt in pts)
        {
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = brush,
                Stroke = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
                StrokeThickness = 1.5
            };
            Canvas.SetLeft(dot, pt.X - 4);
            Canvas.SetTop(dot, pt.Y - 4);
            LinesCanvas.Children.Add(dot);
        }
    }
}
