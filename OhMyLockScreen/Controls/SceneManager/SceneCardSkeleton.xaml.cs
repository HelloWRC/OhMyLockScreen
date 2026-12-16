using Windows.UI.Composition;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;

namespace OhMyLockScreen.Controls.SceneManager;

public sealed partial class SceneCardSkeleton : UserControl
{
    private const string OpacityPropertyName = "Opacity";
    private static readonly TimeSpan PulseDuration = TimeSpan.FromMilliseconds(1400);

    private readonly UISettings _uiSettings = new();
    private long _visibilityCallbackToken;
    private bool _isLoaded;
    private bool _isPulsing;

    public SceneCardSkeleton()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityChanged);
        SyncPulseAnimation();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            _isLoaded = true;
            return;
        }

        if (!_isLoaded)
        {
            return;
        }

        _isLoaded = false;
        UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallbackToken);
        _visibilityCallbackToken = 0;
        StopPulseAnimation();
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property) => SyncPulseAnimation();

    private void SyncPulseAnimation()
    {
        if (!_isLoaded || Visibility != Visibility.Visible || !_uiSettings.AnimationsEnabled)
        {
            StopPulseAnimation();
            return;
        }

        if (_isPulsing)
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(PulseHost);
        var compositor = visual.Compositor;
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.Duration = PulseDuration;
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        animation.InsertKeyFrame(0.0f, 0.55f);
        animation.InsertKeyFrame(0.5f, 1.0f);
        animation.InsertKeyFrame(1.0f, 0.55f);
        visual.StartAnimation(OpacityPropertyName, animation);
        _isPulsing = true;
    }

    private void StopPulseAnimation()
    {
        if (!_isPulsing)
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(PulseHost);
        visual.StopAnimation(OpacityPropertyName);
        visual.Opacity = 1.0f;
        _isPulsing = false;
    }
}
