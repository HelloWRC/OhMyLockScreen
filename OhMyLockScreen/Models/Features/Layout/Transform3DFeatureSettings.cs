using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Models.Features.Layout;

public sealed partial class Transform3DFeatureSettings : TransformSettingsBase
{
    public const string FeatureId = "omls.features.layout.transform3d";

    [ObservableProperty]
    [property: SchemaAnnotation("沿 Z 轴平移，正值靠近观察者。", Unit = "DIP")]
    private double _translateZ;

    [ObservableProperty]
    [property: SchemaAnnotation("绕 X 轴旋转的角度。", Unit = "deg")]
    private double _rotationX;

    [ObservableProperty]
    [property: SchemaAnnotation("绕 Y 轴旋转的角度。", Unit = "deg")]
    private double _rotationY;

    [ObservableProperty]
    [property: SchemaAnnotation("沿局部 Z 轴缩放的倍率，变换中心位于组件平面时无影响。")]
    private double _scaleZ = 1;

    [ObservableProperty]
    [property: SchemaAnnotation("变换中心相对组件平面的深度。", Unit = "DIP")]
    private double _originZ;
}
