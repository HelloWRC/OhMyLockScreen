using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Models.Features.Layout;

public sealed partial class CameraFeatureSettings : ObservableObject, IFeatureSettings
{
    public const string FeatureId = "omls.features.layout.camera";
    public const double DefaultDepth = 1000;

    [ObservableProperty]
    [property: SchemaAnnotation("观察者到 Z=0 平面的距离，值越大透视越弱。", Minimum = 1, Unit = "DIP")]
    private double _depth = DefaultDepth;

    [ObservableProperty]
    [property: SchemaAnnotation("透视中心相对容器中心的水平偏移。", Unit = "DIP")]
    private double _offsetX;

    [ObservableProperty]
    [property: SchemaAnnotation("透视中心相对容器中心的垂直偏移。", Unit = "DIP")]
    private double _offsetY;
}
