using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Models.Features.Layout;

public abstract partial class TransformSettingsBase : ManagedObject, IFeatureSettings
{
    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("在自身布局位置基础上的水平附加位移。", Unit = "DIP")]
    [EditorProperty("X", Description = "水平平移")]
    public partial double TranslateX { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("在自身布局位置基础上的垂直附加位移。", Unit = "DIP")]
    [EditorProperty("Y", Description = "竖直平移")]
    public partial double TranslateY { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("绕变换原点顺时针旋转角度。", Unit = "deg")]
    [EditorProperty("角度", Description = "旋转角度")]
    public partial double Rotation { get; set; }

    [ManagedProperty(DefaultValue = 1d)]
    [SchemaAnnotation("水平缩放倍率，FlipHorizontal 会在渲染时对其额外取反。")]
    [EditorProperty("X", Description = "水平缩放")]
    public partial double ScaleX { get; set; }

    [ManagedProperty(DefaultValue = 1d)]
    [SchemaAnnotation("垂直缩放倍率，FlipVertical 会在渲染时对其额外取反。")]
    [EditorProperty("Y", Description = "竖直缩放")]
    public partial double ScaleY { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public partial bool FlipHorizontal { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public partial bool FlipVertical { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("仅控制编辑器交互缩放时是否默认保持等比（按 Shift 临时切换），不影响渲染。")]
    public partial bool IsScaleLocked { get; set; }

    [ManagedProperty(DefaultValue = 0.5)]
    [SchemaAnnotation("归一化水平变换原点（0 为左边缘，0.5 为中心，1 为右边缘）。")]
    [EditorProperty("X", Description = "水平变换中心")]
    public partial double OriginX { get; set; }

    [ManagedProperty(DefaultValue = 0.5)]
    [SchemaAnnotation("归一化垂直变换原点（0 为上边缘，0.5 为中心，1 为下边缘）。")]
    [EditorProperty("Y", Description = "竖直变换中心")]
    public partial double OriginY { get; set; }
}

public sealed partial class TransformFeatureSettings : TransformSettingsBase
{
    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("水平斜切角度。", Minimum = -89, Maximum = 89, Unit = "deg")]
    [EditorProperty("X", Description = "水平斜切")]
    public partial double SkewX { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("垂直斜切角度。", Minimum = -89, Maximum = 89, Unit = "deg")]
    [EditorProperty("Y", Description = "竖直斜切")]
    public partial double SkewY { get; set; }
}
