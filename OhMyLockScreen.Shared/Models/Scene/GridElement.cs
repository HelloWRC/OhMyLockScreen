using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Shared.Models.Scene;

public partial class GridElement : ObservableObject
{
    [ObservableProperty] private GridElementMode _mode;
    [ObservableProperty]
    [property: SchemaAnnotation("轨道尺寸值：Star 模式为比例权重，Fixed 模式为 DIP 像素值，Auto 模式忽略该值。", Minimum = 0)]
    private double _value = 1;
    [ObservableProperty]
    [property: SchemaAnnotation("轨道最小限制尺寸。", Minimum = 0, Unit = "DIP")]
    private double _minValue;
    [ObservableProperty]
    [property: JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)]
    [property: SchemaAnnotation("轨道最大限制尺寸，默认 Infinity 表示无上限。", Minimum = 0, Unit = "DIP")]
    private double _maxValue = double.PositiveInfinity;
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
