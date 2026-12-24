using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using BuffetManager.App.Helpers;

namespace BuffetManager.App.Controls;

/// <summary>
/// عرض 3D تفاعلي عبر HelixToolkit.Wpf لمقارنة الأركان المالية الأربعة (الأرضية، الكاش، الربح، الدين).
/// </summary>
public partial class FinancialPillars3DControl : UserControl
{
    public static readonly DependencyProperty FloorValueProperty =
        DependencyProperty.Register(nameof(FloorValue), typeof(decimal), typeof(FinancialPillars3DControl),
            new PropertyMetadata(0m, OnMetricChanged));

    public static readonly DependencyProperty NetCashValueProperty =
        DependencyProperty.Register(nameof(NetCashValue), typeof(decimal), typeof(FinancialPillars3DControl),
            new PropertyMetadata(0m, OnMetricChanged));

    public static readonly DependencyProperty NetProfitValueProperty =
        DependencyProperty.Register(nameof(NetProfitValue), typeof(decimal), typeof(FinancialPillars3DControl),
            new PropertyMetadata(0m, OnMetricChanged));

    public static readonly DependencyProperty GameyaDebtValueProperty =
        DependencyProperty.Register(nameof(GameyaDebtValue), typeof(decimal), typeof(FinancialPillars3DControl),
            new PropertyMetadata(0m, OnMetricChanged));

    public decimal FloorValue
    {
        get => (decimal)GetValue(FloorValueProperty);
        set => SetValue(FloorValueProperty, value);
    }

    public decimal NetCashValue
    {
        get => (decimal)GetValue(NetCashValueProperty);
        set => SetValue(NetCashValueProperty, value);
    }

    public decimal NetProfitValue
    {
        get => (decimal)GetValue(NetProfitValueProperty);
        set => SetValue(NetProfitValueProperty, value);
    }

    public decimal GameyaDebtValue
    {
        get => (decimal)GetValue(GameyaDebtValueProperty);
        set => SetValue(GameyaDebtValueProperty, value);
    }

    public FinancialPillars3DControl()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdatePillars();
    }

    private static void OnMetricChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FinancialPillars3DControl ctrl)
            ctrl.Dispatcher.BeginInvoke(ctrl.UpdatePillars);
    }

    private void UpdatePillars()
    {
        decimal maxVal = Math.Max(1m,
            Math.Max(Math.Max(Math.Abs(FloorValue), Math.Abs(NetCashValue)),
                     Math.Max(Math.Abs(NetProfitValue), Math.Abs(GameyaDebtValue))));

        const double maxHeight = 3.2;
        AnimatePillar(FloorScale, Math.Max(0.15, (double)(Math.Max(0m, FloorValue) / maxVal) * maxHeight));
        AnimatePillar(CashScale, Math.Max(0.15, (double)(Math.Max(0m, NetCashValue) / maxVal) * maxHeight));
        AnimatePillar(ProfitScale, Math.Max(0.15, (double)(Math.Max(0m, NetProfitValue) / maxVal) * maxHeight));
        AnimatePillar(DebtScale, Math.Max(0.15, (double)(Math.Max(0m, GameyaDebtValue) / maxVal) * maxHeight));

        FloorLegendVal.Text = FloorValue.ToString("N0", CultureInfo.InvariantCulture);
        CashLegendVal.Text = NetCashValue.ToString("N0", CultureInfo.InvariantCulture);
        ProfitLegendVal.Text = NetProfitValue.ToString("N0", CultureInfo.InvariantCulture);
        DebtLegendVal.Text = GameyaDebtValue.ToString("N0", CultureInfo.InvariantCulture);
    }

    private static void AnimatePillar(ScaleTransform3D scale, double targetY)
    {
        if (MotionBehaviors.IsReducedMotion || !SystemParameters.ClientAreaAnimation)
        {
            scale.BeginAnimation(ScaleTransform3D.ScaleYProperty, null);
            scale.ScaleY = targetY;
            return;
        }

        var anim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(520))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        scale.BeginAnimation(ScaleTransform3D.ScaleYProperty, anim);
    }

    private void ResetCamera_Click(object sender, RoutedEventArgs e)
    {
        SceneCamera.Position = new Point3D(5.8, 4.6, 7.4);
        SceneCamera.LookDirection = new Vector3D(-5.8, -3.5, -7.4);
        SceneCamera.UpDirection = new Vector3D(0, 1, 0);
    }
}
