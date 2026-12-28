using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Media3D;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>为场景内的图层提供与背景同步的视差驱动。</summary>
public interface ISceneParallaxHost
{
    /// <summary>注册一个受场景视差驱动的目标视觉元素；strengthOverride 为 null 时跟随背景视差强度。</summary>
    ISceneParallaxRegistration Register(UIElement target, double? strengthOverride);

    /// <summary>注册一个受场景视差驱动的目标视觉元素，分别指定鼠标与姿态视差强度覆盖；为 null 时跟随背景对应强度。</summary>
    ISceneParallaxRegistration Register(UIElement target, double? pointerStrengthOverride, double? attitudeStrengthOverride)
        => Register(target, pointerStrengthOverride);
}

/// <summary>驱动图层内容的三维旋转，保留原视差宿主的注册协议。</summary>
public interface ISceneParallax3DHost : ISceneParallaxHost
{
    ISceneParallaxRegistration RegisterRotation(UIElement target, CompositeTransform3D rotation,
        double? pointerStrengthOverride, double? attitudeStrengthOverride);
}

/// <summary>已注册图层视差的句柄；释放时从场景移除并重置变换。</summary>
public interface ISceneParallaxRegistration : IDisposable
{
    /// <summary>更新视差强度覆盖；传入 null 时恢复跟随背景视差强度。</summary>
    void SetStrengthOverride(double? strengthOverride);

    /// <summary>分别更新鼠标与姿态视差强度覆盖；传入 null 时恢复跟随背景对应强度。</summary>
    void SetStrengthOverrides(double? pointerStrengthOverride, double? attitudeStrengthOverride)
        => SetStrengthOverride(pointerStrengthOverride);
}
