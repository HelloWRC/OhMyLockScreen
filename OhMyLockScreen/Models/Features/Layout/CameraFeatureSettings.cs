using OhMyLockScreen.Core.Properties;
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
    public partial double Depth { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("透视中心相对容器中心的水平偏移。", Unit = "DIP")]
    public partial double OffsetX { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("透视中心相对容器中心的垂直偏移。", Unit = "DIP")]
    public partial double OffsetY { get; set; }
}
