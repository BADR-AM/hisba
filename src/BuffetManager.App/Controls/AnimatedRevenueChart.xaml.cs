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
        RedrawLines();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(RedrawLines);

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (Points is INotifyCollectionChanged ncc)
            ncc.CollectionChanged -= OnCollectionChanged;
    }

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AnimatedRevenueChart chart)
        {
            if (e.OldValue is INotifyCollectionChanged oldNcc)
                oldNcc.CollectionChanged -= chart.OnCollectionChanged;
            if (e.NewValue is INotifyCollectionChanged newNcc)
                newNcc.CollectionChanged += chart.OnCollectionChanged;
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

        double maxH = 195.0;
        double scale = h < maxH ? Math.Max(0.1, (h - 6.0) / maxH) : 1.0;
        double colW = w / list.Count;

        var cashPts = new List<Point>();
        var floorPts = new List<Point>();

        for (int i = 0; i < list.Count; i++)
        {
            double x = w - (i + 0.5) * colW;
            double yCash = Math.Clamp(h - (list[i].NetCashHeight * scale), 4, h - 2);
            double yFloor = Math.Clamp(h - (list[i].FloorAddedHeight * scale), 4, h - 2);

            cashPts.Add(new Point(x, yCash));
            floorPts.Add(new Point(x, yFloor));
        }

        var floorColor = (TryFindResource("AccentBlueBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x25, 0x63, 0xEB);
        var cashColor = (TryFindResource("AccentCyanBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x06, 0xB6, 0xD4);
        DrawSmoothSplineWithArea(floorPts, h, floorColor, areaAlpha: 38);
        DrawSmoothSplineWithArea(cashPts, h, cashColor, areaAlpha: 44);
    }

    private void DrawSmoothSplineWithArea(List<Point> pts, double bottomY, Color color, byte areaAlpha)
    {
        if (pts.Count == 0) return;

        if (pts.Count > 1)
        {
            // Build smooth cubic Bezier segments through all points
            var strokeFigure = new PathFigure { StartPoint = pts[0], IsClosed = false };
            var areaFigure = new PathFigure { StartPoint = new Point(pts[0].X, bottomY), IsClosed = true };
            areaFigure.Segments.Add(new LineSegment(pts[0], false));

            for (int i = 0; i < pts.Count - 1; i++)
            {
                var p0 = i > 0 ? pts[i - 1] : pts[0];
                var p1 = pts[i];
                var p2 = pts[i + 1];
                var p3 = i + 2 < pts.Count ? pts[i + 2] : p2;

                var cp1 = new Point(
                    p1.X + (p2.X - p0.X) / 6.0,
                    p1.Y + (p2.Y - p0.Y) / 6.0);
                var cp2 = new Point(
                    p2.X - (p3.X - p1.X) / 6.0,
                    p2.Y - (p3.Y - p1.Y) / 6.0);

                strokeFigure.Segments.Add(new BezierSegment(cp1, cp2, p2, true));
                areaFigure.Segments.Add(new BezierSegment(cp1, cp2, p2, true));
            }

            areaFigure.Segments.Add(new LineSegment(new Point(pts[^1].X, bottomY), false));

            var areaBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops = new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(areaAlpha, color.R, color.G, color.B), 0),
                    new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1)
                }
            };

            LinesCanvas.Children.Add(new Path
            {
                Data = new PathGeometry(new[] { areaFigure }),
                Fill = areaBrush
            });

            LinesCanvas.Children.Add(new Path
            {
                Data = new PathGeometry(new[] { strokeFigure }),
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 2.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }

        var dotStroke = Application.Current?.Resources["CardBgBrush"] as Brush ?? new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
        foreach (var pt in pts)
        {
            var dot = new Ellipse
            {
                Width = 8.5,
                Height = 8.5,
                Fill = new SolidColorBrush(color),
                Stroke = dotStroke,
                StrokeThickness = 1.8
            };
            Canvas.SetLeft(dot, pt.X - 4.25);
            Canvas.SetTop(dot, pt.Y - 4.25);
            LinesCanvas.Children.Add(dot);
        }
    }
}
