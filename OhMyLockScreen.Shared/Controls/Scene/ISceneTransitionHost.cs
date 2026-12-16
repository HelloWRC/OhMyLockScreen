using Windows.UI.Xaml;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>图层锁屏进场动画预设。</summary>
public enum LayerEntranceAnimationPreset
{
    /// <summary>缩小进入（默认，由放大到缩小）。</summary>
    ZoomOut = 0,

    /// <summary>放大进入。</summary>
    ZoomIn = 1,

    /// <summary>从下方滑入。</summary>
    SlideUp = 2,

    /// <summary>从上方滑入。</summary>
    SlideDown = 3,

    /// <summary>从右侧滑入。</summary>
    SlideLeft = 4,

    /// <summary>从左侧滑入。</summary>
    SlideRight = 5,

    /// <summary>无位移动效，仅随场景渐显。</summary>
    None = 6
}

/// <summary>图层锁屏退场动画预设。</summary>
public enum LayerExitAnimationPreset
{
    /// <summary>向上滑出（默认，随手势上滑）。</summary>
    SlideUp = 0,

    /// <summary>向下滑出。</summary>
    SlideDown = 1,

    /// <summary>向左滑出。</summary>
    SlideLeft = 2,

    /// <summary>向右滑出。</summary>
    SlideRight = 3,

    /// <summary>缩小退场。</summary>
    ZoomOut = 4,

    /// <summary>放大退场。</summary>
    ZoomIn = 5,

    /// <summary>无位移动效，仅随场景渐隐。</summary>
    None = 6
}

/// <summary>单个图层的锁屏进场与退场动画规格。</summary>
public readonly record struct LayerTransitionSpec(
    LayerEntranceAnimationPreset EntrancePreset,
    LayerExitAnimationPreset ExitPreset,
    double EntranceDurationMs,
    double EntranceDelayMs,
    double Intensity)
{
    public static LayerTransitionSpec Default { get; } = new(
        LayerTransitionMath.DefaultEntrancePreset,
        LayerTransitionMath.DefaultExitPreset,
        LayerTransitionMath.DefaultEntranceDurationMs,
        LayerTransitionMath.DefaultEntranceDelayMs,
        LayerTransitionMath.DefaultIntensity);

    public bool UsesDefaultExitMotion =>
        ExitPreset == LayerTransitionMath.DefaultExitPreset
        && Intensity == LayerTransitionMath.DefaultIntensity;
}

/// <summary>为场景内图层提供统一的锁屏进场与退场过渡协调宿主。</summary>
public interface ISceneTransitionHost
{
    /// <summary>注册一个受场景锁屏进场/退场过渡驱动的图层视觉元素。</summary>
    ISceneTransitionRegistration Register(UIElement target, LayerTransitionSpec spec);
}

/// <summary>已注册图层锁屏过渡的句柄；释放时从场景移除并重置变换。</summary>
public interface ISceneTransitionRegistration : IDisposable
{
    /// <summary>更新该图层的锁屏过渡动画规格。</summary>
    void UpdateSpec(LayerTransitionSpec spec);
}
