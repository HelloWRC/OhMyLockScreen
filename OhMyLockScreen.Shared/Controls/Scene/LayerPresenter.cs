using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.FeatureHost;
using OhMyLockScreen.Shared.Helpers;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>通过 ItemsControl 模板呈现图层中的组件。</summary>
public sealed class LayerPresenter : Control, ISceneBlobContext, IDecoratorHost
{
    public static readonly DependencyProperty BlobUriConverterProperty = DependencyProperty.Register(
        nameof(BlobUriConverter), typeof(SceneBlobUriConverter), typeof(LayerPresenter),
        new PropertyMetadata(null, (sender, _) => ((LayerPresenter)sender)._featureAttacher?.Reload()));

    public SceneBlobUriConverter? BlobUriConverter
    {
        get => (SceneBlobUriConverter?)GetValue(BlobUriConverterProperty);
        set => SetValue(BlobUriConverterProperty, value);
    }

    public static readonly DependencyProperty IsEditingProperty = DependencyProperty.Register(
        nameof(IsEditing), typeof(bool), typeof(LayerPresenter), new PropertyMetadata(false, OnTransitionHostContextChanged));

    public bool IsEditing
    {
        get => GetValue(IsEditingProperty) is true;
        set => SetValue(IsEditingProperty, value);
    }

    public static readonly DependencyProperty LayerProperty = DependencyProperty.Register(
        nameof(Layer), typeof(LayerSettings), typeof(LayerPresenter), new PropertyMetadata(null, OnLayerChanged));

    public static readonly DependencyProperty ParallaxHostProperty = DependencyProperty.Register(
        nameof(ParallaxHost), typeof(ISceneParallaxHost), typeof(LayerPresenter), new PropertyMetadata(null));

    public static readonly DependencyProperty TransitionHostProperty = DependencyProperty.Register(
        nameof(TransitionHost), typeof(ISceneTransitionHost), typeof(LayerPresenter),
        new PropertyMetadata(null, OnTransitionHostContextChanged));

    private FeatureAttacher? _featureAttacher;
    private IDisposable? _layerVisibility;
    private Border? _transitionWrapper;
    private IDecoratorRegistration? _transitionDecorator;
    private ISceneTransitionRegistration? _transitionRegistration;
    private ISceneTransitionHost? _registeredTransitionHost;
    private LayerTransitionSpec? _transitionSpecOverride;
    private bool _isLoaded;

    public DecoratorChain Decorators { get; } = new();

    public LayerSettings? Layer
    {
        get => (LayerSettings?)GetValue(LayerProperty);
        set => SetValue(LayerProperty, value);
    }

    /// <summary>驱动当前图层视差的场景宿主。</summary>
    public ISceneParallaxHost? ParallaxHost
    {
        get => (ISceneParallaxHost?)GetValue(ParallaxHostProperty);
        set => SetValue(ParallaxHostProperty, value);
    }

    /// <summary>驱动当前图层锁屏进场与退场动画的场景宿主。</summary>
    public ISceneTransitionHost? TransitionHost
    {
        get => (ISceneTransitionHost?)GetValue(TransitionHostProperty);
        set => SetValue(TransitionHostProperty, value);
    }

    /// <summary>由锁屏动画特性设置或清除当前图层的进场/退场动画覆盖规格。</summary>
    public void SetTransitionSpecOverride(LayerTransitionSpec? spec)
    {
        var normalized = spec is { } value ? LayerTransitionMath.Normalize(value) : (LayerTransitionSpec?)null;
        if (_transitionSpecOverride == normalized)
        {
            return;
        }

        _transitionSpecOverride = normalized;
        _transitionRegistration?.UpdateSpec(EffectiveTransitionSpec);
    }

    private LayerTransitionSpec EffectiveTransitionSpec => _transitionSpecOverride ?? LayerTransitionSpec.Default;

    public LayerPresenter()
    {
        DefaultStyleKey = typeof(LayerPresenter);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static void OnLayerChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (LayerPresenter)sender;
        if (presenter._featureAttacher != null)
        {
            presenter._featureAttacher.FeatureContainer = presenter.Layer;
        }

        if (presenter._isLoaded)
        {
            presenter.UpdateLayerVisibility();
        }
    }

    private static void OnTransitionHostContextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (LayerPresenter)sender;
        if (presenter._isLoaded)
        {
            presenter.SyncTransitionRegistration();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_isLoaded)
        {
            return;
        }

        _isLoaded = true;
        _featureAttacher ??= new FeatureAttacher(this) { FeatureContainer = Layer };
        _featureAttacher.Attach();
        SyncTransitionRegistration();
        UpdateLayerVisibility();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _isLoaded = false;
        ClearLayerVisibility();
        var attacher = _featureAttacher;
        _featureAttacher = null;
        attacher?.Dispose();
        DetachTransitionRegistration();
    }

    private void SyncTransitionRegistration()
    {
        var host = _isLoaded && !IsEditing ? TransitionHost : null;
        if (host == null)
        {
            DetachTransitionRegistration();
            return;
        }

        if (_transitionWrapper == null)
        {
            var wrapper = new Border();
            _transitionWrapper = wrapper;
            _transitionDecorator = Decorators.Register(wrapper, DecoratorPriorities.LockScreenAnimation);
        }

        if (!ReferenceEquals(host, _registeredTransitionHost))
        {
            var previous = _transitionRegistration;
            _transitionRegistration = null;
            _registeredTransitionHost = null;
            previous?.Dispose();

            _transitionRegistration = host.Register(_transitionWrapper, EffectiveTransitionSpec);
            _registeredTransitionHost = host;
        }
        else
        {
            _transitionRegistration?.UpdateSpec(EffectiveTransitionSpec);
        }
    }

    private void DetachTransitionRegistration()
    {
        var registration = _transitionRegistration;
        _transitionRegistration = null;
        _registeredTransitionHost = null;
        registration?.Dispose();

        var decorator = _transitionDecorator;
        _transitionDecorator = null;
        _transitionWrapper = null;
        decorator?.Dispose();
    }

    private void ClearLayerVisibility()
    {
        _layerVisibility?.Dispose();
        _layerVisibility = null;
    }

    private void UpdateLayerVisibility()
    {
        ClearLayerVisibility();
        if (!_isLoaded || Layer is not { } layer)
        {
            return;
        }

        var visibility = Observable.Create<Visibility>(observer =>
        {
            var disposed = false;

            void Publish()
            {
                if (!disposed)
                {
                    observer.OnNext(layer.IsVisible ? Visibility.Visible : Visibility.Collapsed);
                }
            }

            void OnLayerPropertyChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (!string.IsNullOrEmpty(args.PropertyName) && args.PropertyName != nameof(LayerSettings.IsVisible))
                {
                    return;
                }

                if (Dispatcher.HasThreadAccess)
                {
                    Publish();
                }
                else
                {
                    _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        if (!disposed && _isLoaded && ReferenceEquals(Layer, layer))
                        {
                            Publish();
                        }
                    });
                }
            }

            layer.PropertyChanged += OnLayerPropertyChanged;
            Publish();
            return Disposable.Create(() =>
            {
                disposed = true;
                layer.PropertyChanged -= OnLayerPropertyChanged;
            });
        }).DistinctUntilChanged();

        _layerVisibility = DependencyPropertyBindingHelper.Bind(visibility, this, VisibilityProperty);
    }
}
