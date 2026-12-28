using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BuffetManager.App.Helpers;

namespace BuffetManager.App.Controls;

/// <summary>
/// شعار حِسبة ثلاثي الأبعاد تفاعلي عبر HelixToolkit.Wpf مع إيقاف الدوران تلقائياً في وضع تقليل الحركة.
/// </summary>
public partial class Hisba3DBadgeControl : UserControl
{
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private bool _isLoaded;

    public Hisba3DBadgeControl()
    {
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _timer.Tick += Timer_Tick;

        Loaded += (_, _) =>
        {
            _isLoaded = true;
            MotionBehaviors.ReducedMotionChanged -= OnReducedMotionChanged;
            MotionBehaviors.ReducedMotionChanged += OnReducedMotionChanged;
            UpdateMotionState();
        };
        Unloaded += (_, _) =>
        {
            _isLoaded = false;
            MotionBehaviors.ReducedMotionChanged -= OnReducedMotionChanged;
            _timer.Stop();
            _clock.Stop();
        };
        IsVisibleChanged += (_, _) => UpdateMotionState();
    }

    private void OnReducedMotionChanged() => Dispatcher.BeginInvoke(UpdateMotionState);

    private void UpdateMotionState()
    {
        if (!_isLoaded || !IsVisible || MotionBehaviors.IsReducedMotion)
        {
            _timer.Stop();
            _clock.Stop();
            SpinRotation.Angle = -18;
            FloatTransform.OffsetY = 0;
            return;
        }

        if (!_clock.IsRunning)
            _clock.Start();
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        double t = _clock.Elapsed.TotalSeconds;
        SpinRotation.Angle = Math.Sin(t * 0.9) * 26.0;
        FloatTransform.OffsetY = Math.Sin(t * 1.8) * 0.08;
    }
}
