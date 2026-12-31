using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Features.Layout;

[Bindable]
public sealed partial class CameraFeatureSettings : ManagedObject, IFeatureSettings
{
    public const string FeatureId = "omls.features.layout.camera";
    public const double DefaultDepth = 1000;

    [ManagedProperty(DefaultValue = DefaultDepth)]
    [SchemaAnnotation("观察者到 Z=0 平面的距离，值越大透视越弱。", Minimum = 1, Unit = "DIP")]
    [EditorProperty("透视距离", Description = "距离越大，透视效果越弱。")]
    [NumberEditor(Step = 10)]
    public partial double Depth { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("透视中心相对容器中心的水平偏移。", Unit = "DIP")]
    [EditorProperty("水平偏移", Description = "正值向右移动，负值向左移动。")]
    public partial double OffsetX { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("透视中心相对容器中心的垂直偏移。", Unit = "DIP")]
    [EditorProperty("垂直偏移", Description = "正值向下移动，负值向上移动。")]
    public partial double OffsetY { get; set; }
}
