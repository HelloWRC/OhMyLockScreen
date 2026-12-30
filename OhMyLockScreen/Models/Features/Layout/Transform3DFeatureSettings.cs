using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Schema;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Features.Layout;

[Bindable]
public sealed partial class Transform3DFeatureSettings : TransformSettingsBase
{
    public const string FeatureId = "omls.features.layout.transform3d";

    [ManagedProperty]
    [SchemaAnnotation("沿 Z 轴平移，正值靠近观察者。", Unit = "DIP")]
    public partial double TranslateZ { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("绕 X 轴旋转的角度。", Unit = "deg")]
    public partial double RotationX { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("绕 Y 轴旋转的角度。", Unit = "deg")]
    public partial double RotationY { get; set; }

    [ManagedProperty(DefaultValue = 1d)]
    [SchemaAnnotation("沿局部 Z 轴缩放的倍率，变换中心位于组件平面时无影响。")]
    public partial double ScaleZ { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("变换中心相对组件平面的深度。", Unit = "DIP")]
    public partial double OriginZ { get; set; }
}
