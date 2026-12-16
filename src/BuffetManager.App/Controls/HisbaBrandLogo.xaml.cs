using System.Windows;
using System.Windows.Controls;

namespace BuffetManager.App.Controls;

public partial class HisbaBrandLogo : UserControl
{
    public static readonly DependencyProperty IconSizeProperty =
        DependencyProperty.Register(
            nameof(IconSize),
            typeof(double),
            typeof(HisbaBrandLogo),
            new PropertyMetadata(44d, OnIconSizeChanged));

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public HisbaBrandLogo()
    {
        InitializeComponent();
        UpdateSize(IconSize);
    }

    private static void OnIconSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HisbaBrandLogo ctrl && e.NewValue is double val)
            ctrl.UpdateSize(val);
    }

    private void UpdateSize(double size)
    {
        LogoBadge.Width = size;
        LogoBadge.Height = size;
        var radius = Math.Round(size * 0.23, 1);
        LogoBadge.CornerRadius = new CornerRadius(radius);
        LogoBadge.BorderThickness = new Thickness(size < 24 ? 0.8 : 1.0);
        LogoViewbox.Margin = new Thickness(Math.Max(1.0, Math.Round(size * 0.11, 1)));
    }
}
