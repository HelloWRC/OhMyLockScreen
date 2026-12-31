using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Features.Animation;

[AutoJsonTypeName("omls.features.animation.lockScreen")]
[Bindable]
public sealed partial class LockScreenAnimationFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty(DefaultValue = LayerTransitionMath.DefaultEntrancePreset, Coerce = nameof(CoerceEntrancePreset))]
    [SchemaAnnotation("图层在锁屏显示时执行的进场动画预设（透明度由场景层统一控制）。")]
    [EditorProperty("进场动画", Description = "锁屏出现时播放的动画。", OptionsProvider = typeof(EntrancePresetsOptions), Order = 0)]
    public partial LayerEntranceAnimationPreset EntrancePreset { get; set; }

    [ManagedProperty(DefaultValue = LayerTransitionMath.DefaultExitPreset, Coerce = nameof(CoerceExitPreset))]
    [SchemaAnnotation("图层在锁屏手势上滑与解锁退场时执行的退场动画预设（始终跟随手势进度）。")]
    [EditorProperty("退场动画", Description = "上滑解锁时播放的动画。", OptionsProvider = typeof(ExitPresetsOptions), Order = 3)]
    public partial LayerExitAnimationPreset ExitPreset { get; set; }

    [ManagedProperty(DefaultValue = LayerTransitionMath.DefaultEntranceDurationMs, Coerce = nameof(CoerceEntranceDurationMs))]
    [SchemaAnnotation("进场动画持续时长（毫秒）。", Minimum = LayerTransitionMath.MinEntranceDurationMs, Maximum = LayerTransitionMath.MaxEntranceDurationMs, Unit = "ms")]
    [EditorProperty("进场时长", Description = "设置进场动画持续的时间。", Order = 1)]
    [NumberEditor(Step = 50)]
    [EditorVisibleWhen(nameof(EntrancePreset), LayerEntranceAnimationPreset.None, NotEqual = true)]
    public partial double EntranceDurationMs { get; set; }

    [ManagedProperty(DefaultValue = LayerTransitionMath.DefaultEntranceDelayMs, Coerce = nameof(CoerceEntranceDelayMs))]
    [SchemaAnnotation("进场动画延迟时间（毫秒），可用于多图层错峰入场。", Minimum = LayerTransitionMath.MinEntranceDelayMs, Maximum = LayerTransitionMath.MaxEntranceDelayMs, Unit = "ms")]
    [EditorProperty("进场延迟", Description = "延迟动画开始时间，让不同图层错峰进场。", Order = 2)]
    [NumberEditor(Step = 50)]
    [EditorVisibleWhen(nameof(EntrancePreset), LayerEntranceAnimationPreset.None, NotEqual = true)]
    public partial double EntranceDelayMs { get; set; }

    [ManagedProperty(DefaultValue = LayerTransitionMath.DefaultIntensity, Coerce = nameof(CoerceIntensity))]
    [SchemaAnnotation("进场与退场位移/缩放动效幅度百分比（0 禁用位移与缩放，100 为默认幅度）。", Minimum = LayerTransitionMath.MinIntensity, Maximum = LayerTransitionMath.MaxIntensity, Unit = "%")]
    [EditorProperty("动效幅度", Description = "设为 0% 时关闭位移与缩放。", Order = 4)]
    public partial double Intensity { get; set; }

    private static LayerEntranceAnimationPreset CoerceEntrancePreset(LayerEntranceAnimationPreset value) => LayerTransitionMath.SanitizeEntrancePreset(value);

    private static LayerExitAnimationPreset CoerceExitPreset(LayerExitAnimationPreset value) => LayerTransitionMath.SanitizeExitPreset(value);

    private static double CoerceEntranceDurationMs(double value) => LayerTransitionMath.SanitizeEntranceDurationMs(value);

    private static double CoerceEntranceDelayMs(double value) => LayerTransitionMath.SanitizeEntranceDelayMs(value);

    private static double CoerceIntensity(double value) => LayerTransitionMath.SanitizeIntensity(value);

    public LayerTransitionSpec ToSpec() => new(
        EntrancePreset,
        ExitPreset,
        EntranceDurationMs,
        EntranceDelayMs,
        Intensity);
}
