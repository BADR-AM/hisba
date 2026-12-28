using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BuffetManager.App.Helpers;
using BuffetManager.App.Services;
using BuffetManager.Core.Services;
using SkiaSharp;
using SkiaSharp.Skottie;
using SkiaSharp.Views.Desktop;

namespace BuffetManager.App.Controls;

/// <summary>
/// مشغّل رسوم Lottie المتجهية عبر SkiaSharp.Skottie مع إيقاف تلقائي عند الإخفاء أو تفعيل تقليل الحركة.
/// </summary>
public partial class LottieAnimationControl : UserControl
{
    public static readonly DependencyProperty SourceUriProperty =
        DependencyProperty.Register(nameof(SourceUri), typeof(string), typeof(LottieAnimationControl),
            new PropertyMetadata(string.Empty, OnSourceChanged));

    public static readonly DependencyProperty AutoPlayProperty =
        DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(LottieAnimationControl),
            new PropertyMetadata(true, OnPlaybackPropertyChanged));

    public static readonly DependencyProperty LoopProperty =
        DependencyProperty.Register(nameof(Loop), typeof(bool), typeof(LottieAnimationControl),
            new PropertyMetadata(true, OnPlaybackPropertyChanged));

    public static readonly DependencyProperty SpeedProperty =
        DependencyProperty.Register(nameof(Speed), typeof(double), typeof(LottieAnimationControl),
            new PropertyMetadata(1.0, OnPlaybackPropertyChanged));

    public string SourceUri
    {
        get => (string)GetValue(SourceUriProperty);
        set => SetValue(SourceUriProperty, value);
    }

    public bool AutoPlay
    {
        get => (bool)GetValue(AutoPlayProperty);
        set => SetValue(AutoPlayProperty, value);
    }

    public bool Loop
    {
        get => (bool)GetValue(LoopProperty);
        set => SetValue(LoopProperty, value);
    }

    public double Speed
    {
        get => (double)GetValue(SpeedProperty);
        set => SetValue(SpeedProperty, value);
    }

    private SkiaSharp.Skottie.Animation? _animation;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private bool _isLoaded;

    public LottieAnimationControl()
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
            LoadAnimation();
            UpdatePlaybackState();
        };
        Unloaded += (_, _) =>
        {
            _isLoaded = false;
            MotionBehaviors.ReducedMotionChanged -= OnReducedMotionChanged;
            StopPlayback();
            _animation?.Dispose();
            _animation = null;
        };
        IsVisibleChanged += (_, _) => UpdatePlaybackState();
    }

    public void Restart()
    {
        _clock.Restart();
        _animation?.Seek(0);
        SkiaCanvas.InvalidateVisual();
        UpdatePlaybackState();
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LottieAnimationControl ctrl && ctrl._isLoaded)
        {
            ctrl.LoadAnimation();
            ctrl.UpdatePlaybackState();
        }
    }

    private static void OnPlaybackPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LottieAnimationControl ctrl)
            ctrl.UpdatePlaybackState();
    }

    private void OnReducedMotionChanged() => Dispatcher.BeginInvoke(UpdatePlaybackState);

    private void LoadAnimation()
    {
        _animation?.Dispose();
        _animation = null;

        if (string.IsNullOrWhiteSpace(SourceUri))
            return;

        try
        {
            var uri = new Uri(SourceUri, UriKind.RelativeOrAbsolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo?.Stream == null)
                return;

            using var stream = streamInfo.Stream;
            if (SkiaSharp.Skottie.Animation.TryCreate(stream, out var anim) && anim != null)
            {
                _animation = anim;
                _clock.Restart();
                if (MotionBehaviors.IsReducedMotion)
                    _animation.Seek(Loop ? 0.25 : 1.0);
                else
                    _animation.Seek(0);
            }
        }
        catch (Exception ex)
        {
            AppLogger.LogWarning("LottieAnimationControl.Load", $"Failed loading '{SourceUri}': {ex.Message}");
            _animation = null;
        }
        finally
        {
            SkiaCanvas.InvalidateVisual();
        }
    }

    private void UpdatePlaybackState()
    {
        if (!_isLoaded || _animation == null || !IsVisible || !AutoPlay || MotionBehaviors.IsReducedMotion)
        {
            StopPlayback();
            if (_animation != null && MotionBehaviors.IsReducedMotion)
            {
                _animation.Seek(Loop ? 0.25 : 1.0);
                SkiaCanvas.InvalidateVisual();
            }
            return;
        }

        if (!_clock.IsRunning)
            _clock.Start();
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private void StopPlayback()
    {
        _timer.Stop();
        _clock.Stop();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        if (_animation == null)
        {
            StopPlayback();
            return;
        }

        var durationSec = _animation.Duration.TotalSeconds;
        if (durationSec <= 0.001)
        {
            StopPlayback();
            return;
        }

        double safeSpeed = double.IsFinite(Speed) ? Math.Max(0.1, Speed) : 1.0;
        double elapsed = _clock.Elapsed.TotalSeconds * safeSpeed;
        if (Loop)
        {
            double progress = (elapsed % durationSec) / durationSec;
            _animation.Seek(progress);
        }
        else
        {
            double progress = Math.Min(1.0, elapsed / durationSec);
            _animation.Seek(progress);
            if (progress >= 1.0)
                StopPlayback();
        }

        SkiaCanvas.InvalidateVisual();
    }

    private void SkiaCanvas_PaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        if (_animation == null)
            return;

        var srcW = (float)_animation.Size.Width;
        var srcH = (float)_animation.Size.Height;
        if (srcW <= 0 || srcH <= 0)
            return;

        float scale = Math.Min(e.Info.Width / srcW, e.Info.Height / srcH);
        float drawW = srcW * scale;
        float drawH = srcH * scale;
        float offsetX = (e.Info.Width - drawW) / 2f;
        float offsetY = (e.Info.Height - drawH) / 2f;

        var dst = new SKRect(offsetX, offsetY, offsetX + drawW, offsetY + drawH);
        _animation.Render(canvas, dst);
    }
}
