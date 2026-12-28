using System.Reactive.Disposables;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Attributes.FeatureHost;
using OhMyLockScreen.Shared.Helpers;
using Windows.UI.Xaml.Media.Media3D;

namespace OhMyLockScreen.Services.Features.Layout;

[FeatureInfo(CameraFeatureSettings.FeatureId, "相机控制", description: "为场景、图层或容器组件的子元素设置共享透视。", RequiresContainer = true)]
public sealed class CameraFeature : FeatureBase<IDecoratorHost, CameraFeatureSettings>
{
    private readonly CompositeDisposable _bindings = new();

    public override void Attach(IDecoratorHost target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Detach();
        var settings = Settings;
        var camera = new PerspectiveTransform3D();
        var chain = target.Decorators;
        var previous = chain.ContentTransform3D;
        Target = target;
        try
        {
            _bindings.Add(DependencyPropertyBindingHelper.Bind(settings, s => s.Depth, camera,
                PerspectiveTransform3D.DepthProperty, value => double.IsFinite(value) && value > 0
                    ? value : CameraFeatureSettings.DefaultDepth));
            _bindings.Add(DependencyPropertyBindingHelper.Bind(settings, s => s.OffsetX, camera,
                PerspectiveTransform3D.OffsetXProperty, value => double.IsFinite(value) ? value : 0));
            _bindings.Add(DependencyPropertyBindingHelper.Bind(settings, s => s.OffsetY, camera,
                PerspectiveTransform3D.OffsetYProperty, value => double.IsFinite(value) ? value : 0));
            _bindings.Add(Disposable.Create(() => chain.ContentTransform3D = previous));
            chain.ContentTransform3D = camera;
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
        Target = null;
    }

    protected override void OnSettingsChanged()
    {
        if (Target is { } target)
        {
            Attach(target);
        }
    }
}
