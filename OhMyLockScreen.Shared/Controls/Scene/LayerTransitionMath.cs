using System.Numerics;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>锁屏进场/退场动画在满进度（Progress = 1）时的相对运动向量。</summary>
public readonly record struct LayerTransitionMotion(
    float TranslateXRatio,
    float TranslateYRatio,
    float ScaleDelta)
{
    public static LayerTransitionMotion Identity => new(0f, 0f, 0f);

    public bool IsIdentity => TranslateXRatio == 0f && TranslateYRatio == 0f && ScaleDelta == 0f;
}

/// <summary>锁屏图层进场与退场动画的默认参数、范围归一化与运动向量计算。</summary>
public static class LayerTransitionMath
{
    public const LayerEntranceAnimationPreset DefaultEntrancePreset = LayerEntranceAnimationPreset.ZoomOut;
    public const LayerExitAnimationPreset DefaultExitPreset = LayerExitAnimationPreset.SlideUp;

    public const double MinEntranceDurationMs = 150;
    public const double MaxEntranceDurationMs = 1500;
    public const double DefaultEntranceDurationMs = 450;

    public const double MinEntranceDelayMs = 0;
    public const double MaxEntranceDelayMs = 1000;
    public const double DefaultEntranceDelayMs = 0;

    public const double MinIntensity = 0;
    public const double MaxIntensity = 200;
    public const double DefaultIntensity = 100;

    private const float BaseEntranceScaleDelta = 0.08f;
    private const float BaseEntranceSlideRatio = 0.12f;
    private const float BaseExitSlideRatio = 0.25f;
    private const float BaseExitScaleDelta = 0.12f;
    private const float MinScaleDelta = -0.9f;

    /// <summary>与 ScenePresenter 解锁曲线一致的 Fluent 减速贝塞尔控制点。</summary>
    public static readonly Vector2 EaseOutControlPoint1 = new(0.1f, 0.9f);
    public static readonly Vector2 EaseOutControlPoint2 = new(0.2f, 1.0f);

    public static LayerEntranceAnimationPreset SanitizeEntrancePreset(LayerEntranceAnimationPreset preset)
        => Enum.IsDefined(preset) ? preset : DefaultEntrancePreset;

    public static LayerExitAnimationPreset SanitizeExitPreset(LayerExitAnimationPreset preset)
        => Enum.IsDefined(preset) ? preset : DefaultExitPreset;

    public static double SanitizeEntranceDurationMs(double value)
        => double.IsFinite(value)
            ? Math.Clamp(value, MinEntranceDurationMs, MaxEntranceDurationMs)
            : DefaultEntranceDurationMs;

    public static double SanitizeEntranceDelayMs(double value)
        => double.IsFinite(value)
            ? Math.Clamp(value, MinEntranceDelayMs, MaxEntranceDelayMs)
            : DefaultEntranceDelayMs;

    public static double SanitizeIntensity(double value)
        => double.IsFinite(value)
            ? Math.Clamp(value, MinIntensity, MaxIntensity)
            : DefaultIntensity;

    public static LayerTransitionSpec Normalize(LayerTransitionSpec spec) => new(
        SanitizeEntrancePreset(spec.EntrancePreset),
        SanitizeExitPreset(spec.ExitPreset),
        SanitizeEntranceDurationMs(spec.EntranceDurationMs),
        SanitizeEntranceDelayMs(spec.EntranceDelayMs),
        SanitizeIntensity(spec.Intensity));

    public static LayerTransitionMotion ComputeEntranceMotion(LayerTransitionSpec spec)
    {
        var normalized = Normalize(spec);
        var factor = (float)(normalized.Intensity / 100.0);
        if (factor <= 0f)
        {
            return LayerTransitionMotion.Identity;
        }

        return normalized.EntrancePreset switch
        {
            LayerEntranceAnimationPreset.ZoomOut => new(0f, 0f, BaseEntranceScaleDelta * factor),
            LayerEntranceAnimationPreset.ZoomIn => new(0f, 0f, Math.Max(MinScaleDelta, -BaseEntranceScaleDelta * factor)),
            LayerEntranceAnimationPreset.SlideUp => new(0f, BaseEntranceSlideRatio * factor, 0f),
            LayerEntranceAnimationPreset.SlideDown => new(0f, -BaseEntranceSlideRatio * factor, 0f),
            LayerEntranceAnimationPreset.SlideLeft => new(BaseEntranceSlideRatio * factor, 0f, 0f),
            LayerEntranceAnimationPreset.SlideRight => new(-BaseEntranceSlideRatio * factor, 0f, 0f),
            _ => LayerTransitionMotion.Identity
        };
    }

    public static LayerTransitionMotion ComputeExitMotion(LayerTransitionSpec spec)
    {
        var normalized = Normalize(spec);
        var factor = (float)(normalized.Intensity / 100.0);
        if (factor <= 0f)
        {
            return LayerTransitionMotion.Identity;
        }

        return normalized.ExitPreset switch
        {
            LayerExitAnimationPreset.SlideUp => new(0f, -BaseExitSlideRatio * factor, 0f),
            LayerExitAnimationPreset.SlideDown => new(0f, BaseExitSlideRatio * factor, 0f),
            LayerExitAnimationPreset.SlideLeft => new(-BaseExitSlideRatio * factor, 0f, 0f),
            LayerExitAnimationPreset.SlideRight => new(BaseExitSlideRatio * factor, 0f, 0f),
            LayerExitAnimationPreset.ZoomOut => new(0f, 0f, Math.Max(MinScaleDelta, -BaseExitScaleDelta * factor)),
            LayerExitAnimationPreset.ZoomIn => new(0f, 0f, BaseExitScaleDelta * factor),
            _ => LayerTransitionMotion.Identity
        };
    }
}
