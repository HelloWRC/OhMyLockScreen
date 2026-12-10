using System;
using System.Diagnostics;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;

namespace OhMyLockScreen.Controls.UI;

/// <summary>锁屏生命周期在应用启动后到场景加载前显示的右下角加载指示层，含轻微渐变阴影遮罩与 167ms Fluent 进出场动效。</summary>
public sealed partial class LockScreenLoadingOverlay : UserControl
{
    internal static readonly TimeSpan TransitionDuration = TimeSpan.FromMilliseconds(167);

    // Fluent Fast Out, Slow In (Decelerate) 进入曲线：cubic-bezier(0, 0, 0, 1)
    internal static readonly Point EntranceControlPoint1 = new(0.0, 0.0);
    internal static readonly Point EntranceControlPoint2 = new(0.0, 1.0);

    // Fluent Slow Out, Fast In (Accelerate) 退出曲线：cubic-bezier(1, 0, 1, 1)
    internal static readonly Point ExitControlPoint1 = new(1.0, 0.0);
    internal static readonly Point ExitControlPoint2 = new(1.0, 1.0);

    private Storyboard? _transitionStoryboard;
    private bool _isHidden;
    private bool _isHiding;
    private bool _hasEntered;
    private double _initialOpacity;
    private double _animationFromOpacity;
    private double _animationToOpacity;
    private TimeSpan _animationDuration;
    private long _animationStartTimestamp;

    public LockScreenLoadingOverlay()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    internal bool IsLoading => Visibility == Visibility.Visible && LoadingProgressRing.IsActive && !_isHiding;

    internal bool IsHiding => _isHiding;

    internal double CurrentOpacity => EvaluateCurrentOpacity();

    internal void PreserveHandoffOpacity(double initialOpacity)
    {
        if (_isHidden || _isHiding || _hasEntered)
        {
            return;
        }

        _initialOpacity = Math.Clamp(initialOpacity, 0d, 1d);
        OverlayRoot.Opacity = _initialOpacity;
    }

    internal void Hide()
    {
        if (_isHidden || _isHiding)
        {
            return;
        }

        var currentOpacity = EvaluateCurrentOpacity();
        _isHiding = true;
        StopTransition();

        if (currentOpacity <= 0d)
        {
            CompleteHiddenState();
            return;
        }

        StartOpacityAnimation(
            currentOpacity,
            0d,
            TransitionDuration,
            ExitControlPoint1,
            ExitControlPoint2,
            hideOnComplete: true);
    }

    internal void HideImmediate()
    {
        _isHiding = false;
        _isHidden = true;
        StopTransition();
        CompleteHiddenState();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isHidden || _isHiding || _hasEntered)
        {
            return;
        }

        _hasEntered = true;
        var from = Math.Clamp(_initialOpacity, 0d, 1d);
        if (from >= 1d)
        {
            OverlayRoot.Opacity = 1d;
            return;
        }

        var remainingDuration = from <= 0d
            ? TransitionDuration
            : TimeSpan.FromTicks(Math.Max(1L, (long)Math.Round(TransitionDuration.Ticks * (1d - from))));
        StartOpacityAnimation(
            from,
            1d,
            remainingDuration,
            EntranceControlPoint1,
            EntranceControlPoint2,
            hideOnComplete: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopTransition();
        if (_isHiding)
        {
            CompleteHiddenState();
        }
    }

    private void StartOpacityAnimation(
        double from,
        double to,
        TimeSpan duration,
        Point controlPoint1,
        Point controlPoint2,
        bool hideOnComplete)
    {
        var storyboard = new Storyboard();
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(duration),
            FillBehavior = FillBehavior.HoldEnd
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero),
            Value = from
        });
        animation.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(duration),
            Value = to,
            KeySpline = new KeySpline
            {
                ControlPoint1 = controlPoint1,
                ControlPoint2 = controlPoint2
            }
        });

        Storyboard.SetTarget(animation, OverlayRoot);
        Storyboard.SetTargetProperty(animation, nameof(UIElement.Opacity));
        storyboard.Children.Add(animation);

        _transitionStoryboard = storyboard;
        _animationFromOpacity = from;
        _animationToOpacity = to;
        _animationDuration = duration;
        _animationStartTimestamp = Stopwatch.GetTimestamp();

        void OnCompleted(object? sender, object args)
        {
            storyboard.Completed -= OnCompleted;
            if (!ReferenceEquals(_transitionStoryboard, storyboard))
            {
                return;
            }

            _transitionStoryboard = null;
            _animationStartTimestamp = 0;
            OverlayRoot.Opacity = to;
            if (hideOnComplete)
            {
                CompleteHiddenState();
            }
        }

        storyboard.Completed += OnCompleted;
        try
        {
            OverlayRoot.Opacity = from;
            storyboard.Begin();
        }
        catch (Exception exception)
        {
            storyboard.Completed -= OnCompleted;
            _transitionStoryboard = null;
            _animationStartTimestamp = 0;
            Debug.WriteLine($"无法启动锁屏加载层动效: {exception}");
            OverlayRoot.Opacity = to;
            if (hideOnComplete)
            {
                CompleteHiddenState();
            }
        }
    }

    private double EvaluateCurrentOpacity()
    {
        if (_isHidden)
        {
            return 0d;
        }

        var localOpacity = Math.Clamp(OverlayRoot.Opacity, 0d, 1d);
        if (_transitionStoryboard != null && _animationStartTimestamp != 0 && _animationDuration > TimeSpan.Zero)
        {
            var elapsed = Stopwatch.GetElapsedTime(_animationStartTimestamp);
            var progress = Math.Clamp(elapsed.TotalMilliseconds / _animationDuration.TotalMilliseconds, 0d, 1d);
            var estimated = _animationFromOpacity + (_animationToOpacity - _animationFromOpacity) * progress;
            return _animationToOpacity >= _animationFromOpacity
                ? Math.Max(localOpacity, estimated)
                : Math.Min(localOpacity, estimated);
        }

        return localOpacity;
    }

    private void StopTransition()
    {
        if (_transitionStoryboard is not { } storyboard)
        {
            return;
        }

        _transitionStoryboard = null;
        _animationStartTimestamp = 0;
        try
        {
            storyboard.Stop();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"无法停止锁屏加载层动效: {exception}");
        }
    }

    private void CompleteHiddenState()
    {
        _isHiding = false;
        _isHidden = true;
        OverlayRoot.Opacity = 0d;
        LoadingProgressRing.IsActive = false;
        Visibility = Visibility.Collapsed;
    }
}
