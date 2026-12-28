using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Wpf.Ui.Animations;

namespace BuffetManager.App.Helpers;

/// <summary>
/// سلوكيات حركة ذكية للواجهات والأرقام مع دعم وضع تقليل الحركة (Reduced Motion).
/// </summary>
public static class MotionBehaviors
{
    public static bool IsReducedMotion { get; private set; }
    public static event Action? ReducedMotionChanged;

    public static void SetReducedMotion(bool reduced)
    {
        if (IsReducedMotion == reduced)
            return;
        IsReducedMotion = reduced;
        ReducedMotionChanged?.Invoke();
    }

    public static void ApplyPageTransition(FrameworkElement target)
    {
        target.BeginAnimation(UIElement.OpacityProperty, null);

        if (IsReducedMotion || !SystemParameters.ClientAreaAnimation)
        {
            target.Opacity = 1;
            return;
        }

        try
        {
            if (!TransitionAnimationProvider.ApplyTransition(target, Transition.FadeInWithSlide, 220))
            {
                target.BeginAnimation(UIElement.OpacityProperty, null);
                target.Opacity = 1;
            }
        }
        catch
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1;
        }
    }

    public static readonly DependencyProperty AnimatedCurrencyValueProperty =
        DependencyProperty.RegisterAttached(
            "AnimatedCurrencyValue",
            typeof(decimal),
            typeof(MotionBehaviors),
            new PropertyMetadata(decimal.MinValue, OnAnimatedCurrencyValueChanged));

    public static readonly DependencyProperty AnimatedSuffixProperty =
        DependencyProperty.RegisterAttached(
            "AnimatedSuffix",
            typeof(string),
            typeof(MotionBehaviors),
            new PropertyMetadata(" ج.م"));

    public static decimal GetAnimatedCurrencyValue(DependencyObject obj) =>
        (decimal)obj.GetValue(AnimatedCurrencyValueProperty);

    public static void SetAnimatedCurrencyValue(DependencyObject obj, decimal value) =>
        obj.SetValue(AnimatedCurrencyValueProperty, value);

    public static string GetAnimatedSuffix(DependencyObject obj) =>
        (string)obj.GetValue(AnimatedSuffixProperty);

    public static void SetAnimatedSuffix(DependencyObject obj, string value) =>
        obj.SetValue(AnimatedSuffixProperty, value);

    private static readonly DependencyProperty CurrentDisplayedProperty =
        DependencyProperty.RegisterAttached("CurrentDisplayed", typeof(decimal), typeof(MotionBehaviors), new PropertyMetadata(0m));

    private static readonly DependencyProperty ActiveTimerProperty =
        DependencyProperty.RegisterAttached("ActiveTimer", typeof(DispatcherTimer), typeof(MotionBehaviors), new PropertyMetadata(null));

    private static readonly DependencyProperty ActiveUnloadHandlerProperty =
        DependencyProperty.RegisterAttached("ActiveUnloadHandler", typeof(RoutedEventHandler), typeof(MotionBehaviors), new PropertyMetadata(null));

    private static void OnAnimatedCurrencyValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb)
            return;

        decimal targetVal = (decimal)e.NewValue;
        decimal oldVal = (decimal)tb.GetValue(CurrentDisplayedProperty);
        string suffix = GetAnimatedSuffix(tb) ?? string.Empty;

        if (tb.GetValue(ActiveTimerProperty) is DispatcherTimer existing)
        {
            existing.Stop();
            tb.SetValue(ActiveTimerProperty, null);
        }
        if (tb.GetValue(ActiveUnloadHandlerProperty) is RoutedEventHandler existingUnload)
        {
            tb.Unloaded -= existingUnload;
            tb.SetValue(ActiveUnloadHandlerProperty, null);
        }

        if (IsReducedMotion || !SystemParameters.ClientAreaAnimation || !tb.IsLoaded || oldVal == targetVal)
        {
            tb.SetValue(CurrentDisplayedProperty, targetVal);
            tb.Text = FormatIsolatedCurrency(targetVal, suffix);
            return;
        }

        const int durationMs = 340;
        const int intervalMs = 16;
        var startTick = Environment.TickCount64;
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(intervalMs)
        };

        RoutedEventHandler? onUnloaded = null;
        void Cleanup(bool snapToTarget)
        {
            timer.Stop();
            if (onUnloaded != null)
                tb.Unloaded -= onUnloaded;
            if (ReferenceEquals(tb.GetValue(ActiveTimerProperty), timer))
                tb.SetValue(ActiveTimerProperty, null);
            if (ReferenceEquals(tb.GetValue(ActiveUnloadHandlerProperty), onUnloaded))
                tb.SetValue(ActiveUnloadHandlerProperty, null);
            if (snapToTarget)
            {
                tb.SetValue(CurrentDisplayedProperty, targetVal);
                tb.Text = FormatIsolatedCurrency(targetVal, suffix);
            }
        }

        onUnloaded = (_, _) => Cleanup(snapToTarget: true);
        tb.SetValue(ActiveUnloadHandlerProperty, onUnloaded);
        tb.Unloaded += onUnloaded;

        timer.Tick += (_, _) =>
        {
            double t = Math.Clamp((Environment.TickCount64 - startTick) / (double)durationMs, 0.0, 1.0);
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
            decimal current = oldVal + (targetVal - oldVal) * (decimal)eased;
            tb.SetValue(CurrentDisplayedProperty, current);
            tb.Text = FormatIsolatedCurrency(t >= 1.0 ? targetVal : current, suffix);

            if (t >= 1.0)
                Cleanup(snapToTarget: false);
        };

        tb.SetValue(ActiveTimerProperty, timer);
        timer.Start();
    }

    private static string FormatIsolatedCurrency(decimal value, string suffix)
    {
        var num = Math.Abs(value).ToString("N2", CultureInfo.InvariantCulture);
        return value < 0
            ? $"\u2066-{num}\u2069{suffix}"
            : $"\u2066{num}\u2069{suffix}";
    }

    public static void StaggerChildrenFadeIn(Panel panel, int stepDelayMs = 45)
    {
        if (IsReducedMotion || !SystemParameters.ClientAreaAnimation)
            return;

        int idx = 0;
        foreach (UIElement child in panel.Children)
        {
            if (child.Visibility != Visibility.Visible)
                continue;

            child.Opacity = 0;
            var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
            {
                BeginTime = TimeSpan.FromMilliseconds(Math.Min(idx * stepDelayMs, 240)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            child.BeginAnimation(UIElement.OpacityProperty, anim);
            idx++;
        }
    }
}
