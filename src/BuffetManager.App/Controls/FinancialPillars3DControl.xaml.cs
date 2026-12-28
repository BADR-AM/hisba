using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;

namespace BuffetManager.App.Controls;

/// <summary>
/// عرض 3D تفاعلي عبر HelixToolkit.Wpf لمقارنة الأركان المالية الأربعة (الأرضية، الكاش، الربح، الدين).
/// يعرض القيم السالبة بلون أحمر وأسفل مستوى الشبكة لإظهار العجز أو الخسارة بوضوح.
/// </summary>
public partial class FinancialPillars3DControl : UserControl
{
    private static readonly SolidColorBrush CyanBrush = CreateFrozenBrush(0xFF, 0x06, 0xB6, 0xD4);
    private static readonly SolidColorBrush BlueBrush = CreateFrozenBrush(0xFF, 0x3B, 0x82, 0xF6);
    private static readonly SolidColorBrush EmeraldBrush = CreateFrozenBrush(0xFF, 0x10, 0xB9, 0x81);
    private static readonly SolidColorBrush AmberBrush = CreateFrozenBrush(0xFF, 0xF5, 0x9E, 0x0B);
    private static readonly SolidColorBrush DeficitRedBrush = CreateFrozenBrush(0xFF, 0xEF, 0x44, 0x44);
    private static readonly SolidColorBrush DeficitEmissiveBrush = CreateFrozenBrush(0x28, 0xEF, 0x44, 0x44);

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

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
        Loaded += (_, _) =>
        {
            MotionBehaviors.ReducedMotionChanged -= OnExternalStateChanged;
            MotionBehaviors.ReducedMotionChanged += OnExternalStateChanged;
            AppStateService.ThemeApplied -= OnThemeApplied;
            AppStateService.ThemeApplied += OnThemeApplied;
            ApplyGridTheme();
            UpdatePillars();
        };
        Unloaded += (_, _) =>
        {
            MotionBehaviors.ReducedMotionChanged -= OnExternalStateChanged;
            AppStateService.ThemeApplied -= OnThemeApplied;
        };
    }

    private void OnExternalStateChanged() => Dispatcher.BeginInvoke(UpdatePillars);

    private void OnThemeApplied(bool _) => Dispatcher.BeginInvoke(() =>
    {
        ApplyGridTheme();
        UpdatePillars();
    });

    private void ApplyGridTheme()
    {
        if (TryFindResource("CardBorderBrush") is SolidColorBrush borderBrush)
        {
            FloorGrid.Fill = CreateFrozenBrush(0x99, borderBrush.Color.R, borderBrush.Color.G, borderBrush.Color.B);
        }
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

        const double maxHeight = 3.0;
        UpdateSinglePillar(FloorValue, maxVal, maxHeight, FloorOffset, FloorScale, FloorDiffuse, FloorEmissive, CyanBrush, null, FloorLegendVal);
        UpdateSinglePillar(NetCashValue, maxVal, maxHeight, CashOffset, CashScale, CashDiffuse, CashEmissive, BlueBrush, CashDot, CashLegendVal);
        UpdateSinglePillar(NetProfitValue, maxVal, maxHeight, ProfitOffset, ProfitScale, ProfitDiffuse, ProfitEmissive, EmeraldBrush, ProfitDot, ProfitLegendVal);
        UpdateSinglePillar(GameyaDebtValue, maxVal, maxHeight, DebtOffset, DebtScale, DebtDiffuse, DebtEmissive, AmberBrush, null, DebtLegendVal);
    }

    private void UpdateSinglePillar(
        decimal value,
        decimal maxVal,
        double maxHeight,
        TranslateTransform3D offset,
        ScaleTransform3D scale,
        DiffuseMaterial diffuse,
        EmissiveMaterial emissive,
        Brush normalBrush,
        System.Windows.Shapes.Ellipse? legendDot,
        TextBlock legendText)
    {
        bool isNegative = value < 0m;
        double magnitude = Math.Max(0.15, (double)(Math.Abs(value) / maxVal) * maxHeight);

        offset.OffsetY = isNegative ? -0.5 : 0.5;
        diffuse.Brush = isNegative ? DeficitRedBrush : normalBrush;
        if (isNegative)
            emissive.Brush = DeficitEmissiveBrush;
        else if (normalBrush is SolidColorBrush sb)
            emissive.Brush = CreateFrozenBrush(0x26, sb.Color.R, sb.Color.G, sb.Color.B);

        if (legendDot != null)
            legendDot.Fill = isNegative ? DeficitRedBrush : normalBrush;

        legendText.Text = value.ToString("N0", CultureInfo.InvariantCulture);
        if (isNegative)
            legendText.Foreground = DeficitRedBrush;
        else if (TryFindResource("PrimaryTextBrush") is Brush primary)
            legendText.Foreground = primary;

        AnimatePillar(scale, magnitude);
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
        SceneCamera.Position = new Point3D(6.2, 4.4, 8.6);
        SceneCamera.LookDirection = new Vector3D(-6.2, -4.0, -8.6);
        SceneCamera.UpDirection = new Vector3D(0, 1, 0);
    }
}
