using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;

namespace OhMyLockScreen.Models.Features.Layout;

[SchemaAnnotation("网格子项定位设置；仅当父图层或父容器的 Kind 为 Grid 时生效。")]
public partial class GridLayoutFeatureSettings : ObservableObject, IFeatureSettings
{
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("从 0 开始的行索引。", Minimum = 0)]
    private int _row;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("从 0 开始的列索引。", Minimum = 0)]
    private int _column;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("跨越的行数，默认 1。", Minimum = 1)]
    private int _rowSpan = 1;
    [ObservableProperty]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [property: SchemaAnnotation("跨越的列数，默认 1。", Minimum = 1)]
    private int _columnSpan = 1;
}
