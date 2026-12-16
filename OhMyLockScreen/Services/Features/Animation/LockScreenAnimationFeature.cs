using System.Reactive.Disposables;
using System.Reactive.Linq;
using DynamicData.Binding;
using OhMyLockScreen.Models.Features.Animation;
using OhMyLockScreen.Shared.Abstractions.FeatureHost;
using OhMyLockScreen.Shared.Attributes.FeatureHost;
using OhMyLockScreen.Shared.Controls.Scene;

namespace OhMyLockScreen.Services.Features.Animation;

[FeatureInfo(Id, "锁屏动画")]
public sealed class LockScreenAnimationFeature : FeatureBase<LayerPresenter, LockScreenAnimationFeatureSettings>
{
    public const string Id = "omls.features.animation.lockScreen";

    private readonly CompositeDisposable _bindings = new();

    public override void Attach(LayerPresenter target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Detach();
        var settings = Settings;
        Target = target;

        try
        {
            _bindings.Add(Observable.CombineLatest(
                    settings.WhenValueChanged(source => source.EntrancePreset),
                    settings.WhenValueChanged(source => source.ExitPreset),
                    settings.WhenValueChanged(source => source.EntranceDurationMs),
                    settings.WhenValueChanged(source => source.EntranceDelayMs),
                    settings.WhenValueChanged(source => source.Intensity),
                    static (entrance, exit, duration, delay, intensity) =>
                        new LayerTransitionSpec(entrance, exit, duration, delay, intensity))
                .DistinctUntilChanged()
                .Subscribe(spec => Target?.SetTransitionSpecOverride(spec)));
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
        target?.SetTransitionSpecOverride(null);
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
}
