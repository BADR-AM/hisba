using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace BuffetManager.App.Controls;

public partial class AnimatedRevenueChart : UserControl
{
    public static readonly DependencyProperty PointsProperty =
        DependencyProperty.Register(nameof(Points), typeof(IEnumerable), typeof(AnimatedRevenueChart), new PropertyMetadata(null));

    public static readonly DependencyProperty HasDataProperty =
        DependencyProperty.Register(nameof(HasData), typeof(bool), typeof(AnimatedRevenueChart), new PropertyMetadata(false));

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
    }
}
