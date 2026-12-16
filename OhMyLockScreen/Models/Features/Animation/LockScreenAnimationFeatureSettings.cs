using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.Scene;

namespace OhMyLockScreen.Models.Features.Animation;

[AutoJsonTypeName("omls.features.animation.lockScreen")]
public sealed class LockScreenAnimationFeatureSettings : ObservableObject, IFeatureSettings
{
    private LayerEntranceAnimationPreset _entrancePreset = LayerTransitionMath.DefaultEntrancePreset;
    private LayerExitAnimationPreset _exitPreset = LayerTransitionMath.DefaultExitPreset;
    private double _entranceDurationMs = LayerTransitionMath.DefaultEntranceDurationMs;
    private double _entranceDelayMs = LayerTransitionMath.DefaultEntranceDelayMs;
    private double _intensity = LayerTransitionMath.DefaultIntensity;

    [SchemaAnnotation("图层在锁屏显示时执行的进场动画预设（透明度由场景层统一控制）。")]
    public LayerEntranceAnimationPreset EntrancePreset
    {
        get => _entrancePreset;
        set => SetProperty(ref _entrancePreset, LayerTransitionMath.SanitizeEntrancePreset(value));
    }

    [SchemaAnnotation("图层在锁屏手势上滑与解锁退场时执行的退场动画预设（始终跟随手势进度）。")]
    public LayerExitAnimationPreset ExitPreset
    {
        get => _exitPreset;
        set => SetProperty(ref _exitPreset, LayerTransitionMath.SanitizeExitPreset(value));
    }

    [SchemaAnnotation("进场动画持续时长（毫秒）。", Minimum = LayerTransitionMath.MinEntranceDurationMs, Maximum = LayerTransitionMath.MaxEntranceDurationMs, Unit = "ms")]
    public double EntranceDurationMs
    {
        get => _entranceDurationMs;
        set => SetProperty(ref _entranceDurationMs, LayerTransitionMath.SanitizeEntranceDurationMs(value));
    }

    [SchemaAnnotation("进场动画延迟时间（毫秒），可用于多图层错峰入场。", Minimum = LayerTransitionMath.MinEntranceDelayMs, Maximum = LayerTransitionMath.MaxEntranceDelayMs, Unit = "ms")]
    public double EntranceDelayMs
    {
        get => _entranceDelayMs;
        set => SetProperty(ref _entranceDelayMs, LayerTransitionMath.SanitizeEntranceDelayMs(value));
    }

    [SchemaAnnotation("进场与退场位移/缩放动效幅度百分比（0 禁用位移与缩放，100 为默认幅度）。", Minimum = LayerTransitionMath.MinIntensity, Maximum = LayerTransitionMath.MaxIntensity, Unit = "%")]
    public double Intensity
    {
        get => _intensity;
        set => SetProperty(ref _intensity, LayerTransitionMath.SanitizeIntensity(value));
    }

    public LayerTransitionSpec ToSpec() => new(
        EntrancePreset,
        ExitPreset,
        EntranceDurationMs,
        EntranceDelayMs,
        Intensity);
}
