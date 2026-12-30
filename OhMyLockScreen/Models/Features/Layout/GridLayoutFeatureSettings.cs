using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Features.Layout;

[SchemaAnnotation("网格子项定位设置；仅当父图层或父容器的 Kind 为 Grid 时生效。")]
[Bindable]
public partial class GridLayoutFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("从 0 开始的行索引。", Minimum = 0)]
    public partial int Row { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("从 0 开始的列索引。", Minimum = 0)]
    public partial int Column { get; set; }

    [ManagedProperty(DefaultValue = 1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("跨越的行数，默认 1。", Minimum = 1)]
    public partial int RowSpan { get; set; }

    [ManagedProperty(DefaultValue = 1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("跨越的列数，默认 1。", Minimum = 1)]
    public partial int ColumnSpan { get; set; }
}
