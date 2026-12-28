using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Models.Features.Layout;

public abstract partial class TransformSettingsBase : ObservableObject, IFeatureSettings
{
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("在自身布局位置基础上的水平附加位移。", Unit = "DIP")]
    private double _translateX;

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("在自身布局位置基础上的垂直附加位移。", Unit = "DIP")]
    private double _translateY;

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("绕变换原点顺时针旋转角度。", Unit = "deg")]
    private double _rotation;

    [ObservableProperty]
    [property: SchemaAnnotation("水平缩放倍率，FlipHorizontal 会在渲染时对其额外取反。")]
    private double _scaleX = 1;

    [ObservableProperty]
    [property: SchemaAnnotation("垂直缩放倍率，FlipVertical 会在渲染时对其额外取反。")]
    private double _scaleY = 1;

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private bool _flipHorizontal;

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    private bool _flipVertical;

    [ObservableProperty]
    [property: SchemaAnnotation("仅控制编辑器交互缩放时是否默认保持等比（按 Shift 临时切换），不影响渲染。")]
    private bool _isScaleLocked = true;

    [ObservableProperty]
    [property: SchemaAnnotation("归一化水平变换原点（0 为左边缘，0.5 为中心，1 为右边缘）。")]
    private double _originX = 0.5;

    [ObservableProperty]
    [property: SchemaAnnotation("归一化垂直变换原点（0 为上边缘，0.5 为中心，1 为下边缘）。")]
    private double _originY = 0.5;
}

public sealed partial class TransformFeatureSettings : TransformSettingsBase
{
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("水平斜切角度。", Minimum = -89, Maximum = 89, Unit = "deg")]
    private double _skewX;

    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("垂直斜切角度。", Minimum = -89, Maximum = 89, Unit = "deg")]
    private double _skewY;
}
