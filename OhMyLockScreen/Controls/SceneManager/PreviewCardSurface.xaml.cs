using System.Numerics;
using System.Runtime.Versioning;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI.Composition;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;

namespace OhMyLockScreen.Controls.SceneManager;

public sealed partial class PreviewCardSurface : UserControl
{
    private const string TranslationPropertyName = "Translation";
    private const string OpacityPropertyName = "Opacity";

    private readonly UISettings _uiSettings = new();
    private CoreDispatcher? _dispatcher;
    private Compositor? _compositor;
    private CompositionRoundedRectangleGeometry? _clipGeometry;
    private CompositionGeometricClip? _clip;
    private CubicBezierEasingFunction? _enterEasing;
    private CubicBezierEasingFunction? _leaveEasing;
    private bool _isLoaded;
    private bool _uiSettingsHooked;
    private int _liftAnimationToken;

    internal FrameworkElement CardRootElement => CardRoot;
    internal FrameworkElement HeaderOverlayElement => HeaderOverlay;
    internal FrameworkElement DescriptionElement => DescriptionTextBlock;
    internal FrameworkElement FooterOverlayElement => FooterOverlay;
    internal MaskedBackdropBlurBrush BackdropBrush => CardBackdropBrush;
    internal int CurrentLiftAnimationToken => _liftAnimationToken;
    internal int CompletedLiftAnimationToken { get; private set; }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PreviewCardSurface), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(PreviewCardSurface), new PropertyMetadata(""));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    private bool _expanded;
    private bool _pressed;

    public UIElement? Preview { get; set; }
    public UIElement? Footer { get; set; }
    public UIElement? Overlay { get; set; }
    public Thickness TitleMargin { get; set; }

    public PreviewCardSurface()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    internal void SetInteraction(bool expanded, bool pressed, bool useTransitions)
    {
        _expanded = expanded;
        _pressed = pressed;
        SyncInteractionMotion(useTransitions);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        _dispatcher = Dispatcher;
        EnsureCompositionResources();
        UpdateClipGeometrySize();

        if (!_uiSettingsHooked && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            _uiSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            _uiSettingsHooked = true;
        }

        SyncInteractionMotion(useTransitions: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // 防护 UWP 同帧重挂投递的过期 Unloaded 事件。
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
        _dispatcher = null;
        _expanded = false;
        _pressed = false;

        if (_uiSettingsHooked && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            _uiSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
            _uiSettingsHooked = false;
        }

        ResetVisualStateOnUnload();
        ReleaseCompositionResources();
    }

    private void EnsureCompositionResources()
    {
        // 仅动画内部 CardRoot，外层 ScenePreviewCard 的 Visual 保留给 SceneListMotionController。
        ElementCompositionPreview.SetIsTranslationEnabled(CardRoot, true);
        ElementCompositionPreview.SetIsTranslationEnabled(HeaderOverlay, true);

        var clipVisual = ElementCompositionPreview.GetElementVisual(CardClipHost);
        var compositor = clipVisual.Compositor;
        if (!ReferenceEquals(_compositor, compositor))
        {
            ReleaseCompositionResources();
            _compositor = compositor;
        }

        if (_clipGeometry == null)
        {
            _clipGeometry = compositor.CreateRoundedRectangleGeometry();
            _clipGeometry.CornerRadius = new Vector2(ScenePreviewCardMotion.CardCornerRadius);
            UpdateClipGeometrySize();
        }

        if (_clip == null)
        {
            _clip = compositor.CreateGeometricClip(_clipGeometry);
        }

        clipVisual.Clip = _clip;

        _enterEasing ??= compositor.CreateCubicBezierEasingFunction(
            ScenePreviewCardMotion.HoverEnterControlPoint1,
            ScenePreviewCardMotion.HoverEnterControlPoint2);
        _leaveEasing ??= compositor.CreateCubicBezierEasingFunction(
            ScenePreviewCardMotion.HoverLeaveControlPoint1,
            ScenePreviewCardMotion.HoverLeaveControlPoint2);
    }

    private void ReleaseCompositionResources()
    {
        ElementCompositionPreview.GetElementVisual(CardClipHost).Clip = null;
        _clip?.Dispose();
        _clip = null;
        _clipGeometry?.Dispose();
        _clipGeometry = null;
        _enterEasing?.Dispose();
        _enterEasing = null;
        _leaveEasing?.Dispose();
        _leaveEasing = null;
        _compositor = null;
    }

    private void UpdateClipGeometrySize()
    {
        if (_clipGeometry == null)
        {
            return;
        }

        var width = CardClipHost.ActualWidth > 0 ? (float)CardClipHost.ActualWidth : (float)ActualWidth;
        var height = CardClipHost.ActualHeight > 0 ? (float)CardClipHost.ActualHeight : (float)ActualHeight;
        _clipGeometry.Size = new Vector2(width, height);
    }

    private void OnCardClipHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateClipGeometrySize();
        if (_isLoaded && !_expanded)
        {
            SyncInteractionMotion(useTransitions: false);
        }
    }

    private void SyncInteractionMotion(bool useTransitions)
    {
        if (!_isLoaded)
        {
            return;
        }

        EnsureCompositionResources();

        var expanded = _expanded;
        var animate = useTransitions && _uiSettings.AnimationsEnabled;
        var cardHeight = CardClipHost.ActualHeight > 0
            ? (float)CardClipHost.ActualHeight
            : ScenePreviewCardMotion.DefaultCardHeight;

        FooterOverlay.IsHitTestVisible = expanded;

        var duration = expanded ? ScenePreviewCardMotion.HoverEnterDuration : ScenePreviewCardMotion.HoverLeaveDuration;
        var easing = expanded ? _enterEasing! : _leaveEasing!;

        var targetMaskOffsetY = expanded
            ? ScenePreviewCardMotion.HoverMaskOffsetY
            : ScenePreviewCardMotion.GetRestMaskOffsetY(cardHeight);
        if (CardBackdropBrush.SupportsAnimatedMask || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            if (animate)
            {
                CardBackdropBrush.AnimateMaskOffsetY(
                    targetMaskOffsetY,
                    duration,
                    expanded ? ScenePreviewCardMotion.HoverEnterControlPoint1 : ScenePreviewCardMotion.HoverLeaveControlPoint1,
                    expanded ? ScenePreviewCardMotion.HoverEnterControlPoint2 : ScenePreviewCardMotion.HoverLeaveControlPoint2);
            }
            else
            {
                CardBackdropBrush.SetMaskOffsetYImmediate(targetMaskOffsetY);
            }
        }
        else
        {
            ApplyOpacity(BackdropMaskLayer, expanded ? 1f : 0.45f, animate, duration, easing);
        }

        var targetHeaderY = expanded
            ? ScenePreviewCardMotion.HoverHeaderOffsetY
            : ScenePreviewCardMotion.GetRestHeaderOffsetY(cardHeight);
        var headerVisual = ElementCompositionPreview.GetElementVisual(HeaderOverlay);
        if (animate)
        {
            var headerAnimation = _compositor!.CreateVector3KeyFrameAnimation();
            headerAnimation.Duration = duration;
            headerAnimation.InsertKeyFrame(1.0f, new Vector3(0f, targetHeaderY, 0f), easing);
            headerVisual.StartAnimation(TranslationPropertyName, headerAnimation);
        }
        else
        {
            headerVisual.StopAnimation(TranslationPropertyName);
            headerVisual.Properties.InsertVector3(TranslationPropertyName, new Vector3(0f, targetHeaderY, 0f));
        }

        var targetDetailOpacity = expanded ? 1f : 0f;
        ApplyOpacity(DescriptionTextBlock, targetDetailOpacity, animate, duration, easing);
        ApplyOpacity(FooterOverlay, targetDetailOpacity, animate, duration, easing);

        var targetLiftY = ScenePreviewCardMotion.GetTargetLiftOffsetY(expanded, _pressed, _uiSettings.AnimationsEnabled);
        var cardRootVisual = ElementCompositionPreview.GetElementVisual(CardRoot);
        var finalTranslation = new Vector3(0f, targetLiftY, 0f);
        var token = ++_liftAnimationToken;
        if (animate)
        {
            var batch = _compositor!.CreateScopedBatch(CompositionBatchTypes.Animation);
            var spring = _compositor.CreateSpringVector3Animation();
            spring.Target = TranslationPropertyName;
            spring.FinalValue = finalTranslation;
            spring.DampingRatio = ScenePreviewCardMotion.LiftSpringDampingRatio;
            spring.Period = ScenePreviewCardMotion.LiftSpringPeriod;
            cardRootVisual.StartAnimation(TranslationPropertyName, spring);

            var dispatcher = _dispatcher;
            batch.Completed += (sender, args) =>
            {
                if (sender is CompositionScopedBatch completedBatch)
                {
                    completedBatch.Dispose();
                }

                if (dispatcher == null)
                {
                    return;
                }

                _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    if (_isLoaded && ReferenceEquals(_dispatcher, dispatcher) && _liftAnimationToken == token)
                    {
                        var visual = ElementCompositionPreview.GetElementVisual(CardRoot);
                        visual.Properties.InsertVector3(TranslationPropertyName, finalTranslation);
                        CompletedLiftAnimationToken = token;
                    }
                });
            };
            batch.End();
        }
        else
        {
            cardRootVisual.StopAnimation(TranslationPropertyName);
            cardRootVisual.Properties.InsertVector3(TranslationPropertyName, finalTranslation);
            CompletedLiftAnimationToken = token;
        }
    }

    private void ApplyOpacity(UIElement element, float targetOpacity, bool animate, TimeSpan duration, CubicBezierEasingFunction easing)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (animate)
        {
            var animation = _compositor!.CreateScalarKeyFrameAnimation();
            animation.Duration = duration;
            animation.InsertKeyFrame(1.0f, targetOpacity, easing);
            visual.StartAnimation(OpacityPropertyName, animation);
            return;
        }

        visual.StopAnimation(OpacityPropertyName);
        visual.Opacity = targetOpacity;
    }

    private void ResetVisualStateOnUnload()
    {
        FooterOverlay.IsHitTestVisible = false;

        var cardHeight = CardClipHost.ActualHeight > 0
            ? (float)CardClipHost.ActualHeight
            : ScenePreviewCardMotion.DefaultCardHeight;

        var resetToken = ++_liftAnimationToken;
        CompletedLiftAnimationToken = resetToken;

        var cardRootVisual = ElementCompositionPreview.GetElementVisual(CardRoot);
        cardRootVisual.StopAnimation(TranslationPropertyName);
        cardRootVisual.Properties.InsertVector3(TranslationPropertyName, Vector3.Zero);

        var headerVisual = ElementCompositionPreview.GetElementVisual(HeaderOverlay);
        headerVisual.StopAnimation(TranslationPropertyName);
        headerVisual.Properties.InsertVector3(
            TranslationPropertyName,
            new Vector3(0f, ScenePreviewCardMotion.GetRestHeaderOffsetY(cardHeight), 0f));

        var descriptionVisual = ElementCompositionPreview.GetElementVisual(DescriptionTextBlock);
        descriptionVisual.StopAnimation(OpacityPropertyName);
        descriptionVisual.Opacity = 0f;

        var footerVisual = ElementCompositionPreview.GetElementVisual(FooterOverlay);
        footerVisual.StopAnimation(OpacityPropertyName);
        footerVisual.Opacity = 0f;

        if (CardBackdropBrush.SupportsAnimatedMask || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            CardBackdropBrush.SetMaskOffsetYImmediate(ScenePreviewCardMotion.GetRestMaskOffsetY(cardHeight));
        }
        else
        {
            var maskVisual = ElementCompositionPreview.GetElementVisual(BackdropMaskLayer);
            maskVisual.StopAnimation(OpacityPropertyName);
            maskVisual.Opacity = 0.45f;
        }
    }

    [SupportedOSPlatform("windows10.0.19041.0")]
    private void OnAnimationsEnabledChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args)
    {
        var dispatcher = _dispatcher;
        if (!_isLoaded || dispatcher == null)
        {
            return;
        }

        _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
        {
            if (_isLoaded && ReferenceEquals(_dispatcher, dispatcher))
            {
                SyncInteractionMotion(useTransitions: false);
            }
        });
    }

}
