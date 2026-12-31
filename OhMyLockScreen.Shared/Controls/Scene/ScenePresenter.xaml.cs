using System;
using System.Diagnostics;
using System.Threading.Tasks;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ScenePresenter : UserControl, ISceneBlobContext, IDecoratorHost, ISceneVideoHost
{
    public DecoratorChain Decorators { get; } = new();
    public static readonly DependencyProperty BlobUriConverterProperty = DependencyProperty.Register(
        nameof(BlobUriConverter), typeof(SceneBlobUriConverter), typeof(ScenePresenter), new PropertyMetadata(null));

    public SceneBlobUriConverter? BlobUriConverter
    {
        get => (SceneBlobUriConverter?)GetValue(BlobUriConverterProperty);
        private set => SetValue(BlobUriConverterProperty, value);
    }

    private void UpdateBlobContext()
    {
        if (Scene?.SceneId == BlobUriConverter?.SceneId)
        {
            return;
        }

        BlobUriConverter = Scene is { } scene && IAppHost.TryGetService<ISceneBlobStorageService>() is { } storage
            ? new SceneBlobUriConverter(storage, scene.SceneId)
            : null;
    }

    public static readonly DependencyProperty IsEditingProperty = DependencyProperty.Register(
        nameof(IsEditing), typeof(bool), typeof(ScenePresenter), new PropertyMetadata(false));

    public bool IsEditing
    {
        get => GetValue(IsEditingProperty) is true;
        set => SetValue(IsEditingProperty, value);
    }

    internal static readonly TimeSpan UnlockDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan UnlockReturnDuration = TimeSpan.FromMilliseconds(180);

    private static readonly DependencyProperty UnlockReturnProgressProperty = DependencyProperty.Register(
        "UnlockReturnProgress", typeof(double), typeof(ScenePresenter), new PropertyMetadata(0d, OnUnlockReturnProgressChanged));

    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(
        nameof(Scene), typeof(SceneSettings), typeof(ScenePresenter), new PropertyMetadata(null, OnSceneChanged));

    private FeatureAttacher? _featureAttacher;
    private IJsDriverAttachment? _drivers;
    private long _driverVisibilityToken;
    private Window? _viewWindow;
    private Storyboard? _unlockReturnStoryboard;
    private Storyboard? _unlockStoryboard;
    private TaskCompletionSource? _unlockCompletion;
    private Task? _unlockAnimationTask;
    private double _unlockTargetY;

    public SceneSettings? Scene
    {
        get => (SceneSettings?)GetValue(SceneProperty);
        set => SetValue(SceneProperty, value);
    }

    public event EventHandler<string>? BackgroundFailed;

    /// <summary>子组件请求退出当前锁屏或预览视图时触发。</summary>
    public event EventHandler? DismissalRequested;

    /// <summary>场景开始播放解锁退场动画时触发。</summary>
    public event EventHandler? DismissalStarted;

    public bool IsDismissing { get; private set; }

    public void RequestDismissal() => DismissalRequested?.Invoke(this, EventArgs.Empty);

    public ScenePresenter()
    {
        // 在 x:Bind 的 Loading 处理器填充图层前先确保默认深色主题已写入。
        Loading += OnLoading;
        InitializeComponent();
        InitializeParallax();
        InitializeTransitions();
        InitializeBackgroundLayout();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Task PlayUnlockAnimationAsync()
    {
        return _unlockAnimationTask ??= PlayUnlockAnimationCoreAsync();
    }

    internal bool IsReturningFromUnlockDrag => _unlockReturnStoryboard != null;

    private double UnlockTravel => Math.Max(ActualHeight, 0) / 4;

    internal void SetUnlockDragOffset(double upwardDistance)
    {
        if (upwardDistance > 0)
        {
            CancelEntranceAnimation();
        }

        double travel = UnlockTravel;
        double offset = Math.Clamp(upwardDistance, 0, travel);
        double progress = travel > 0 ? offset / travel : 0;
        ApplyUnlockVisuals(-offset, 1 - progress);
    }

    internal void PlayUnlockReturnAnimation()
    {
        double progress = 1 - LayersLayer.Opacity;
        if (progress <= 0 || IsReturningFromUnlockDrag)
        {
            return;
        }

        var storyboard = new Storyboard();
        _unlockReturnStoryboard = storyboard;
        storyboard.Completed += OnUnlockReturnStoryboardCompleted;

        try
        {
            // A dependent progress animation keeps the rendered offset available for keyboard interruption.
            AddDoubleAnimation(storyboard, this, "UnlockReturnProgress", progress, 0, UnlockReturnDuration)
                .EnableDependentAnimation = true;
            storyboard.Begin();
        }
        catch (Exception exception)
        {
            ResetUnlockDrag();
            Debug.WriteLine($"无法启动锁屏回弹动画：{exception}");
        }
    }

    internal void ResetUnlockDrag()
    {
        StopUnlockReturnAnimation();
        ApplyUnlockVisuals(0, 1);
        DetachExitTransitions();
    }

    private static void OnUnlockReturnProgressChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (ScenePresenter)sender;
        var progress = (double)args.NewValue!;
        if (presenter.IsReturningFromUnlockDrag)
        {
            presenter.ApplyUnlockVisuals(-presenter.UnlockTravel * progress, 1 - progress);
        }
    }

    private void ApplyUnlockVisuals(double y, double opacity)
    {
        var progress = Math.Clamp(1 - opacity, 0, 1);
        if (HasCustomExitAnimation)
        {
            LayersTransform.Y = 0;
            SyncExitProgress(progress);
        }
        else
        {
            LayersTransform.Y = y;
        }

        LayersLayer.Opacity = opacity;
        BackgroundViewport.Opacity = opacity;
        SetParallaxMultiplier(opacity);
    }

    private void OnUnlockReturnStoryboardCompleted(object? sender, object args)
    {
        ResetUnlockDrag();
    }

    private void StopUnlockReturnAnimation()
    {
        var storyboard = _unlockReturnStoryboard;
        _unlockReturnStoryboard = null;
        if (storyboard != null)
        {
            storyboard.Completed -= OnUnlockReturnStoryboardCompleted;
            storyboard.Stop();
        }
    }

    private bool IsActive
    {
        get;
        set;
    }

    private static void OnSceneChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (ScenePresenter)sender;
        if (presenter.IsActive)
        {
            presenter.AttachDrivers();
        }

        presenter.UpdateBlobContext();
        if (presenter._featureAttacher != null)
        {
            presenter._featureAttacher.FeatureContainer = presenter.Scene;
        }

        if (presenter.IsActive)
        {
            if ((args.OldValue as SceneSettings)?.SceneId != (args.NewValue as SceneSettings)?.SceneId)
            {
                presenter.ResetParallaxMotion();
            }

            presenter.RefreshParallaxStrength();
            presenter.UpdateBackgroundSubscriptions();
            presenter.UpdateBackground();
        }
    }

    private void OnLoading(FrameworkElement sender, object args) => EnsureDefaultRequestedTheme();

    private bool IsViewVisible => DesktopVisible ?? _viewWindow?.Visible ?? true;
    private bool CanUpdateDrivers =>
        IsActive && IsViewVisible && Visibility == Visibility.Visible && !_backgroundSuspended && !IsDismissing;

    private void AttachDrivers()
    {
        _drivers?.Dispose();
        _drivers = Scene is { } scene
            ? IAppHost.TryGetService<IJsDriverHost>()?.Attach(scene, Dispatcher, CanUpdateDrivers)
            : null;
    }

    private void EnsureDefaultRequestedTheme()
    {
        // Defer the default dark theme until tree entry so XAML parsing inside a light page never poisons subsequent ThemeResources.
        if (ReferenceEquals(ReadLocalValue(RequestedThemeProperty), DependencyProperty.UnsetValue))
        {
            RequestedTheme = ElementTheme.Dark;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (IsActive)
        {
            return;
        }

        IsActive = true;
        _viewWindow = Window.Current;
        if (_viewWindow != null)
        {
            _viewWindow.Closed += OnWindowClosed;
            _viewWindow.VisibilityChanged += OnWindowVisibilityChanged;
        }

        EnsureDefaultRequestedTheme();
        _parallaxClock = IAppHost.TryGetService<TimeProvider>() ?? TimeProvider.System;
        _driverVisibilityToken = RegisterPropertyChangedCallback(VisibilityProperty,
            (_, _) => _drivers?.SetVisible(CanUpdateDrivers));
        AttachDrivers();
        UpdateBlobContext();
        Bindings.Update();
        _featureAttacher ??= new FeatureAttacher(this) { FeatureContainer = Scene };
        _featureAttacher.Attach();
        AttachParallaxComposition();
        RefreshParallaxStrength();
        AttachBackground();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        Deactivate();
    }

    private void OnWindowVisibilityChanged(object sender, VisibilityChangedEventArgs args)
    {
        _drivers?.SetVisible(CanUpdateDrivers);
        UpdateBackgroundAudio();
        SyncAccelerometerParallax();
    }

    private void OnWindowClosed(object sender, CoreWindowEventArgs args)
    {
        if (!IsActive)
        {
            return;
        }

        Deactivate();
    }

    private void Deactivate()
    {
        IsActive = false;
        if (_viewWindow != null)
        {
            _viewWindow.Closed -= OnWindowClosed;
            _viewWindow.VisibilityChanged -= OnWindowVisibilityChanged;
            _viewWindow = null;
        }

        DetachParallaxComposition();
        DetachTransitionComposition();
        DetachBackground();
        CancelUnlockAnimation();
        ResetUnlockDrag();
        Bindings.Update();
        Bindings.StopTracking();

        var attacher = _featureAttacher;
        _featureAttacher = null;
        attacher?.Dispose();
        UnregisterPropertyChangedCallback(VisibilityProperty, _driverVisibilityToken);
        _drivers?.Dispose();
        _drivers = null;
    }

    private Task PlayUnlockAnimationCoreAsync()
    {
        IsDismissing = true;
        _drivers?.SetVisible(false);
        SyncAccelerometerParallax();
        CancelEntranceAnimation();
        StopVideoIdleMonitoring();
        UpdateBackgroundAudio();
        DismissalStarted?.Invoke(this, EventArgs.Empty);
        StopUnlockReturnAnimation();
        FreezeParallaxMotion();

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storyboard = new Storyboard();
        _unlockCompletion = completion;
        _unlockStoryboard = storyboard;
        var hasCustomExit = HasCustomExitAnimation;
        _unlockTargetY = hasCustomExit ? 0 : -UnlockTravel;
        storyboard.Completed += OnUnlockStoryboardCompleted;

        try
        {
            var currentProgress = Math.Clamp(1 - LayersLayer.Opacity, 0, 1);
            if (hasCustomExit)
            {
                LayersTransform.Y = 0;
            }
            else
            {
                AddDoubleAnimation(storyboard, LayersTransform, nameof(TranslateTransform.Y), LayersTransform.Y, _unlockTargetY, UnlockDuration);
            }

            AddDoubleAnimation(storyboard, LayersLayer, nameof(UIElement.Opacity), LayersLayer.Opacity, 0, UnlockDuration);
            AddDoubleAnimation(storyboard, BackgroundViewport, nameof(UIElement.Opacity), BackgroundViewport.Opacity, 0, UnlockDuration);

            storyboard.Begin();
            if (hasCustomExit)
            {
                StartExitProgressAnimation(currentProgress);
            }

            StartParallaxUnlockAnimation();
        }
        catch (Exception exception)
        {
            CancelUnlockAnimation(exception);
        }

        return completion.Task;
    }

    private static DoubleAnimationUsingKeyFrames AddDoubleAnimation(
        Storyboard storyboard,
        DependencyObject target,
        string targetProperty,
        double from,
        double to,
        TimeSpan duration)
    {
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
                ControlPoint1 = new Point(0.1, 0.9),
                ControlPoint2 = new Point(0.2, 1)
            }
        });

        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, targetProperty);
        storyboard.Children.Add(animation);
        return animation;
    }

    private void OnUnlockStoryboardCompleted(object? sender, object args)
    {
        ApplyUnlockVisuals(_unlockTargetY, 0);
        CancelUnlockAnimation();
    }

    private void CancelUnlockAnimation(Exception? exception = null)
    {
        var storyboard = _unlockStoryboard;
        var completion = _unlockCompletion;
        _unlockStoryboard = null;
        _unlockCompletion = null;
        StopParallaxUnlockAnimation();
        StopExitProgressAnimation();

        if (storyboard != null)
        {
            storyboard.Completed -= OnUnlockStoryboardCompleted;
            storyboard.Stop();
        }

        if (exception == null)
        {
            completion?.TrySetResult();
        }
        else
        {
            completion?.TrySetException(exception);
        }
    }
}
