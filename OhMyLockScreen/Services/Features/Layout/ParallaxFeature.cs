using System.Reactive.Disposables;
using System.Reactive.Linq;
using DynamicData.Binding;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Attributes.FeatureHost;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Media3D;

namespace OhMyLockScreen.Services.Features.Layout;

[FeatureInfo("omls.features.layout.parallax", "视差")]
public sealed class ParallaxFeature : ParallaxFeatureBase<ParallaxFeatureSettings>;

[FeatureInfo(Parallax3DFeatureSettings.FeatureId, "三维视差", description: "随鼠标和设备姿态倾斜图层，沿用三维变换的旋转中心。")]
public sealed class Parallax3DFeature : ParallaxFeatureBase<Parallax3DFeatureSettings>
{
    protected override int Priority => DecoratorPriorities.Parallax3D;

    protected override void ConfigureWrapper(LayerPresenter layer, Border wrapper, CompositeDisposable bindings)
    {
        var rotation = new CompositeTransform3D();
        wrapper.Transform3D = rotation;
        var centerBindings = new CompositeDisposable();
        bindings.Add(centerBindings);

        void UpdateCenter()
        {
            var pose = layer.Transform3D as CompositeTransform3D;
            rotation.CenterX = pose?.CenterX ?? layer.ActualWidth / 2;
            rotation.CenterY = pose?.CenterY ?? layer.ActualHeight / 2;
            rotation.CenterZ = pose?.CenterZ ?? 0;
        }

        void ObserveCenter()
        {
            centerBindings.Clear();
            if (layer.Transform3D is CompositeTransform3D pose)
            {
                DependencyProperty[] properties =
                [
                    CompositeTransform3D.CenterXProperty,
                    CompositeTransform3D.CenterYProperty,
                    CompositeTransform3D.CenterZProperty
                ];
                foreach (var property in properties)
                {
                    var token = pose.RegisterPropertyChangedCallback(property, (_, _) => UpdateCenter());
                    centerBindings.Add(Disposable.Create(() => pose.UnregisterPropertyChangedCallback(property, token)));
                }
            }

            UpdateCenter();
        }

        void OnSizeChanged(object sender, SizeChangedEventArgs args) => UpdateCenter();

        layer.SizeChanged += OnSizeChanged;
        bindings.Add(Disposable.Create(() => layer.SizeChanged -= OnSizeChanged));
        var transformToken = layer.RegisterPropertyChangedCallback(UIElement.Transform3DProperty, (_, _) => ObserveCenter());
        bindings.Add(Disposable.Create(() => layer.UnregisterPropertyChangedCallback(UIElement.Transform3DProperty, transformToken)));
        ObserveCenter();
    }

    protected override ISceneParallaxRegistration? Register(ISceneParallaxHost host, Border wrapper,
        double? pointer, double? attitude)
        => (host as ISceneParallax3DHost)?.RegisterRotation(wrapper, (CompositeTransform3D)wrapper.Transform3D, pointer, attitude);
}

public abstract class ParallaxFeatureBase<TSettings> : FeatureBase<LayerPresenter, TSettings>
    where TSettings : ParallaxFeatureSettings
{
    private readonly CompositeDisposable _bindings = new();
    private Border? _wrapper;
    private IDecoratorRegistration? _decoratorRegistration;
    private ISceneParallaxRegistration? _parallaxRegistration;
    private ISceneParallaxHost? _registeredHost;
    private double? _pointerStrengthOverride;
    private double? _attitudeStrengthOverride;
    private long? _hostCallbackToken;

    protected virtual int Priority => DecoratorPriorities.Parallax;

    protected virtual void ConfigureWrapper(LayerPresenter layer, Border wrapper, CompositeDisposable bindings) { }

    protected virtual ISceneParallaxRegistration? Register(ISceneParallaxHost host, Border wrapper,
        double? pointer, double? attitude) => host.Register(wrapper, pointer, attitude);

    public override void Attach(LayerPresenter target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Detach();
        var settings = Settings;
        Target = target;

        try
        {
            var wrapper = new Border();
            _wrapper = wrapper;
            ConfigureWrapper(target, wrapper, _bindings);
            _decoratorRegistration = target.Decorators.Register(wrapper, Priority);
            _hostCallbackToken = target.RegisterPropertyChangedCallback(
                LayerPresenter.ParallaxHostProperty,
                OnParallaxHostChanged);

            _bindings.Add(settings.WhenValueChanged(source => source.OverrideStrength)
                .CombineLatest(
                    settings.WhenValueChanged(source => source.Strength),
                    settings.WhenValueChanged(source => source.AttitudeStrength),
                    (overrideStrength, strength, attitudeStrength) => overrideStrength
                        ? ((double?)strength, (double?)attitudeStrength)
                        : ((double?)null, (double?)null))
                .DistinctUntilChanged()
                .Subscribe(strengthOverrides =>
                {
                    (_pointerStrengthOverride, _attitudeStrengthOverride) = strengthOverrides;
                    SyncParallaxRegistration();
                }));
        }
        catch
        {
            Detach();
            throw;
        }
    }

    public override void Detach()
    {
        _bindings.Clear();

        var target = Target;
        Target = null;

        if (target != null && _hostCallbackToken is { } token)
        {
            _hostCallbackToken = null;
            target.UnregisterPropertyChangedCallback(LayerPresenter.ParallaxHostProperty, token);
        }

        var parallax = _parallaxRegistration;
        _parallaxRegistration = null;
        _registeredHost = null;
        parallax?.Dispose();

        var decorator = _decoratorRegistration;
        _decoratorRegistration = null;
        _wrapper = null;
        _pointerStrengthOverride = null;
        _attitudeStrengthOverride = null;
        decorator?.Dispose();
    }

    protected override void OnSettingsChanged()
    {
        if (Target is { } target)
        {
            if (SettingsInternal == null)
            {
                Detach();
            }
            else
            {
                Attach(target);
            }
        }
    }

    private void OnParallaxHostChanged(DependencyObject sender, DependencyProperty property)
        => SyncParallaxRegistration();

    private void SyncParallaxRegistration()
    {
        var host = Target?.ParallaxHost;
        if (!ReferenceEquals(host, _registeredHost))
        {
            var previous = _parallaxRegistration;
            _parallaxRegistration = null;
            _registeredHost = null;
            previous?.Dispose();

            if (host != null && _wrapper != null)
            {
                var registration = Register(host, _wrapper, _pointerStrengthOverride, _attitudeStrengthOverride);
                _registeredHost = host;
                _parallaxRegistration = registration;
            }
        }
        else if (_parallaxRegistration != null)
        {
            _parallaxRegistration.SetStrengthOverrides(_pointerStrengthOverride, _attitudeStrengthOverride);
        }
    }
}
