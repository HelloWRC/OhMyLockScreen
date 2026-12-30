using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Schema;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Shared.Models.Scene;

[Bindable]
public partial class GridElement : ManagedObject
{
    [ManagedProperty]
    public partial GridElementMode Mode { get; set; }

    [ManagedProperty(DefaultValue = 1d)]
    [SchemaAnnotation("轨道尺寸值：Star 模式为比例权重，Fixed 模式为 DIP 像素值，Auto 模式忽略该值。", Minimum = 0)]
    public partial double Value { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("轨道最小限制尺寸。", Minimum = 0, Unit = "DIP")]
    public partial double MinValue { get; set; }

    [ManagedProperty(DefaultValue = double.PositiveInfinity)]
    [JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)]
    [SchemaAnnotation("轨道最大限制尺寸，默认 Infinity 表示无上限。", Minimum = 0, Unit = "DIP")]
    public partial double MaxValue { get; set; }
}

public enum GridElementMode
{
    [SchemaAnnotation("按可用剩余空间的比例权重（Value）分配尺寸。")]
    Star,
    [SchemaAnnotation("固定为 Value 指定的 DIP 尺寸。")]
    Fixed,
    [SchemaAnnotation("根据子元素内容自动适配尺寸，忽略 Value。")]
    Auto
}
