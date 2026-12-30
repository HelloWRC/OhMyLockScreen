using System.Text.Json.Serialization;
using Windows.UI.Xaml;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.FeatureHost;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Helpers.Serialization;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Features.Layout;

[Bindable]
public partial class LayoutFeatureSettings : ManagedObject, IFeatureSettings
{
    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("固定宽度，仅当 IsAutoWidth 为 false 时生效。", Minimum = 0, Unit = "DIP")]
    public partial double Width { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [SchemaAnnotation("固定高度，仅当 IsAutoHeight 为 false 时生效。", Minimum = 0, Unit = "DIP")]
    public partial double Height { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时忽略 Width 并按内容或布局自适应宽度。")]
    public partial bool IsAutoWidth { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("为 true 时忽略 Height 并按内容或布局自适应高度。")]
    public partial bool IsAutoHeight { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("仅控制编辑器画布拖拽落点是否自动改写对齐方式与 Margin；不影响锁屏运行态。")]
    public partial bool IsAutoAlignment { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public partial VerticalAlignment VerticalAlignment { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public partial HorizontalAlignment HorizontalAlignment { get; set; }

    [ManagedProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(ThicknessJsonConverter))]
    [SchemaAnnotation("外边距；在 Canvas 中以 Left/Top（对齐为 Left/Top 时）定位，在 Grid 中配合对齐决定偏移。", Unit = "DIP")]
    public partial Thickness Margin { get; set; }
}
