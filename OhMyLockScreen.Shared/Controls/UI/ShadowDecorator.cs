using System.Numerics;
using System.Reactive.Disposables;
using System.Runtime.Versioning;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;

namespace OhMyLockScreen.Shared.Controls.UI;

/// <summary>在内容后方按实际 Alpha 轮廓投射自定义外阴影的通用装饰容器。</summary>
public sealed class ShadowDecorator : ContentControl, IVisualOutsetProvider
{
    public static readonly DependencyProperty ShadowSpecProperty = DependencyProperty.Register(
        nameof(ShadowSpec),
        typeof(ShadowEffectSpec),
        typeof(ShadowDecorator),
        new PropertyMetadata(null, (sender, _) => ((ShadowDecorator)sender).SyncShadow()));

    public static readonly DependencyProperty SourceElementProperty = DependencyProperty.Register(
        nameof(SourceElement),
        typeof(FrameworkElement),
        typeof(ShadowDecorator),
        new PropertyMetadata(null, (sender, _) => ((ShadowDecorator)sender).SyncShadow()));

    private readonly List<IVisualRedirectSourceProvider> _observedProviders = [];
    private IVisualOutsetProvider? _observedOutsetProvider;
    private FrameworkElement? _shadowHost;
    private FrameworkElement? _original;
    private FrameworkElement? _contentPresenter;
    private FrameworkElement? _activeHost;
    private FrameworkElement? _activeSource;
    private CompositeDisposable? _resources;
    private Visual? _originalVisual;
    private Visual? _output;
    private RedirectVisual? _redirect;
    private CompositionPropertySet? _props;
    private DropShadow? _shadow;
    private CompositionVisualSurface? _maskSurface;
    private Thickness _visualOutsetThickness;
    private double _visualOutset;
    private bool _isLoaded;

    public ShadowEffectSpec? ShadowSpec
    {
        get => (ShadowEffectSpec?)GetValue(ShadowSpecProperty);
        set => SetValue(ShadowSpecProperty, value);
    }

    /// <summary>可选的轮廓源元素；未指定时使用模板内容区本身。</summary>
    public FrameworkElement? SourceElement
    {
        get => (FrameworkElement?)GetValue(SourceElementProperty);
        set => SetValue(SourceElementProperty, value);
    }

    public double VisualOutset => _visualOutset;

    public Thickness VisualOutsetThickness => _visualOutsetThickness;

    public event EventHandler? VisualOutsetChanged;

    public ShadowDecorator()
    {
        DefaultStyleKey = typeof(ShadowDecorator);
        RegisterPropertyChangedCallback(ContentProperty, (_, _) => SyncShadow());
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        ReleaseShadowVisualsOnly();
        _shadowHost = GetTemplateChild("PART_ShadowHost") as FrameworkElement;
        _original = GetTemplateChild("PART_Original") as FrameworkElement;
        _contentPresenter = GetTemplateChild("PART_Content") as FrameworkElement;
        SyncShadow();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _isLoaded = true;
        SyncShadow();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            _isLoaded = true;
            SyncShadow();
            return;
        }

        _isLoaded = false;
        ReleaseShadow();
    }

    private void SyncShadow()
    {
        if (!_isLoaded)
        {
            ReleaseShadow();
            return;
        }

        var effectiveSource = ResolveEffectiveSource();
        if (ShadowSpec is not { } spec
            || !double.IsFinite(spec.Opacity) || spec.Opacity <= 0 || spec.Color.A == 0
            || _shadowHost is not { } host
            || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)
            || !CompositionCapabilities.GetForCurrentView().AreEffectsSupported()
            || effectiveSource is not { } source)
        {
            ReleaseShadowVisualsOnly();
            SetVisualOutset(OpacityEffectHelper.NormalizeOutset(_observedOutsetProvider?.VisualOutsetThickness ?? default));
            return;
        }

        try
        {
            if (!ReferenceEquals(_activeHost, host) || !ReferenceEquals(_activeSource, source) || _shadow == null)
            {
                ReleaseShadowVisualsOnly();
                CreateShadowVisuals(host, source);
            }

            ApplySpec(spec);
        }
        catch
        {
            ReleaseShadowVisualsOnly();
            throw;
        }
    }

    private void OnRedirectSourceChanged(object? sender, EventArgs args) => SyncShadow();

    private void OnChildVisualOutsetChanged(object? sender, EventArgs args) => SyncShadow();

    private FrameworkElement? ResolveEffectiveSource()
    {
        ReleaseObservedProviders();
        if ((SourceElement ?? Content) is IVisualOutsetProvider outsetProvider)
        {
            _observedOutsetProvider = outsetProvider;
            outsetProvider.VisualOutsetChanged += OnChildVisualOutsetChanged;
        }

        if (SourceElement != null)
        {
            return SourceElement;
        }

        if (Content is not IVisualRedirectSourceProvider)
        {
            return _contentPresenter;
        }

        object? current = Content;
        while (current is IVisualRedirectSourceProvider provider)
        {
            if (_observedProviders.Contains(provider))
            {
                return null;
            }

            _observedProviders.Add(provider);
            provider.VisualRedirectSourceChanged += OnRedirectSourceChanged;
            if (ReferenceEquals(provider, Content) && provider is StripeMaskDecorator { IsMaskActive: false })
            {
                return _contentPresenter;
            }

            current = provider.VisualRedirectSource;
        }

        return current as FrameworkElement;
    }

    private void ReleaseObservedProviders()
    {
        if (_observedOutsetProvider != null)
        {
            _observedOutsetProvider.VisualOutsetChanged -= OnChildVisualOutsetChanged;
            _observedOutsetProvider = null;
        }

        if (_observedProviders.Count == 0)
        {
            return;
        }

        foreach (var provider in _observedProviders)
        {
            provider.VisualRedirectSourceChanged -= OnRedirectSourceChanged;
        }

        _observedProviders.Clear();
    }

    [SupportedOSPlatform("windows10.0.18362")]
    private void CreateShadowVisuals(FrameworkElement host, FrameworkElement source)
    {
        var resources = _resources = new CompositeDisposable();
        var sourceVisual = ElementCompositionPreview.GetElementVisual(source);
        var compositor = sourceVisual.Compositor;

        var shadow = compositor.CreateDropShadow();
        resources.Add(shadow);
        var props = compositor.CreatePropertySet();
        resources.Add(props);
        props.InsertScalar("pad", 0f);
        var size = compositor.CreateExpressionAnimation(
            "source.Size.X > 0 && source.Size.Y > 0 ? source.Size + Vector2(props.pad * 2, props.pad * 2) : Vector2(0, 0)");
        resources.Add(size);
        size.SetReferenceParameter("source", sourceVisual);
        size.SetReferenceParameter("props", props);

        Visual output;
        if (ReferenceEquals(source, _contentPresenter) && _original != null)
        {
            // 只在原位绘制一次内容，再从同一合成层投影。亚克力不会把自己的阴影采入下一帧。
            var layer = compositor.CreateLayerVisual();
            resources.Add(layer);
            var redirect = compositor.CreateRedirectVisual(sourceVisual);
            resources.Add(redirect);
            var contentSize = compositor.CreateExpressionAnimation("source.Size");
            resources.Add(contentSize);
            contentSize.SetReferenceParameter("source", sourceVisual);
            redirect.StartAnimation(nameof(Visual.Size), contentSize);
            layer.Children.InsertAtTop(redirect);
            shadow.SourcePolicy = CompositionDropShadowSourcePolicy.InheritFromVisualContent;
            layer.Shadow = shadow;
            output = layer;
            _redirect = redirect;
            _originalVisual = ElementCompositionPreview.GetElementVisual(_original);
        }
        else
        {
            // 外部轮廓和编辑器条纹遮罩使用独立的未遮罩源，保留原内容显示。
            var surface = compositor.CreateVisualSurface();
            resources.Add(surface);
            surface.SourceVisual = sourceVisual;
            surface.StartAnimation(nameof(CompositionVisualSurface.SourceSize), size);
            var mask = compositor.CreateSurfaceBrush(surface);
            resources.Add(mask);
            mask.Stretch = CompositionStretch.None;
            mask.HorizontalAlignmentRatio = 0f;
            mask.VerticalAlignmentRatio = 0f;
            shadow.Mask = mask;
            var sprite = compositor.CreateSpriteVisual();
            resources.Add(sprite);
            sprite.Shadow = shadow;
            output = sprite;
            _maskSurface = surface;
        }

        output.StartAnimation(nameof(Visual.Size), size);
        _activeHost = host;
        ElementCompositionPreview.SetElementChildVisual(host, output);
        if (_originalVisual != null)
        {
            _originalVisual.Opacity = 0;
        }

        _activeSource = source;
        _props = props;
        _shadow = shadow;
        _output = output;
    }

    [SupportedOSPlatform("windows10.0.18362")]
    private void ApplySpec(ShadowEffectSpec spec)
    {
        if (_shadow == null || _output == null || _props == null)
        {
            return;
        }

        var childThickness = OpacityEffectHelper.NormalizeOutset(_observedOutsetProvider?.VisualOutsetThickness ?? default);
        _shadow.Opacity = (float)Math.Clamp((spec.Color.A / 255.0) * spec.Opacity, 0, 1);
        _shadow.Color = Color.FromArgb(255, spec.Color.R, spec.Color.G, spec.Color.B);
        var blurRadius = double.IsFinite(spec.BlurRadius) ? (float)Math.Clamp(spec.BlurRadius, 0, 100) : 0f;
        _shadow.BlurRadius = blurRadius;

        var childOutset = OpacityEffectHelper.GetMaxOutset(childThickness);
        var outsetPad = (float)Math.Ceiling(childOutset);
        _props.InsertScalar("pad", outsetPad);
        _output.Offset = new Vector3(-outsetPad, -outsetPad, 0f);
        if (_redirect != null)
        {
            _redirect.Offset = new Vector3(outsetPad, outsetPad, 0f);
        }
        else if (_maskSurface != null)
        {
            _maskSurface.SourceOffset = new Vector2(-outsetPad, -outsetPad);
        }

        var pad = outsetPad + (blurRadius > 0f ? MathF.Ceiling(blurRadius) + 2f : 0f);
        var offsetX = double.IsFinite(spec.OffsetX) ? (float)spec.OffsetX : 0f;
        var offsetY = double.IsFinite(spec.OffsetY) ? (float)spec.OffsetY : 0f;
        _shadow.Offset = new Vector3(offsetX, offsetY, 0f);

        var combined = new Thickness(
            Math.Max(childThickness.Left, Math.Max(0, pad - offsetX)),
            Math.Max(childThickness.Top, Math.Max(0, pad - offsetY)),
            Math.Max(childThickness.Right, Math.Max(0, pad + offsetX)),
            Math.Max(childThickness.Bottom, Math.Max(0, pad + offsetY)));
        SetVisualOutset(OpacityEffectHelper.NormalizeOutset(combined));
    }

    private void ReleaseShadow()
    {
        ReleaseObservedProviders();
        ReleaseShadowVisualsOnly();
        SetVisualOutset(default);
    }

    private void SetVisualOutset(Thickness value)
    {
        if (_visualOutsetThickness == value)
        {
            return;
        }

        _visualOutsetThickness = value;
        _visualOutset = OpacityEffectHelper.GetMaxOutset(value);
        VisualOutsetChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ReleaseShadowVisualsOnly()
    {
        var host = _activeHost;
        var resources = _resources;
        var original = _originalVisual;
        _activeHost = null;
        _activeSource = null;
        _resources = null;
        _originalVisual = null;
        _output = null;
        _redirect = null;
        _props = null;
        _shadow = null;
        _maskSurface = null;

        if (original != null)
        {
            try
            {
                original.Opacity = 1f;
            }
            catch
            {
                // 视图关闭时原内容可能已销毁。
            }
        }

        if (host != null)
        {
            try
            {
                ElementCompositionPreview.SetElementChildVisual(host, null);
            }
            catch
            {
                // 视觉树销毁期间宿主可能已脱离当前合成器。
            }
        }

        resources?.Dispose();
    }
}
